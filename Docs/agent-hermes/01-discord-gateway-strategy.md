# Discord 게이트웨이 — 전략 (조사 단계)

> 2026-12-08 · 상태: **조사 완료, 구현 전** · 호스트: Avalonia (WPF 미러링 없음)
> 근거: [README.md](README.md) (Hermes 게이트웨이 분석) + AgentZero 코드 조사(아래 경로들)

## 목표 (operator 요구)

1. **채널 = 로비.** 봇이 워크스페이스와 터미널을 나열한다 — "활성 터미널 1, 2".
2. **고르면 스레드.** 1을 고르면 그 터미널 전용 스레드가 열리고, **스레드 ↔ 고유 터미널 ID** 가 1:1로 묶인다.
   스레드 안의 입력은 그 터미널로, 화면·승인 요청·완료 알림은 스레드로.
3. **워크스페이스 목록**에서 설정된 Agent(`CliDefinition`: Claude, Codex, AgentOne, Netclaw, 셸)로 **새 탭**을 연다.
4. **활성 탭 제어 / 새로 구동 / 이름만 있는(아직 시작 안 한) 탭 깨우기.**
5. **세션 resume** — 새로 시작하거나 지난 대화를 골라 이어서.
6. **게이트웨이는 가급적 AgentZero 자신.** 별도 서버 운영은 가능하지만 기본안이 아니다.

## 결론 먼저

- **게이트웨이는 AgentZero(Avalonia) 프로세스 안에 둔다.** 이유 셋:
  - Discord Gateway 는 봇이 **밖으로** 여는 WebSocket 이다 → 포트 개방·NAT·인증서 불필요. Hermes 도 외부
    게이트웨이(Relay)는 "실험" 옵션일 뿐, 기본은 에이전트와 같은 프로세스다.
  - **PTY 는 xterm WebView 컨트롤과 함께 시작된다**(`Views/TerminalsView.axaml.cs:712` `EnsureStarted` →
    `XtermWebViewTerminalControl.StartPty`). 탭 깨우기·새 탭·resume 은 GUI 프로세스 안에서만 가능하다 —
    외부 서버로 가면 결국 CLI 파이프를 거쳐 같은 일을 다시 부른다.
  - 승인 감지(`ApprovalParser`/`AgentEventStream`), 상태(`AgentActivityTracker`), 화면(`TerminalScreenText`)이
    모두 이 프로세스의 메모리에 있다.
- 대가: **PC(앱)가 꺼지면 봇도 오프라인.** 오프라인 버퍼링·다중 PC 가 필요해지면 그때 Hermes Relay 형태
  (AgentZero 가 릴레이로 다이얼아웃)를 붙인다 — 어댑터 인터페이스(R1)를 지키면 갈아끼우기만 하면 된다.
- 라이브러리: **Discord.Net 3.20.2** (안정, 스레드·버튼·셀렉트 메뉴·슬래시 지원; 호스트가 AOT 아님).
  대안 NetCord 1.0.0-beta.32(베타), DSharpPlus 5.0.0(막 정식).

## UX

```
#agentzero (로비 채널)
  /az ws                → 워크스페이스 카드 목록
     AgentZeroLite  C:\code\psmon\AgentZeroLite
       1 ▶ claude  · Blocked (승인 대기)
       2 ▶ codex   · Working
       3 ○ hermes  · 이름만 (시작 안 함)
     [터미널 선택 ▾] [+ 새 Agent ▾]
  1 선택 → 🧵 "AgentZeroLite/claude" 스레드 생성 (or 기존 스레드로 링크)

🧵 AgentZeroLite/claude   (스레드 ↔ tab uid 7f3c…)
  (평문)          → 터미널에 입력 + Enter (TerminalSubmit: 에코 뒤 Enter)
  /az screen      → 현재 화면 (TerminalScreenText.Tidy, ```코드블록```, 길면 .txt 첨부)
  [Esc] [Ctrl+C] [Enter] [↑] [↓]   ← 키 버튼 (screen 메시지에 붙음)
  ⚠ 승인 요청 카드: "Bash(rm -rf build)"  [1. Yes] [2. Yes, don't ask] [3. No]
  ✅ Done — 턴 종료 (화면 꼬리 첨부) · @소유자
```

- **새 Agent**: 워크스페이스 → 정의 선택(셀렉트 메뉴) → **resume 질문**: `[새로 시작]` + 최근 세션 셀렉트
  메뉴(제목·시각·`⎇ 브랜치`; 다른 탭이 연 대화는 `OPEN IN …` 로 비활성) → 시작 → 스레드 생성.
