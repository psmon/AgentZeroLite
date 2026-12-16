---
name: notion-cli
description: |
  Notion REST API를 CLI/스크립트로 호출하는 스킬. `.secret/notion.json` 의 Internal
  Integration Token 을 런타임에 로드해 **Node 표준 라이브러리만으로** 페이지 생성·갱신·
  이미지 첨부·조회를 수행한다. WSL·python·npm install 이 필요 없다.

  다음 상황에서 반드시 이 스킬을 사용할 것:
  - "노션에 발행", "Notion 페이지 생성/수정", "노션에 이미지 첨부", "노션 페이지 조회"
  - **이미 발행된 페이지에 블록 하나만 추가/삭제** — cross-link callout 삽입, 문단 한 개 보강,
    잘못 들어간 블록 제거 (`insert` / `rm` — 페이지를 다시 만들지 않는다)
  - **KO/EN 양판에 같은 수정을 넣어야 할 때** (한쪽 고치고 다른 쪽도 고치는 왕복)
  - 마크다운 문서를 Notion 페이지로 올려야 할 때 (하네스 Type B* / Type G 의 publishing 단계)
  - Notion MCP(`mcp__claude_ai_Notion__*`)가 이 세션에 연결돼 있지 않거나 404/권한으로 막혔을 때
  - "Notion API CLI 호출", "notion-publish", "ntn", "notion-curl" 언급 시
  - `.secret/notion.json` 형태의 토큰을 다른 컴퓨터에 부트스트랩할 때
  - 노션 발행이 실패했을 때의 진단 (401/404/블록 제한/이미지 업로드/한글 깨짐)

  스킬 생성/수정 시에는 반드시 skill-creator 스킬을 활용할 것.
disable-model-invocation: true
allowed-tools: Read, Write, Edit, Glob, Grep, Bash
---

# Notion CLI Skill — Node 주 경로 + WSL/ntn 보조 (v2.0.0)

**주 경로는 `scripts/notion-publish.cjs` 하나다.** Node 18+ 만 있으면 되고 WSL·python·
npm install 이 필요 없다.

v1.x 는 WSL 안의 `ntn` 바이너리에 발행 전체를 의존했는데, 그 구조에는 단일 실패 지점이
있었다 — **WSL VM 의 네트워크가 죽으면 발행이 통째로 멈춘다.** 2026-09-12 에 실제로 그 일이
일어났고(WSL 안에서 외부 전 호스트 불통), 복구를 위해 만든 경로가 지금의 주 경로다.
WSL 은 보조로 남는다.

---

## 1. 어떤 경로를 쓸 것인가

| 하려는 일 | 쓸 것 |
|---|---|
| 마크다운 → 새 Notion 페이지 | `notion-publish.cjs create` |
| 기존 페이지 본문 전체 교체 | `notion-publish.cjs update` |
| 로컬 이미지 첨부 (≤5MB) | `notion-publish.cjs attach` |
| 제목만 변경 | `notion-publish.cjs title` |
| 페이지 메타 / 블록 트리 확인 | `notion-publish.cjs get` / `blocks` |
| 그 밖의 임의 REST 호출 | `lib/notion-api.cjs` 의 `api()` 를 require 해서 직접 |
| 간단한 마크다운 페이지 생성 · 가벼운 검색 | Notion MCP (연결돼 있다면 더 간편) |
| ~~마크다운 변환이 필요한 발행~~ | ~~WSL + ntn~~ → **더 이상 1순위 아님** (§5) |

> **MCP 와의 관계**: Notion MCP 가 이 세션에 연결돼 있고 단순 작업이면 MCP 가 더 간편하다.
> 다만 MCP 는 세션마다 붙어 있지 않고 워크스페이스 권한에 막히기도 한다. 이 스킬은
> **항상 되는 경로**다. 자동화·CI·MCP 부재 상황에서는 이쪽을 쓴다.

---

## 2. 주 경로 — `notion-publish.cjs`

```bash
node .claude/skills/notion-cli/scripts/notion-publish.cjs <subcommand> ...
```

