---
date: 2026-12-18T01:20:00+09:00
agent: security-guard
type: review
mode: execution
trigger: "release build"
---

# Release gate — Turn checkpoints + Cohere Transcribe (v0.33.0 → v0.34.0)

## 실행 요약

릴리스 diff(`v0.33.0...HEAD`, agent-one·harness 제외 56 files)의 보안 표면을 점검했다. 제품에 들어가는 새 표면은 둘이다:
**턴 체크포인트**(ZeroCommon `Workspace/Turns/` — 섀도 git 저장소에 워크스페이스 파일 스냅샷, 복원이 워크스페이스에 파일을 쓴다,
`-cli turns`)와 **Cohere Transcribe 2 Nano**(k2-fsa 릴리스의 `.tar.bz2`를 받아 `tar`로 풀고 앱의 ONNX Runtime으로 실행).
agent-one 변경은 별도 제품(별도 태그 `agent-one-v*`)이라 이 게이트의 범위가 아니다. 작업 트리의 미커밋 agent-one 변경도 릴리스에
들어가지 않는다.

## 결과

| # | 심각도 | 항목 | 처리 |
|---|---|---|---|
| S-1 | Low | **스냅샷은 워크스페이스 파일의 사본이다** (`TurnSnapshotStore.cs:91`). `.gitignore`가 빼지 않은 비밀 파일(추적 중인 `.env` 등)은 `<DataRoot>/checkpoints/<hash>.git`에 한 번 더 놓인다(CWE-312 계열, 로컬 한정). | 수용. 같은 사용자 프로필 안이고, `.gitignore`·10 MB 상한·탭당 50턴 보존(`TurnRecorder.KeepPerTab`)이 걸려 있으며 밖으로 나가지 않는다. 개인정보 처리방침에 문장을 추가했다(이번 릴리스). |
| S-2 | Low | **복원 경로 검사** (`TurnSnapshotStore.cs:201`): `..` 포함·루트 경로를 거절하고 git에는 `--` 뒤 literal pathspec(`GIT_LITERAL_PATHSPECS=1`)으로 넘긴다. 폴더 안의 심볼릭 링크 디렉터리를 거치는 경로는 링크 대상에 쓸 수 있다(CWE-59). | 변경 없음. 경로는 섀도 저장소가 기록한 것(그 폴더에서 `ls-files`로 얻은 목록)이거나 사용자 전용 CLI 파이프의 인자다. |
| S-3 | Low | **`-cli turns revert <id>`의 인자** — 턴 id는 저널에서 찾아 쓰고 커밋 해시는 저널이 가진 값이다(인자가 git 옵션 자리에 들어가지 않는다). `rev-parse --verify -q "<commit>:<path>"`의 path는 한 인자 안에 있어 옵션이 되지 않는다. | 변경 없음. |
| S-4 | Info | **git 실행** (`ShadowGit.cs:53`): 셸 없음, `ArgumentList`, 프롬프트 끔, 시간 제한, `GIT_DIR`·`GIT_WORK_TREE`·`GIT_INDEX_FILE`·`GIT_OBJECT_DIRECTORY` 상속 제거. 폴더의 `.gitattributes`가 이름 붙인 필터(LFS 등)는 섀도의 `info/attributes`(`* -text -filter -ident`, 우선순위가 더 높다)와 `-c filter.lfs.*=`로 꺼져 있어 스냅샷이 워크스페이스가 지정한 프로그램을 돌리지 않는다. 섀도는 `init --bare`라 워크스페이스의 hook을 쓰지 않는다. | 변경 없음. |
| S-5 | Low | **모델 아카이브** (`SherpaModelArchive.cs:78`): `https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/`의 고정 자산 이름을 받아 시스템 `tar -xjf`로 스테이징 폴더에 푼다. 해시 고정은 없다(CWE-494) — 스트리밍 STT·화자 분리 모델이 이미 쓰던 같은 경로이고 이번에 공용 함수로 옮겼을 뿐이다. bsdtar/GNU tar는 기본으로 절대 경로와 `..` 항목을 거절한다. 산출물은 ONNX 그래프 + `tokens.txt`(코드 아님). | 변경 없음. 다음 단계 제안에 해시 고정. |
| S-6 | Info | 의존성·매니페스트: `*.csproj`·`Package.appxmanifest`·`.iss`·워크플로·EF 마이그레이션 변경 없음. 새 네이티브 DLL 없음(Cohere는 기존 ONNX Runtime). | 변경 없음. |
| S-7 | Info | 덤프: 추적 파일·작업 트리에 `*.stackdump` / `*.dmp` 없음. | — |

범위 7항목: 주입 표면(턴 기록은 터미널에 입력하지 않는다. `git`·`tar` 실행은 S-4·S-5) · 액터 이름(새 액터 없음) · IPC(`turns`는 기존
사용자 전용 파이프의 한 명령, S-3) · 네이티브(없음) · 영속성(마이그레이션 없음, 저널은 `checkpoints/journal/*.json`) · 의존성(S-6) ·
덤프(S-7).

## 평가

| 축 | 결과 |
|---|---|
| Coverage | 7/7 |
| Severity calibration | A — CWE-312 / 59 / 494, 수용 근거 명시 |
| Actionability | B — 수정이 필요한 항목 없음, 제안 2건 |

Critical 0 / High 0 / Medium 0 / Low 4 / Info 3 → **게이트 통과**.

## 다음 단계 제안

- k2-fsa 모델 아카이브에 SHA-256 고정(KittenTTS 2 다운로더처럼 manifest).
- 턴 기록을 워크스페이스 단위로 끄는 설정과 "스냅샷 지우기" 버튼(지금은 보존 한도만 있다).