- **이름만 있는 탭**(복원됐지만 `IsTerminalStarted=false`)을 고르면 같은 resume 질문 → 시작 → 스레드.
- 탭이 닫히면 스레드에 "터미널 종료" 남기고 아카이브. 앱 재시작 시 바인딩 복원(스레드 id ↔ tab uid).
- 출력은 **스트리밍하지 않는다.** TUI 는 같은 화면을 다시 그리므로 원시 출력은 쓰레기다. 화면 스냅샷은
  요청 시 + 상태 전이(Blocked/Done/Notify) 시에만. "라이브 화면"(한 메시지를 N초마다 편집, 동일 내용
  건너뜀)은 나중 옵션.

## 📡 웹 리모트와 비교 (M0021, `ZeroCommon/Remote`, `Services/Remote/RemoteServer.cs`, `Wasm/remote`)

| 항목 | 웹 리모트 | Discord 게이트웨이 |
|------|----------|-------------------|
| 화면 전달 | **원시 ANSI 를 그대로 흘림** — 붙을 때 최근 256 KB 스냅샷(`RemoteSessionActor.PreStart`), 이후 `OutputReceived` 프레임마다 `output`. 브라우저의 **xterm.js 가 직접 에뮬레이션**하므로 TUI 다시 그리기가 문제 안 됨. `attached`/`size` 프레임으로 PTY 크기에 맞춰 그림 | Discord 는 에뮬레이터가 없다 → **서버(우리)가 에뮬레이션 결과를 보낸다**: `GetConsoleText()`(렌더러가 돌려준 뷰포트) → `TerminalScreenText.Tidy` → 코드블록. 원시 스트림 불가 |
| 전달 시점 | 실시간, 연속 | 스냅샷(요청·상태 전이), 선택적으로 편집형 라이브 화면 |
| 입력 | 키 그대로(`input`) + 제어키(`key`) | 평문 → `WriteAndSubmit`(Enter 는 에코 뒤), 제어키는 버튼 |
| 승인 | 사람이 화면 보고 직접 키 입력 | **화면을 파싱해 버튼으로**(`ApprovalParser` → `ApprovalAutoResponder`) |
| 알림 | 없음(열어 둔 동안만) | Blocked/Done/Notify 를 스레드로 — 폰 푸시 |
| 터미널 목록 | `terminals` 프레임 2.5초마다 | 로비 카드(요청 시) + 스레드 바인딩 |
| 연결 방향 | **인바운드** `TcpListener` 0.0.0.0:8787 — LAN 전용, 외부에서는 못 닿음 | **아웃바운드** WSS — 어디서든, 포트 개방 없음 |
| 인증 | 8자리 PIN(5분, 1회) → 256비트 토큰(해시만 저장) | Discord 계정(2FA) + 소유자 ID |
| 탭 수명 | 이미 시작된 탭에 붙기만 | 새 탭·깨우기·resume 까지 |
| 액터 | `/user/stage/remote` 허브 + 세션별 액터, 호스트 경계 `IRemoteTerminals` | **같은 패턴** `/user/stage/chat` + 스레드별 액터, `IChatTerminals` |
| 빌드 플래그 | `IncludeRemote` / `REMOTE_CONTROL` (Store 둘 다 제외) | `IncludeChatGateway` / `CHAT_GATEWAY` (**MS Store 포함**, Mac App Store 만 제외 — 아래 "에디션") |

**묶음이 아니라 렌더링**: 원시 출력을 N초씩 모아 보내는 것(batching)으로는 안 된다. 스피너 한 바퀴는
`⠋ Working␍⠙ Working␍⠹ Working…`, PSReadLine·TUI 는 `ESC[2A` 같은 커서 이동으로 같은 자리를 덮어쓴다 —
모아도 덮어쓰기 전 글자가 전부 남는다. 그 바이트를 가상 화면에 **적용한 결과**(마지막에 보이는 `⠹ Working`
한 줄)를 보내야 하고, 그 결과는 이미 xterm.js 렌더러가 `GetConsoleText()` 로 돌려준다. 셸 탭도 같다
(PowerShell 프롬프트도 커서를 움직인다).

**재사용**: 허브/세션 액터 구조, 호스트 경계 인터페이스, 키 맵, 빌드 플래그 방식, `ITerminalSession`. 다른 점은
"보이는 화면"을 누가 만드느냐 하나다 — 웹은 브라우저가, Discord 는 우리가.

**역할 분담**: 실시간으로 지켜보는 일은 웹 리모트가 이미 잘한다. Discord 는 **어디서든 닿는 알림·승인·짧은
지시**에 집중하고, 같은 LAN 이면 스레드에 "🖥 웹 리모트로 열기" 링크를 붙여 넘긴다 — 라이브 화면(옵션 B)을
Discord 에 억지로 만들 이유가 줄어든다. 단, 웹 리모트는 LAN 밖에서 닿지 않으므로 밖에서는 스냅샷이 유일한 화면.

