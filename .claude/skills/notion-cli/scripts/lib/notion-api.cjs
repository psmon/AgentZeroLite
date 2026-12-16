'use strict';
// Shared Notion REST client — Node stdlib only, no WSL / python / npm install.
// Secret resolution mirrors the rest of the skill: derive the repo root from this
// file's location so the scripts keep working when the repo is cloned elsewhere,
// and allow NOTION_SECRET_PATH to override for unusual layouts.

const fs = require('fs');
const path = require('path');
const https = require('https');

// scripts/lib -> scripts -> notion-cli -> skills -> .claude -> <repo root>
const REPO_ROOT = path.resolve(__dirname, '..', '..', '..', '..', '..');
const SECRET_PATH = process.env.NOTION_SECRET_PATH || path.join(REPO_ROOT, '.secret', 'notion.json');
const API_VERSION = process.env.NOTION_API_VERSION || '2022-06-28';

function token() {
  if (!fs.existsSync(SECRET_PATH)) {
    throw new Error(`Secret not found: ${SECRET_PATH}\nSet NOTION_SECRET_PATH or create .secret/notion.json`);
  }
  const key = JSON.parse(fs.readFileSync(SECRET_PATH, 'utf8')).api_key;
  if (!key) throw new Error(`api_key missing in ${SECRET_PATH}`);
  return key;
}

/** Call the Notion REST API. Returns parsed JSON (errors come back as objects, not throws). */
function api(method, endpoint, body) {
  return new Promise((resolve, reject) => {
    const payload = body ? Buffer.from(JSON.stringify(body), 'utf8') : null;
    const headers = {
      Authorization: 'Bearer ' + token(),
      'Notion-Version': API_VERSION,
      'Content-Type': 'application/json',
    };
    if (payload) headers['Content-Length'] = payload.length;

    const req = https.request(
      { hostname: 'api.notion.com', path: '/v1' + endpoint, method, headers },
      (res) => {
        let raw = '';
        res.on('data', (c) => (raw += c));
        res.on('end', () => {
          try { resolve(JSON.parse(raw)); }
          catch (e) { resolve({ object: 'error', code: 'unparseable', message: raw.slice(0, 500), status: res.statusCode }); }
        });
      }
    );
    req.on('error', reject);
    if (payload) req.write(payload);
    req.end();
  });
}

/** Upload a file body to a file_uploads send URL as multipart/form-data. */
function sendFile(sendUrl, filePath, contentType) {
  return new Promise((resolve, reject) => {
    const boundary = '----notion' + Date.now().toString(16);
    const file = fs.readFileSync(filePath);
    const head = Buffer.from(
      `--${boundary}\r\nContent-Disposition: form-data; name="file"; filename="${path.basename(filePath)}"\r\n` +
      `Content-Type: ${contentType}\r\n\r\n`, 'utf8');
    const tail = Buffer.from(`\r\n--${boundary}--\r\n`, 'utf8');
    const body = Buffer.concat([head, file, tail]);
    const u = new URL(sendUrl);
    const req = https.request(
      {
        hostname: u.hostname, path: u.pathname + u.search, method: 'POST',
        headers: {
          Authorization: 'Bearer ' + token(),
          'Notion-Version': API_VERSION,
          'Content-Type': `multipart/form-data; boundary=${boundary}`,
          'Content-Length': body.length,
        },
      },
      (res) => {
        let raw = '';
        res.on('data', (c) => (raw += c));
        res.on('end', () => {
          try { resolve(JSON.parse(raw)); }
          catch (e) { resolve({ object: 'error', message: raw.slice(0, 500), status: res.statusCode }); }
        });
      }
    );
    req.on('error', reject);
    req.write(body);
    req.end();
  });
}

/** Walk every child block of a page/block, following pagination. */
async function allChildren(blockId, depth = 0) {
  const out = [];
  let cursor = null;
  for (;;) {
    const r = await api('GET', `/blocks/${blockId}/children?page_size=100` + (cursor ? `&start_cursor=${cursor}` : ''));
    if (!r.results) throw new Error(`children fetch failed: ${r.code} ${r.message || ''}`);
    for (const b of r.results) {
      out.push(b);
      if (b.has_children && depth < 3) out.push(...(await allChildren(b.id, depth + 1)));
    }
    if (!r.has_more) break;
    cursor = r.next_cursor;
  }
  return out;
}

/**
 * Append blocks in batches of 100 (the API cap). Optionally insert after a block.
 *
 * When `after` is given the anchor has to MOVE with each batch: the API inserts
 * a batch immediately after the anchor, so reusing the original anchor would put
 * batch 2 in front of batch 1, and a >100-block insert would come out shuffled.
 * Each batch therefore re-anchors on the last block the previous batch created.
 *
 * Returns `{ count, ids }` — the ids let a caller report, or undo, exactly what
 * it put in.
 */
async function appendBlocks(pageId, blocks, after) {
  const created = [];
  let anchor = after;
  for (let i = 0; i < blocks.length; i += 100) {
    const body = { children: blocks.slice(i, i + 100) };
    if (anchor) body.after = anchor;
    const r = await api('PATCH', `/blocks/${pageId}/children`, body);
    if (!r.results) throw new Error(`append failed at ${i}: ${r.code} ${r.message || ''}`);
    // With `after`, the API answers with the new blocks AND every sibling that
    // follows them — measured: inserting one callout came back with 100 blocks,
    // 99 of which already existed. Only the first N are ours, so take exactly
    // what we sent. Reporting the rest would be bad enough; handing them to a
    // caller as an "undo" list would delete most of the page.
    const mine = r.results.slice(0, body.children.length);
    for (const b of mine) created.push(b.id);
    if (anchor && mine.length) anchor = mine[mine.length - 1].id;
  }
  return { count: created.length, ids: created };
}

/** The concatenated plain text of one block, whatever its type. */
function blockText(block) {
  const body = block[block.type];
  if (!body) return '';
  const rich = body.rich_text || body.caption || body.title;
  if (!Array.isArray(rich)) return '';
  return rich.map((r) => r.plain_text || '').join('');
}

/** Top-level children only — an anchor lookup has no business recursing. */
async function topLevelChildren(pageId) {
  const out = [];
  let cursor = null;
  for (;;) {
    const r = await api('GET', `/blocks/${pageId}/children?page_size=100` + (cursor ? `&start_cursor=${cursor}` : ''));
    if (!r.results) throw new Error(`children fetch failed: ${r.code} ${r.message || ''}`);
    out.push(...r.results);
    if (!r.has_more) break;
    cursor = r.next_cursor;
  }
  return out;
}

function fail(msg) { console.error('error: ' + msg); process.exit(1); }

module.exports = { api, sendFile, allChildren, topLevelChildren, blockText, appendBlocks, fail, REPO_ROOT, SECRET_PATH, API_VERSION };
