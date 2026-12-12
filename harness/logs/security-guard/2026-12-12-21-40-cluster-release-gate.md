---
date: 2026-12-12T21:40:00+09:00
agent: security-guard
type: review
mode: execution
trigger: "release build"
---

# Release gate — AgentZero Cluster (v0.32.0 → v0.33.0)

## 실행 요약

릴리스 diff(`v0.32.0...HEAD`, 51 files)의 보안 표면을 점검했다. 이번 릴리스의 새 표면은 하나다: **AgentZero Cluster** —
LAN에서 듣는 Akka.Remote TCP(서버 25520, 클라이언트 임의 포트), UDP 디스커버리(25521)와 웨이크(25522), 그리고 원격
노드가 이 PC의 터미널에 입력·키·새 탭·닫기를 보내는 경로. 나머지(REMOTESPACE UI, Debug `--instance`, 배치 스크립트,
문서)는 이 경로의 화면이거나 개발 도구다.

## 결과

| # | 심각도 | 항목 | 처리 |
|---|---|---|---|
| S-1 | **High → 수정** | Akka.Remote 기본 설정은 **원격 배포**(`DaemonMsgCreate`: 상대가 타입 이름으로 이쪽에 액터 생성을 요청), `PossiblyHarmful` 시스템 메시지, 임의 경로의 `ActorSelection`을 받는다. LAN의 키 없는 노드가 바로 이 리스너에 닿는다(CWE-502/CWE-306). | `ClusterHocon`에 `untrusted-mode = on` + `trusted-selection-paths`(클러스터 액터 둘 + Akka.Cluster 내부 경로)를 넣었다. 실측: 클러스터 테스트 28/28 그대로 통과, 새 `ClusterUntrustedTests` — 허용 경로는 Identify에 응답, 다른 액터는 응답 없음. |
| S-2 | Medium (수용) | 키를 가진 서버는 클라이언트 터미널에 임의 입력을 보내고 정의된 CLI(CMD·PowerShell·Claude…)를 열 수 있다 — 원격 명령 실행이 이 기능의 목적이다. | 설계상 수용. 통제: 내부 IP만(`LanAddress.IsInternal`), 클러스터 키(입장 HMAC, 서버 welcome 서명, 명령마다 HMAC + 증가 순번), 기본 꺼짐(사람이 모드를 켜야 듣는다), 클라이언트는 미니 모드 띠에 "Driven by …"와 마지막 조작을 보여 주고 ■ Leave가 항상 있다. 새 탭은 클라이언트에 등록된 정의 id만(임의 명령줄 아님), 워크스페이스는 존재하는 것만. |
| S-3 | Low | 타입명 역직렬화: Akka의 `json`(Newtonsoft TypeNameHandling) 자리는 `RefusingJsonSerializer`, 우리 메시지는 닫힌 manifest 표(`ClusterWireSerializer`, 120 000 B 상한). 남는 경로는 Akka misc 직렬화기의 예외(`Status.Failure`) 복원 — 타입 이름으로 **생성자 없이**(uninitialized) 객체를 만들 뿐 코드가 돌지 않고, 우리 액터는 그 메시지를 처리하지 않는다. | 변경 없음. 업스트림 동작 기록. |
| S-4 | Low | 리스너는 내부 주소에 바인드하지만 Akka에는 상대 IP 필터 훅이 없다 — VPN 등으로 그 서브넷에 라우팅되는 외부 호스트도 TCP 연결은 된다. 입장은 키로 막힌다. | 문서화(CLAUDE.md: 외부 네트워크는 미지원). TLS(DotNetty SSL)는 외부 네트워크 도입 때 함께. |
| S-5 | Low | UDP 디스커버리 응답이 서버 이름·노드 id·주소·포트를 내부 IP 질의자에게 알려 준다(포트 스캔 수준 정보). 웨이크는 HMAC + 시각(±2분) + nonce 재생 방지. | 변경 없음. |
| S-6 | Info | 클러스터 키: 12자(60비트), DPAPI로 봉인 저장, CLI 인자로 받지 않고 `status`는 `hasKey`만. 온라인 대입은 시도마다 Akka 조인 + 15초 내 down이라 비현실적. | 변경 없음. |
| S-7 | Info | 클라이언트 로그에 "server typed into X: <앞 57자>"가 남는다 — 원격으로 입력한 명령 일부가 로컬 로그(`%LOCALAPPDATA%`)에 기록된다. | 변경 없음(감사 목적). 화면 읽기는 기록하지 않음. |
| S-8 | Info | 의존성: Akka.Cluster 1.5.67(+ Akka.Remote, Akka.Coordination, DotNetty 0.7.x, Google.Protobuf) — NuGet 취약점 경고 없음, 모두 관리 코드(새 네이티브 DLL 없음). | 변경 없음. |
| S-9 | Info | Store MSIX가 클러스터를 포함하고 매니페스트에 `privateNetworkClientServer`를 선언(operator 결정 2026-12-12). Mac App Store는 컴파일 제외. Debug 전용 `--instance`는 `#if DEBUG` 안. | 변경 없음. |

범위 7항목: 주입 표면(S-2) · 액터 이름(클러스터 액터 이름은 상수, 사용자 입력 없음) · IPC(`-cli cluster`는 기존 사용자 전용
파이프, 키 미노출) · 네이티브(없음) · 영속성(마이그레이션 변경 없음) · 의존성(S-8) · 덤프(추적·작업 트리 모두 없음).

## 평가

| 축 | 결과 |
|---|---|
| Coverage | 7/7 |
| Severity calibration | A — CWE-502/306, 설계 수용 근거 명시 |
| Actionability | A — S-1은 수정 + 동작 테스트로 확인 |

Critical 0 / High 0(1건 수정) / Medium 1(설계 수용) / Low 3 / Info 4 → **게이트 통과**.

## 다음 단계 제안

- 외부 네트워크 지원 전: DotNetty TLS + 상호 인증서, 상대 IP 필터.
- 클러스터 키 길이 선택(고급): 지금 12자 → 옵션으로 20자 이상.