## 지금 있는 것 / 없는 것 (코드 조사)

| 필요 | 있음 | 없음 → 할 일 |
|------|------|-------------|
| 터미널 1개를 원격 세션으로 | `ZeroCommon/Remote/RemoteHubActor` + `RemoteSessionActor`(스냅샷 → `OutputReceived` 구독 → `Write`/`SendControl`), 호스트 어댑터 `IRemoteTerminals` (`Services/Remote/RemoteServer.cs:20`) | 같은 패턴으로 `/user/stage/chat` 브리지 액터 |
| 입력 | `ITerminalSession.WriteAndSubmit`, `TerminalSubmit.EnterWhenSettledAsync`, 긴 글 `TerminalTextSender` | — |
| 화면 | `GetConsoleText()` + `TerminalScreenText.Tidy` (CLI `terminal-read`, `CliCommandRouter.cs:360`) | — |
| 키 | `terminal-key` 키 맵 (`CliCommandRouter.cs:313-345`) | 버튼 ↔ 키 맵 공유 |
| 승인 | `ApprovalParser.ParseApprovalPrompt` → 옵션 번호/텍스트, `AgentEventStream.ApprovalRequested`, 응답 `ApprovalAutoResponder.SendAsync`(↓×N + Enter) | **`AgentEventStream` 은 지금 활성 세션 하나만**(`AgentBotViewModel.cs:323`) → 바인딩된 탭마다 하나 |
| 알림 | `AttentionNotifier` + `MainWindowViewModel.AttentionRaised` | 기존 인스턴스는 "앱 활성 시 조용히"에 묶임 → **Discord 전용 인스턴스 + 설정** |
| 워크스페이스 목록 | `MainWindowViewModel.Workspaces` / `Tabs` / `IsTerminalStarted` / 에이전트 상태 | 외부 진입점 (CLI 동사도 없음) |
| 새 탭 | `NewTerminal(CliDefinition)`, `CliDefinitions` | 워크스페이스·정의 지정 진입점 |
| 탭 깨우기 | `TerminalsView.EnsureStarted` (View 안) | **시작 로직을 서비스로** |
| resume | `AgentResumeTarget.ListSessionsWithWorktrees`, `TabSessionMemory.Pick`, `SessionsOpenElsewhere` | **선택이 모달 다이얼로그뿐**(`ResumeSessionDialog`) → 선택값을 인자로 |
| **고유 터미널 ID** | DB `CliTab.Id` 만 — Avalonia `TerminalTabViewModel` 은 안 가짐. 라우팅은 group/tab 인덱스(탭 닫으면 밀림)나 제목(바뀜) | **탭 UID 신설 + 영속** |
| 비밀 저장 | `SecretProtection` (DPAPI / AES-GCM), 패턴 `LlmSettingsStore` | `discord-settings.json` (봇 토큰 봉인) |
| AI 모드 질의 (범위 밖) | `WearableAgentActor`(대화별 `AgentLoopActor`, 최신 질문 우선) | 나중에 한다면 스레드별 루프 — GUI 채팅 콜백 가로채기 금지(`AgentBotActor` 는 콜백 1쌍) |
| 외부 연동 | 없음 (Discord/Telegram/Slack/웹훅 코드 0, `ClientWebSocket` 은 테스트에만) | 전부 신규 |

## 구조

```
AgentZeroAvalonia (GUI 프로세스)
 ├ Services/ChatGateway/DiscordAdapter      Discord.Net 소켓 — IChatPlatform 구현 (R1)
 ├ Services/ChatGateway/GuiChatTerminals    IChatTerminals 구현 — VM/View 를 UI 스레드에서 호출
 └ ZeroCommon
    ├ Chat/IChatPlatform, ChatEvent, ChatSendResult        Hermes BasePlatformAdapter 축소판
    ├ Chat/ChatBindingStore                                 스레드 id ↔ tab uid (재시작 복원)
    ├ Chat/ChatGatewaySettings(+Store)                      토큰(봉인), guild, 로비 채널, 허용 사용자
    └ Actors /user/stage/chat  ChatBridgeActor              인가·라우팅·승인 대기·알림
                  /bind-<uid> ChatThreadActor               탭 1개: 화면, 입력, AgentEventStream, 알림
```

`IChatTerminals`(호스트 경계, `IRemoteTerminals` 확장판):
`ListWorkspaces()`, `Resolve(uid)`, `NewTab(ws, definitionId)`, `Start(uid, ResumeChoice)`,
`ListSessions(uid)` — `ResumeChoice = Ask | New | Session(id)`.

