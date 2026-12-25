"""dump_catalogs.py — pull iteminfo + PALOC catalogs out of a game install as JSONL.

Companion to `tools/analyze/dump_save_fields.py`. Where that tool flattens
a `.save` into one-row-per-field JSONL, this one dumps the **lookup
tables** the save references: iteminfo (ItemKey → string_key + metadata)
and PALOC (localized strings, keyed by `(type_byte, upper32)` extracted
from each entry's decimal-encoded u64 string_key).

Outputs (under `--out <dir>`):
    iteminfo.jsonl              one row per item, full `parse_iteminfo_from_bytes` dict
                                (body + header, so `string_key` is filled in)
    paloc_<lang>.jsonl          one row per PALOC entry; columns include
                                `unk_id`, raw `string_key` string, derived
                                `key` (upper 32 bits), `type_byte` (lower 8
                                bits), `mid` (middle 24 bits), and the
                                localized `value` string.

Joined in duckdb against `dump_save_fields.py` output, this gives the RE
substrate the user asked for: "given an unknown Key value, does any catalog
recognise it? does it collide with a known namespace's value range?".

Skipped from this v1 (still useful, but additional work):
- `stringinfo` — no Python binding yet; needs an upstream PR adding one.
  Lives in group 0008 next to iteminfo (`common.gamedata_layout` resolves
  the directory: `gamedata/binarystaticinfo__/bin/stringinfo.staticinfobody`
  since 2.01).
- `skill` body + header — `parse_skillinfo_from_bytes` exists but
  the dict shape is more involved; add when the user picks up the
  `skill_info` bridge follow-up (#4 in docs/status.md).

Versions tested: 1.06, 2.06.

Example — dump English PALOC + iteminfo, then ask duckdb which Keys in the
save resolve to a known item name:

    uv run python tools/analyze/dump_catalogs.py \\
        --game-dir "D:/SteamLibrary/steamapps/common/Crimson Desert" \\
        --out out/analyze/2026-05-14_catalogs/

    duckdb -c "
      CREATE VIEW save  AS SELECT * FROM read_json_auto(
        'out/analyze/2026-05-14_save_fields/slot0.jsonl', format='newline_delimited');
      CREATE VIEW items AS SELECT * FROM read_json_auto(
        'out/analyze/2026-05-14_catalogs/iteminfo.jsonl', format='newline_delimited');
      CREATE VIEW paloc AS SELECT * FROM read_json_auto(
        'out/analyze/2026-05-14_catalogs/paloc_eng.jsonl', format='newline_delimited');

      -- For every (type, value) seen in the save, ask each catalog if it knows.
      SELECT s.type, s.value, items.string_key AS item_id, p70.value AS item_name_eng
      FROM   (SELECT DISTINCT type, value FROM save WHERE type = 'ItemKey') s
      LEFT   JOIN items ON CAST(s.value AS BIGINT) = items.key
      LEFT   JOIN paloc p70 ON CAST(s.value AS BIGINT) = p70.key AND p70.type_byte = 112
      LIMIT  20;
    "
"""

from __future__ import annotations

import argparse
import json
import sys
from collections.abc import Callable
from functools import partial
from pathlib import Path
from typing import Any

# Make tools/ importable when run as a plain script.
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from common.cli import load_crimson_rs, require_args  # noqa: E402
from common.gamedata_layout import (  # noqa: E402
    GAMEDATA_GROUP,
    paloc_files,
    resolve_bin_layout,
)
from common.paths import discover_installs  # noqa: E402

# language code -> (PAZ group dir, paloc file name). Mirrors
# LocalizationProvider.KnownLanguageCodes on the C# side; keep in sync
# when Pearl Abyss adds a new language. Group range 0019..0050.
LANG_TO_GROUP: dict[str, str] = {
    "kor": "0019",
    "eng": "0020",
    "jpn": "0021",
    "rus": "0022",
    "tur": "0023",
    "spa-es": "0024",
    "spa-mx": "0025",
    "fre": "0026",
    "ger": "0027",
    "ita": "0028",
    "pol": "0029",
    "por-br": "0030",
    "zho-tw": "0031",
    "zho-cn": "0032",
}

