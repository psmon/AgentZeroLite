#!/usr/bin/env node
'use strict';
// notion-publish.cjs — the primary Notion publishing path (v2.0.0).
//
// Runs on plain Node (>=18) with the standard library only: no WSL, no ntn, no
// python, no npm install. That matters because the WSL/ntn path has a single point
// of failure — if the WSL VM loses networking, every publish stops. This path only
// needs the machine's own network stack.
//
// Subcommands:
//   create <parent_page_id> <file.md> [--title "..."] [--icon 📘]
//   update <page_id>        <file.md> [--title "..."]     (replaces page content)
//   attach <page_id>        <image>   [after_block_id]     (<=5MB, Free-plan safe)
//   title  <page_id>        "<title>"
//   get    <page_id>
//   blocks <page_id>        [limit]
//
// Markdown handling is deliberate: YAML frontmatter is stripped, and unless you pass
// --title the leading `# H1` becomes the page title rather than a duplicate heading
// block. Both are things you otherwise have to remember every single time.

const fs = require('fs');
const path = require('path');
const { api, sendFile, allChildren, topLevelChildren, blockText, appendBlocks, fail } = require('./lib/notion-api.cjs');
const { convert } = require('./lib/md2blocks.cjs');

/**
 * A flag takes the next token as its value, unless that token is another flag
 * or there is none — then it is a bare switch and its value is `true`. Without
 * this, `--at-end` at the end of the line would swallow `undefined` and read as
 * "not given".
 */
function parseFlags(argv) {
  const flags = {}; const rest = [];
  for (let i = 0; i < argv.length; i++) {
    if (!argv[i].startsWith('--')) { rest.push(argv[i]); continue; }
    const next = argv[i + 1];
    if (next === undefined || next.startsWith('--')) flags[argv[i].slice(2)] = true;
    else flags[argv[i].slice(2)] = argv[++i];
  }
  return { flags, rest };
}