## 선행 작업 (Discord 없이도 가치 있음)

- **D0-a 탭 UID.** `TerminalTabViewModel.Uid`(GUID 문자열) + `CliTab.Uid` 컬럼(마이그레이션은 `ZeroCommon/Data/Migrations/`),
  기존 행은 마이그레이션에서 채운다. 레이아웃 JSON 은 건드리지 않는다(WPF 와 바이트 동일 규칙).
- **D0-b 시작 서비스.** `EnsureStarted` 의 계획·resume·Launch 를 View 밖 서비스로; View 는 컨트롤 생성만
  담당하고 자기 호출도 서비스로. 다이얼로그는 `ResumeChoice.Ask` 의 한 구현이 된다.
  화면 안 뺏기 규칙(`DesktopPin`) 유지 — 원격 시작은 포커스·활성화 없음.
- **D0-c CLI 동사.** `workspace-list`, `terminal-new <ws> <definition>`, `terminal-start <uid|target>
  [--resume new|<id>]`, `terminal-sessions <target>`. Discord 전에 `-cli` 로 e2e 검증이 된다
  (agentzero-cli 스킬·명령 맵 갱신 포함).

### D0 구현 결과 (2026-12-08)

- **탭 UID**: `ITerminalTabIdentity` + `TerminalTabUid`(ZeroCommon `Module/ICliGroupInfo.cs`), `CliTab.Uid`
  (마이그레이션 `AddCliTabUid`), 저장 규칙 `CliWorkspacePersistence.UidFor` — 탭 자신의 id → 저장된 행의 id
  (WPF 처럼 id 를 모르는 호스트가 저장해도 유지) → 새 id. `terminal-list` 에 `uid`, 모든 대상 지정에 `--uid`.
- **시작 서비스**: View 의 `EnsureStarted` 는 그대로 두고(컨트롤을 만드는 곳이라서) 바깥에서 부를 입구와
  미리 정한 답을 붙였다 — `MainWindowViewModel.StartTab(tab, ResumeChoice?)` → `StartTabRequested` →
  `EnsureStarted`; `TerminalTabViewModel.PresetResume` 가 있으면 다이얼로그를 건너뛴다. `ResumeChoice` 는
  ZeroCommon(`Agents/ResumeChoice.cs`)으로 내렸고, 세션 목록은 `Services/TabResumeSessions` 하나로 다이얼로그와
  CLI 가 같이 쓴다. 다른 탭이 연 대화는 원격 resume 도 거부(한 대화 = 한 탭).
- **CLI**: `workspace-list`, `terminal-new <ws> <def> [--resume new|ask|<id>]`,
  `terminal-start <target> [--resume new|ask|last|<id>]`, `terminal-sessions <target>`. **`--resume` 기본값은
  `new`** — 화면 앞에 없는 호출자가 다이얼로그를 기다리게 두지 않는다.
- **D1 이 알아야 할 것 — 실측됨**: PTY 는 WebView 와 무관하게 바로 시작된다(`PtyHostFactory.Start`). "보이는 화면"
  (`GetConsoleText`)은 xterm.js 렌더러가 돌려주는 값이라 숨은 탭은 비어 있을 거라 걱정했지만, **한 번도 화면에
  보인 적 없는 탭(화면에 없는 워크스페이스에서 시작)도 화면 텍스트에 방금 친 `echo` 결과가 있었다**(2026-12-08,
  Debug GUI, 보조 모니터). 숨은 WebView 도 렌더링한다 — 원시 출력 대체 경로는 지금은 필요 없다.
- **E2E (2026-12-08, `zero-test` 워크스페이스, agent-desk-test 패널, 13/13 통과)**: workspace-list 의 32자리 uid ·
  화면에 없는 워크스페이스에 `terminal-new` → 바로 시작, 사람이 보던 워크스페이스 유지 · `--uid` 로 입력/출력 왕복 ·
  재시작 뒤 같은 uid, 그 탭은 `not-started` · `terminal-start --uid` 로 깨움, 두 번째는 `already_started` ·
  `terminal-new zero-test Claude --resume new` 가 resume 다이얼로그 없이 시작 · `terminal-sessions` (Claude, 2개) ·
  셸 탭 sessions 거부 · 만든 탭 정리. **미검증**: 세션 id 로 resume 시작(사람의 실제 대화를 다시 여는 일이라 건너뜀 —
  다이얼로그가 고른 경우와 같은 경로를 탄다).

### 실서버 검증 (2026-12-09, 서버 AgentZero, `zero-test`)

- **D1**: 로비 `/az ws`, 스레드 생성, 스냅샷 — 동작. 설정에서 겪은 것: 처음에 Server id 칸에 애플리케이션 ID 를
  넣음 → 연결 시 봇이 들어간 서버 이름·ID 를 오류란에 보여 주도록 고침. Message Content Intent 꺼짐 → 4014 안내 동작.
