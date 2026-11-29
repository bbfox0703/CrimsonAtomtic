# CLAUDE.md

> **Minimal index.** Detailed specs, history, and rules live elsewhere — this
> file points to them.
>
> **🎯 Picking up a new session?** Read [docs/status.md](docs/status.md)
> first — it captures where we are, the next concrete task, and the
> gotchas worth not relearning.

## Rule 0 — Minimalism

This file follows the **minimalism principle**. Anything that needs more than
one line of context belongs in a referenced doc, not here. Before treating
this file as the source of truth, always check:

- [`docs/`](docs/) — architecture, format specs, policies
- Sub-tree `CLAUDE.md` files (e.g. [`tools/CLAUDE.md`](tools/CLAUDE.md))
- `README.md` in each folder

If a rule grows past one or two lines, move it to a referenced doc and leave a
one-line pointer here.

⛔ **Every `CLAUDE.md` stays ≤ 40 KB (40,960 bytes)**: it is loaded on every
turn, so a line nobody needs yet costs bytes on all of them. Check the size
before committing (`ClaudeMdSizeTests` fails over the line); over it, trim or
move text out, do not grow. A new doc gets its row in
[docs/CLAUDE.md](docs/CLAUDE.md); a row here only if every session needs it.

## Project

Crimson Desert save editor + game-data toolchain. Tracks the live game install
(currently **2.06**) and stays compatible with 1.05 / 1.06 saves via schema
auto-detection. Cross-platform goal: Windows (must), Linux, macOS.

- High-level architecture: [docs/architecture.md](docs/architecture.md)
- Data hygiene policy: [docs/data-policy.md](docs/data-policy.md)
- UI/UX principles: [docs/ui-design.md](docs/ui-design.md)

## Stack

- **App / UI**: Avalonia UI 12 on .NET 10, published as Native AOT trimmed binary
- **Native core**: Rust — [`vendor/crimson-rs`](vendor/crimson-rs/) with PyO3 (for tools) **and** C ABI (for the AOT app)
- **Tooling**: Python 3.12 (always through `uv run`, never a bare `python` / `pip`: [docs/dev-workflow.md](docs/dev-workflow.md#python)) under [`tools/`](tools/) — extraction, diff, inspect, analyze
- **Tests**: xUnit 3 (C#), pytest (Python), `cargo test` (Rust)

## Mandatory rules

1. **Language**: code and comments in English. UI strings live in `Resources/Strings/` in en / ja / zh-TW, every key in all three. In-game item names use game-data language (see [docs/ui-design.md](docs/ui-design.md)).
2. **Single instance**: UI uses a Mutex.
3. **Async everywhere**: all I/O, IPC, alerts are async.
4. **Platform abstraction**: any OS-specific call (P/Invoke, registry, OS commands) goes through an interface in the `Core` project. `Core` itself contains no platform-specific code.
5. **AOT-safe C#**: no reflection-based APIs. Source generators only (`[JsonSerializable]`, `[ObservableProperty]`, etc.).
6. **Logs**: `%LOCALAPPDATA%\CrimsonAtomtic\Logs\<category>\<process>\`. 4-file rotation, 8 MB max each. Root `Logs/` has only subfolders, no loose files.
7. **Magic strings**: one centralised file per project, well-commented.
8. **Vendor deps**: cloned into [`vendor/`](vendor/), never git submodules. `vendor/<name>/` is **read-only** — any change to `crimson-rs` is committed at the source repo `D:\Github\crimson-rs` first, then mirrored in via [`vendor/update_vendors.ps1`](vendor/update_vendors.ps1) (`reset --hard origin/main`: it refuses a clone holding local changes or commits, and `-Force` discards them). It writes the commit to `vendor/crimson-rs.ref`, which CI builds. See [`vendor/README.md`](vendor/README.md).
9. **Python tools**: every `.py` prints usage + exits with code 2 when called with no args. No side effects at import time. See [tools/CLAUDE.md](tools/CLAUDE.md).
10. **No derived data committed**: if file B is generated from A, only A is committed. B is in `.gitignore` and the generator is documented in the relevant `README.md`. See [docs/data-policy.md](docs/data-policy.md).
11. **`CRIMSON-DESERT-SAVE-EDITOR` is one-time-mining only**: `D:\Github\CRIMSON-DESERT-SAVE-EDITOR` may be mined once for images / parser ideas; the new project must not depend on it going forward. The only ongoing external dependency is `vendor/crimson-rs`.
12. **Foundation over workaround**: when parsing produces wrong data, fix the parser or schema, not the consumer. See [docs/data-policy.md](docs/data-policy.md).

## Workflow rules

- **Build verification**: after code changes, fully rebuild and inspect the actual build output before claiming success.
- **Refactoring**: when asked to refactor/rename, change the code (move files, update imports, rename classes) — not just docs.
- **Debugging**: verify a fix against the actual bytes / data structure it touches, not the expected shape.
- **PRs**: before `gh pr create`, run `git status` and `git log --oneline -5`; resolve any divergence.
- **Code comments**: say why, never restate the code; no history, line numbers, audit / PR ids, enumerations to keep in sync, unenforced "only" claims or plan wording — [docs/code-comments.md](docs/code-comments.md), gated by `CommentRulesTests`.
- **Push target**: `origin` only — never `upstream` or any remote the user does not own.
- **Images**: if either side of an image is over 2,000 px, view a downscaled copy (an oversized image ends the session).

## Pointers

- Architecture decision (A1, Avalonia + crimson-rs C ABI): [docs/architecture.md](docs/architecture.md)
- Game install + save paths, version history: [docs/game-versions.md](docs/game-versions.md)
- `.save` format (header, ChaCha20, HMAC, LZ4): [docs/save-format.md](docs/save-format.md)
- Decompressed save body (schema + TOC + decoder): [docs/save-body-format.md](docs/save-body-format.md)
- PABGB format family (iteminfo, skill, store, field, …): [docs/pabgb-formats.md](docs/pabgb-formats.md)
- Asset containers (PAZ, PAMT, PAPGT, PALOC): [docs/paz-containers.md](docs/paz-containers.md)
- CrimsonForge coverage gaps (the canonical RE-reference repo for CD formats): [docs/crimsonforge-coverage-gaps.md](docs/crimsonforge-coverage-gaps.md)
- **「啟動 release CI」** = run the runbook in [docs/release-process.md](docs/release-process.md) end to end (pre-flight → player-facing bilingual notes → annotated tag → CI draft → replace notes → verify; publishing stays the user's call)
- **What shipped and why** (append-only, newest first; add an entry in the same PR as the work): [docs/dev-log.md](docs/dev-log.md)
- Dev workflow (branch/merge flow, switching machines, crimson-rs requests, running tests, in-game test saves, driving the UI, agent working notes): [docs/dev-workflow.md](docs/dev-workflow.md). Workflow facts go there, not in machine-local agent memory.
- Python toolchain conventions: [tools/CLAUDE.md](tools/CLAUDE.md)
- Rust core (our fork): [vendor/crimson-rs/README.md](vendor/crimson-rs/README.md)
