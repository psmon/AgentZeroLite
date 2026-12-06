# Default host — Avalonia (WPF only when asked)

> Canon since 2026-12-06 (operator decision). Every harness agent that names a GUI project, builds,
> tests or reviews a host reads this first. Mirrors the *Default host* section of the root `CLAUDE.md`.

## The rule

**The WPF → Avalonia conversion succeeded.** `Project/AgentZeroAvalonia` is the standard host.

| Request says | Target |
|---|---|
| nothing about a host ("AgentZero", "the app", "the GUI", "the bot", "settings", "사용성 개선") | **Avalonia** |
| "Avalonia", "공식 호스트", macOS / Linux | **Avalonia** |
| "WPF", "WPF 고쳐", "WPF에도", "레퍼런스 빌드" | WPF (and only what was asked) |

- New features, fixes and usability work are built in the Avalonia host only. **Do not mirror a change into
  WPF** — `git diff --stat main -- Project/AgentZeroWpf` stays empty unless WPF was asked for.
- Shared logic still goes down into `Project/ZeroCommon` (it reaches both hosts by itself).
- WPF stays buildable and is released on demand (`release-wpf.yml`) as the **reference build**. It is no longer
  the place where features are tried first.

## What WPF still has — ported on demand ("추가 영입")

The ⏳ rows of `README-Avalonia.md` → *Converted so far*. Snapshot at 2026-12-06:

| WPF-only feature | Note |
|---|---|
| Browser page (tabbed WebView) | web tools run headless meanwhile |
| OS-control, Vision, Music, Note / Document viewers, Scrap pages | "second phase" |
| AgentBot skills: SkillSync, starter-pack import, `.agent-zero/` cache, slash autocomplete | one dependency chain |
| AgentBot answer TTS, barge-in, mute, delegation | playback queue is NAudio-only in WPF |
| Bottom OUTPUT / LOG / NOTE tabs | Avalonia's bottom panel has BOT / CODE |

When a request needs one of these: say it is a WPF-only feature, port it (move logic down to `ZeroCommon` first,
then a thin Avalonia view), and flip its row to ✅ in both `README-Avalonia.md` and `README-Avalonia-KR.md`.
Do not port speculatively.

## What this changes for agents

| Agent | Before | Now |
|---|---|---|
| build-doctor | Debug build of `AgentZeroWpf.csproj` | Debug build of `AgentZeroAvalonia.csproj` first; WPF only when the change touches it or a WPF release is asked |
| test-runner | `AgentZeroWpf/**` → AgentTest | also `AgentZeroAvalonia/**` → `AgentZeroAvalonia.Tests` (headless) |
| code-coach / security-guard / test-sentinel | WPF paths as the GUI examples | the same invariants apply to `Project/AgentZeroAvalonia`; WPF paths only when WPF changed |
| music-curator / voice-curator | WPF `Services/Music` and `UI/Components` | still valid for the WPF-only pages; Avalonia's audio goes through ZeroCommon `Audio/IAudioCapturePlatform` and `Voice/` |