- **D2**: 스레드에 친 글 → 터미널 입력, 키 버튼 — 동작.
- **D3**: ➕ New terminal(워크스페이스 → 정의 → 새 대화/지난 대화), 이름만 있는 탭 ▶ Start new · ⟲ Last session ·
  Resume… — 동작.
- **자연스러운 답변(D2.5)**: 🔄 를 눌러야 하는 불편 → Hermes 가 자연스러운 이유는 에이전트 자신이라 답변 텍스트를
  가졌기 때문. 우리는 **에이전트의 자기 로그**에서 읽는다 (`Agents/AgentReplyReader`: Claude transcript 의 `end_turn`
  메시지, Codex rollout 의 `task_complete.last_agent_message`). 메시지에 👀 → "입력 중…" → 턴 종료 시 💬 답변 본문
  (마크다운, 1900자 분할·펜스 균형, 3개 넘으면 `reply.md`) → ✅. 셸은 화면이 3초 멈추면 스냅샷, 답을 못 읽은 에이전트는
  8초 뒤 스냅샷. 🔄 는 감지 실패 대비로 유지(operator). 리액션에는 Add Reactions 권한 — 초대 링크에 추가(이미 초대한
  봇은 링크를 한 번 더 승인). **동작 확인됨 — "자연스러움"**.
- **훅 검토 (보류)**: Claude Code `Stop` 훅은 `last_assistant_message` 를 주고, 문서가 "턴 종료 시점에 transcript 에
  최종 메시지가 아직 없을 수 있다"고 경고한다(우리는 다음 패스에 다시 읽어 메움). 훅은 전역 `~/.claude/settings.json`
  에만 넣을 수 있고(세션별 주입 방법 문서에 없음), Store 판 exe 경로에 버전이 들어 있어 업데이트마다 깨진다 → 1단계(로그
  읽기)로 충분하면 보류. 정확도·속도가 아쉬우면 env 로 범위를 좁힌 async 훅을 선택 기능으로.
- **추후 검토: 진행 상황 메시지** — transcript 에는 도구 호출이 일어나는 즉시 `tool_use`(이름·입력·시각)로 남는다
  (WebSearch `query`, Bash `command`/`description`, Edit/Write/Read 경로). 턴마다 진행 메시지 하나를 3초 이상 간격으로
  고쳐 쓰고(최근 10단계), 끝나면 "✔ N단계 · 시간" 으로 접는 방식(Hermes stream_consumer 와 같은 편집 스트리밍).
  플랫폼에 "보낸 메시지 id 받기 + 편집" 이 필요. Codex 는 rollout 의 도구 이벤트 형태를 실제 기록으로 확인한 뒤.
- 남은 것(D4): Hermes 답변 읽기(`state.db`), 탭 종료 → 스레드 아카이브, 감사 로그, `/az new` 단축 명령.

### D1 구현 (2026-12-09)

- ZeroCommon `Chat/`: `ChatContracts`(R1 어댑터 `IChatPlatform`, 호스트 경계 `IChatTerminals`, 메시지·버튼·셀렉트),
  `ChatGatewaySettings`(+Store, 토큰 봉인) · `ChatBindingStore`(`chat-bindings.json`), `ChatScreen`(스냅샷·로비 카드:
  1900자, 넘치면 아래쪽 + `screen.txt`, 펜스 깨기, 마크다운 이스케이프, 25개씩 셀렉트 최대 4개), `ChatGatewayCore`
  (소유자만 조작, 로비/바인딩 스레드에서만, 스레드 재사용·삭제된 스레드 교체, 알림 → 스레드(멘션) 또는 로비(*Open* 버튼)).
  메시지 본문은 로그에 남기지 않는다.
- Avalonia: `Services/ChatGateway/DiscordChatPlatform`(Discord.Net 3.20.2, 길드 슬래시 `/az ws|screen`, 핸들러는
  게이트웨이 태스크 밖, 4014 = Message Content Intent 안내, 재연결 전 옛 클라이언트 dispose), `ChatGatewayHost`,
  🛰 페이지(`ChatGatewayView`, 초대 링크 생성), 자체 `AttentionNotifier`(창이 앞에 있어도 보냄), `-cli discord`.
- 빌드 플래그 `IncludeChatGateway`(기본 true, MSIX 포함), Mac App Store publish 는 false + 스크립트 검사.
- 실제 Discord 연결은 위 "실서버 검증" 에서 확인.

### 클러스터 연동 + 실행 중 우선 로비 (2026-12-20)

