# Game versions

## Current install

`D:\SteamLibrary\steamapps\common\Crimson Desert` — **version 2.07.03** (the Steam store page now calls the game
"Crimson Desert Enhanced"; the install folder kept its name)

Top-level layout:

```
Crimson Desert/
├── 0000/ ... 0035/      # 36 asset pack groups, each contains *.paz + 0.pamt
├── bin64/               # CrimsonDesert.exe, DX12, DLSS/FSR/XeSS, Steam, Sentry
├── dlc/dlc_01/          # 2.04: a second install root, same group numbers and layouts
├── CDMods/              # cdumm.db (SQLite mod registry) + vanilla/ unpack cache
├── gamedata/            # <lang>/*.paloc (2.01; one blob per language before)
├── meta/                # 0.papgt (master pack tree), 0.pathc, 0.paver (version stamp)
├── mods/                # _enabled/, _asi/, _lang/ (user mods)
└── config.json
```

- **Engine**: proprietary Pearl Abyss engine, DirectX 12.
- **Total size on disk**: ~126 GB.
- **Version stamp**: `meta/0.paver` is binary-encoded, 10 bytes through 2.03.
  Layout is fully decoded (see `crimson-rs` `src/binary/paver.rs`, exposed via
  `crimson_paver_read_from_*`): three little-endian u16s `(major, minor,
  patch)` followed by a little-endian u32 `build`; 2.04 inserts a DLC list
  (`u32` count, then `u32` length + name + `u32` revision per DLC) ahead of
  `build`. The schema-compatibility
  key is the **`(major, minor)` pair** — it used to be described as "the
  minor", which was true only while the major sat at 1 for every shipped
  patch. **Game 2.00 is the first major bump, and it RESETS the minor**
  (1.18 → 2.00 is `18` → `0`), so a bare minor no longer identifies a schema:
  minor `0` means 2.00 today and would have meant a hypothetical 1.00
  yesterday. Live 2.07.03 install:
  `02 00 07 00 03 00 01 00 00 00 06 00 00 00 "dlc_01" 10 00 00 00 48 a5 b8 b0`
  → major 2, minor 7, patch 3, DLC `dlc_01` revision 16, build `0xb0b8a548`.
  (2.07.02 was `02 00 07 00 02 00 …` with `dlc_01` revision 15, build
  `0x019cf167`; 2.07.01 was `02 00 07 00 01 00 …` with `dlc_01` revision 14, build
  `0xa35cf97b`; 2.07.00 was `02 00 07 00 00 00 …` with `dlc_01` revision 13, build
  `0xa075a992`; 2.06.01 was `02 00 06 00 01 00 …` with `dlc_01` revision 12, build
  `0x79e93f75`; 2.06.00 was `02 00 06 00 00 00 …` with `dlc_01` revision 11, build
  `0xe1bd9840`; 2.05.01 was `02 00 05 00 01 00 …` with `dlc_01` revision 9, build
  `0x4ef4be86`; 2.05.00 was `02 00 05 00 00 00 …` with `dlc_01` revision 8, build
  `0x6b551ea7`; 2.04.08 was `02 00 04 00 08 00 …` with `dlc_01` revision 7, build
  `0xe4d53a97`; 2.04.03 was
  `02 00 04 00 03 00 01 00 00 00 06 00 00 00 "dlc_01" 02 00 00 00 e2 7e be 3e`,
  build `0x3ebe7ee2`; 2.03.00 was `02 00 03 00 00 00 38 51 04 03`,
  build `0x03045138`; 2.02.00 was `02 00 02 00 00 00 58 5c 92 c8`,
  build `0xc8925c58`; 2.01.00 was `02 00 01 00 00 00 cb 5f 1e a3`,
  build `0xa31e5fcb`; 2.00.00 was `02 00 00 00 00 00 14 d2 41 b2`,
  build `0xb241d214`; 1.18.00 was `01 00 12 00 00 00 0f 7c 57 28`,
  build `0x28577c0f`; 1.17.00 was `01 00 11 00 00 00 97 4c 5e d0`,
  build `0xd05e4c97`; 1.16.00 was `01 00 10 00 00 00 e1 6d 1d 8d`,
  build `0x8d1d6de1`; 1.15.00 was `01 00 0f 00 00 00 e1 88 84 6a`,
  build `0x6a8488e1`; 1.14.00 was `01 00 0e 00 00 00 f8 42 7d 59`,
  build `0x597d42f8`; 1.13.00 was `01 00 0d 00 00 00 0d 2c 6a 53`,
  build `0x536a2c0d`; 1.12.00 was `01 00 0c 00 00 00 02 84 73 ac`,
  build `0xac738402`; 1.11.00 was `01 00 0b 00 00 00 24 7a 2c 20`,
  build `0x202c7a24`; 1.10.00 was `01 00 0a 00 00 00 ac b2 84 cf`,
  build `0xcf84b2ac`; 1.09.00 was `01 00 09 00 00 00 24 48 f3 bb`,
  build `0xbbf34824`; 1.08.00 was `01 00 08 00 00 00 3e b0 39 dc`,
  build `0xdc39b03e`.) The editor reads this at startup and warns when the
  install's `(major, minor)` isn't one the parser can load —
  `GameDataVersion.IsCompatibleWithParser` now gates on
  `Major == ParserTargetMajor` **and** `Minor ∈ CompatibleMinors`
  (currently `2` and `{6}`), and, on the target minor, `Patch >=
  ParserMinPatch` (currently `0`, any patch; it was `8` for 2.04 and `1` for 2.05, see 2.04.08 and 2.05.01 below). The major half was added at the 2.00 alignment
  and is not cosmetic: with the minor reset to `0`, the old minor-only test
  would have reported a hypothetical `1.00.xx` install as compatible with the
  2.00 parser. **2.00 carries two iteminfo layout drifts** (crimson-rs commit
  `0f2363b`): (1) `SubItem` gained a payload-free `type_id == 18` — the same
  renumbering 1.12 (16) and 1.13 (17) did, with no item still reading
  14..=17 — and (2) a new always-zero `u32` (`unk_pre_max_endurance_a`) sits
  directly ahead of the 1.12-era `unk_pre_max_endurance`. Iteminfo went
  6,573 → 6,810 items (+237, none removed), 6,190,316 → 6,446,719 B;
  `skill.pabgb` grew to 2,046 entries with no drift. Because those changes
  shift every item, a 1.18 install really does mis-decode against this
  build — the flagged incompatibility is **substantive**, like
  1.17-on-a-1.18-build and 1.15-on-a-1.16-build, not the target-only
  convention it was at 1.14/1.15/1.17. `ParserTargetMajor.ParserTargetMinor`
  = `2.0` is what the dialog displays (it used to hard-code the `1.` prefix,
  which would have rendered as `1.00.xx` here). All three values are read from
  the crimson-rs C ABI, not hand-coded. The **C ABI surface only grew** —
  `crimson_parser_target_gamedata_major()` is purely additive, nothing
  existing moved — so the C# interop change was one new `LibraryImport`.

## Historical versions

Used for **cross-version diffing** when the game patches and a parser breaks.