| 서브커맨드 | 동작 |
|---|---|
| `create <parent_page_id> <file.md> [--title "..."] [--icon 📘]` | 페이지 생성. 100블록씩 배치 append |
| `update <page_id> <file.md> [--title "..."]` | 기존 자식 블록 전부 삭제 후 재구성 (본문 교체) — **파괴적, §2-1 먼저 읽을 것** |
| `insert <page_id> <fragment.md> <앵커>` | 기존 블록을 **건드리지 않고** 조각을 끼워 넣는다. 앵커는 `--after <block_id>` / `--after-text "..."` / `--before-text "..."` / `--at-end` 중 하나 |
| `rm <page_id> <block_id> [block_id ...]` | 블록을 보관 처리(삭제). `insert` 의 undo |
| `attach <page_id> <image> [after_block_id]` | 단일파트 File Upload → image 블록 삽입 |
| `title <page_id> "<title>"` | 제목만 PATCH |
| `get <page_id>` | 페이지 메타 (title/url/public_url/parent) |
| `blocks <page_id> [limit]` | 블록 트리 재귀 조회 + 타입별 집계 |

출력은 JSON(`blocks` 만 사람이 읽는 형식), 실패는 stderr + exit 1.

### 마크다운 처리에서 자동으로 해주는 것

매번 손으로 챙기다 빠뜨리기 쉬운 두 가지를 스크립트가 처리한다.

1. **YAML frontmatter strip** — vault 파일의 `---` 블록이 페이지 상단에 그대로 박히는 사고 방지
2. **H1 → 페이지 제목 승격** — `--title` 을 안 주면 선두 `# 제목` 을 title 로 올리고 본문에서
   제거한다. Notion API 는 H1 을 자동으로 title 로 만들어주지 않아서, 이걸 안 하면 사이드바에
   "Untitled" 로 뜨고 본문엔 제목이 중복된다.

### 지원 마크다운

| 지원 | 미지원 (알고 쓸 것) |
|---|---|
| `#`~`###`, 문단, `-`/`1.` 리스트 | h4 이상 (Notion 에 없음) |
| 표 (헤더 행 자동) | 표 셀 안의 블록 요소 |
| ```` ``` ```` 코드펜스 (언어 매핑) | 중첩 리스트 들여쓰기 |
| `>` 인용 (내부 불릿은 자식 블록) | 각주, 정의 목록 |
| `---` 구분선 | |
| `<callout icon="📊" color="blue_bg">` | |
| `**bold**` `*italic*` `` `code` `` `~~strike~~` `[text](url)` | 링크 라벨 안의 복합 서식 |

문단 안의 소프트 줄바꿈은 **병합하지 않는다.** 마크다운 원본에서 한 문단을 한 줄로 쓰는 쪽이
결과가 깨끗하다 — 줄바꿈이 그대로 문단 분리로 렌더되기 때문이다.

### 표준 발행 흐름 (캐논)

```bash
S=.claude/skills/notion-cli/scripts/notion-publish.cjs
PARENT=34db85459d5580f2a56ae5b07653a370          # 예: AI-DOC

# 1) 본문 발행 — 이미지 자리는 본문에 callout 플레이스홀더로 남겨둔다
node $S create $PARENT private-doc/my-article.md --icon 📘

# 2) 플레이스홀더 block_id 확인
node $S blocks <page_id> 20 | grep '이미지 #1'

# 3) 이미지 첨부 (플레이스홀더 바로 뒤에 삽입)
node $S attach <page_id> image/gpt-image-2/2026-09-12-hero.png <callout_block_id>