운영자 요구: 이 PC 가 AgentZero Cluster **서버**일 때 디스코드 로비에 클라이언트 노드(rtx-note, MacMini)의 터미널도 나오고
제어도 되게. 그리고 `/az ws` 는 워크스페이스 묶음보다 **실행 중인 것을 먼저**.

- **`ClusterChatTerminals`** (ZeroCommon `Chat/`): 이 PC 의 `IChatTerminals` + 서버의 `IClusterDriver`(=`ClusterNode`)를
  하나의 `IChatTerminals` 로. 클라이언트 탭 uid 는 `<nodeId>~<uid>`, 워크스페이스 이름은 `<노드> ▸ <워크스페이스>`
  (`ChatWorkspace.Node` / `ShortName`). 모든 조작은 서버 터미널 뷰가 이미 쓰는 클러스터 명령으로 간다. 클라이언트 목록은
  2초 넘으면 다시 묻는다(`Fresh`).
- **게이트웨이는 비동기 멤버만 부른다**: `IChatTerminals` 에 `WorkspacesAsync / FindAsync / ScreenAsync / SendTextAsync /
  SendKeyAsync / DefinitionsAsync(workspace) / LastReplyAsync` (기본 구현 = 동기 쌍둥이 → 기존 구현체는 그대로). 원격 탭은
  네트워크 왕복이고, 동기 멤버는 UI 스레드에서 불릴 수 있어서다. 원격 탭에 대해 동기 멤버는 캐시만 보거나 null.
- **턴 추적**: 창의 감지 패스에는 원격 탭이 없다 → `OnPassAsync` 가 패스에 없는 uid 를 `FindAsync` 로 찾아 상태를 만든다
  (예전 같으면 "this terminal is closed" 로 바로 끝났다). 에이전트 여부 = 정의가 resumable.
- **알림**: `ChatGatewayHost` 가 연결·서빙 중 3초마다 `PollAlertsAsync` — 원격 탭이 blocked / done 으로 바뀌면 알림(첫 회는 학습만).
- **새 클러스터 명령** `start` / `sessions` / `reply` (`ClusterCommandKinds.Since2612`): 시작 안 한 원격 탭 ▶ 시작 · ⟲ 이어 열기 ·
  에이전트 답변 읽기. **클라이언트도 업데이트해야** 동작한다 — 1.34 이하 클라이언트는 모르는 명령을 `refused` 로 거절하고,
  어댑터가 "rtx-note 의 AgentZero 를 업데이트하라" 로 바꿔 보여 준다. reply 를 거절한 노드에는 같은 버전 동안 다시 묻지 않고,
  그 탭에 입력한 턴은 화면이 멈추면 화면으로 끝난다. 화면·입력·키·승인·새 터미널·닫기는 기존 명령이라 **서버만** 업데이트하면 된다.
- **로비** (`ChatScreen.Lobby`): `▶ Active (n)` — 실행 중인 탭을 워크스페이스·노드 구분 없이(blocked → done → working → idle,
  같은 상태 안에서는 창 순서 = 이 PC 먼저), 그다음 `○ Not started (n)` — 워크스페이스마다 한 줄. 선택 목록도 같은 순서.
  원격은 `🔗 rtx-note ▸ infra/Claude`. **새 터미널의 워크스페이스 선택**은 머신마다 목록 하나(`az:nw`, `az:nw:1`, …, 최대 5개) —
  서버 + 클라이언트 둘이면 25개를 넘는다.
- **보안**: 디스코드 소유자는 이제 서버가 조작하는 LAN 클라이언트들도 조작한다. 클라이언트는 이미 서버에 조작을 맡긴 상태라
  권한이 새로 생기지는 않지만, 소유자 계정이 뚫리면 클러스터 전체가 걸린다.
- **E2E 도구**: `-cli discord lobby | screen <uid> | send <uid> <text> | key <uid> <key>` — 게이트웨이가 올릴/입력할 것을
  디스코드 없이. `Docs/scripts/discord-cluster-e2e.ps1`: 릴리즈의 서버·봇 끄기(런타임만) → Debug 프로필에 현재 설정 복사 →
  Debug 서버 + 봇 → 실제 클라이언트 재접속 → 로비·원격 스냅샷(읽기만) → 임시 클라이언트(`--instance cli`, zero-test)로
  입력·키 제어. Debug 서버는 사람이 디스코드에서 `/az ws` 를 해 볼 수 있게 남기고, `-Restore` 가 되돌린다.
