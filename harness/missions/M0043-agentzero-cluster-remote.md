---
id: M0043
title: AgentZero Cluster — 내부 네트워크 리모트 (서버/클라이언트, Akka.Cluster)
operator: psmon
language: ko
status: in_progress   # 구현·헤드리스/2-GUI E2E 통과, 실제 PC 두 대 LAN 검증 대기
priority: high
created: 2026-12-12
related: [M0042]
---

# 요청 (Brief)

AgentZero에 리모트 기능을 영입한다. 서버 모드면 Akka.Cluster가 작동하며 디스커버리 역할(조인 등)을 한다.
내부 네트워크를 기본 지원(외부 네트워크는 개발 안정성 이후 도입, 보안상 미지원). 시드 역할은 한 대만.
같은 네트워크면 감지 기능으로 서버를 찾는다. AgentZero 설정에서 서버 모드/클라이언트 모드를 시작할 수 있고,
서버 모드는 컨트롤 역할이라 모든 기능을 쓰며, 연결 수립에 성공한 클라이언트는 작은 미니 버전으로 바뀌어 제어를 받는다.
조인 중지를 할 수 있고, 연결이 끊기면 10분 동안만 재시도한 뒤 재시도는 일시정지된다. 서버는 연결했던 노드를 알기에
다시 깨워 주는 기능이 있다. 설명/아이콘은 디스코드 설정처럼 하나의 메인 기능 아이콘으로 메뉴에 둔다.

추가 지침(같은 날):
- 한 PC에서 두 대를 띄워 테스트할 수 있게 Debug에서 지원. Release는 하나로 고정.
- 두 대 E2E는 보조 모니터에서 서버 왼쪽, 클라이언트 오른쪽 2분할.
- 클러스터는 다운로드판 전용이 아니라 MS Store판에도 들어가는 일반 기능.

## Acceptance

- [x] 서버/클라이언트/끄기 모드, 서버 = 유일한 시드, 클라이언트 조인 (Akka.Cluster 1.5.67)
- [x] 내부 네트워크만 (사설 IPv4·링크 로컬·루프백), 외부 주소는 거부
- [x] LAN 서버 찾기 (UDP 브로드캐스트 디스커버리)
- [x] 클라이언트 입장 후 미니 모드 (터미널만 + "Driven by" 띠 + ■ Leave), 서버가 클라이언트 터미널 조작
- [x] 조인 중지 (최종 — 깨우지 않음)
- [x] 끊기면 10분 재시도 → 일시정지 → 서버가 깨우기 (서명된 UDP)
- [x] 메인 메뉴 아이콘 🔗 Cluster 페이지, `-cli cluster …`
- [x] Debug `--instance <이름>` 두 번째 인스턴스 (Release는 단일 고정)
- [x] MS Store MSIX 포함 (Mac App Store만 제외)
- [ ] 실제 PC 두 대 LAN 검증 (방화벽 프롬프트 포함) — operator
- [ ] security-guard 리뷰 (LAN 리스너 + Akka.Remote 공격면)
