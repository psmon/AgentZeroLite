# Notion publishing — the notion-cli skill, as tech-writer uses it

Owner: tech-writer. Snapshot: 2026-12-16. Tool: `.claude/skills/notion-cli/` (brought in from
`C:\code\psmon\my-note` on 2026-12-16; its secret is `.secret/notion.json`, git-ignored).

## The call map

```bash
node .claude/skills/notion-cli/scripts/notion-publish.cjs <sub> ...
#   create <parentPageId> <title> <markdownFile>   new page under a parent
#   update <pageId> <markdownFile>                  replace a page's body
#   insert <pageId> ...                             append block(s) to a page
#   get    <pageId>                                 page meta (title, url, parent)
#   blocks <pageId>                                 the page's block tree
```

Low-level REST (for anything the subcommands do not cover): require
`.claude/skills/notion-cli/scripts/lib/notion-api.cjs` and call `api(method, path, body)`.
It resolves the token from `.secret/notion.json` (or `NOTION_SECRET_PATH`).

## Access (measured 2026-12-16)

- Integration name: **mynote**. Token valid; `/users/me` and `/search` work.
- **A page must be shared with the integration** or every call returns `object_not_found`
  ("Make sure the relevant pages and databases are shared with your integration"). This is the
  first gate before any write — verify with `get <pageId>`.
- Shared and writable: the **AI-DOC** page (`34db85459d5580f2a56ae5b07653a370`) and its children.
- NOT shared (measured): the page `3fbb85459d5580a19e3dd365ad672346` (the link first given). To use
  it, the operator adds the mynote connection in Notion (••• → Connections → mynote).

## The PDSA-record structure

- Home page (created under AI-DOC): **AgentZero PDSA 자가개선 로그**
  = `438b85459d5581c69530e7d231904a76`
  (https://app.notion.com/p/AgentZero-PDSA-438b85459d5581c69530e7d231904a76).
- One **sub-page per cycle** under the home page, title `Cycle #N — <주제>`.
- Each cycle page: 가설(Plan) · 실행/측정(Do) · 분석(Study) · 개선·결정(Act) · 회고. Evidence quoted
  from the ao session log and `git` — never from memory.

## Traps met

- Write probe without litter: create a child page, then `PATCH /pages/<id> {archived:true}` to
  remove it. (Used once to confirm B-plan writability.)
- `page_id` in a URL has no dashes; the API accepts it with or without, but `get`/`blocks` want the
  32-char form. `.replace(/-/g,"")` normalises.