/** Strip YAML frontmatter; lift the leading H1 out as the title unless one was given. */
function readMarkdown(file, explicitTitle) {
  if (!fs.existsSync(file)) fail(`markdown not found: ${file}`);
  let md = fs.readFileSync(file, 'utf8').replace(/^﻿/, '');
  md = md.replace(/^---\r?\n[\s\S]*?\r?\n---\r?\n/, '');
  let title = explicitTitle;
  const h1 = md.match(/^\s*#\s+(.+?)\s*$/m);
  if (!title && h1 && md.trimStart().startsWith('#')) {
    title = h1[1].replace(/\*\*/g, '').replace(/`/g, '').trim();
    md = md.replace(/^\s*#\s+.*\r?\n/, '');
  }
  return { md: md.replace(/^\s+/, ''), title };
}

const richTitle = (t) => [{ type: 'text', text: { content: String(t).slice(0, 2000) } }];

async function cmdCreate(rest, flags) {
  const [parent, file] = rest;
  if (!parent || !file) fail('usage: create <parent_page_id> <file.md> [--title "..."] [--icon 📘]');
  const { md, title } = readMarkdown(file, flags.title);
  if (!title) fail('no title: add a leading "# Heading" to the markdown or pass --title');
  const blocks = convert(md);

  const payload = {
    parent: { type: 'page_id', page_id: parent },
    properties: { title: { title: richTitle(title) } },
    children: blocks.slice(0, 100),
  };
  if (flags.icon) payload.icon = { type: 'emoji', emoji: flags.icon };

  const page = await api('POST', '/pages', payload);
  if (!page.id) fail(`create failed: ${page.code} — ${(page.message || '').slice(0, 400)}`);

  const appended = blocks.length > 100 ? (await appendBlocks(page.id, blocks.slice(100))).count : 0;
  const fresh = await api('GET', '/pages/' + page.id);
  console.log(JSON.stringify({
    status: 'ok', action: 'create', id: page.id,
    title: fresh.properties.title.title.map((t) => t.plain_text).join(''),
    blocks: blocks.length, appended,
    url: fresh.url, public_url: fresh.public_url,
  }, null, 2));
}

async function cmdUpdate(rest, flags) {
  const [pageId, file] = rest;
  if (!pageId || !file) fail('usage: update <page_id> <file.md> [--title "..."]');
  const { md, title } = readMarkdown(file, flags.title);
  const blocks = convert(md);

  // Replace semantics: the API has no "replace children", so clear then append.
  // Only top-level children are deleted; their nested children go with them.
  const existing = await api('GET', `/blocks/${pageId}/children?page_size=100`);
  if (!existing.results) fail(`fetch failed: ${existing.code} — ${(existing.message || '').slice(0, 300)}`);
  let ids = existing.results.map((b) => b.id);
  let cursor = existing.has_more ? existing.next_cursor : null;
  while (cursor) {
    const more = await api('GET', `/blocks/${pageId}/children?page_size=100&start_cursor=${cursor}`);
    ids = ids.concat((more.results || []).map((b) => b.id));
    cursor = more.has_more ? more.next_cursor : null;
  }
  for (const id of ids) await api('DELETE', '/blocks/' + id);

  const appended = (await appendBlocks(pageId, blocks)).count;
  if (title) await api('PATCH', '/pages/' + pageId, { properties: { title: { title: richTitle(title) } } });

  const fresh = await api('GET', '/pages/' + pageId);
  console.log(JSON.stringify({
    status: 'ok', action: 'update', id: pageId,
    title: fresh.properties.title.title.map((t) => t.plain_text).join(''),
    removed: ids.length, blocks: appended,
    public_url: fresh.public_url,
  }, null, 2));
}

async function cmdAttach(rest) {
  const [pageId, img, after] = rest;
  if (!pageId || !img) fail('usage: attach <page_id> <image> [after_block_id]');
  if (!fs.existsSync(img)) fail(`image not found: ${img}`);
  const size = fs.statSync(img).size;
  if (size > 5 * 1024 * 1024) fail(`image is ${(size / 1048576).toFixed(2)}MB — the single-part upload cap is 5MB`);

  const ext = path.extname(img).toLowerCase();
  const ct = { '.png': 'image/png', '.gif': 'image/gif', '.webp': 'image/webp', '.svg': 'image/svg+xml' }[ext] || 'image/jpeg';

  const created = await api('POST', '/file_uploads', { mode: 'single_part', filename: path.basename(img), content_type: ct });
  if (!created.id) fail(`file_upload create failed: ${created.code} — ${(created.message || '').slice(0, 300)}`);

  const sent = await sendFile(created.upload_url || `https://api.notion.com/v1/file_uploads/${created.id}/send`, img, ct);
  if (sent.status !== 'uploaded' && sent.object !== 'file_upload') fail(`upload failed: ${JSON.stringify(sent).slice(0, 300)}`);

  const body = { children: [{ object: 'block', type: 'image', image: { type: 'file_upload', file_upload: { id: created.id } } }] };
  if (after) body.after = after;
  const patched = await api('PATCH', `/blocks/${pageId}/children`, body);
  if (!patched.results) fail(`image block insert failed: ${(patched.message || '').slice(0, 300)}`);

  console.log(JSON.stringify({
    status: 'ok', action: 'attach', file: path.basename(img),
    size_mb: +(size / 1048576).toFixed(2), upload_id: created.id,
    block_id: patched.results[0].id, after: after || null,
  }, null, 2));
}

/**
 * Put a markdown fragment into a page WITHOUT rebuilding it.
 *
 * `update` is a nuke-and-rebuild: it deletes every child block and appends the
 * file again. That is correct for a rewrite, but it is the wrong tool for a
 * small edit, because anything the markdown does not contain is destroyed —
 * uploaded images most of all, since they live only in Notion and re-attaching
 * them costs one upload each. Measured: adding a single cross-link callout to a
 * published page cost one update plus five re-attaches, and every block id on
 * the page was reissued.
 *
 * So `insert` touches nothing that is already there. Anchor it by block id when
 * you have one, or by text when you do not — text is what survives an update,
 * so a heading you can see on the page is a more durable anchor than an id.
 */
async function cmdInsert(rest, flags) {
  const [pageId, file] = rest;
  if (!pageId || !file) {
    fail('usage: insert <page_id> <fragment.md> (--after <block_id> | --after-text "<substring>" | --before-text "<substring>" | --at-end)');
  }
  if (!fs.existsSync(file)) fail(`markdown not found: ${file}`);

  // A fragment has no title to lift — a leading "# " is a real heading here.
  const md = fs.readFileSync(file, 'utf8')
    .replace(/^﻿/, '')
    .replace(/^---\r?\n[\s\S]*?\r?\n---\r?\n/, '')
    .replace(/^\s+/, '');
  const blocks = convert(md);
  if (!blocks.length) fail('the fragment produced no blocks — is the file empty?');

  const anchors = ['after', 'after-text', 'before-text', 'at-end'].filter((k) => flags[k] !== undefined);
  if (anchors.length !== 1) fail(`give exactly one anchor, not ${anchors.length} (${anchors.join(', ') || 'none'})`);

  let after = null;
  let how = anchors[0];

  if (flags.after) {
    after = flags.after;
  } else if (flags['after-text'] || flags['before-text']) {
    const needle = flags['after-text'] || flags['before-text'];
    const children = await topLevelChildren(pageId);
    const hit = children.findIndex((b) => blockText(b).includes(needle));
    if (hit < 0) fail(`no top-level block contains ${JSON.stringify(needle)} — check the text as Notion stored it (it rewrites some links)`);
    const dupes = children.filter((b) => blockText(b).includes(needle)).length;
    if (dupes > 1) fail(`${dupes} blocks contain ${JSON.stringify(needle)} — use a longer substring so the anchor is unambiguous`);
    if (flags['after-text']) {
      after = children[hit].id;
    } else {
      // The API can insert after a block but never before one, so "before X"
      // means "after whatever precedes X". Nothing precedes the first block.
      if (hit === 0) fail('that block is the first on the page, and the API cannot insert before it — anchor on the block after it instead');
      after = children[hit - 1].id;
    }
    how = `${anchors[0]}: ${needle}`;
  }
  // --at-end leaves `after` null, which appends.

  const { count, ids } = await appendBlocks(pageId, blocks, after);
  console.log(JSON.stringify({
    status: 'ok', action: 'insert', id: pageId,
    inserted: count, anchor: how, after: after,
    block_ids: ids,
    undo: `notion-publish.cjs rm ${pageId} ${ids.join(' ')}`,
  }, null, 2));
}

/** Archive blocks by id — the undo for `insert`, and the only way to drop one block. */
async function cmdRm(rest) {
  const [pageId, ...ids] = rest;
  if (!pageId || !ids.length) fail('usage: rm <page_id> <block_id> [block_id ...]');
  const removed = [];
  const failed = [];
  for (const id of ids) {
    const r = await api('DELETE', '/blocks/' + id);
    if (r.id) removed.push(id);
    else failed.push({ id, error: (r.message || r.code || 'unknown').slice(0, 160) });
  }
  console.log(JSON.stringify({
    status: failed.length ? 'partial' : 'ok', action: 'rm', id: pageId,
    removed: removed.length, failed,
  }, null, 2));
  if (failed.length) process.exit(1);
}

async function cmdTitle(rest) {
  const [pageId, title] = rest;
  if (!pageId || !title) fail('usage: title <page_id> "<title>"');
  const r = await api('PATCH', '/pages/' + pageId, { properties: { title: { title: richTitle(title) } } });
  if (!r.id) fail(`title patch failed: ${r.code} — ${(r.message || '').slice(0, 300)}`);
  console.log(JSON.stringify({ status: 'ok', action: 'title', title: r.properties.title.title.map((t) => t.plain_text).join(''), public_url: r.public_url }, null, 2));
}

async function cmdGet(rest) {
  const [pageId] = rest;
  if (!pageId) fail('usage: get <page_id>');
  const r = await api('GET', '/pages/' + pageId);
  if (!r.id) fail(`get failed: ${r.code} — ${(r.message || '').slice(0, 300)}`);
  console.log(JSON.stringify({
    id: r.id, title: r.properties.title.title.map((t) => t.plain_text).join(''),
    icon: r.icon && r.icon.emoji, url: r.url, public_url: r.public_url,
    parent: r.parent, last_edited_time: r.last_edited_time,
  }, null, 2));
}

async function cmdBlocks(rest) {
  const [pageId, limit] = rest;
  if (!pageId) fail('usage: blocks <page_id> [limit]');
  const all = await allChildren(pageId);
  const n = limit ? parseInt(limit, 10) : all.length;
  const counts = {};
  all.forEach((b) => { counts[b.type] = (counts[b.type] || 0) + 1; });
  console.error(`total ${all.length} blocks ${JSON.stringify(counts)}`);
  all.slice(0, n).forEach((b) => {
    const node = b[b.type] || {};
    const text = (node.rich_text || []).map((x) => x.plain_text).join('');
    console.log(`${b.id} [${b.type}] ${text.slice(0, 90)}`);
  });
}

(async () => {
  const [cmd, ...argv] = process.argv.slice(2);
  const { flags, rest } = parseFlags(argv);
  try {
    switch (cmd) {
      case 'create': return await cmdCreate(rest, flags);
      case 'update': return await cmdUpdate(rest, flags);
      case 'insert': return await cmdInsert(rest, flags);
      case 'rm': return await cmdRm(rest);
      case 'attach': return await cmdAttach(rest);
      case 'title': return await cmdTitle(rest);
      case 'get': return await cmdGet(rest);
      case 'blocks': return await cmdBlocks(rest);
      default:
        console.error('usage: notion-publish.cjs {create|update|insert|rm|attach|title|get|blocks} ...');
        process.exit(2);
    }
  } catch (e) { fail(e.message); }
})();