- 테스트: `ClusterChatTerminalsTests`(가짜 드라이버, 게이트웨이 통과 포함), `ClusterNodeTests` 루프백 2노드에 start/sessions/reply.
- **실측 E2E (2026-12-20, 3차 16/16)**: Store 1.34 에서 서버·봇 인수 → Debug 서버 `192.168.0.77:25520` + 봇 connected →
  rtx-note(Windows)·MacMini(macOS **다운로드판** — Developer ID, 샌드박스 없음; Mac App Store판에는 클러스터가 없다) 1.34
  클라이언트가 3초 안에 재접속 → `/az ws` 카드 `▶ Active (9)` 에 두 노드의 실행 중 탭이
  이 PC 의 것과 섞여 상태순(✅ done → 💤 idle), `○ Not started (13)` 은 워크스페이스마다 한 줄, 선택 목록 22개 중 클라이언트 14개 →
  MacMini 의 Claude 탭 스냅샷(읽기) → 임시 클라이언트로 `send` 출력 줄 확인 · `Interrupt` 로 ping 중단(`^C`) · 없는 원격 uid 거절.
  같은 디버그 서버에서 MacMini에 새 터미널: zsh는 `pwd` = 워크스페이스 폴더 · `ls` 정상, Claude는 `hi`에 4초 만에 인사 답변(done).
  1·2차의 실패는 스크립트 쪽이었다(인자 배열 풀림, 방화벽 Block 규칙, 백그라운드 셸이 물려준 Ctrl+C 무시 — `gui-e2e-display.md`).

## 단계

| 단계 | 내용 | 완료 기준 |
|------|------|----------|
| **D0** | 위 선행 작업 | CLI 로 새 탭·깨우기·resume 지정 시작, Avalonia 테스트 |
| **D1 읽기** | 봇 연결, 로비 `/az ws`, 스레드 바인딩, `/az screen`, Blocked/Done/Notify 를 스레드로 | 폰에서 상태·화면 확인 |
| **D2 제어** | 평문 입력, 키 버튼, 승인 카드(R3) | 폰에서 승인·답장 |
| **D3 수명** | 새 Agent, 이름만 있는 탭 깨우기, resume 셀렉트, 탭 종료 → 아카이브, 재시작 복원 | 폰에서 처음부터 Agent 기동 |
| **D4 견고화** | liveness·재연결(R6), 감사 로그, 분할/첨부(R5), 설정 UI | 하루 무인 운영 |

범위 밖(2026-12-08 결정): **AI 모드**(봇에게 직접 질문, `WearableAgentActor` 형 루프) — 복잡도 대비 이득이 작다.

## 보안 — 이게 핵심 위험

스레드에 친 글이 터미널 입력이 된다 = **제어 권한을 가진 Discord 계정이 이 PC 의 셸을 갖는다.**

**결정 (operator, 2026-12-08): 제어는 소유자 ID 하나만. 나머지는 구경만.**
근거: 에이전트 대부분(Hermes 포함)이 이미 Discord 를 채팅 채널로 쓰고, 계정 보호는 Discord 자체 인증(2FA
포함)이 강하다 — AgentZero 가 그 위에 페어링·PIN 을 또 쌓지 않는다. **누가 보느냐는 Discord 운영의 일**이다:
채널·스레드 권한을 operator 가 조정하면 다른 사람은 볼 수도 없다. AgentZero 는 **누가 조작하느냐**만 결정한다.

- **제어 = 소유자 1명** (`OwnerUserId`, 설정). 평문 입력·키 버튼·승인 버튼·`/az` 명령 전부 소유자만.
  인가 검사는 `defer()` 전에(R4). Hermes 의 허용 목록·역할·페어링(R8)은 가져오지 않는다.
- **다른 사람 = 관람자.** 스레드의 화면·알림은 Discord 권한이 허락하는 만큼 보인다. 그들의 메시지는
  터미널에 가지 않고 무시(조용히), 버튼·슬래시 명령은 ephemeral "소유자만 조작할 수 있습니다".
- guild 하나·로비 채널 하나에 고정 — 다른 서버에 초대된 봇은 응답하지 않는다.
- 봇이 스스로 채널 권한을 바꾸지 않는다(가시성은 operator 소관). 스레드는 로비 채널의 권한을 따른다.
- **셸 탭(CMD/PW/bash)도 제어 대상** (2026-12-08 결정) — 소유자 1인 제어라 에이전트 탭과 구분하지 않는다.
- **승인 카드**: 타임아웃 = 아무것도 안 누름(터미널은 계속 대기) — 우리는 에이전트 승인을 대신 "거부"
  하지 않고 화면에 그대로 둔다. 늦은 클릭은 카드가 가리킨 프롬프트 지문(`GetApprovalFingerprint`)이
  아직 화면에 있을 때만 키를 보낸다 — 아니면 "이미 지나감".