| Path                              | Version  | Storage |
| --------------------------------- | -------- | ------- |
| `F:\Crimson Desert\1.06.01\`      | 1.06.01  | SSD     |
| `X:\Crimson Desert\1.05.01\`      | 1.05.01  | HDD     |
| `X:\Crimson Desert\1.04.01\`      | 1.04.01  | HDD     |
| `X:\Crimson Desert\1.03.01\`      | 1.03.01  | HDD     |

Each subfolder contains the same layout as the current install (pack groups + bin64 + CDMods + meta + mods).

**Migration note**: SSD on F: is finite. Older versions may move to X: as new patches arrive. Code that scans for historical installs should accept multiple roots, not hardcode F: or X:.

## Save files

Per-user, not per-version:

```
%LOCALAPPDATA%\Pearl Abyss\CD\save\<UserID>\
├── slot0/
│   ├── save.save     # main state, ~1.6 MB
│   └── lobby.save    # quick-select metadata, ~506 B
├── slot1/ ... slot105/
└── steam_autocloud.vdf
```

- `<UserID>` is the Pearl Abyss account ID (numeric, e.g. `102190433`).
- Magic header on both files: ASCII `SAVE`.
- Body is ChaCha20 + HMAC + LZ4 — see [save-format.md](save-format.md).
- **Save schema in 2.07** (a 2.06.01-written and a 2.07.01-written save of the same
  playthrough, compared type by type; each save carries its own schema, and 103 of
  the 105 types are unchanged; 2.07.02 and 2.07.03 write the same schema as 2.07.01):
  - `ItemDyeSaveData`: `_dyeSlotNo` is renamed `_dyeSlotNoOrGroupNo` (still an i8;
    the existing values, 1 and 7, carried over), and `_dyeingColorPalleteInfoKey`
    (`DyeingColorPalleteInfoKey`, u16) is appended. The editor matches either slot
    name (`SaveSchemaNames.IsDyeSlotNo`). What a group number in that field means,
    and when the palette key is set, is not known yet: no dye element in the pool
    has the key present.
  - `MercenarySaveData`: `_fieldNPCSaveDataKey` (`FieldNPCSaveDataKey`) is added.
    The editor does not read it.

## Version detection

1. The install's version is `meta/0.paver`, read through the C ABI (`NativePaverReader.TryReadFromInstall`) and checked by `IsCompatibleWithParser` against the target the crimson-rs build reports (see [Current install](#current-install)).
2. Saves need no game-version detection: each save embeds its own schema, which the body decoder reads (see [save-body-format.md](save-body-format.md)).

## Diffing playbook

When a new patch lands and a parser fails:

1. Snapshot the new install (manual: rename the live folder to `<root>\<ver>\`, restage from Steam).
2. Round-trip the new install's gamedata tables through `crimson-rs` (its tests, or the Python module after `scripts/setup_python_env.ps1`) to find which ones no longer parse byte-identical. `tools/diff/` has no diff scripts yet; `tools/analyze/dump_catalogs.py` output from both installs can be compared for item adds / removes.
3. If a binary format's bytes shifted, narrow the field range with `crimson-rs`'s `BinaryReadTracked` trait, then patch the parser. Add a fixture + regression test.

The 1.05 → 1.06 jump turned out to be **zero schema changes** (only +17 items), so the parser stayed the same. The 1.06 → 1.07, 1.07 → 1.08, and 1.08 → 1.09 jumps similarly stayed data-only — the editor loads them all through one schema path. 1.08 → 1.09 in particular was content-only with **no schema drift** (`crimson-rs` commit `0619789`): iteminfo byte-identical to 1.08, all 30 gamedata tables parse, save read/decode/mutate/write-reseal roundtrip clean; per-table key deltas vs 1.08 were character +6, skill +5, knowledge +5, factionspawn +1, gimmick −8, the other 25 tables unchanged. We expect most patches to be data-only; structural changes are the exception (e.g. the slot104 / 1.05-era 23-field `ItemSaveData` vs 1.06+'s 25-field shape — see [status.md](status.md)), and our pipeline is built to make those exceptions detectable.

**1.09 → 1.10 was the first iteminfo schema drift since the 1.05/1.06-era ItemSaveData change** — the data-only streak ended. Two iteminfo layout changes (`crimson-rs` commit `dd2ed2e`, byte-perfect on all 6,325 items): (1) **removed** `money_icon_path: StringInfoKey` (the 4-byte `0x73e1c5ea` "no money icon" stub between `map_icon_path` and `use_map_icon_alert`), and (2) **added** `UnitData.unk_post_icon_path: u32` between `icon_path` and `item_name` (populated on `MoneyTypeDefine` — camp/contribution currencies, pinball coin). Separately, the save body changed too: 1.10 widened the `ContentsMiscSaveData` ReflectObject-list leading-pad from 3 to 4 bytes (`crimson-rs` `f1513b8`) — the decoder's leading-pad scan was extended 0..=3 → 0..=4; **without that fix the editor silently corrupted any 1.10 save it wrote** (107 KB undecoded → dropped on re-encode). The furthest-reach tiebreak keeps 1.09 and older saves byte-identical, so old-save load/round-trip is unaffected. The parser now targets 1.10 exclusively (`CompatibleMinors = {10}`).

**1.10 → 1.11 was a second consecutive iteminfo schema drift, but with NO save-body change.** iteminfo (`crimson-rs` commit `8fdeb45`, byte-perfect on all 6,333 items, +8 vs 1.10): a new boolean `u8` `unk_post_apply_drop_stat_type` is inserted between `apply_drop_stat_type` and `drop_default_data`, so every item grows by exactly one byte at the `drop_default_data` boundary (RE'd by a tandem byte-walk against the kept real-1.10 binary; anchored export ok=6,333, leftover=0, fail=0). The save body did **not** drift this time: the format is unchanged (v2 / flags `0x0080`), every live slot (`slot0/1/2`, `slot100`–`slot108`) parses with `hmac_ok` and body decode `undecoded_bytes=0`, and a body-stable write round-trips — including `slot100` (old-format) and `slot102` (its 1.11 save-as), which both decode/re-encode clean. The parser now targets 1.11 exclusively (`CompatibleMinors = {11}`); 1.10 iteminfo no longer round-trips against it, so a user still on 1.10 is warned. Per-table gamedata deltas captured in `crimson-rs` `data/gamedata-keys-1.11/` (e.g. `gameplayvariableinfo` 47 → 55).

**1.11 → 1.12 was a third consecutive iteminfo schema drift, again with NO save-body change.** iteminfo (`crimson-rs` commit `0694dfb`, byte-perfect on all 6,483 items, +150 vs 1.11) drifted in four places, RE'd by a tandem byte-walk against the kept real-1.11 binary: (1) a payload-free `SubItem` `type_id == 16` variant (15 → 16 on 4,496 items); (2) an unconditional `unk_pre_max_endurance: u32` before `max_endurance`; (3) a sibling-value-gated `unk_pre_gimmick_visual: u32` (present when `equip_type_info != 0 || item_type == 74` — the first sibling-gated field, which extended the `py_binary_struct!` macro with a `=> <cond>` conditional-field form); and (4) inter-element `u32` separators in `EnchantData` (N−1 per N elements, via the new `EnchantDataList`). `serialize_iteminfo` round-trips byte-identical on the live binary (export ok=6,483, leftover=0, fail=0). Separately, `partprefabdyeslotinfo` drifted (−143 rows, 1,111 → 968, plus a new 5-byte per-slot field — `u8` + `u32`, uniformly `0xFF`/0); the dye-editor bridge parses the live 1.12 table again. The save body did **not** drift: format unchanged (v2 / flags `0x0080`); the new-format `slot106` / `slot107` both parse `hmac_ok` with `undecoded_bytes=0` (1107 blocks, 3098/3098 fields decoded) and re-seal decode-stable. The one save-side change is a `relocate_trailing_pad_offsets` bug fix (confined to trailing_pad byte ranges so the offset-relocation pass no longer rewrites decoded content that coincidentally equals `old_off + p + 4` — fixes the clear-then-set and batch-vs-single mutation round-trip invariants). The parser now targets 1.12 exclusively (`CompatibleMinors = {12}`); 1.11 iteminfo no longer round-trips against it, so a user still on 1.11 is warned. Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-1.12/` (30 tables, 94,608 keys).