# 4) 플레이스홀더 제거 — image 는 별도 블록이라 그대로 남는다
node $S rm <page_id> <callout_block_id>
```

---

## 2-1. 발행된 페이지를 고칠 때 — `update` 는 대개 과잉이다

`update` 는 **자식 블록을 전부 지우고 파일을 다시 붙인다.** 통째로 다시 쓸 때는 맞는 도구지만,
작은 수정에는 값이 비싸다. **마크다운에 없는 것은 전부 사라지기 때문이다** — 업로드한 이미지가
특히 그렇다. 이미지는 Notion 안에만 있고 되붙이는 데 업로드가 한 장당 한 번 든다.

> **실측 (2026-09-25)**: 발행된 글에 cross-link callout **하나**를 넣으려고 `update` 를 돌렸더니
> `removed: 249` — 이미지 5장이 함께 날아가 재첨부해야 했고, 페이지의 **모든 block_id 가 새로
> 발급**돼 앵커를 다시 조회해야 했다.

그래서 수정 규모로 도구를 고른다.

| 하려는 일 | 도구 |
|---|---|
| 글을 통째로 다시 씀 (문단 다수 교체·재구성) | `update` — 이미지가 있으면 재첨부 각오 |
| 블록 몇 개 추가 (cross-link, 문단 보강, 주석) | **`insert`** |
| 블록 몇 개 제거 | **`rm`** |
| 이미지 추가 | `attach` |
| 제목만 변경 | `title` |

### 앵커 고르는 법

```bash
S=.claude/skills/notion-cli/scripts/notion-publish.cjs

# 텍스트 앵커 — 가장 권장. block_id 와 달리 update 를 거쳐도 살아남는다
node $S insert <page_id> frag.md --after-text "2.5 GraphLoop"

# 특정 블록 앞에 — API 에 "before" 가 없어서 "그 앞 블록의 뒤" 로 번역된다
node $S insert <page_id> frag.md --before-text "## 참고 자료"

# id 앵커 — blocks 로 방금 확인한 경우
node $S insert <page_id> frag.md --after <block_id>

