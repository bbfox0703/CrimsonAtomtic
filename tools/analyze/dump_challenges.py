"""dump_challenges.py — enumerate every `Challenge_*` row from missioninfo, with save-side state.

Phase A.1 of the Browse Challenges feature: produce the authoritative
challenge catalog from the game's own data, plus (optionally) the
completion state for each one in a given save file.

Workflow:

1. Extract the missioninfo body + header and the English paloc file(s)
   from a live Crimson Desert install via PyO3 `crimson_rs.extract_file`.
   The row names live in the header, so the two are parsed together.
2. Parse them with `crimson_rs.parse_missioninfo_from_bytes`, which takes
   the 2.06 body + header pair and refuses an older table.
3. Keep rows whose `internal_name` starts with one of the prefixes.
4. Look each row's `paloc_key` (the mission-title key) up in the English
   paloc files for the title.
5. If `--save` is provided, parse the save and walk every
   `MissionStateData` block: for each challenge key found, record its
   `_state` value (and whether `_completedTime` is present — important
   for the "one-click complete" feature design, since promoting that
   absent field needs a length-changing edit).
6. Emit JSONL — one challenge per line — with category derived from
   the internal-name structure.

Row shape:
    {
      "key": 1002173,
      "internal_name": "Mission_MiniGame_Duel_Unarmed_0",
      "title": "Win once in an unarmed duel",
      "title_raw": null,                // the stored title, when "title" was unwrapped from it
      "category_path": ["MiniGame", "Duel", "Unarmed"],
      "tier": null,

      // With --save only. Null when the save does not hold the key.
      "save_state": 5,
      "save_has_completed_time": true,
      "save_completed_time": 123456,    // null when the save leaves it absent

      // With --ign-text only, on the rows whose title is on the IGN page.
      "ign_category": "...",
      "ign_subcategory": "...",
      "ign_goal": "...",
      "ign_reward": "..."
    }

NOTE: `internal_name` may NOT start with `Challenge_` exactly — IGN
groups some entries as "Challenges" that PA's data labels as
`Mission_MiniGame_*` (e.g. arm-wrestling, shooting contest, duels).
The user's screenshots confirmed both `Mission_MiniGame_*` and
`Challenge_*` rows appear in the editor's challenges list. Default
prefix filter is `Challenge_,Mission_MiniGame_` — override with
`--prefix` if needed.

Versions tested: 2.06.
"""

from __future__ import annotations

import argparse
import difflib
import json
import re
import sys
from collections import Counter
from collections.abc import Iterator
from pathlib import Path
from types import ModuleType
from typing import Any, TextIO

# ── IGN HTML parsing ─────────────────────────────────────────────────────────


_ROMAN_TO_INT = {
    "I": 1, "II": 2, "III": 3, "IV": 4, "V": 5,
    "VI": 6, "VII": 7, "VIII": 8, "IX": 9, "X": 10,
}


# How alike a line and the last row's name must be for the line to be that
# row's echo. Tolerates a missing trailing char ('s'/'e') but still rejects
# real subcategory headers like "Goyen's Advice - Two-Handed Weapon".
_ECHO_SIMILARITY = 0.85


def _normalise_title(s: str) -> str:
    """Title comparison key: lowercase + Roman→Arabic suffix + collapsed
    whitespace + apostrophe normalised. IGN ships titles like
    `"Sword of Trials 1"` (Arabic) while the bridge ships
    `"Sword of Trials I"` (Roman). Convert both to the same shape."""
    s = s.strip().lower()
    s = s.replace("’", "'")        # right-single-quote → ASCII apostrophe
    s = re.sub(r"\s+", " ", s)
    # Trailing Roman numeral → Arabic
    parts = s.rsplit(" ", 1)
    if len(parts) > 1:
        suffix = parts[1].upper()
        if suffix in _ROMAN_TO_INT:
            s = f"{parts[0]} {_ROMAN_TO_INT[suffix]}"
    return s