**1.12 → 1.13 was a fourth consecutive iteminfo schema drift, again with NO save-body change.** iteminfo (crimson-rs tag `v1.0.13.x`, byte-perfect on all 6,508 items, +25 vs 1.12) drifted in the item-payload layout: (1) the payload-free `SubItem` variant's `type_id` bumped 16 → 17 (both sites); and (2) the former `prefab_data_list` and `gimmick_visual_prefab_data_list` were merged into a single `MergedPrefabVisualData` block relocated to the *end* of each item (the enchant-data list and the equip/gem-gated `unk_pre_gimmick_visual` stay in the middle; a constant `0xff00` item tail follows). `serialize_iteminfo` round-trips byte-identical on the live binary. Separately, `partprefabdyeslotinfo` grew 968 → 1,538 rows (+570) and the 1.12 `(0xFF, 0)` 5-byte per-slot pad was RE'd as a `u8` marker + `u32 extra_layer_count`; 1.13's new dyeable gear sets `count = 1`, adding a second material/dye layer (`DyeExtraLayer`) exposed via four new *additive* getters (`crimson_..._lookup_slot_extra_layer_{count,material,mask,flag}`); the same schema refinement also recovered 9 new-gear rows the old blind-pad model could not parse (1,529 → all 1,538). The existing C# dye bridge still parses the live 1.13 table (additive change — surfacing the 2nd layer in the UI is optional feature work, not a correctness requirement). The save body did **not** drift: format unchanged (v2 / flags `0x0080`); `slot107` is the live 1.13 native save and parses `hmac_ok` with `undecoded_bytes=0`, and every live slot round-trips decode-stable. The parser now targets 1.13 exclusively (`CompatibleMinors = {13}`); 1.12 iteminfo no longer round-trips against it, so a user still on 1.12 is warned. Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-1.13/` (30 tables). Note one game-side content shuffle rather than a parse drift: the `Pyeonjeon_Arrow` (key 2200) `item_type` was remapped 0 → 23. **This alignment also retired the manual `ParserTargetMinor` / `CompatibleMinors` bump chain (8→9→10→11→12→13):** the C# values are now read from the crimson-rs C ABI (`crimson_parser_target_gamedata_minor()` + `crimson_parser_compatible_gamedata_minors()`, commit `a3ab5ee`), so Rust is the single source of truth. (Editor `VerMinor` still tracks it as a manual lock-step build-identity bump.)

**1.13 → 1.14 was CONTENT-ONLY — no schema drift in any subsystem.** After four consecutive iteminfo schema drifts (1.10 → 1.11 → 1.12 → 1.13), 1.14 broke the streak: the iteminfo item **values** changed but the layout is byte-identical to 1.13 (crimson-rs tag `v1.0.14.x`, `serialize_iteminfo` round-trips byte-perfect on all 6,508 items, 0 skipped), and the save body, `skill.pabgb`, and all 30 gamedata bridges parse unchanged. The gamedata-key diff vs 1.13 is a single row (`knowledgeinfo −1`; 95,185 keys across 30 tables). The save body did **not** drift: format unchanged (v2 / flags `0x0080`); `slot107` is the live 1.14 native save (paver `1/14/0/0x597d42f8`, 2026-07-17) and parses `hmac_ok` with `undecoded_bytes=0`, and every live slot round-trips decode-stable. The **only** parser change was the version pin `PARSER_TARGET_GAMEDATA_MINOR` 13 → 14; because the C# `ParserTargetMinor` / `CompatibleMinors` have been ABI-sourced since 1.13, the editor picked up the new target with no hand-edit beyond the manual `VerMinor` lock-step bump (13 → 14) and the version-pin test refresh. `CompatibleMinors` stays a single-element allow-list (`{14}`) by convention, so 1.13-and-earlier installs are warned even though the 1.13 layout is byte-compatible. Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-1.14/` (30 tables).

**1.14 → 1.15 was CONTENT-ONLY — no schema drift in any subsystem** (a second content-only patch in a row, following the 1.10 → 1.13 run of four consecutive iteminfo drifts). The `iteminfo.pabgb` keeps the exact 1.13/1.14 layout — only item field **values** changed (identical 5,938,891 B; SHA256 `c7ae5543…` vs 1.14 `de621624…`) — and the save body, `skill.pabgb`, and all 30 gamedata bridges parse unchanged (crimson-rs commit `82d0bae` / tag `v1.0.15.x`; `serialize_iteminfo` round-trips byte-perfect on all 6,508 items, 0 skipped — anchored export ok=6,508, leftover=0, fail=0). The gamedata-key snapshot in `crimson-rs` `data/gamedata-keys-1.15/` (30 tables, 95,185 keys) is **byte-identical to 1.14** — zero key changes in any table. The save body did **not** drift: format unchanged (v2 / flags `0x0080`); the live 1.15 install stamps paver `1/15/0/0x6a8488e1` (2026-07-24), and every live slot round-trips decode-stable. The **only** parser change was the version pin `PARSER_TARGET_GAMEDATA_MINOR` 14 → 15; because the C# `ParserTargetMinor` / `CompatibleMinors` have been ABI-sourced since 1.13, the editor picked up the new target with no hand-edit beyond the manual `VerMinor` lock-step bump (14 → 15) and the version-pin test refresh. `CompatibleMinors` stays a single-element allow-list (`{15}`) by convention, so 1.14-and-earlier installs are warned even though the 1.14 layout is byte-compatible.

**1.15 → 1.16 was a STRUCTURAL drift — the largest since 1.13, and the first patch ever to break the skill parser.** The two-patch content-only streak (1.14, 1.15) ended. crimson-rs commit `e81acc5` / tag `v1.0.16.x`; verified against the live 1.16 install (paver `1/16/0/0x8d1d6de1`, 2026-08-01).

*iteminfo* (6,508 → 6,581 items; 5,938,891 → 6,145,386 B) drifted in **four** places, RE'd by a tandem byte-walk (`scripts/diff_115_116.py`) against the kept real-1.15 binary: (1) the head-side `inventory_info: InventoryKey` was **removed**; (2) `DockingChildData::unk_post_summon_tag: u8` (added back in 1.08) was **removed** — a conditional field visible only on the 391 items that carry `docking_child_data`, and that discriminator partitions the table with fp=0/fn=0; (3) a 10 + 28·N byte block (`u32` + `u8` flag + `CArray<UnkPreRespawnData>` + `u8`) was **inserted** before `respawn_time_seconds`, with `unk_pre_max_endurance` swapped to sit *before* it — only 14 items have a non-empty list, so the block costs a flat 10 B elsewhere, which is why it first read as a fixed 10-byte insert; and (4) `inventory_info` **reappears at the item END** as `inventory_info_list: [u16; 9]`, absorbing the 1.13-era constant `unk_tail` as slot 8. Anchored export ok=6,581, leftover=0, fail=0, no_anchor=0; full `serialize_iteminfo` round-trip byte-identical.