CATALOG_CHOICES = ("iteminfo", "paloc")

ITEMINFO_TABLE = "iteminfo"

U64_MAX = 0xFFFF_FFFF_FFFF_FFFF


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="dump_catalogs.py",
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    p.add_argument(
        "--game-dir",
        type=Path,
        default=None,
        help="path to a Crimson Desert install. Default: first install "
        "found by common.paths.discover_installs().",
    )
    p.add_argument(
        "--out",
        type=Path,
        required=True,
        help="output directory; created if missing.",
    )
    p.add_argument(
        "--catalog",
        action="append",
        choices=CATALOG_CHOICES,
        default=None,
        help="catalog to dump. Repeatable. Default: all.",
    )
    p.add_argument(
        "--language",
        action="append",
        default=None,
        help=f"PALOC language code (repeatable). Default: eng. "
        f"Known: {', '.join(sorted(LANG_TO_GROUP))}.",
    )
    p.add_argument(
        "--force",
        action="store_true",
        help="overwrite existing JSONL files in the output dir.",
    )
    return p


def resolve_game_dir(explicit: Path | None) -> Path | None:
    if explicit is not None:
        return explicit if explicit.is_dir() else None
    installs = discover_installs()
    return installs[0] if installs else None


def coerce_json_safe(value: Any) -> Any:
    """Walk a nested PyO3 dict/list and turn bytes into hex strings.

    json.dumps refuses bytes outright; we want lossless emission so the
    JSONL is round-trip-able even when iteminfo entries carry raw byte
    fields (none observed in 1.06, but the contract should hold).
    """
    if isinstance(value, (bytes, bytearray)):
        return value.hex()
    if isinstance(value, dict):
        return {k: coerce_json_safe(v) for k, v in value.items()}
    if isinstance(value, (list, tuple)):
        return [coerce_json_safe(v) for v in value]
    return value


def split_paloc_string_key(string_key: str) -> tuple[int | None, int | None, int | None]:
    """Decompose PALOC's decimal-encoded u64 string_key.

    Returns `(key, type_byte, mid)` where:
      key       = upper 32 bits (the namespace key — ItemKey / CharacterKey / …)
      type_byte = lowest 8 bits (0x70 == item name, 0x30 == character / faction, …)
      mid       = middle 24 bits (not predictable; kept for completeness)

    Returns `(None, None, None)` when `string_key` isn't a pure decimal u64.
    """
    # int() also takes signs, spaces, underscores and the digits of other scripts.
    # The length check keeps it off numbers too long for it to convert.
    if not (string_key.isascii() and string_key.isdecimal()
            and len(string_key) <= len(str(U64_MAX))):
        return None, None, None
    n = int(string_key)
    if n > U64_MAX:
        return None, None, None
    key = (n >> 32) & 0xFFFF_FFFF
    mid = (n >> 8) & 0xFF_FFFF
    type_byte = n & 0xFF
    return key, type_byte, mid


def dump_iteminfo(crimson_rs: Any, game_dir: Path, out_path: Path, force: bool) -> int:
    if out_path.exists() and not force:
        print(
            f"refusing to overwrite {out_path} — pass --force to replace.",
            file=sys.stderr,
        )
        return -1

    # 2.01 renamed the directory and every extension; resolve, don't assume.
    layout = resolve_bin_layout(game_dir)
    raw = crimson_rs.extract_file(
        str(game_dir), GAMEDATA_GROUP, layout.dir, layout.body(ITEMINFO_TABLE)
    )
    # Since 2.06 each row's string_key lives in the header; a body parsed
    # without it comes back with every string_key empty.
    header = crimson_rs.extract_file(
        str(game_dir), GAMEDATA_GROUP, layout.dir, layout.header(ITEMINFO_TABLE)
    )
    items = crimson_rs.parse_iteminfo_from_bytes(raw, header)
    if not items:
        print(
            "iteminfo parsed with no rows; refusing to write an empty catalog.",
            file=sys.stderr,
        )
        return -1
    if not any(item.get("string_key") for item in items):
        print(
            f"iteminfo parsed {len(items):,} rows but none has a string_key; "
            "refusing to write a catalog that resolves no names.",
            file=sys.stderr,
        )
        return -1
    out_path.parent.mkdir(parents=True, exist_ok=True)
    written = 0
    with out_path.open("w", encoding="utf-8") as f:
        for item in items:
            row = coerce_json_safe(item)
            f.write(json.dumps(row, ensure_ascii=False, separators=(",", ":")))
            f.write("\n")
            written += 1
    return written