def parse_ign_challenges_text(text_path: Path) -> list[dict]:
    """Parse the user-pasted IGN text dump.

    Each logical row in the page table is 4 tab-separated cells
    (`name`, `goal`, `reward`, `completed`). When IGN displays multi-
    bullet `goal` or `reward` values, the cell wraps across multiple
    physical lines — the tab separator that follows that cell sits on
    a later physical line. After the row's `reward` cell, there's a
    BLANK line, then the `completed` cell's value (just the row's name
    again) on its own line, then the next row.

    Parsing strategy: build one logical row's text buffer line-by-line,
    flush on blank line, then expect the next non-blank line to be the
    completed-cell echo (skipped). Categories and subcategories are
    no-tab lines at the same level — distinguished by their literal
    suffix ('List and Rewards' = category).

    Returns rows shaped like:
        {category, subcategory, name, name_key, goal, reward}
    """
    rows: list[dict] = []
    category = ""
    subcategory = ""
    buf: str | None = None     # currently-collecting logical row text
    last_name: str | None = None  # last completed row's name (for echo skip)
    expecting_echo = False

    def flush() -> None:
        nonlocal buf, last_name, expecting_echo
        if buf is None:
            return
        i1 = buf.find("\t")
        if i1 == -1:
            # No tabs at all — not a data row, just discard.
            buf = None
            return
        name = buf[:i1].strip()
        rest = buf[i1 + 1 :]
        # IGN's text sometimes drops the goal/reward separator tab when
        # the source HTML uses a different layout for that row (observed
        # on "Under the Ashen Banner Pike" — only 1 tab in the row). For
        # those, surface everything as `goal` and leave `reward` empty.
        # The match-by-name still works for cross-referencing the bridge.
        i2 = rest.find("\t")
        if i2 == -1:
            goal = rest.strip()
            reward = ""
        else:
            goal = rest[:i2].strip()
            reward = rest[i2 + 1 :].split("\t")[0].strip()
        rows.append({
            "category": category,
            "subcategory": subcategory,
            "name": name,
            "name_key": _normalise_title(name),
            "goal": goal,
            "reward": reward,
        })
        last_name = name
        expecting_echo = True
        buf = None

    for raw_line in text_path.read_text(encoding="utf-8").splitlines():
        line = raw_line.rstrip()
        if not line.strip():
            # Blank line — flush any in-progress row, then expect echo next.
            flush()
            continue

        # If we just flushed a row, the next non-blank line should be the
        # completed-cell echo (just the row's name again). Skip and move
        # on; if it doesn't match the name, fall through and process
        # normally (defensive — shouldn't happen in well-formed input).
        if expecting_echo:
            # IGN's "Completed" column has minor typos and capitalisation
            # drift compared to the row name (e.g. row "Crystals in the
            # Veins" → echo "Crystal in the Veins"; row "Well-Informed
            # Greymane" → echo "Well-Informed Greyman"; row "Bow Aimed
            # At Fate" → echo "Bow Aimed at Fate"). Use a fuzzy ratio so
            # the typos don't get re-classified as subcategory headers.
            expecting_echo = False
            if last_name is not None:
                ratio = difflib.SequenceMatcher(
                    None, line.strip().casefold(), last_name.casefold()
                ).ratio()
                if ratio >= _ECHO_SIMILARITY:
                    continue

        # Currently collecting a multi-line row? Append + continue.
        if buf is not None:
            buf += "\n" + line
            continue

        # Top-level category heading.
        if line.endswith("List and Rewards"):
            category = line.replace(" List and Rewards", "").strip()
            subcategory = ""
            continue

        # Column-header row.
        if "\t" in line and line.split("\t", 1)[0].strip().lower() == "challenge":
            continue

        # Data row start.
        if "\t" in line:
            buf = line
            continue

        # No tabs and not a category line — subcategory header.
        subcategory = line.strip()

    # Flush trailing row, if any (no trailing blank line in pasted text).
    flush()
    return rows

# PALOC stores some titles as template references of the form
#   {StaticInfo:Knowledge:Knowledge_Node_Abyssone_0001#Ethereal Pathway}
# The "real" display string is the bit after `#` — the game's UI layer
# expands the {StaticInfo:…} reference, but our editor doesn't have a
# template expander yet (separate upstream feature). Strip the wrapper
# locally so the catalog reads cleanly. ~4% of challenges have this
# shape in 1.06.
_TEMPLATE_TITLE_RE = re.compile(r"^\{[^}#]*#([^}]+)\}$")


def clean_title(title: str | None) -> str | None:
    if not title:
        return title
    m = _TEMPLATE_TITLE_RE.match(title)
    return m.group(1) if m else title