# 페이지 끝에 덧붙이기
node $S insert <page_id> frag.md --at-end
```

`--after-text` / `--before-text` 는 **최상위 블록의 평문**에서 부분 문자열을 찾는다. 두 개 이상
맞으면 실패하고 더 긴 문자열을 요구한다 — 엉뚱한 자리에 조용히 붙는 것보다 낫다. 찾을 때는
**Notion 이 저장한 형태**를 기준으로 한다(노션이 도메인형 텍스트를 링크로 바꿔 놓는 경우가 있어,
한글·이모지가 섞인 구간을 앵커로 잡는 편이 안전하다).

`insert` 결과 JSON 의 `undo` 필드를 그대로 붙여 넣으면 방금 넣은 것만 정확히 되돌린다.

### KO/EN 양판 동시 패치

같은 수정을 두 판에 넣는 일은 이 저장소에서 반복된다. 조각 파일 하나를 언어별로 두고
앵커만 바꿔 두 번 부르면 된다 — `update` 왕복(+이미지 재첨부)과 비교해 비용이 한 자릿수로 떨어진다.

```bash
S=.claude/skills/notion-cli/scripts/notion-publish.cjs
node $S insert $KO_PAGE frag.ko.md --after-text "기준 시점"
node $S insert $EN_PAGE frag.en.md --after-text "As of"
```

**로컬 원본(.md)도 같이 고친다.** 로컬이 단일 진실원이므로, 다음에 누군가 `update` 를 돌렸을 때
이 조각이 사라지면 안 된다.

---

## 3. 설정

| 항목 | 값 |
|---|---|
| 시크릿 | `<repo>/.secret/notion.json` — `{ "base_url": "...", "api_key": "ntn_..." }` |
| 경로 override | `NOTION_SECRET_PATH` |
| API 버전 | `2022-06-28` (override: `NOTION_API_VERSION`) |
| 런타임 | Node 18+ (표준 라이브러리만) |

시크릿 경로는 스크립트 위치에서 리포 루트를 역산한다. 다른 PC 에 clone 해도 그대로 동작한다.

### Integration 발급 (최초 1회)

1. https://www.notion.so/profile/integrations → `+ New integration`
2. Type **Internal**, 사용할 Workspace 선택
3. Capabilities: Read / Update / Insert content (필요 시 comments)
4. `Show` → `ntn_...` 토큰 복사 → `.secret/notion.json`

### 페이지에 Integration 연결 (404 의 근본 원인)

토큰만으로는 부족하다. **대상 페이지 또는 그 부모에 Integration 이 연결돼야** 한다.

1. 페이지 우측 상단 `⋯` (Share 버튼 아님) → `Connections`
2. `+ Add connections` → Integration 이름 검색 → `Confirm`

> **상속된다.** 워크스페이스 홈이나 AI-DOC 같은 허브 페이지에 한 번만 연결하면 모든 하위
> 페이지가 자동으로 따라온다. 페이지마다 반복할 일이 아니다.

확인: `node scripts/notion-publish.cjs get <page_id>` 가 JSON 을 돌려주면 성공.

---

## 4. 알려진 API 사실 (검증표)

| 항목 | 결과 | 비고 |
|---|---|---|
| Internal Token 직접 REST 호출 | ✅ | `Authorization: Bearer` + `Notion-Version` |
| `POST /v1/pages` 에 **마크다운 문자열** 투입 | ❌ | `content should be an array` — 공개 API 는 **블록 객체만** 수용. `md2blocks` 가 필요한 이유 |
| 한 요청당 children | **100개 상한** | 초과분은 `PATCH /blocks/{id}/children` 배치 append |
| `properties.title` 자동 매핑 (H1) | ❌ | 스크립트가 H1 승격으로 해결 |
| 단일파트 File Upload + image 블록 | ✅ | Free plan 호환, **5MB 이하** |
| `ntn files create` (multipart) | ❌ | Free plan 거부 |
| `/v1/search` | ⚠️ indexing 지연 | 존재 확인은 `/v1/pages/{id}` 직접 페치로 |
| `PATCH /blocks/{id}/children` 의 `after` 응답 | ⚠️ **생성 블록 + 뒤따르는 형제 전부** | 실측: callout 1개를 끼웠는데 `results` 가 100개(99개는 기존 블록). **앞에서 보낸 개수만큼만** 잘라 쓸 것 — 전부를 "방금 만든 것"으로 취급하면 undo 가 페이지를 지운다 |
| 100블록 초과를 `after` 로 삽입 | ⚠️ 배치마다 재앵커 필요 | 원래 앵커를 재사용하면 2번째 배치가 1번째 **앞**에 꽂힌다. `appendBlocks` 가 직전 배치의 마지막 블록으로 앵커를 옮긴다 |
| 블록 "앞에" 삽입 | ❌ API 미지원 | `before` 파라미터가 없다. `--before-text` 는 "앞 블록의 뒤"로 번역 — 첫 블록 앞에는 못 넣는다 |
| `Notion-Version` 허용 값 | `2021-05-11` `2021-05-13` `2021-08-16` `2022-02-22` `2022-06-28` `2025-09-03` `2026-03-11` | `ntn` 내부 문자열(`2026-01-19`)은 **서버가 거부** |
| 이모지 아이콘 PATCH | ⚠️ 일부 거부 | 변이선택자(U+FE0F) 포함 이모지가 400 나는 사례 있음 — 장식이므로 실패 시 생략 |
| 페이지를 Integration 에 연결 | 필수 | "Could not find page" 404 의 근본 원인 |

---

## 5. 보조 경로 — WSL + `ntn`

`ntn` 은 마크다운을 서버측에서 블록으로 변환해주므로 **변환 결과 비교용**으로는 쓸 만하다.
다만 아래 제약 때문에 1순위에서 내렸다.

- **WSL VM 네트워크에 종속** — VM 네트워크가 죽으면 전 호스트 불통이 되고, 복구에
  `wsl --shutdown` 이 필요할 수 있다. docker-desktop 배포판이 함께 떠 있으면 그 조치는
  **사용자가 요청하지 않은 부작용**을 만든다. 그래서 함부로 못 쓴다.
- Git Bash 에서 호출하면 **CRLF**(`set: pipefail: invalid option name`)와 **경로 변환**
  (`Files/Git/mnt/c/...`)이 겹친다 → `tr -d '\r'` 정규화 + `MSYS_NO_PATHCONV=1`
- `wsl.exe` 호출 사이 **`/tmp` 가 휘발**한다. 정규화한 스크립트는 리포 내 영속 경로에 둘 것.
- `ntn api` 는 PAT 만으로 "no workspace selected" 로 실패한다.
- 본문의 `Akka.NET` 같은 문자열을 `http://Akka.NET` **죽은 링크로 자동 변환**한다.