def dump_paloc(
    crimson_rs: Any,
    game_dir: Path,
    lang: str,
    out_path: Path,
    force: bool,
) -> int:
    group = LANG_TO_GROUP.get(lang)
    if group is None:
        print(
            f"unknown language code {lang!r}; known: {', '.join(sorted(LANG_TO_GROUP))}",
            file=sys.stderr,
        )
        return -1
    if out_path.exists() and not force:
        print(
            f"refusing to overwrite {out_path} — pass --force to replace.",
            file=sys.stderr,
        )
        return -1

    # One blob through 2.00; 2.01 split each language into one file per
    # namespace. The container is a flat entry list and the namespace is
    # already encoded in every key, so concatenating the parts in load
    # order reproduces the pre-2.01 whole.
    located = paloc_files(game_dir, group, lang)
    if located is None:
        print(
            f"no {lang!r} paloc in group {group} under {game_dir}",
            file=sys.stderr,
        )
        return -1
    vfs_dir, file_names = located
    entries: list[dict[str, Any]] = []
    for file_name in file_names:
        raw = crimson_rs.extract_file(str(game_dir), group, vfs_dir, file_name)
        entries.extend(crimson_rs.parse_paloc_bytes(raw))
    out_path.parent.mkdir(parents=True, exist_ok=True)
    written = 0
    with out_path.open("w", encoding="utf-8") as f:
        for entry in entries:
            string_key = entry.get("string_key", "")
            key, type_byte, mid = split_paloc_string_key(string_key)
            row = {
                "lang": lang,
                "unk_id": entry.get("unk_id"),
                "string_key": string_key,
                "key": key,
                "type_byte": type_byte,
                "mid": mid,
                "value": entry.get("string_value", ""),
            }
            f.write(json.dumps(row, ensure_ascii=False, separators=(",", ":")))
            f.write("\n")
            written += 1
    return written


def run_dump(out_path: Path, unit: str, dump: Callable[[], int]) -> bool:
    """Run one catalog's dump and report it; False when it wrote nothing.

    `dump` prints its own reason when it returns a negative count.
    """
    try:
        written = dump()
    except LookupError as e:
        print(e, file=sys.stderr)
        return False
    if written < 0:
        return False
    print(f"wrote {out_path}: {written:,} {unit}", file=sys.stderr)
    return True


def main() -> int:
    parser = build_parser()
    require_args(parser)
    args = parser.parse_args()

    crimson_rs = load_crimson_rs()

    game_dir = resolve_game_dir(args.game_dir)
    if game_dir is None:
        if args.game_dir is None:
            print(
                "no --game-dir given and discover_installs() found nothing. "
                "Pass --game-dir <CrimsonDesert install root>.",
                file=sys.stderr,
            )
        else:
            print(f"not a directory: {args.game_dir}", file=sys.stderr)
        return 1
    print(f"game-dir: {game_dir}", file=sys.stderr)

    catalogs = args.catalog or list(CATALOG_CHOICES)
    languages = args.language or ["eng"]

    args.out.mkdir(parents=True, exist_ok=True)

    ok = True
    if "iteminfo" in catalogs:
        out_path = args.out / "iteminfo.jsonl"
        ok &= run_dump(
            out_path, "items",
            partial(dump_iteminfo, crimson_rs, game_dir, out_path, args.force),
        )

    if "paloc" in catalogs:
        for lang in languages:
            paloc_path = args.out / f"paloc_{lang}.jsonl"
            ok &= run_dump(
                paloc_path, f"entries (lang={lang})",
                partial(dump_paloc, crimson_rs, game_dir, lang, paloc_path, args.force),
            )

    return 0 if ok else 1


if __name__ == "__main__":
    raise SystemExit(main())