# Make tools/ importable when run as a plain script.
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from common.cli import die, load_crimson_rs, require_args  # noqa: E402
from common.gamedata_layout import (  # noqa: E402
    GAMEDATA_GROUP,
    paloc_files,
    resolve_bin_layout,
)
from common.paths import discover_installs  # noqa: E402

MISSIONINFO_TABLE = "missioninfo"
PALOC_GROUP = "0020"

DEFAULT_PREFIXES = "Challenge_,Mission_MiniGame_"


# ── Category derivation ──────────────────────────────────────────────────────


def split_internal_name(name: str) -> tuple[list[str], str | None]:
    """Derive `(category_path, tier)` from an internal name.

    Example: `Challenge_SealedArtifact_Mastery_OneHandSword_I`
        → category_path = ["SealedArtifact", "Mastery", "OneHandSword"]
          tier          = "I"

    The leading `Challenge` / `Mission` segment is dropped (that's the
    prefix filter). Trailing single roman numerals are stripped off as
    the tier; everything in between is the category breadcrumb.
    """
    parts = name.split("_")
    if not parts:
        return [], None
    # Drop the leading "Challenge" / "Mission" sentinel.
    parts = parts[1:]
    # Trailing tier: "I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X"
    # — plus pure-digit suffixes like "_0" / "_1" that some Mission rows use.
    tier: str | None = None
    if parts:
        last = parts[-1]
        is_roman = last and all(c in "IVX" for c in last) and last
        is_digit = last.isdigit()
        if is_roman or is_digit:
            tier = last
            parts = parts[:-1]
    return parts, tier


# ── Save walking ─────────────────────────────────────────────────────────────


def _mission_elements(blocks: list[dict]) -> Iterator[dict]:
    """Every `MissionStateData` element in the save's quest blocks."""
    for block in blocks:
        if block.get("class_name") != "QuestSaveData":
            continue
        for f in block.get("fields", []):
            if f.get("name") == "_missionStateList" and f.get("kind") == "object_list":
                yield from (e for e in f.get("elements") or [] if isinstance(e, dict))


def walk_save_mission_states(crimson_rs: ModuleType, save_path: Path) -> dict[int, dict]:
    """For each MissionStateData block in the save, record:
        { mission_key: { state, has_completed_time, completed_time, ui_state } }

    Walks via PyO3 `crimson_rs.decode_save_body_blocks` because the
    save's MissionStateData lives inside QuestSaveData's
    _missionStateList object_list.
    """
    parsed = crimson_rs.parse_save_from_file(str(save_path))
    decoded = crimson_rs.decode_save_body_blocks(parsed["body"])

    out: dict[int, dict] = {}
    for elem in _mission_elements(decoded["blocks"]):
        present = {
            f.get("name"): f.get("value") for f in elem.get("fields", []) if f.get("present")
        }
        key = present.get("_key")
        if isinstance(key, int):
            out[key] = {
                "state": present.get("_state"),
                "has_completed_time": "_completedTime" in present,
                "completed_time": present.get("_completedTime"),
                "ui_state": present.get("_uiState"),
            }
    return out


# ── Main ─────────────────────────────────────────────────────────────────────


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        prog="dump_challenges.py",
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    p.add_argument("--game-dir", type=Path, default=None,
                   help="path to a Crimson Desert install. Default: auto-discover.")
    p.add_argument("--save", type=Path, default=None,
                   help="path to a .save file. When provided, each row gets save_state + "
                        "save_has_completed_time columns.")
    p.add_argument("--out", type=Path, default=None,
                   help="output JSONL path. Default: stdout.")
    p.add_argument("--prefix", type=str, default=DEFAULT_PREFIXES,
                   help=f"comma-separated internal_name prefixes to include. "
                        f"Default: {DEFAULT_PREFIXES}.")
    p.add_argument("--ign-text", type=Path, default=None,
                   help="path to a plain-text dump of the IGN "
                        "\"Challenges List and Rewards\" page (paste the "
                        "table region from the page into a .txt file). "
                        "Enriches each row with IGN category / subcategory / "
                        "goal / reward when the challenge title matches.")
    p.add_argument("--summary", action="store_true",
                   help="print a category breakdown + save-state histogram to stderr "
                        "after dumping.")
    return p