```bash
# 보조 경로 (필요할 때만)
export MSYS_NO_PATHCONV=1
wsl.exe -d Ubuntu -- bash -lc "tr -d '\r' < <repo>/.claude/skills/notion-cli/scripts/notion-publish.sh > /tmp/np.sh \
  && NOTION_REPO_ROOT=<repo> bash /tmp/np.sh create <parent> <file.md>"
```

레거시 셸 자산(`notion-curl.sh`, `notion-publish.sh`, `install.ps1`, `wsl-bootstrap.sh`,
`ntn-wrapper.ps1`)은 호환을 위해 남겨두지만 **새 작업에서 먼저 손대지 않는다.**

---

## 6. 트러블슈팅

| 증상 | 원인 | 해결 |
|---|---|---|
| `404 object_not_found` | Integration 미연결 | §3 연결 절차 |
| `401 unauthorized` | 토큰 문제 | `get` 으로 검증, `.secret/notion.json` 확인 |
| `validation_error: content should be an array` | 마크다운 직접 투입 | `md2blocks` 경유 (주 경로가 이미 처리) |
| 사이드바에 "Untitled" | title 미설정 | `--title` 또는 H1 확인 / `title` 서브커맨드 |
| 본문 일부만 올라감 | 100블록 상한 | 주 경로는 자동 배치. 직접 호출 시 배치 필요 |
| 이미지가 빈 블록 | 로컬 경로를 external URL 로 참조 | `attach` 사용 |
| 한글이 `?????` 로 깨짐 | 셸 인라인 인자의 cp949 변환 | **인자로 넘기지 말 것** (아래) |
| WSL 에서 전 호스트 불통 | WSL VM 네트워크 사망 | 주 경로로 전환 — 이 스킬의 존재 이유 |

> **인코딩 주의.** Git Bash 에서 한글·em dash 를 명령줄 인자로 넘기면 깨진다. 실제로 이
> 문제로 Notion 페이지 제목이 한 번 깨졌다. 텍스트는 **UTF-8 파일에 써서 파일 경로를
> 넘기거나**, Node 스크립트 안에 리터럴로 둔다. `title` 서브커맨드처럼 인자가 불가피하면
> 결과를 `get` 으로 되읽어 확인할 것.

---

## 7. 안티패턴

| 안티패턴 | 이유 | 올바른 방법 |
|---|---|---|
| 발행에 WSL+ntn 부터 시도 | 단일 실패 지점 | `notion-publish.cjs` 우선 |
| 한글/특수문자를 CLI 인자로 전달 | cp949 로 깨짐 | 파일 경유 또는 스크립트 리터럴 |
| frontmatter 포함 .md 를 그대로 발행 | 페이지 상단에 YAML 노출 | 주 경로가 자동 strip (직접 호출 시 수동) |
| create 후 title 확인 없이 종료 | "Untitled" 방치 | 반환 JSON 의 `title` 확인 |
| `/v1/search` 로 존재 검증 | indexing 지연 → false negative | `get <page_id>` 직접 페치 |
| 페이지마다 Integration 연결 | 반복 작업 | 부모/홈에 한 번 → 상속 |
| 블록 하나 넣으려고 `update` 호출 | 이미지 전멸 + 전 블록 id 재발급 (실측 `removed: 249`) | `insert` 로 끼워 넣는다 (§2-1) |
| `insert` 앵커를 지난 세션의 block_id 로 지정 | `update` 를 한 번이라도 거치면 그 id 는 없다 | `--after-text` 로 본문 텍스트를 앵커로 (텍스트가 id 보다 오래 산다) |
| Notion 페이지만 고치고 로컬 .md 는 방치 | 다음 `update` 때 그 수정이 사라짐 | 로컬 원본을 단일 진실원으로 함께 수정 |
| 5MB 초과 이미지를 attach | 단일파트 상한 초과 | 리사이즈 후 첨부 |
| 시크릿 경로 하드코딩 | 다른 PC 에서 깨짐 | 스크립트 기준 역산 + `NOTION_SECRET_PATH` |
| 본문에 인용한 외부 URL 미검증 | 죽은 링크 발행 | 발행 전 200 확인 |
| `wsl --shutdown` 으로 즉석 복구 | docker-desktop 등 동거 배포판까지 내려감 | 주 경로로 우회 후 사용자에게 보고 |

