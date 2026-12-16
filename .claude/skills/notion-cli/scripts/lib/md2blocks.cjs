'use strict';
// Markdown -> Notion blocks converter (Notion-Version 2022-06-28).
// Pure function, no network: feed it markdown, get an array of Notion block objects.
//
// Why this exists: the public Notion API only accepts block objects, never raw
// markdown. Every publish path therefore needs this conversion somewhere. Doing it
// here in Node keeps the whole pipeline on one runtime with no external dependency.
//
// Supports: headings (h1-h3), paragraphs, bullet/numbered lists, tables, fenced code,
// blockquotes (with nested bullets as children), dividers, and <callout icon color> blocks.
// Inline: **bold**, *italic*, `code`, ~~strike~~, [text](url).

const MAX_TEXT = 1900;

function rich(str) {
  const out = [];
  if (!str) return out;
  // token order matters: code first so markers inside code are literal
  const re = /(`[^`]+`)|(\[[^\]]*\]\([^)\s]+\))|(\*\*[^*]+\*\*)|(~~[^~]+~~)|(\*[^*\n]+\*)/g;
  let last = 0, m;
  const push = (content, ann, link) => {
    if (!content) return;
    for (let i = 0; i < content.length; i += MAX_TEXT) {
      const chunk = content.slice(i, i + MAX_TEXT);
      const t = { type: 'text', text: { content: chunk } };
      if (link) t.text.link = { url: link };
      if (ann) t.annotations = ann;
      out.push(t);
    }
  };
  while ((m = re.exec(str)) !== null) {
    push(str.slice(last, m.index));
    const tok = m[0];
    if (m[1]) push(tok.slice(1, -1), { code: true });
    else if (m[2]) {
      const mm = tok.match(/^\[([^\]]*)\]\(([^)\s]+)\)$/);
      let label = mm[1], url = mm[2];
      // strip inline markers inside link label (Notion link text is plain here)
      const ann = {};
      if (/^\*\*[\s\S]*\*\*$/.test(label)) { label = label.slice(2, -2); ann.bold = true; }
      push(label || url, Object.keys(ann).length ? ann : null, url);
    } else if (m[3]) push(tok.slice(2, -2), { bold: true });
    else if (m[4]) push(tok.slice(2, -2), { strikethrough: true });
    else if (m[5]) push(tok.slice(1, -1), { italic: true });
    last = m.index + tok.length;
  }
  push(str.slice(last));
  return out.slice(0, 100);
}

const p = (t) => ({ object: 'block', type: 'paragraph', paragraph: { rich_text: rich(t) } });

function convert(md) {
  const lines = md.replace(/\r\n/g, '\n').split('\n');
  const blocks = [];
  let i = 0;
  const splitRow = (l) => l.trim().replace(/^\|/, '').replace(/\|$/, '').split('|').map((c) => c.trim());

  while (i < lines.length) {
    const line = lines[i];
    const t = line.trim();

    if (t === '') { i++; continue; }

    // fenced code
    if (/^```/.test(t)) {
      const lang = t.slice(3).trim() || 'plain text';
      const buf = [];
      i++;
      while (i < lines.length && !/^```/.test(lines[i].trim())) buf.push(lines[i++]);
      i++;
      const known = ['javascript','typescript','python','bash','shell','json','yaml','csharp','c#','sql','html','css','go','rust','java','markdown','diff','plain text','powershell','mermaid','xml','docker','graphql','kotlin','scala','swift','php','ruby','r','elixir','erlang','haskell','lua','perl','scheme','protobuf','toml','ini','makefile'];
      let l = lang.toLowerCase();
      if (l === 'csharp') l = 'c#';
      if (!known.includes(l)) l = 'plain text';
      blocks.push({ object: 'block', type: 'code', code: { rich_text: [{ type: 'text', text: { content: buf.join('\n').slice(0, 1900) } }], language: l } });
      continue;
    }

    // callout (XML-ish, single or multi line until </callout>)
    if (/^<callout/i.test(t)) {
      const icon = (t.match(/icon="([^"]*)"/) || [])[1] || '💡';
      const color = (t.match(/color="([^"]*)"/) || [])[1] || 'gray_background';
      const buf = [];
      i++;
      while (i < lines.length && !/^<\/callout>/i.test(lines[i].trim())) buf.push(lines[i++]);
      i++;
      const norm = color.endsWith('_bg') ? color.replace(/_bg$/, '_background') : color;
      blocks.push({ object: 'block', type: 'callout', callout: { rich_text: rich(buf.join(' ').trim()), icon: { type: 'emoji', emoji: icon }, color: norm } });
      continue;
    }

    // divider
    if (/^---+$/.test(t)) { blocks.push({ object: 'block', type: 'divider', divider: {} }); i++; continue; }

    // heading
    const h = t.match(/^(#{1,3})\s+(.*)$/);
    if (h) {
      const lvl = h[1].length;
      const type = 'heading_' + lvl;
      blocks.push({ object: 'block', type, [type]: { rich_text: rich(h[2]) } });
      i++; continue;
    }

    // table
    if (/^\|/.test(t) && i + 1 < lines.length && /^\|[\s:|-]+\|?$/.test(lines[i + 1].trim())) {
      const header = splitRow(lines[i]);
      i += 2;
      const rows = [header];
      while (i < lines.length && /^\|/.test(lines[i].trim())) rows.push(splitRow(lines[i++]));
      const width = header.length;
      blocks.push({
        object: 'block', type: 'table',
        table: {
          table_width: width, has_column_header: true, has_row_header: false,
          children: rows.map((r) => ({
            object: 'block', type: 'table_row',
            table_row: { cells: Array.from({ length: width }, (_, c) => rich(r[c] || '')) },
          })),
        },
      });
      continue;
    }

    // blockquote (consume consecutive > lines)
    if (/^>/.test(t)) {
      const buf = [];
      while (i < lines.length && /^>/.test(lines[i].trim())) buf.push(lines[i++].trim().replace(/^>\s?/, ''));
      const children = [];
      let head = [];
      for (const b of buf) {
        if (/^[-*+]\s+/.test(b)) children.push({ object: 'block', type: 'bulleted_list_item', bulleted_list_item: { rich_text: rich(b.replace(/^[-*+]\s+/, '')) } });
        else if (b === '') continue;
        else if (children.length) children.push(p(b));
        else head.push(b);
      }
      const q = { object: 'block', type: 'quote', quote: { rich_text: rich(head.join(' ')) } };
      if (children.length) q.quote.children = children.slice(0, 100);
      blocks.push(q);
      continue;
    }

    // lists
    const b = t.match(/^[-*+]\s+(.*)$/);
    if (b) { blocks.push({ object: 'block', type: 'bulleted_list_item', bulleted_list_item: { rich_text: rich(b[1]) } }); i++; continue; }
    const n = t.match(/^\d+\.\s+(.*)$/);
    if (n) { blocks.push({ object: 'block', type: 'numbered_list_item', numbered_list_item: { rich_text: rich(n[1]) } }); i++; continue; }

    // paragraph: merge soft-wrapped lines
    const buf = [t];
    i++;
    while (i < lines.length) {
      const nx = lines[i].trim();
      if (nx === '' || /^(#{1,3} |[-*+] |\d+\.\s|\||>|```|---+$|<callout)/.test(nx)) break;
      buf.push(nx); i++;
    }
    blocks.push(p(buf.join(' ')));
  }
  return blocks;
}

module.exports = { convert, rich };

if (require.main === module) {
  const fs = require('fs');
  const blocks = convert(fs.readFileSync(process.argv[2], 'utf8'));
  fs.writeFileSync(process.argv[3], JSON.stringify(blocks), 'utf8');
  const counts = {};
  blocks.forEach((x) => { counts[x.type] = (counts[x.type] || 0) + 1; });
  console.log('blocks:', blocks.length, JSON.stringify(counts));
}