def load_tables(
    crimson_rs: ModuleType, game_dir: Path
) -> tuple[list[dict[str, Any]], dict[str, str]]:
    """The install's missions, and its English titles by PALOC string key."""
    print("extracting missioninfo + paloc(eng)…", file=sys.stderr)
    # 2.01 renamed the gamedata directory and every extension, and split
    # each language's paloc blob into one file per namespace — resolve both
    # rather than assuming either layout.
    try:
        layout = resolve_bin_layout(game_dir)
        located = paloc_files(game_dir, PALOC_GROUP, "eng")
    except LookupError as e:
        die(e)
    missioninfo = crimson_rs.extract_file(
        str(game_dir), GAMEDATA_GROUP, layout.dir, layout.body(MISSIONINFO_TABLE))
    missioninfo_header = crimson_rs.extract_file(
        str(game_dir), GAMEDATA_GROUP, layout.dir, layout.header(MISSIONINFO_TABLE))
    if located is None:
        die(f"no English paloc in group {PALOC_GROUP}")
    paloc_dir, paloc_names = located

    try:
        missions = crimson_rs.parse_missioninfo_from_bytes(
            missioninfo, missioninfo_header)
    except ValueError as e:
        die(f"missioninfo parse failed: {e}")

    # A split language is one file per namespace. Namespaces do not overlap,
    # so the order the files are merged in does not matter.
    titles: dict[str, str] = {}
    for paloc_name in paloc_names:
        blob = crimson_rs.extract_file(str(game_dir), PALOC_GROUP, paloc_dir, paloc_name)
        try:
            entries = crimson_rs.parse_paloc_bytes(blob)
        except ValueError as e:
            die(f"paloc parse failed for {paloc_name}: {e}")
        for entry in entries:
            titles.setdefault(entry["string_key"], entry["string_value"])
    return missions, titles


def main() -> int:
    parser = build_parser()
    require_args(parser)
    args = parser.parse_args()

    # Titles carry CJK and U+FFFD, which a cp950 console cannot encode.
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")

    crimson_rs = load_crimson_rs()

    if args.save is not None and not args.save.is_file():
        die(f"--save not a file: {args.save}")
    if args.ign_text is not None and not args.ign_text.is_file():
        die(f"--ign-text not a file: {args.ign_text}")

    game_dir = args.game_dir
    if game_dir is None:
        installs = discover_installs()
        game_dir = installs[0] if installs else None
    if game_dir is None or not Path(game_dir).is_dir():
        die(f"no game install found at {game_dir}")
    print(f"game-dir: {game_dir}", file=sys.stderr)

    missions, titles = load_tables(crimson_rs, game_dir)

    save_states: dict[int, dict] | None = None
    if args.save is not None:
        print(f"walking save: {args.save}", file=sys.stderr)
        save_states = walk_save_mission_states(crimson_rs, args.save)
        print(f"  {len(save_states):,} MissionStateData entries found in save",
              file=sys.stderr)
    return _dump(args, missions, titles, save_states)


def _read_ign(text_path: Path) -> list[dict]:
    print(f"parsing IGN text: {text_path}", file=sys.stderr)
    rows = parse_ign_challenges_text(text_path)
    print(f"  parsed {len(rows):,} IGN rows "
          f"({len({r['name_key'] for r in rows}):,} unique normalised titles)",
          file=sys.stderr)
    return rows


def _build_row(
    mission: dict[str, Any],
    titles: dict[str, str],
    save_states: dict[int, dict] | None,
    ign_by_key: dict[str, dict],
) -> dict[str, Any]:
    key, name = mission["key"], mission["name"]
    title_raw = titles.get(str(mission["paloc_key"])) or None
    title = clean_title(title_raw)
    category_path, tier = split_internal_name(name)

    row: dict[str, Any] = {
        "key": key,
        "internal_name": name,
        "title": title,
        "title_raw": title_raw if title_raw != title else None,
        "category_path": category_path,
        "tier": tier,
    }
    if save_states is not None:
        s = save_states.get(key, {})
        row["save_state"] = s.get("state")
        row["save_has_completed_time"] = s.get("has_completed_time")
        row["save_completed_time"] = s.get("completed_time")
    ign = ign_by_key.get(_normalise_title(title)) if title else None
    if ign is not None:
        row["ign_category"] = ign["category"]
        row["ign_subcategory"] = ign["subcategory"]
        row["ign_goal"] = ign["goal"]
        row["ign_reward"] = ign["reward"]
    return row