*skill* (1,999 → 2,013 entries) took its **first-ever** drift: `PostBuff::unk_pre_damage_type: u8` before `damage_type`, so every entry gains exactly 1 B. Before the fix 589 of 2,013 entries failed to parse — the `BuffData` brute-force tail probe does not cover `PostBuff`, so unlike previous patches this drift was *not* absorbed automatically (`try_parse_post_buff_end`'s flag block went 6 → 7).

Two RE findings worth keeping: (a) **a byte-identical round-trip does NOT validate field boundaries** — the first 1.16 model round-tripped perfectly while `respawn_time_seconds` decoded as `-4294967296`; the *value distribution* (0 / −1 / 604800 = 7 days) is what caught the 4-byte error. (b) `[u16; 9]` rather than 8 + a separate tail: all 9 × 6,581 slot values fall in `{1,2,3,5,6,7,8,9,10,13,14,255}` with no out-of-domain `u16`, and slot 7, slot 8 and `unk_pre_max_endurance` deviate on exactly the same 59 `Trade_*_PackedInVehicle` items.

The save body did **not** drift: format unchanged (v2 / flags `0x0080`); all 12 live slots parse `hmac_ok` with `undecoded_bytes=0`. The **C ABI surface is unchanged** — `CrimsonItemInfoSummary` still exports `inventory_info`, now sourced from `inventory_info_list[0]`, which is byte-for-byte the value that field carried pre-1.16 — so no C# interop change was needed and the 80-byte struct pin still holds. `CompatibleMinors` = `{16}`; unlike 1.14/1.15 this is a **genuine** incompatibility rather than the target-only convention, since 1.15 data really does mis-decode. Soft test pins bumped alongside: `gameplayvariableinfo` 57→56, `itemgroupinfo` 1550→1597, `mercenaryinfo` 19→21, `reserveslot` 30→28, and `Pyeonjeon_Arrow` `item_type` 23→0 (a game-side enum remap — the second for this key, which read 0 through 1.12 and 23 in 1.13–1.15; `item_tier` / `quick_slot_index` / flags unchanged, which is what proves the field is still aligned). Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-1.16/` (30 tables, 96,076 keys, +891; 13 tables changed, all PABGH shapes still auto-detect).

**1.16 → 1.17 was CONTENT-ONLY — no schema drift in any subsystem.** The structural 1.16 patch was a one-off; 1.17 goes back to the 1.14/1.15 pattern. crimson-rs commit `0767361` / tag `v1.0.17.x`, validated against the live 1.17 install (paver `1/17/0/0xd05e4c97`, 2026-08-09). The only crimson-rs code changes are version pins — the iteminfo parser itself is untouched.

*iteminfo* went 6,581 → **6,572** items (6,145,386 → 6,139,734 B, SHA256 `f5d1ba50…`): nine keys were removed (1004912–1004920, the `Item_Set_*_Tier0_Reminiscence` block) and none added. Anchored export ok=6,572, leftover=0, fail=0, no_anchor=0, and `serialize_iteminfo` round-trips byte-identical. The check that proves this is content-only rather than a layout drift masked by compensating value changes: of the 6,572 surviving items **6,435 are byte-identical, 137 changed values, and zero changed size** — and the −5,652 B file delta is *exactly* the sum of the nine removed items' spans, so nothing else moved. (Contrast the 1.16 lesson that a byte-identical round-trip alone does not validate field boundaries; here the size-delta accounting is what carries the proof.)

*skill* did not drift: `skill.pabgb` / `.pabgh` are byte-identical to 1.16, so the parser cannot have regressed — `_probe_skill_entry_failures` reports 2,013/2,013 ok.

The save body did **not** drift: format unchanged (v2 / flags `0x0080`); `slot107` is the live 1.17 save and decodes 1,107 blocks / 3,097 fields at 100%, undecoded bytes 0/5,204,773, with all live-save c_abi round-trips (inventory, socket, dye, deferred-redecode, mutate→write) green. Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-1.17/` (30 tables, 96,076 keys): `gimmickinfo` +1 (13,690 — new key 1012695) and `itemgroupinfo` −1 (1,596 — removed key 18566); the other 28 tables are key-identical. `CompatibleMinors` = `{17}` by the usual target-only convention, so a 1.16 install is warned even though its layout would still parse. On the editor side the alignment cost only the manual `VerMinor` 16→17 lock-step bump plus the `NativePaverReaderTests` version-pin refresh — **no** count/value pin moved this time (notably `Pyeonjeon_Arrow` `item_type` stayed 0), and the C ABI surface is unchanged.

**1.17 → 1.18 ships exactly ONE iteminfo drift; everything else is content-only.** crimson-rs commit `87fd09f` (PR #90, merged `e4261be`), validated against the live 1.18 install (paver `1/18/0/0x28577c0f`, 2026-08-15).

*iteminfo* (6,572 → **6,573** items; 6,139,734 → 6,190,316 B, SHA256 `771fecb3…`): every `MergedPrefabVisualData` element gained a `u32` between `tribe_gender_list` and the 3-byte flag tail. It reads the **same constant on all 12,274 elements of all 6,573 items** — `0xeac5e173`, the "empty string" Jenkins sentinel already documented under the 1.10 `money_icon_path` removal — so it is very likely a string/prefab name hash shipping unset; it is typed as a bare `u32` until a populated value turns up. The one new item is key 1005446 `Demian_Greyfur_Fabric_Cloak_II`. `serialize_iteminfo` round-trips byte-identical on the live binary.

RE'd with `scripts/diff_117_118.py` (a clone of `diff_115_116.py`) against the kept 1.17 binary. **Two other length-changing signatures in that report are walk artifacts, not drifts**: 1.18 reorders the `item_group_info_list` u16s, which manufactures compensating ±1 B pairs against `look_detail_mission_info` (93×) and `enable_alert_system_to_ui` (5×). Worth remembering as its own trap — a value **reordering** inside a fixed-size list can present in a byte-walk diff as a pair of offsetting inserts/deletes on unrelated neighbouring fields.

*skill* did not drift: 2,027 entries, probe 2,027/2,027 ok, format still `WithField58`. The save body did **not** drift either: format unchanged (v2 / flags `0x0080`); `slot107` is the live 1.18 save and decodes with `undecoded_bytes=0`. Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-1.18/` (30 tables, 96,197 keys): 9 tables moved, 21 key-identical. The extracted-bin roster went 270 → **268** — `zoneinfo` was dropped, and nothing in the toolchain references it.

Soft pins bumped Rust-side: `itemgroupinfo` 1596→1597, `houseinfo` 4→12, `triggerregioninfo` 12→13, `IS_EQUIP_QUICK_SLOT_VISIBLE` 1005→1006 (the one new item is equipment). One pin was **re-shaped rather than re-numbered**: `part_prefab_dye_slot_info_lossy_live` asserted `slot_count == 1` on more than a quarter of rows, and 1.18's 65 new rows pushed that to 399/1,619 = 24.6%. All 1,619 rows parse, every KNOWN name+slot_count still matches, and the histogram is textbook right-skewed — so this is content, not the record-schema drift the check guards (1.12 broke it to 0 rows). The fixed fraction was replaced by "`slot_count == 1` must be the modal bucket".

`CompatibleMinors` = `{18}`; unlike 1.14/1.15/1.17 this is a **genuine** incompatibility rather than the target-only convention, since 1.17 iteminfo really does mis-decode. On the editor side the alignment cost the manual `VerMinor` 17→18 lock-step bump plus the `NativePaverReaderTests` version-pin refresh — **no** count/value pin moved on the C# side (the drift is absorbed entirely in Rust and the C ABI surface is unchanged), so all 381 C# tests pass with only those pins touched.

**1.18 → 2.00 is the FIRST MAJOR BUMP, and it ships two iteminfo drifts.** crimson-rs commit `0f2363b` (PR #91, merge `8e942d7`), validated against the live 2.00 install (paver `2/0/0/0xb241d214`, 2026-08-26).

The version-model change matters more than either drift. `meta/0.paver`'s **`minor` resets across a major bump** — 1.18 → 2.00 is `18` → `0` — so the minor alone stopped identifying a schema: minor `0` means 2.00 today and would have meant a hypothetical 1.00 yesterday. Rust added `PARSER_TARGET_GAMEDATA_MAJOR = 2` beside `PARSER_TARGET_GAMEDATA_MINOR = 0`, exposed as a new `crimson_parser_target_gamedata_major()` bridge (purely additive; the existing minor + compatible-minors surfaces are untouched, and their entries are now read as minors *within* that major). On the editor side that closed a real hole: `GameDataVersion.IsCompatibleWithParser` was `Array.IndexOf(CompatibleMinors, Minor) >= 0`, which with `CompatibleMinors = {0}` would have waved a `1.00.xx` install straight through into a mis-decode. It now gates on `Major == ParserTargetMajor` first, and `NativePaverReaderTests` carries a dedicated regression case for exactly that shape (same minor, wrong major). The mismatch dialog had the same bug in its readout — it hard-coded a `"1."` prefix and would have shown the 2.00 target as `1.00.xx`.

*iteminfo* (6,573 → **6,810** items, +237 with none removed; 6,190,316 → 6,446,719 B) drifted in two places: (1) `SubItem` gained a payload-free `type_id == 18`, the same renumbering 1.12 (16) and 1.13 (17) did — every site that read 17 in 1.18 reads 18 in 2.00 (item-level `default_sub_item` on all 6,810 items, `drop_default_data.default_sub_item` on 6,806, the other 4 reading tag 0), and no item still reads 14..=17; and (2) a new always-zero `u32` (`unk_pre_max_endurance_a`) inserted directly ahead of the 1.12-era `unk_pre_max_endurance`, so the block before `respawn_time_seconds` now carries two `u32`s (unconditional: 6,513 of the 6,573 carried-over items are exactly +4 B, and on 1,500 sampled carry-overs `old[max_endurance..] == new[max_endurance + 4..]` byte-for-byte). `serialize_iteminfo` round-trips byte-identical on the live binary; anchored export ok=6,810, leftover=0, fail=0, no_anchor=0.

**Drift (2)'s *position* is not decidable from the byte diff** — this is the new trap worth keeping. It lands inside an all-zero run, so inserting it before `unk_pre_max_endurance`, between the two, or after `respawn_time_seconds` all produce identical bytes and all round-trip byte-perfectly. What settles it is the value-sanity argument the 1.16 swap already rests on: only with the new `u32` first do both neighbours keep their known distributions — `unk_pre_max_endurance` still reads `0x01000000` on exactly the 59 `Trade_*_PackedInVehicle` items, and `respawn_time_seconds` still reads 0 (6,053) / −1 (755) / 604800 (2, the `Item_Egg_KuKu` and `Item_Egg_Wyvern` 7-day respawns). The wrong placements drag `0x01000000` into the new field and turn 604800 into `604800 << 32` and −1 into `-4294967296` — the exact nonsense signature 1.16 documented. A round-trip proves nothing about placement inside a constant run; check value distributions.

*skill* did not drift: 2,027 → **2,046** entries, probe 2,046/2,046 ok, format still `WithField58` — even a major bump left it alone. The save body did **not** drift either: format unchanged (v2 / flags `0x0080`); the live 2.00 save decodes 1,103 blocks / 3,315 fields with `undecoded_bytes` 0/5,229,306. Per-table gamedata snapshot in `crimson-rs` `data/gamedata-keys-2.00/` (30 tables, 96,997 keys): 13 tables moved, 17 key-identical. The extracted-bin roster went 268 → **269**: `levelgimmicksceneobjectinfo_misc.base.pabgm` is new while `levelgimmicksceneobjectinfo.pabgb` shrank 3,410,666 → 21,376 B as its payload moved into that new `.pabgm` container — nothing in the toolchain parses either.

Soft pins bumped Rust-side: `gameadviceinfo` 472→478, `gameplayvariableinfo` 56→59, `globalgameevent` 188→191, `IS_EQUIP_QUICK_SLOT_VISIBLE` 1006→1008. One pin was **re-shaped rather than re-numbered** on both sides: the whole `globalgameevent` 188 → 191 delta is 2.00 removing `RoyalSupply` (`0x424a`) and adding four per-faction rows `RoyalSupply_{Her,Dem,Del,Var}` (`0x4308`–`0x430b`), all still group `0x4241` with `paloc_key = 0` — so Rust's `KNOWN_BODY` triple and the C# `NicheBridges_LiveInstall_LoadAllAndResolveKnownKeys` assertion were each replaced one-for-four. That C# assertion was the **only** count/value pin that moved this side; unlike 1.17/1.18 it did move, because the row it named no longer exists.

`CompatibleMinors` = `{0}` (read as "minor 0 within major 2"); like 1.16 and 1.18 this is a **genuine** incompatibility rather than the target-only convention, since 1.18 iteminfo really does mis-decode. On the editor side the alignment cost the manual `VerMajor` 1→2 / `VerMinor` 18→0 lock-step bump (`VerPatch` back to 1), the new `ParserTargetGamedataMajor` `LibraryImport` and the major-aware compatibility gate, the mismatch-dialog prefix fix, and the paver + RoyalSupply pin refreshes — 382 C# tests green, 0 skipped.

**2.00 → 2.01 is a RENAME PATCH: every gamedata file moved and not one byte inside them changed.** Vendored from `crimson-rs` `main` (PR #93, merge `5dbeefb`), validated against the live 2.01 install (paver `2/1/0/0xa31e5fcb`, 2026-09-04).

The archive layer moved wholesale:

| | 1.05 – 2.00 | 2.01+ |
|---|---|---|
| table directory | `gamedata/binary__/client/bin` | `gamedata/binarystaticinfo__/bin` |
| table body | `<table>.pabgb` | `<table>.staticinfobody` |
| table index | `<table>.pabgh` | `<table>.staticinfoheader` |
| misc blob | `<table>.pabgm` | `<table>.staticinfomisc` (in `bin/misc`) |
| gimmick charts | `binarygimmickchart__/bin/*.pabgb` | `binarygimmickchart__/bin/*.binarygimmick` |
| localization | `stringtable/binary__/localizationstring_<lang>.paloc` | `stringtable/binary__/<lang>/<namespace>.paloc` |

Contents are byte-identical either way, so **no parser changed** — `PARSER_TARGET_GAMEDATA_MINOR` 0 → 1 is the only Rust-side edit, and `CompatibleMinors` = `{1}` is the *target-only convention* (as with 1.14 / 1.15 / 1.17), not a real incompatibility: 2.00 data still parses byte-perfectly against this build.

Editor-side the rename was the whole job, and it was **not** cosmetic: `LocalizationProvider` hardcoded the pre-2.01 directory and all 40-odd filenames, so on a 2.01 install every bridge returned NOT_FOUND and the app resolved no names at all. Both sides now go through a new `GameDataLayout` (mirroring crimson-rs's `gamedata_layout.rs`, which is `#[cfg(test)]` there and so unreachable over the C ABI): tables are named by *stem* and the directory + extensions come from a newest-first probe of the group-0008 manifest, so a kept pre-2.01 install still works. Localization needed more than a rename — 2.01 splits a language into one file per namespace, and `crimson_paloc_load_from_bytes` takes one blob — so a language is now held as its parts behind `MultiPalocCatalog`, and the `*_lookup_display_name` bridges (which each take a single PALOC *native handle*) are offered one part at a time. Namespaces don't overlap, so at most one part answers.

One soft pin moved, on the C# side only: `MissionKey 1000157`'s English title was reworded **"Unfamiliar Lands" → "Unfamiliar Land"**. A game-side text edit, not a parse drift — the 25-character `MissionKey 1000083` title resolves unchanged through the identical path.

**The Dye editor is greyed out as of this alignment.** 2.01 widened `partprefabdyeslotinfo`'s per-slot `mask` from 3 bytes to **12** *and re-encoded the contents* — in 5,572 of 6,555 comparable slot pairs the old three bytes do not appear as a contiguous window anywhere inside the new twelve, so no sub-slice is the pre-2.01 field. The twelve read as four groups of three, and **which group a slot uses is not yet RE'd**. Measured through the release dll over all 1,626 prefabs / 6,585 slots, the legacy 3-byte getter the editor calls reads all-zero on **2,196 slots (33.3%)** whose full field is non-zero — a third of the dye UI would render blank and write edits from that wrong reading. Per the foundation-over-workaround rule the menu item is disabled (with the reason in its tooltip) until the mask groups are decoded upstream and the editor moves to the new `crimson_part_prefab_dye_slot_info_lookup_slot_{,extra_layer_}mask_full` sized-buffer bridges. Everything else about dyeing still parses: the table loads all 1,626 rows on 2.01.

On the editor side the alignment cost the manual `VerMinor` 0→1 lock-step bump (`VerPatch` back to 1), the `GameDataLayout` + `MultiPalocCatalog` additions, the paver pin refresh, and the one mission-title pin — 395 C# tests green, 0 skipped.

**2.01 → 2.02 is CONTENT-ONLY — nothing crimson-rs parses changed layout.** Vendored from `crimson-rs` `main` at `1753d71` (the 2.02 work is PR #95, merge `3296b5c`: commits `03d91e2` + `04047a2`), validated against the live 2.02 install (paver `2/2/0/0xc8925c58`, 2026-09-11). The archive layout is the 2.01 one, unchanged.

*Data.* `iteminfo` and `skill` (body and header) are byte-identical to 2.01 — iteminfo is still 6,813 items / 6,450,232 B / SHA256 `e646e4a0…`, and the refreshed Python module round-trips the live file byte-identical. Of the 269 extracted gamedata files, 252 are byte-identical to the kept `gamedata-bin/2.01`; the 17 that changed are `conditioninfo`, `gameversiondatainfo`, `gimmickgroupinfo`, `knowledgegroupinfo`, `knowledgeinfo`, `localstringinfo`, `missioninfo` and `stringinfo` (body + header each) plus `gimmickinfo` (body only), and crimson-rs's row-level diff accounts for every byte as content — one knowledge entry removed, a `patch_2_02_00` version row, one mission, one condition, a few dozen gimmick rows — with every header shape intact. Gamedata keys: 30 tables / 97,118, 29 key-identical to 2.01 (`knowledgeinfo` −1). The save body did not drift (crimson-rs: 0 undecoded bytes on all 12 live saves, two of them 2.02-written). One number looked like drift and wasn't: slot107's `trailing_pad` total moved 236 → 237, and the new `_probe_save_trailing_pad_census` shows it tracks save content — the 2.01 slot0 and its 2.02 re-save pad class-for-class identically.

`partprefabdyeslotinfo` is byte-identical too (body and header), so the 2.01 Dye-editor measurement — 2,196 of 6,585 slots reading all-zero through the legacy 3-byte mask getter — still stands, and the editor stays disabled.

*Parser and C ABI.* The only parser change is `PARSER_TARGET_GAMEDATA_MINOR` 1 → 2; `CompatibleMinors` = `{2}` is the target-only convention again (2.01 data parses byte-perfectly). The C ABI only **grew**: the curated quest tables (`main_quest_chapter`, `side_quest_faction`, transcribed from a wiki) were checked against the live English PALOC for the first time, the rows whose titles had drifted were re-paired with their game rows, and every row now carries its `MissionKey` / `QuestKey` behind seven additive entry points — `crimson_main_quest_{chapter_for_mission_key, arc_for_mission_key, chapter_for_quest_key, table_get_entry_keys}` and `crimson_side_quest_{faction_for_mission_key, faction_for_quest_key, table_get_entry_key}`. The title lookups are unchanged. The side-quest table turned out to be mostly missions (64 of 84 rows), not quests.

*Editor side.* The manual `VerMinor` 1 → 2 lock-step bump (`VerPatch` stays 1), the paver pin refresh, the seven key lookups wired through `NativeMainQuestChapter` / `NativeSideQuestFaction` (kind + key as `QuestRollupKey`), and version-neutral Dye-menu text ("unsupported since 2.01" rather than "2.01 unsupported", which read wrong on a 2.02 install). Unrelated to the patch, the SDK moved to 10.0.401 and the ILCompiler central pin had to follow (10.0.11 → 10.0.12) before anything would restore. **No count/value pin moved on the C# side**: the untouched suite failed exactly the four paver pins, and after the bump 401 C# tests are green, 0 skipped.

**2.02 → 2.03 ships ONE iteminfo drift and a new container around every PALOC file.** Vendored from `crimson-rs` `main` at `234b289` (the 2.03 work is PR #97, merge `332c47b`: commit `e932797`; PR #98 on top touches scripts only), validated against the live 2.03 install (paver `2/3/0/0x03045138`, 2026-09-18). The gamedata archive layout is the 2.01 one, unchanged.

*iteminfo* (6,813 → **6,816** items — three `Dev_QA_dlc_Ocean_*` keys 1006028–1006030, none removed; 6,450,232 → 6,465,724 B, SHA256 `87a1bbcd…`): `inventory_info_list` widened `[u16; 9]` → `[u16; 10]`, so every carried-over item is exactly +2 B. The new slot reads `0xFF` except on the 59 `Trade_*_PackedInVehicle` items, where it is 21 (`Ship`) — the same sentinel and the same 59 items that placed slot 8 at 1.16, and what pins the new slot after it. The refreshed Python module round-trips the live file byte-identical, with all 6,816 items carrying 10 slots. `CrimsonItemInfoSummary.inventory_info` is still slot 0, so the C ABI and the 80-byte struct pin are unchanged.

*PALOC*: all 585 `.paloc` files (15 languages × 39 namespaces) are now wrapped in a 0x200-byte header (`"paloc"`, `u32` 0, `u32` LZ4-block length, `u32` decompressed length, zero padding) plus one LZ4 block around the **unchanged** entry list; the PAMT stores them uncompressed. Unfixed, this would have blanked every name in the editor — `parse_paloc_bytes` and both C-ABI loaders failed on every file. crimson-rs now unwraps inside `crimson_paloc_load_from_bytes` / `_from_file` (and Python's `parse_paloc_bytes`) and accepts both layouts, so **the editor's PALOC path needed no code change**: it still extracts each file and hands it to `NativePalocCatalog.LoadFromBytes` as-is. Live: 585/585 files carry the container and parse; English is 191,070 entries.

*Other tables*: skill 2,061 → **2,069** (probe 2,069/2,069, format still `WithField58`). Gamedata keys: 30 tables / 97,398, 23 key-identical to 2.02 (stageinfo +221/−2, gimmickinfo +36/−1, partprefabdyeslotinfo +19, skill +8, itemgroupinfo +2, questinfo +1/−1, gameplayvariableinfo −3). The C# count pins are all floors, so none moved. `partprefabdyeslotinfo` grew to 1,645 prefabs / 6,634 slots with the 12-byte mask shape unchanged; re-measured through the rebuilt dll, the legacy 3-byte getter reads all-zero on **2,212 slots (33.3%)** whose full field is non-zero, so the Dye editor stays disabled.

*Save body*: no drift. The two 2.03-written saves load through the editor's own `NativeSaveLoader` (HMAC ok, format v2 / `0x0080`, every field decoded, 0 undecoded bytes — slot107 1,091 blocks / 3,289 fields, slot102 1,168 / 3,464) and re-save to a decode-identical body.

*Text*: an English copy pass retitled six curated main-quest missions, two arcs and one side-quest mission (upstream's curated tables follow; no key moved) and **changed `MissionKey 1000157` back to "Unfamiliar Lands"** after two patches as "Unfamiliar Land" — the one C# pin that moved besides the paver pins.

`CompatibleMinors` = `{3}`; unlike 2.01 and 2.02 this is a **genuine** incompatibility, since 2.02 iteminfo really does mis-decode against the 10-slot parser. On the editor side the alignment cost the manual `VerMinor` 2 → 3 lock-step bump (`VerPatch` stays 1), the paver pin refresh, the mission-title pin, and doc refreshes; the untouched suite failed exactly those five of 401 tests.

**2.03 → 2.04 rewrites the row layout and the archive index, and adds the first DLC.** Vendored from `crimson-rs` `main` at `8e84704` (PR #101: commit `1f32ec2`), validated against the live 2.04 install (paver `2/4/3/0x3ebe7ee2`, Steam build 26345091, 2026-11-01). The full record is the 2.04 row of the "Validated patches" table in `vendor/crimson-rs/scripts/CLAUDE.md` and the "ItemInfo (2.04)" header in `src/item_info/item.rs`.

*Absorbed in Rust.* Every named table row now opens `[len][name][key]`; iteminfo (7,064 items) and skill (2,159) were reordered; PAMT tries use relative parents with a closing extension table; PAPGT lost its checksum for a 64-byte trailer that looks like a signature. The C ABI did not move in shape, with two changes in meaning: `CrimsonItemInfoSummary.quick_slot_index` always reads 0 because iteminfo dropped the field (nothing in the editor shows it), and `IS_IMPORTANT_ITEM` now derives from the three-valued `item_importance_kind`. `CompatibleMinors` = `{4}`, a genuine incompatibility.

*The DLC is what needed editor work.* `dlc/dlc_01/` is a second install root with the same groups, directories and layouts; its files are named `<table>.dlc_01.staticinfobody` and `<namespace>.dlc_01.paloc`, and each table holds only DLC rows (iteminfo: 1,310 new keys, 242 repeating a base key with the same `string_key`). A 2.04-written save references those rows, and **the suite stayed green while the editor showed them blank**: slot102, slot2 and slot107 each hold eight `Diving_PlateArmor_*` items only the DLC table defines. `LocalizationProvider` now reads every `dlc/*` root (`GameDataLayout.DlcNames`): each language's PALOC parts include the DLC's, and iteminfo, stringinfo and 18 key tables fall back to the DLC copy after a base miss. **Enumeration stays base-only on purpose**, so `GetItem` / `ItemCount` and the pickers never offer an item the player may not own; which row wins with the DLC loaded is unknown, so the base row does.

*Index-driven loads.* Stage and quest moved to `crimson_{stage,quest}info_load_from_bytes_with_pabgh`: the headerless scan misses 3,165 stage rows on 2.04 (1,974 on 2.03). Measured over slot102 after both changes, unresolved distinct keys went StageKey 3,133 → 0, QuestKey 31 → 0, FactionNodeKey 140 → 0, QuestGaugeKey 7 → 0, StoreKey 24 → 0, ItemKey 8 → 0, MissionKey 1,702 → 1,420.

*Still blank, and not from this patch.* Of the 1,420 MissionKey and 106 CharacterKey values, 1,415 and 106 were already in the 2.03 key snapshots, so they predate 2.04. Icon extraction (`IconExtractionService`) walks base items and group 0012 only, so a DLC item has a name but no icon.

*Save body*: format unchanged (v2 / `0x0080`); slot102 decodes 1,166 blocks with 0 undecoded bytes. Upstream records one content change worth knowing: re-saving on 2.04 strips `_equipItemList` from most hired mercenaries (slot0 → slot102: 252 → 57 items). That is the game, not the decoder.

*Other editor costs.* The manual `VerMinor` 3 → 4 bump (`VerPatch` stays 1), paver and synthetic-stringinfo pins (the hash and the zero swapped places), and an SDK-driven ILCompiler pin 10.0.12 → 10.0.14 (SDK 10.0.403). The untouched suite failed exactly five of 402 tests: four paver pins and that synthetic blob.

**2.04.03 → 2.04.08 is the first layout change inside a minor.** Vendored from `crimson-rs` `main` at `08dbc2d` (PR #102), validated against the live install (paver `2/4/8/0xe4d53a97`, `dlc_01` revision 7, 2026-11-07). Two strings (`charged_sound_name`, `charged_sound_param`) now sit between `filter_type` and `unk_texture_path` in every iteminfo row, so every base row grew 8 B (both empty) and v2.04.01 resolved no names at all; seven DLC ship cannons fill them. Iteminfo has 7,069 base rows (+5) and 1,552 DLC rows. Skill is byte-identical; everything else is content.

The minor is still 4, so a `(major, minor)` gate would have passed a 2.04.03 install that no longer parses. crimson-rs added `PARSER_MIN_GAMEDATA_PATCH = 8` behind `crimson_parser_min_gamedata_patch()`, and `GameDataVersion.IsCompatibleWithParser` now also requires `Patch >= ParserMinPatch` when the install's minor is the target minor; the mismatch dialog reads `2.04.08+`. The new export is read first, so a vendored lib older than it fails closed. `VerPatch` 1 → 2: the next release is v2.04.02.

Same cut, editor side: the item pickers now list the 1,310 DLC-only items after the base ones (8,379 in all; the 242 DLC rows repeating a base key stay out) with a "DLC" column naming the source, and the gem picker gains 19 DLC gems. Whether the game accepts a DLC item on an install without the entitlement is untested. Icon extraction tries `dlc/<name>/0012` before the base `0012`, because the textures are split between them (the diving armour in the DLC group, the sawmill notice in the base one). A DLC root whose files are missing or corrupt no longer takes a whole language down; `Bootstrap_WithoutOrWithBrokenDlc_LoadsTheBaseGame` builds both installs from directory junctions to the live groups and checks the base game loads unchanged.

**2.04.08 → 2.05 named the rows of both dye tables; everything else is content.** Vendored from `crimson-rs` `main` at `d4036b0` (the 2.05 work is PR #105, merge `3425e06`; PR #106 is docs), validated against the live install (paver `2/5/0/0x6b551ea7`, `dlc_01` revision 8, Steam build 26636972, 2026-11-13). `partprefabdyeslotinfo` and `partprefabdyetexturepalleteinfo` rows, nameless since 2.04, carry a name again; both crimson-rs parsers required the empty name, so they had read **0 rows on 2.04 and 2.04.08** without failing loudly (the Dye editor was already off, so nothing visible broke). They accept either now, and `item_part_prefab` recovered with them. Iteminfo is 7,068 base and 1,555 `dlc_01` rows (1,311 DLC-only); skill is 2,160 entries.

The version gate moved entirely inside crimson-rs: target minor 5, `CompatibleMinors` `{5}`, and `ParserMinPatch` reset to `0` (listing minor 4 as compatible would have let 2.04.03 past the old patch floor). The C# gate needed no change. Upstream also read the running game's item key array (now 24-byte elements) and found the base header's rows first, then the DLC-only rows in `iteminfo.dlc_01` order, with overridden keys keeping their base slot: the same order `LocalizationProvider.GetItem` enumerates.

Editor side: the manual `VerMinor` 4 → 5 bump (`VerPatch` back to 1) and the paver pins; the patch-floor test now follows whatever floor the ABI reports instead of naming 2.04.03. The untouched suite failed exactly six paver pins of 408. Separately, the machine's .NET SDK had been swapped for 11.0.100 (the .NET 10 SDK was gone, so nothing built); after reinstalling SDK 10.0.404 (runtime 10.0.15) the ILCompiler pin went 10.0.14 → 10.0.15. On slot2/slot1/slot0 (all 2.05-written) every block decodes with 0 undecoded bytes, and the unresolved keys per type are identical to 2.04.08's.

**2.05 → 2.05.01 is the second layout change inside a minor.** Vendored from `crimson-rs` `main` at `9f4a2ba` (PR #113; the work is `86e1b30`), validated against the live install (paver `2/5/1/0x4ef4be86`, `dlc_01` revision 9, Steam build 26776744, 2026-11-19). Every iteminfo row gained a `u8` (`unk_post_discardable`, between `discardable` and `is_packed_in_vehicle`; 1 on the 133 items with `item_type` 102/103, else 0), and every notice-paper page element gained a trailing `u8` (2 on the DLC's 40 treasure-map pages, else 0). Without it no row parsed, so v2.05.01 resolves no item names on a 2.05.01 install. The rest is content: 804 base and 273 DLC notice papers gained a page. Row counts, order and every other value are unchanged; the 2.05.01 key snapshots equal 2.05's.

The minor is still 5, so crimson-rs raised `PARSER_MIN_GAMEDATA_PATCH` 0 → 1 and a 2.05.00 install now reads incompatible (`2.05.01+` in the dialog). The C ABI surface is unchanged and the C# gate needed nothing.

Editor side: `VerPatch` 1 → 2, so the next release is v2.05.02, and the paver pins (live → 2.05.01, previous → 2.05.00, which the patch floor now rejects; floor pin 0 → 1). The untouched suite failed exactly three paver pins of 408. Unresolved distinct keys per TypeName on slot102 (2.05.01-written) are identical to slot1 (2.05.00-written), both read against the 2.05.01 install: ItemKey 753 of 753 resolve; the only blanks are the known MissionKey 1,420, CharacterKey 106, FactionKey 60, InventoryKey 8 and StringInfoKey 1. Upstream checked the save body: slot102 and slot107 decode (v2 / `0x0080`, HMAC ok), with 0 trailing-pad bytes and idempotent round-trips.

**2.05.01 → 2.06 moved every static-info row's name into the table header.** Vendored from `crimson-rs` `main` at `2983e1e` (PR #115; the work is `95fa25f`), validated against the live install (paver `2/6/0/0xe1bd9840`, `dlc_01` revision 11, Steam build 26949954, 2026-11-27). Each `.staticinfoheader` now lists `[key][u32 len][name][u32 offset][u32 size]` per row, and each body row opens `[key][u32 row index]` before the unchanged 2.05.01 remainder. `dyecolorgroupinfo` colour records also grew from 8 to 22 bytes. crimson-rs reads the new header everywhere: the table parsers that already took body + header rebuild the pre-2.06 layout internally, and the nine bridges that took only the body gained additive `*_load_from_bytes_with_header` C ABI. Target minor 6, `CompatibleMinors` `{6}`, `ParserMinPatch` back to `0`.

Editor side, the first real interop change since 2.04: the body-only loaders find **no rows** on 2.06, so `LocalizationProvider` now extracts each table's header with its body. Mission, knowledge, quest gauge, gimmick, character and sub-level (base and `dlc_01`) call `_with_header`; quest and stage already went through `_with_pabgh`, which upstream left working, so their now-useless body-only overloads were removed along with the six replaced ones. Iteminfo (base and DLC) calls `crimson_iteminfo_load_from_bytes_with_header`, which rejects a pre-2.06 header with `BODY_PARSE`; that case falls back to the body-only loader, the path older installs need. `VerMinor` 5 → 6, `VerPatch` back to 1 (next release v2.06.01). The untouched suite failed 16 of 408: six paver pins, the eight key-info bridge tests and the iteminfo name round-trip (all body-only loads), and `Bootstrap_LiveInstall_ResolvesAndOffersDlcRows`. Unresolved distinct keys per TypeName on slot0 and slot102 (both 2.06-written) equal 2.05.01's: ItemKey 752 of 752 resolve, and the only blanks are the known MissionKey 1,420, CharacterKey 106, FactionKey 60, InventoryKey 8 and StringInfoKey 1.

**2.06 → 2.06.01 is content-only: no layout the editor reads moved.** Vendored from `crimson-rs` `main` at `e73e980` (the 2.06.01 work is PR #132, `98fe8c9`, no parser code; PR #133 adds the icon list), validated against the live install (paver `2/6/1/0x79e93f75`, `dlc_01` revision 12, Steam build 27031466, 2026-11-30). `ParserMinPatch` stays `0`, so 2.06.00 reads the same. The archives were hashed again here: 482 of 497 static-info files are identical. iteminfo changes one row, 1007080 `PS_Portal_Lantern` (new icons and prefabs, now `cd_t0000_lantern_0011`), and stringinfo gains its five strings; crimson-rs lists the rest.

Editor side: the paver pins (live → 2.06.01; 2.06.00 pinned as still compatible) and the icon of 1007080. It lists the lit, auto and default states of `Lantern_0011`, and 2.06.01 ships a texture for the default one only (2.06's `Lantern_0006` had all three), while the bridge returned only the first entry; of 8,379 items it is the one a later entry gives an icon. Icon extraction now takes the first listed icon whose texture exists, and a refill after a game update deletes the image of an item that has none. `VerPatch` is unchanged. The 2.06.01-written slot2, slot102 and slot107 decode with 0 undecoded bytes and re-seal to the same body. slot107 carries four record types slot1 lacks, but all four are in the May 2026 backups with the same fields: a save lists only the types it uses.

**2.06.01 → 2.07 adds an inline condition to every iteminfo page.** Vendored from `crimson-rs` `main` at `3de13f1` (PR #137), validated against the live install (paver `2/7/0/0xa075a992`, `dlc_01` revision 13, Steam build 27279318, 2026-12-11). Each `PageData` element gained an inline condition (`00` none, `01` + bytecode) and a `u8` before its trailing byte; only 1000604 `Quest_WantedPaper_0103` carries a condition. The body-only iteminfo loader reads through `item_info::read_item`, so no C ABI signature changed. Target minor 7, `CompatibleMinors` `{7}`, `ParserMinPatch` `0`: 2.06.x is incompatible. Content: base iteminfo rows 2,183–2,365 and 2,805–2,814 reordered (same keys), `iteminfo.dlc_01` lost 16 DLC-only items, and `missioninfo.dlc_01` lost six missions (1004818–1004823). Two 2.07 saves decode with no undecoded range in crimson-rs.

Editor side: the paver pins and the version (`VerMinor` 7, `VerPatch` 1). The six removed missions show as bare keys in a 2.06.01 save, which the key-coverage baseline now allows.

**2.07 → 2.07.01 is content-only: no layout the editor reads moved.** Vendored from `crimson-rs` `main` at `454c9bc` (the 2.07.01 work is PR #140, no parser code), validated against the live install (paver `2/7/1/0xa35cf97b`, `dlc_01` revision 14, Steam build 27311695, 2026-12-11). `ParserMinPatch` stays `0`, so 2.07.00 reads the same. All 277 base static-info files and the English PALOC are byte-identical to 2.07; in `dlc_01` one condition was rekeyed (0xF8007 → 0xF8008) with the event handler that refers to it. Item keys and CE item IDs are unchanged.

Editor side: the paver pins (live → 2.07.01; 2.07.00 pinned as still compatible) and `VerPatch` 1 → 2 for the release.

**2.07.01 → 2.07.02 is content-only: no layout the editor reads moved.** Vendored from `crimson-rs` `main` at `63563cf` (PR #141; its only source changes are test row pins), validated against the live install (paver `2/7/2/0x019cf167`, `dlc_01` revision 15, Steam build 27464221, 2026-12-17). `ParserMinPatch` stays `0`. Unlike 2.07.01, group `0008` was rewritten: 245 of 277 base static-info files are byte-identical, and every changed table still parses and round-trips. iteminfo gained five base rows (1007082–1007086, Christmas props, rows 1,171–1,175), so every base item key after row 1,170 sits one place later in the key array and the CE item IDs moved; `iteminfo.dlc_01` gained 1007081. `globalgameevent` 191 → 194 rows (the `RoyalSupply` group reworked: `_Dem` and `_Del` removed, five `_Her_*` rows added), `itemgroupinfo` 1,688 → 1,689, `stringinfo` 33,861 → 33,866. The 2.07.02-written saves have the same save schema as the 2.07.01 ones (every type, both pool saves).

Editor side: the paver pins (live → 2.07.02; 2.07.01 and 2.07.00 pinned as still compatible).

**2.07.02 → 2.07.03 changed the exe only.** Vendored from `crimson-rs` `main` at `a123e08` (PR #142, docs and key snapshots, no code), validated against the live install (paver `2/7/3/0xb0b8a548`, `dlc_01` revision 16, Steam build 27471360, 2026-12-17). The patch rewrote groups `0010`, `0013`, `0014`, `meta` and the exe, not `0008`: every static-info table, the English PALOC, the item keys and the CE item IDs equal 2.07.02's. The 2.07.03-written saves have the 2.07.02 save schema (every type, both pool saves).

Editor side: the paver pins (live → 2.07.03; 2.07.02, 2.07.01 and 2.07.00 pinned as still compatible).
