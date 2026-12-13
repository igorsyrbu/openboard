<!--
Thanks for helping! Please read CONTRIBUTING.md first.

Title: start with the part of OpenBoard this changes, then a colon. It becomes a changelog line.
  Core: · Mac: · Windows: · Linux: · Agents: · Site: · Docs: · Build:
  Example: "Mac: Add due-date reminders"
If it seems to need two prefixes, it probably should be two pull requests.
-->

## What and why

<!-- A sentence or two: what changed, and why. -->

Closes #<!-- issue number; features need an agreed issue first -->

## Screenshots

<!--
Anything you can see: before and after, in light and dark mode.
Movement or interaction (dragging, animations, transitions, hover): add a screen recording too.
Delete this section if nothing visible changed.
-->

| | Before | After |
|---|---|---|
| Light | | |
| Dark | | |

Recording:

## Checklist

### Scope
- [ ] It does one thing: one fix, one feature, or one refactor.
- [ ] It changes one platform (Mac, Windows, or Linux). A core change may include the app changes it needs.
- [ ] It branches from `main`, is up to date with it, and isn't stacked on another open pull request.
- [ ] No unrelated formatting, renames, or moved files.

### Checks
- [ ] `cd core && cargo test` passes.
- [ ] Mac app changed: `mac/build.sh` builds without warnings.
- [ ] Windows app changed: `dotnet publish src/OpenBoard.App` builds and `dotnet test tests/OpenBoard.Core.Tests` passes (run from `windows/`).
- [ ] Linux app changed: `cd linux && cargo test && cargo clippy --all-targets` passes.

### If it applies
<!-- Tick what applies, and delete the lines that don't. -->
- [ ] Rules or data change: done in the Rust core, with a test.
- [ ] New stored field: a migration appended to `MIGRATIONS` in `core/src/db.rs`.
- [ ] New action: a menu item and a keyboard shortcut (`AppCommands.swift` on Mac, `Commands.cs` on Windows).
- [ ] UI change: looked at it in light and dark (`mac/tools/snap.sh` on Mac).
- [ ] `openboard` command or MCP tools changed: the guide part of `AGENTS.md` is updated.
- [ ] Feature added, finished, changed, or removed in an app: its row in `FEATURE_PARITY.md` is updated (✅, ◐ with what's missing, or ❌), and the Summary counts with it.