def _write_rows(rows: list[dict], sink: TextIO) -> None:
    for r in rows:
        sink.write(json.dumps(r, ensure_ascii=False, separators=(",", ":")))
        sink.write("\n")


def _dump(
    args: argparse.Namespace,
    missions: list[dict[str, Any]],
    titles: dict[str, str],
    save_states: dict[int, dict] | None = None,
) -> int:
    """Join the parsed tables with the optional save / IGN inputs and emit."""
    ign_rows = None if args.ign_text is None else _read_ign(args.ign_text)
    ign_by_key = {r["name_key"]: r for r in ign_rows or []}

    # Enumerate every challenge / mini-game mission
    prefixes = tuple(p.strip() for p in args.prefix.split(",") if p.strip())
    print(f"enumerating missioninfo entries with prefixes: {prefixes}", file=sys.stderr)

    print(f"  total missioninfo rows: {len(missions):,}", file=sys.stderr)
    if not missions:
        print("missioninfo loaded with no rows; refusing to write an empty catalog",
              file=sys.stderr)
        return 1

    selected = [m for m in missions if m["name"].startswith(prefixes)]
    # The first row of a key wins.
    by_key: dict[int, dict[str, Any]] = {}
    for mission in selected:
        by_key.setdefault(mission["key"], mission)
    rows = [_build_row(m, titles, save_states, ign_by_key) for m in by_key.values()]

    print(f"  matched: {len(rows):,} challenge rows", file=sys.stderr)
    print(f"  skipped non-matching prefix: {len(missions) - len(selected):,}", file=sys.stderr)

    # Stable order: category_path lexicographic, then tier, then key.
    rows.sort(key=lambda r: (tuple(r["category_path"]), r["tier"] or "", r["key"]))
    if args.out is None:
        _write_rows(rows, sys.stdout)
    else:
        args.out.parent.mkdir(parents=True, exist_ok=True)
        with args.out.open("w", encoding="utf-8") as sink:
            _write_rows(rows, sink)
        print(f"wrote {args.out}", file=sys.stderr)

    if args.summary:
        _print_categories(rows)
        if ign_rows is not None:
            _print_ign_coverage(rows, ign_rows)
        if save_states is not None:
            _print_state_histogram(rows)
    return 0


def _print_categories(rows: list[dict]) -> None:
    print("\n=== Category breakdown ===", file=sys.stderr)
    cats = Counter(tuple(r["category_path"][:2]) for r in rows)
    for cat, count in cats.most_common():
        print(f"  {count:>4}  {' / '.join(cat) if cat else '<root>'}",
              file=sys.stderr)


def _print_ign_coverage(rows: list[dict], ign_rows: list[dict]) -> None:
    print("\n=== IGN enrichment coverage ===", file=sys.stderr)
    matched = sum(1 for r in rows if "ign_category" in r)
    bridge_titles = {_normalise_title(r["title"]) for r in rows if r.get("title")}
    ign_only = [r for r in ign_rows if r["name_key"] not in bridge_titles]
    print(f"  bridge ↔ IGN matched : {matched:,} of {len(ign_rows):,} IGN rows "
          f"({100.0 * matched / len(ign_rows) if ign_rows else 0:.1f}%)",
          file=sys.stderr)
    print(f"  IGN-only (no bridge match): {len(ign_only):,}", file=sys.stderr)
    if ign_only:
        print("  sample IGN-only entries (no bridge MissionKey — Combat/Life "
              "category in IGN may use a different namespace, OR victim of "
              "issue #1 mojibake):", file=sys.stderr)
        for r in ign_only[:10]:
            print(f"    [{r['category']} / {r['subcategory']}] \"{r['name']}\"",
                  file=sys.stderr)


def _print_state_histogram(rows: list[dict]) -> None:
    print("\n=== Save-state histogram (challenges only) ===", file=sys.stderr)
    states = Counter(r["save_state"] for r in rows if r["save_state"] is not None)
    for state, count in sorted(states.items()):
        print(f"  _state={state}: {count:,}", file=sys.stderr)
    print(f"  not in save:  {len(rows) - states.total():,}", file=sys.stderr)
    completed = sum(1 for r in rows if r["save_has_completed_time"] is True)
    print(f"  _completedTime present: {completed:,}", file=sys.stderr)


if __name__ == "__main__":
    raise SystemExit(main())