- **킬 스위치**: 설정 토글 + `/az lock`(로비, 소유자만) → 모든 바인딩 읽기 전용.
- **감사 로그**: `logs/chat-audit/*.jsonl` (누가, 어느 탭, 무엇을 — 본문은 길이·해시만, Hermes 규칙과 같이
  INFO 로그에 본문 금지).
- **화면 텍스트는 비밀을 담을 수 있다**(키, 토큰이 찍힌 출력). 관람자가 그것도 본다 — 가시성은 채널
  권한으로 조정한다는 점을 설정 화면과 문서에 한 줄로 명시한다.
- 봇 토큰은 `SecretProtection` 으로 봉인. Message Content intent(privileged)는 개발자 포털에서 켜야 함 —
  꺼져 있으면 봇이 오프라인이 되므로 연결 실패 메시지에 그 안내.
- **빌드 플래그** `IncludeChatGateway` → `CHAT_GATEWAY` (Remote 의 `IncludeRemote` 와 같은 방식).

## 에디션 (operator 결정, 2026-12-08)

| 에디션 | Discord 리모트 | 비고 |
|--------|---------------|------|
| **Microsoft Store (MSIX)** | **포함** — 이 기능은 중요하다 | `build-msix.ps1` 는 `IncludeChatGateway` 를 끄지 않는다 (Remote 는 계속 뺀다) |
| Windows 다운로드 (Setup / zip) | 포함 | |
| macOS 다운로드 (Developer ID .pkg) | **지원 예정** | 코드는 크로스플랫폼(Discord.Net), 사람의 `macos-smoke.md` 확인 뒤 공지 |
| **Mac App Store** | **미지원 (앞으로도)** | `build-appstore.sh` 가 `-p:IncludeChatGateway=false` 로 빼고, 남아 있으면 거부 (Remote 와 같은 검사). 에디션 자체를 접는 것도 검토 중(2026-12-09, operator) — App Sandbox 안에서만 돌아 네이티브 기능 대부분과 맞지 않는다(JetBrains IDE 가 Mac App Store 에 없는 이유와 같다). 겪은 제약은 CLAUDE.md macOS 절: 앱이 설치한 CLI 는 격리되어 탭에서 못 돈다, 전용 AppKit 런처, 홈·Homebrew 임시 예외 |
| Linux (.deb / tar.gz) | 다운로드와 같이 포함 | |

**웹 리모트와 달리 Store 에 넣는 이유** — 웹 리모트는 PC 가 포트를 열고 **들어오는 연결을 기다린다**(LAN
리스너, PIN·토큰 인증을 우리가 책임진다). 그래서 Store 에디션에서 뺐다. Discord 리모트는 **나가는 연결만**
쓰고(리스닝 포트 없음), 계정 인증·2FA·가시성은 Discord 가 맡으며 앱은 소유자 ID 하나만 조작을 허락한다.
Hermes 를 비롯한 여러 에이전트가 원격 제어를 이 형태(Discord · Telegram 연동)로 붙이고 있다 — 사용자에게도,
심사에도 익숙한 방식이다.

**MS Store 심사 대비** (제출 기록은 `Docs/avalonia-v2/microsoft-store.md`): 인증 노트에 쓸 것 —
① 사용자가 봇 토큰과 소유자 ID 를 넣기 전에는 아무 연결도 하지 않는다(기본 꺼짐), ② 나가는 WSS 하나
(`gateway.discord.gg`), 들어오는 포트 없음, ③ 조작은 설정한 소유자 계정만, 다른 사람은 보기만, ④ 토큰은
DPAPI 로 봉인. Store 패키지는 터미널 탭을 desktop-app breakaway 로 띄우므로 Discord 에서 친 명령도 사용자
프로필에서 돈다 — 탭을 직접 쓰는 것과 같다.

**다음 플랫폼**: Telegram — 어댑터 인터페이스(R1) 위에 두 번째 구현으로. 범위·시기는 미정.

## 열린 질문 (operator 결정)

1. ~~사용자: 1인 전용인가, 팀원도 쓰나?~~ → **결정: 제어는 소유자 ID 만, 다른 사람은 관람만, 가시성은 Discord 채널 권한** (보안 절 참고)
2. ~~셸 탭 제어 허용?~~ → **결정: 허용** (에이전트 탭과 동일)
3. ~~로비 채널 하나? 워크스페이스마다?~~ → **결정: 채널 하나에서 전부 제어** (워크스페이스는 로비 카드로 구분, 터미널은 스레드)
4. ~~AI 모드도 넣을까?~~ → **결정: 이번 범위에서 제외** (복잡도). 터미널 제어만. D4 의 "스레드별 AI 모드"도 삭제
5. 라이브 화면(편집 메시지)이 필요한가, 요청/전이 시 스냅샷으로 충분한가? — 설명 후 결정 대기
