# CrimsonAtomtic

<img src="./img/Logo.webp" alt="CrimsonAtomic"/>  

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0078D4)](https://www.microsoft.com/windows)
[![License](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-UI-8B5CF6)](https://avaloniaui.net/)
[![Built with Claude Code](https://img.shields.io/badge/Built%20with-Claude%20Code-CC785C?logo=claude)](https://claude.ai/code)
[![Game Version](https://img.shields.io/badge/Game-Crimson%20Desert%201.05%E2%80%932.07-D63B3B)](https://www.playcrimsondesert.com/)

A clean, fast save editor + game-data toolchain for **Crimson Desert** (Pearl
Abyss). Two things move independently here:

- **Save read/write is version-agnostic.** Each save embeds its own schema, so
  the editor reads and **re-saves any patch's save (1.05–2.07) in that save's
  own format** — no version conversion. Open a 1.05 save, edit it, save it
  back, and it stays a 1.05 save (the version stamp is preserved; the round-trip
  is byte-perfect). You never need to downgrade your install to open an older
  save.
- **Item names / icons resolve against the installed game (currently 2.07).**
  Name and icon lookup reads the live install's game-data, *not* the schema
  embedded in the save. So structural editing of an old save always works, but
  if an item's key changed between that save's patch and 2.07 it may show as a
  bare key instead of a name. This is also why the editor warns **once at
  startup** if your *installed game* isn't a version it can resolve names for
  (right now: anything other than 2.07) — that warning is about your install,
  not about which save you open.

Cross-platform goal: Windows (primary), Linux, macOS.

<img src="./img/UI_demo_01.webp" alt="UI"/>  

## Layout

```
CrimsonAtomtic/
├── CLAUDE.md                 # minimal rule index — start here
├── CrimsonAtomtic.slnx       # .NET solution
├── Directory.Build.props     # shared MSBuild settings
├── Directory.Packages.props  # central package versions
├── build.ps1 / build.cmd     # build entry point (Rust core + C# build / test / AOT publish)
├── build_number.txt          # the version's fourth part, bumped by build.ps1
├── global.json               # .NET SDK pin (exact version)
├── docs/                     # architecture, format specs, data hygiene policy
├── src/                      # C# / Avalonia 12 / .NET 10 / Native AOT
│   ├── CrimsonAtomtic.Core         # platform interfaces
│   ├── CrimsonAtomtic.SaveModel    # save records (+ AOT JSON ctx), scalar-edit helpers
│   ├── CrimsonAtomtic.RustInterop  # crimson-rs C ABI layer ([LibraryImport])
│   ├── CrimsonAtomtic.Ui           # Avalonia app
│   └── CrimsonAtomtic.Tests        # xUnit 3
├── tools/                    # Python 3.12+ toolchain: extract / diff / inspect / analyze
├── vendor/                   # crimson-rs clone (gitignored) + the committed crimson-rs.ref
└── scripts/                  # build / setup / package scripts (PowerShell 7+)
```

## Why this project exists

A fresh save editor for Crimson Desert, built around a few clear architectural choices:

- Native AOT C# / Avalonia UI for performance and a fast startup path.
- A single Rust core (`vendor/crimson-rs`, our fork) owns all binary-format
  knowledge. No format logic is duplicated into C# or Python.
- Hygienic data flow: only sources are committed; derived files are
  regenerated, not stored. See [docs/data-policy.md](docs/data-policy.md).

For the full architectural rationale see [docs/architecture.md](docs/architecture.md).

## Editor features (current)

The UI ships with a left-rail navigator over the decoded save and a focused
set of Tools-menu bulk operations. Highlights:

- **Generic block / field editor** — every TOC block surfaced as a tree;
  per-field edit with typed validation, present/absent toggle, change
  journal, and a close-on-dirty save prompt. Composite scalars
  (`float3` / `float4` / `quaternion` / `uint4`) display + edit through a
  single bracketed textbox (e.g. `"[1.5, 2.0, -3.25]"` for a position).
  A value dropdown beside the textbox, each list starting with unset (absent):
  an NPC's marital state, affinity and trust; an item's enchant level, valid
  socket count, endurance / sharpness (maximum, or 65535 unbreakable),
  container and dye theme / palette; every bool. An `ItemKey` field gets
  **Pick item…** (base-game and DLC items, gems only in a socket), a
  `CharacterKey` field **Pick character…**.
- **Inventory** — virtualised lists per container, item picker with icons
  via the on-disk `IconCache/`, add-to-bag, fill-stacks-to-max (per bag and
  across all inventories), remove-element.
- **Sockets editor (v2)** — Fill / Change / Clear per slot, durability
  reset for greater gems, 3 built-in + 3 user-customisable gem sets with
  an Apply-Set toolbar, automatic `_validSocketCount` bump.
- **Dye editor** — per-item slot editor with R/G/B/A + grime + material
  (palette tier) + colour-group dropdowns, all resolved live from the
  three dye gamedata bridges, plus a read-only **Layers** hint that surfaces
  1.13's second material/dye layer on newly dyeable gear. Async load +
  "Loading dyed items…" feedback for large saves.
- **Sealed Abyss Artifact challenges** — per-row "Mark Challenge Complete"
  (Pattern B v1: FAR tracker flip + X_2 sub-mission insert) plus
  **Tools → Complete All Sealed Abyss Artifact Challenges** which sweeps
  every challenge whose data shape qualifies, regardless of whether the
  artifact item is still held. Bulk dialog shows per-key skip reasons so
  out-of-scope cases (multi-objective Living_*/Cooking shapes) are
  explicitly explained. Deferred-redecode batch collapses ~423 body
  re-decodes into one (200× wall-clock speedup on the 141-challenge
  sweep).
- **Abyss Gates** — bulk **Unlock All Abyss Gates (Map Discovery)** for
  the knowledge layer plus a per-gate Lock/Unlock dialog for the gate-state
  layer.
- **Mount Unlock** — Tools → **Unlock Mounts** dialog. The six sigil-gated
  special mounts (White Bear, Silver Fang, Snowwhite Deer, Alpine Ibex,
  Rock Tusk Warthog, Phoenix) are unlocked the game-legitimate way: the
  matching *Sigil of Solidarity* is granted into Quest Artifacts; you use
  it in-game and the engine does the rest. The **Dragon (Blackstar)** is
  unlocked fully in-editor — its real mercenary element, embedded as a
  name-keyed element template, is rebuilt under your save's own schema (so
  it fits whichever game patch wrote the save) and inserted with a fresh
  mercenary number, without displacing your active mount; its 187-key
  summon/riding knowledge is injected and its HP filled to 2500 — no
  whole-save donor required.
- **Knowledge editor** — Tools → **Edit Knowledge**. Every `knowledgeinfo`
  entry bucketed into 16 curated categories, with search + learned/unlearned
  filters and a checkbox table (Select all / Unselect all / Invert). Learn
  per-item or per-category — never a blunt "learn everything" — with a
  warning before map-reveal (`Node`) or codex (`Collection`) bulk sets.
- **Vendor Buyback** — list every item the player has sold to vendors
  (StoreKey resolved live via `storeinfo.pabgb`), per-row Remove to
  free a buyback slot, per-row **Jump…** to open the item in the main
  block editor for stack / endurance / sockets / dye edits; two-pass
  filter (store-name match expands to every sold item in that store;
  item-name narrows per-row).
- **Reset divorced NPCs** — Tools → **Reset Divorced NPCs** puts an NPC a
  hero is divorced from back to no relationship, so it can be courted again.
  Ordinary NPCs only. Any other marital state, a witch's included, is a raw
  edit in the field editor, unchecked against the rest of the save.
- **Raise friendliness** — Tools → **Raise Animal Friendliness to 95** and
  **Raise NPC Friendliness to 95** set every friendliness below 95 to 95:
  the strays, farm animals and pets in one, every other character in the
  other (the heroes left out). A character with no value keeps none. Needs
  the game install, which tells an animal from a person.
- **Mercenary rename** — with character portrait column driven by the
  PAZ NPC portrait pipeline, plus generic class glyphs (🐎 / 🛒 / 🎈 /
  🦌 / 👤) for mounts / wagons / animals / NPCs that don't ship a
  per-character portrait.
- **Browse Items / Browse Characters / NPCs** — reference dialogs over the
  full `iteminfo` and `characterinfo` tables. The character browser
  doubles as a **modal CharacterKey picker** invoked from the main
  edit panel for `CharacterKey`-typed scalar fields.
- **Browse Character References** — flat-list every save-side
  `CharacterKey` reference (top-level + nested) via the
  `crimson_save_list_character_refs` C ABI; per-row **Jump…** navigates
  the main block tree to the containing block. Banner warns that
  reference linkage is best-effort across different field contexts.
- **Find Items** — cross-bag search with per-row Go button that jumps the
  main window straight to the item-detail view.
- **Auto-find saves on launch** — Steam / Epic / Game Pass plain-folder
  probe + most-recent preference + per-platform backup tree.
- **Window position memory** — the main window reopens at its last-closed
  position / size / maximized state (validated against the monitors present
  this session; an off-screen rect resets to centered-on-primary), and
  maximize/restore is drift-free. All resizable dialogs share the same
  drift-free maximize/restore.
- **First-launch disclaimer** — bilingual (中文 + English) modal shown
  once per machine; acceptance persisted to `settings.json`. Version-
  gated so future material changes can re-prompt every user.
- **32 key-resolver bridges** — name resolution for `MissionKey`,
  `QuestKey`, `StageKey`, `KnowledgeKey`, `CharacterKey`, `SkillKey`,
  `StoreKey`, `MercenaryKey`, `RegionKey`, `ItemGroupKey`, etc. — all
  decoded live from the game's own gamedata catalogs so the user sees
  "Hernandian Honor Guard Armor / 赫南迪安榮譽近衛盔甲" instead of
  `9102 <u32>`.

See [docs/status.md](docs/status.md) for the full feature ledger and roadmap.

## Stack

| Layer | Tech |
|---|---|
| App / UI | Avalonia UI 12 on .NET 10, Native AOT trimmed |
| Native core | Rust ([`vendor/crimson-rs`](vendor/crimson-rs/)): a C ABI build for the app (DLL in dev, statically linked into the AOT exe) and a separate PyO3 build for the tools |
| Tooling | Python 3.12+ under [`tools/`](tools/) |
| Tests | xUnit 3 (C#), pytest (Python), `cargo test` (Rust) |

## Thanks

Thanks to the community save editor `CRIMSON-DESERT-SAVE-EDITOR` for being a useful reference point during early reverse-engineering.

Thanks also to NattKh's
[CRIMSON-DESERT-SAVE-EDITOR-AND-GAME-MODS](https://github.com/NattKh/CRIMSON-DESERT-SAVE-EDITOR-AND-GAME-MODS)
— a valuable reference for several save structures (including the dragon-mount
element + knowledge set behind our Mount Unlock feature).

## First-time setup

Needs PowerShell 7.2+ (`pwsh`), the .NET SDK pinned in `global.json`
(10.0.404 exactly, no roll-forward), the Rust toolchain with the MSVC build
tools, and [uv](https://docs.astral.sh/uv/) for the tools (it provides Python 3.12). Windows x64 is the only build target.

```powershell
# 1. Clone crimson-rs into vendor\ (github.com/bbfox0703/crimson-rs, main);
#    the commit is written to vendor\crimson-rs.ref
.\vendor\update_vendors.ps1

# 2. Build the Rust core and the C# solution (Release by default)
.\build.ps1                        # or: build.cmd

# 3. For tools\ only: create .venv\ and build the PyO3 module
.\scripts\setup_python_env.ps1
```

`build.ps1` (with `build.cmd` as a cmd.exe wrapper: `build debug`,
`build publish`, `build dll`, `build test`, `build clean`, …) is the single
entry point:

| Command | Does |
|---|---|
| `.\build.ps1` | Rust core + `dotnet build -c Release` |
| `.\build.ps1 -Mode Debug` | Rust core + `dotnet build -c Debug` |
| `.\build.ps1 -Mode Publish` | Rust core + Native AOT publish to `dist\win-x64\` |
| `.\build.ps1 -Target DLL` | Rust core only |
| `.\build.ps1 -Target UI` | Rust core + C# build (with `-Mode Publish`: a Release build, then the AOT publish) |
| `.\build.ps1 -Target Test` | Rust core + build and run the C# tests |
| `-Clean` | Delete `dist\` and every project's `bin\` / `obj\` first |

The Rust core is always built with the release profile, whatever the mode.
The version's fourth part comes from `build_number.txt`, which `build.ps1`
bumps only after a successful build (never for `-Target DLL`). What each
script under `scripts\` does is in [scripts/README.md](scripts/README.md).

Run the C# tests directly with:

```powershell
dotnet run --project src/CrimsonAtomtic.Tests/CrimsonAtomtic.Tests.csproj -c Debug
```

`dotnet test` does not work: the .NET 10 SDK dropped the VSTest bridge. The
Python tools' tests run with `uv run pytest`.

CI ([`.github/workflows/ci.yml`](.github/workflows/ci.yml)) builds the Rust
core at the commit in `vendor/crimson-rs.ref` and runs both test suites on
every pull request and every push to `dev` / `main`.

## Running a tool

```powershell
# After setup:
uv run python tools\extract\extract_save.py --help
```

Every script in `tools/` prints full usage when run with no arguments. See
[tools/README.md](tools/README.md) for the inventory and
[tools/CLAUDE.md](tools/CLAUDE.md) for conventions.

## License

[MIT](LICENSE). This project does not derive from any other editor's code;
the Rust core under `vendor/crimson-rs` is our own work.