---

## 8. 스킬 자산

```
.claude/skills/notion-cli/
├── SKILL.md
└── scripts/
    ├── notion-publish.cjs      ★ 주 경로 CLI (create/update/attach/title/get/blocks)
    ├── lib/
    │   ├── notion-api.cjs      REST 클라이언트 · 멀티파트 업로드 · 배치 append · 블록 재귀 조회
    │   └── md2blocks.cjs       마크다운 → Notion 블록 (순수 함수, 네트워크 없음)
    ├── notion-curl.sh          (보조) WSL curl 헬퍼
    ├── notion-publish.sh       (보조) ntn 래퍼
    ├── install.ps1             (보조) WSL/ntn 부트스트랩
    ├── wsl-bootstrap.sh        (보조)
    └── ntn-wrapper.ps1         (보조) PowerShell ntn 함수
```

라이브러리는 그대로 require 해서 쓸 수 있다:

```js
const { api } = require('./.claude/skills/notion-cli/scripts/lib/notion-api.cjs');
const { convert } = require('./.claude/skills/notion-cli/scripts/lib/md2blocks.cjs');
```

관련: Notion MCP 1차 채널 스킬 `notion-common-skill` · 같은 패턴의 REST 스킬 `webnori-wiki`

---

## 9. 변경 이력

| 버전 | 날짜 | 변경 |
|---|---|---|
| 1.0.0 | 2026-05-16 | 초안 — ntn 부트스트랩 + PowerShell wrapper + WSL bashrc 토큰 로더 |
| 1.0.1 | 2026-05-16 | `ntn-wrapper.ps1` 에서 `Export-ModuleMember` 제거 |
| 1.1.0 | 2026-05-16 | `notion-curl.sh` — REST 직접 호출이 주 경로로 격상 |
| 1.1.1 | 2026-05-16 | `notion-publish.sh` (create) + workspace 자동 주입 |
| 1.1.2 | 2026-05-16 | `notion-publish.sh` update 서브커맨드 |
| 1.2.0 | 2026-05-17 | `attach` — 단일파트 File Upload API 로 Free-plan 이미지 자동 첨부 |
| 1.3.0 | 2026-05-25 | PowerShell 네이티브 메타 조작 — WSL 없이 title PATCH·fetch 가능 |
| **2.1.0** | **2026-09-25** | **비파괴 편집 도입 — `insert`(앵커 4종: `--after` / `--after-text` / `--before-text` / `--at-end`) + `rm`. §2-1 "발행된 페이지를 고칠 때" 신설, KO/EN 양판 동시 패치 흐름 정식화. 함께 고친 버그 3종: ① `after` 삽입이 100블록 초과 시 배치가 역순으로 꽂히던 문제(배치마다 재앵커) ② `after` 응답에 섞여 오는 기존 형제를 "생성 블록"으로 오인하던 문제(보낸 개수만큼만 채택 — undo 가 페이지를 지울 뻔했다) ③ 값 없는 플래그(`--at-end`)를 `undefined` 로 읽던 `parseFlags`. 근거: "KO/EN 양판 개정이 항상 2회 update" 관찰 3/3 누적 + cross-link callout 1개에 `removed: 249` + 이미지 5장 재첨부 실측.** |
| **2.0.0** | **2026-09-12** | **WSL 의존 제거. `notion-publish.cjs` + `lib/`(notion-api·md2blocks) 신설로 마크다운 변환·발행·이미지 첨부 전 과정을 Node 표준 라이브러리만으로 수행. WSL/ntn 보조로 강등. frontmatter strip·H1 제목 승격·100블록 배치를 스크립트에 내재화. 하네스 로그 13건 / 우회 누적 12종 + WSL 네트워크 사망 사고가 근거.** |
