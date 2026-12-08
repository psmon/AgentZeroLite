# Hermes 메시징 게이트웨이 분석 — AgentZero Lite

> 스냅샷: 2026-12-08 · 대상: [NousResearch/hermes-agent](https://github.com/NousResearch/hermes-agent) (Python, commit `1e1de36c`)
> 참조 클론: 조사 당시 세션 스크래치에 shallow clone — 지속 분석이 필요하면 `C:\code\psmon\research\hermes-agent` 에 다시 받는다 (읽기 전용, 레포에 복사 금지).
> 설치본 `%LOCALAPPDATA%\hermes` 는 인증 파일(`auth.json`, `.env`)이 있으므로 **조사 대상이 아니다** — 소스로만 본다.
> 이 문서를 쓴 이유: AgentZero 를 Discord 에서 제어하는 기능 설계 → [01-discord-gateway-strategy.md](01-discord-gateway-strategy.md)

먼저 읽을 원문: `website/docs/developer-guide/gateway-internals.md`, `gateway/AGENTS.md`,
`gateway/platforms/ADDING_A_PLATFORM.md`.

## 한 줄 요약

**게이트웨이 프로세스가 곧 에이전트 호스트다.** `hermes gateway run` 하나가 플랫폼 어댑터(asyncio)와
에이전트(`AIAgent.run_conversation`, 스레드 실행기)를 **같은 프로세스**에 둔다 — IPC/HTTP/큐로 에이전트를
부르지 않는다. TUI·데스크톱·대시보드가 오히려 이 게이트웨이에 붙는 클라이언트다.

## 구조

| 주제 | Hermes 의 답 | 위치 |
|------|-------------|------|
| 프로세스 | 상주 프로세스, PID 파일 + 시작시각으로 생존 판정. Windows = Scheduled Task / Startup 폴더(.vbs), Linux systemd, macOS launchd, Docker s6. 종료코드 78 = 설정 오류(재시작 금지), 75 = 재시도 | `gateway/run.py`, `hermes_cli/gateway*.py` |
| 로컬 클라이언트 | WebSocket `/api/ws` (`hermes-gateway-v1`), 30초 1회용 티켓은 로컬 제어 소켓에서 — Windows 는 사용자 SID DACL 이 걸린 named pipe. TCP 포트 아님 | `gateway/control_socket.py` |
| 플랫폼 추상화 | `BasePlatformAdapter`: 필수 `connect/disconnect/send/get_chat_info`, 선택 `edit_message/send_typing/send_exec_approval/create_handoff_thread/…` + 능력 플래그(`MAX_MESSAGE_LENGTH`, `splits_long_messages`…) | `gateway/platforms/base.py:1772` |
| 정규화 | 인바운드 `MessageEvent` + `SessionSource(platform, chat_id, chat_type, user_id, thread_id, parent_chat_id, scope_id…)`; 아웃바운드 `SendResult(success, message_id, retryable, retry_after, error_kind)` | `gateway/platforms/event.py`, `gateway/session.py` |
| 플랫폼 = 플러그인 | `plugins/platforms/<name>/adapter.py` + `plugin.yaml`, 지연 로드 | `gateway/platform_registry.py` |

## Discord 어댑터

- **discord.py `commands.Bot`, 상시 Gateway WebSocket** (웹훅 아님). Intents: `message_content`,
  `dm_messages`, `guild_messages`(+`voice_states`). `members` 는 이름/역할 해석이 필요할 때만 — 켜지 않은
  privileged intent 를 요청하면 봇이 오프라인이 된다(`PrivilegedIntentsRequired` → 안내문).
- **평문 + 슬래시 커맨드 둘 다.** 채널은 @멘션 필요(예외 채널 목록 있음), DM 은 불필요. 슬래시 커맨드
  동기화는 지문으로 변경 시에만, 429 대기 상한. **인가 검사는 `defer()` 전에** — 거절을 ephemeral 로 답하려고.
- **세션 키** `agent:{ns}:discord:{chat_type}:{chat_id}[:{thread_id}][:{user_id}]` — DM 마다 1세션,
  **스레드는 참여자 공유 1세션**, 공유 채널은 사용자별. auto-thread 는 만들 스레드 id 로 첫 메시지부터 키를 잡는다.
- **긴 답**: 2000자 한도, 1900에서 분할, 8개 초과면 `reply-<id>.md` 첨부 하나로(31개 폭주 사고 후).
- **스트리밍**: 메시지 하나를 보내고 편집(기본 꺼짐, 0.8초 간격, flood 3회면 새 메시지로). 2000자에 닿은
  미리보기의 동일 편집은 건너뜀 — 편집도 레이트리밋을 먹는다.
- **재연결**: liveness 프로브(ready, heartbeat ACK 나이, 지연, **이벤트 침묵** 기본 4h) → 새 어댑터를
  30초→5분 백오프로. RESUME 재전송 dedup, 재연결 후 놓친 메시지 backfill(처리 완료를 영속 표시).

## 보안 · 승인

- **인가 순서**: 플랫폼 allow-all → `DISCORD_ALLOWED_USERS` → 역할 → 페어링 → 전역 allow-all → **거부**.
  채널 허용/무시 목록, 봇 발신자는 `allow_bots` + 루프 가드.
- **페어링**: 모르는 DM 에 8자 코드(1h TTL, 대기 3개, 실패 5회 잠금), 소유자가 CLI 로 승인.
- **위험 도구 승인**: 에이전트 스레드가 Event 로 대기 → 세션 키별 콜백이 카드 전송. Discord 는 임베드 +
  버튼 **Allow Once / Allow Session / Always Allow / Deny**. `/approve`, `/deny`, 현지어 "예"도 됨 —
  **두 메시지 가드를 모두 건너뛰고 인라인 처리**해야 한다(백그라운드로 보내면 세션 수명과 경합).
- **타임아웃 = 거부** (기본 300초. 60초는 텔레그램 탭이 닿기 전에 닫혀 실패). `/stop` 도 거부로 닫힘.
  타임아웃 뒤 늦게 온 클릭이 "승인됨"을 보고하면 안 된다. 카드는 명령 전체가 보인다고 증명될 때까지 Deny 만.
- **답할 사람이 없는 경로**(웹훅, cron, 자체 시작 턴)는 프롬프트하지 않고 `unattended_mode`(기본 거부).
- 토큰은 평문 `~/.hermes/.env` (암호화 없음, 볼트 플러그인 선택). 토큰 하나 = 프로필 하나(락).

## 세션 · 라우팅

- 2단 가드: 어댑터가 바쁜 세션의 새 메시지를 보류, 러너가 실행 중에도 `/stop /new /queue /status /approve
  /deny` 처리. 바쁠 때 새 메시지 = `interrupt`(기본) / `queue` / `steer`.
- 빠른 연속 메시지는 0.6초(분할로 보이면 2초) 묶음 — Discord 클라이언트의 2000자 자동 분할 대응.
- 사용자 메시지 없이 보내는 출력: `gateway/delivery.py` (명시 대상 / home 채널 `/sethome` / 원 채팅).
  백그라운드 프로세스 완료는 원 채팅에 새 턴을 연다. `channel_directory.json` 은 5분마다 다시 쓰는 캐시.

## 원격 게이트웨이 (Relay, 실험)

별도 커넥터 서비스가 플랫폼 토큰·소켓을 쥐고, Hermes 게이트웨이는 `wss://…/relay` 로 **밖으로 다이얼**한다.
인바운드는 같은 소켓으로 내려오므로 포트 개방 불필요(NAT 뒤 OK). 커넥터가 오프라인 동안 버퍼링 후 ack 재전송.
4401 = 비밀 폐기, 재연결 중단.

## AgentZero 에 가져올 것 (선택)

| # | 내용 | Hermes 위치 | 판단 |
|---|------|------------|------|
| **R1** 🥇 | 플랫폼 어댑터 인터페이스 + 정규화된 이벤트/전송결과 | `gateway/platforms/base.py`, `event.py` | 채택 — Discord 를 첫 구현으로, Telegram/Slack 은 같은 자리에 |
| **R2** | 스레드 = 세션 키 (참여자 공유) | `gateway/session.py:752` | 채택 — 스레드 ↔ 터미널 UID |
| **R3** | 승인 카드(버튼) + 타임아웃=거부 + 늦은 클릭 무효 + 인라인 처리 | `approval/`, `adapter_exec_approval_view.py` | 채택 — 옵션은 우리 `ApprovalParser` 가 화면에서 읽은 것 |
| **R4** | 인가 순서(허용 목록 → 거부), 채널 제한, 인가 후 defer | `gateway/authz_mixin.py` | 채택 — 기본 소유자 1인 |
| **R5** | 긴 출력 분할 1900 / 8개 초과 첨부 | discord adapter `:1191` | 채택 |
| **R6** | liveness 프로브 + 옛 클라이언트 닫고 재연결 | discord adapter `:1268`, `run.py:3056` | 채택 |
| R7 | 편집 스트리밍 | `gateway/stream_consumer.py` | 보류 — TUI 화면은 다시 그려져서 "라이브 화면" 편집 메시지로만 고려 |
| R8 | 페어링 코드 · 허용 목록 · 역할 | `gateway/pairing.py`, `authz_mixin.py` | 불채택 — 제어는 소유자 ID 하나, 계정 보호는 Discord 인증(2FA)에, 가시성은 채널 권한에 맡김 (2026-12-08 결정) |
| R9 | Relay (외부 게이트웨이) | `gateway/relay/` | 보류 — Discord 연결은 이미 아웃바운드라 불필요. 다중 PC·오프라인 버퍼가 필요해질 때 |

## 기록된 함정 (다시 배우지 말 것)

- 재연결 전 옛 discord 클라이언트를 닫지 않으면 `on_message` 가 두 번 — 이중 답장.
- REST 성공 ≠ Gateway 소켓 생존. heartbeat 는 ACK 하는데 이벤트가 안 오는 소켓이 있다. 침묵 한도가 짧으면 조용한 길드에서 재연결 루프.
- 슬래시 커맨드 동기화 같은 느린 작업은 connect 경로 밖에서.
- 메시지 본문을 INFO 로그에 남기지 말 것(디버그 업로드로 샌다).
- 무인 경로는 절대 프롬프트에서 막히지 않는다.
