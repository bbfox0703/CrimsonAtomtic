"""Pure helpers inside the analyze/ scripts."""

from __future__ import annotations

import json
from pathlib import Path
from types import ModuleType

import pytest
from conftest import load_tool


@pytest.fixture(scope="module")
def catalogs() -> ModuleType:
    return load_tool("analyze/dump_catalogs.py")


@pytest.fixture(scope="module")
def keycases() -> ModuleType:
    return load_tool("analyze/extract_keycases.py")


@pytest.fixture(scope="module")
def challenges() -> ModuleType:
    return load_tool("analyze/dump_challenges.py")


@pytest.fixture(scope="module")
def save_fields() -> ModuleType:
    return load_tool("analyze/dump_save_fields.py")


def test_split_paloc_string_key(catalogs: ModuleType) -> None:
    n = (0x0001_E240 << 32) | (0xABCDEF << 8) | 0x70
    assert catalogs.split_paloc_string_key(str(n)) == (0x0001_E240, 0x70, 0xABCDEF)
    assert catalogs.split_paloc_string_key("not-a-number") == (None, None, None)
    assert catalogs.split_paloc_string_key(str(1 << 64)) == (None, None, None)
    assert catalogs.split_paloc_string_key("-1") == (None, None, None)


def test_coerce_json_safe_hexes_bytes(catalogs: ModuleType) -> None:
    assert catalogs.coerce_json_safe({"a": [b"\x01\xff", (1, b"")]}) == {
        "a": ["01ff", [1, ""]]
    }


def test_load_iteminfo_treats_empty_string_key_as_unresolved(
    keycases: ModuleType, tmp_path: Path
) -> None:
    path = tmp_path / "iteminfo.jsonl"
    rows = [
        {"key": 1, "string_key": "Sword"},
        {"key": 2, "string_key": ""},
        {"key": 3},
    ]
    path.write_text("\n".join(json.dumps(r) for r in rows), encoding="utf-8")
    items = keycases.load_iteminfo(path)
    assert items == {1: "Sword"}

    unresolved = keycases.build_resolves(2, items, {})
    assert unresolved["iteminfo_id"] is None
    assert keycases._is_fully_unresolved(unresolved)
    assert not keycases._is_fully_unresolved(keycases.build_resolves(1, items, {}))


def test_split_internal_name(challenges: ModuleType) -> None:
    assert challenges.split_internal_name(
        "Challenge_SealedArtifact_Mastery_OneHandSword_I"
    ) == (["SealedArtifact", "Mastery", "OneHandSword"], "I")
    assert challenges.split_internal_name("Mission_MiniGame_Duel_Unarmed_0") == (
        ["MiniGame", "Duel", "Unarmed"], "0")
    assert challenges.split_internal_name("Challenge_Abyss") == (["Abyss"], None)


def test_clean_title_strips_static_info_references(challenges: ModuleType) -> None:
    raw = "{StaticInfo:Knowledge:Knowledge_Node_Abyssone_0001#Ethereal Pathway}"
    assert challenges.clean_title(raw) == "Ethereal Pathway"
    assert challenges.clean_title("Plain") == "Plain"
    assert challenges.clean_title(None) is None


def test_parse_ign_challenges_text(challenges: ModuleType, tmp_path: Path) -> None:
    text = (
        "Combat List and Rewards\n"
        "Swordplay\n"
        "Challenge\tGoal\tReward\tCompleted\n"
        "Sword of Trials I\tWin a duel\t100 Silver\t\n"
        "\n"
        "Sword of Trials I\n"
        "Bow Aimed At Fate\tHit\n"
        "three targets\tA bow\t\n"
        "\n"
        "Bow Aimed at Fate\n"
    )
    path = tmp_path / "ign.txt"
    path.write_text(text, encoding="utf-8")
    rows = challenges.parse_ign_challenges_text(path)
    assert [(r["category"], r["subcategory"], r["name"]) for r in rows] == [
        ("Combat", "Swordplay", "Sword of Trials I"),
        ("Combat", "Swordplay", "Bow Aimed At Fate"),
    ]
    assert rows[0]["name_key"] == "sword of trials 1"
    assert rows[1]["goal"] == "Hit\nthree targets"
    assert rows[1]["reward"] == "A bow"


@pytest.mark.parametrize(
    ("raw", "expected"),
    [
        (b"\x01\x02", (None, None, "0102", None)),
        (True, (1, None, None, None)),
        (False, (0, None, None, None)),
        (7, (7, None, None, None)),
        (1.5, (None, 1.5, None, None)),
        (float("-inf"), (None, None, None, None)),
        ([1.0, float("nan")], (None, None, None, [1.0, None])),
        ([1, 2**32 - 1], (None, None, None, [1, 2**32 - 1])),
        (None, (None, None, None, None)),
    ],
)
def test_split_typed_value(save_fields: ModuleType, raw: object, expected: tuple) -> None:
    assert save_fields._split_typed_value(raw) == expected


def test_split_typed_value_refuses_a_kind_without_a_column(save_fields: ModuleType) -> None:
    with pytest.raises(TypeError, match="str"):
        save_fields._split_typed_value("odd")


def test_dump_challenges_joins_titles_by_paloc_key(
    challenges: ModuleType, tmp_path: Path
) -> None:
    out = tmp_path / "challenges.jsonl"
    args = challenges.build_parser().parse_args(["--out", str(out)])
    missions = [
        {"key": 7, "name": "Challenge_Abyss_I", "paloc_key": 42},
        {"key": 8, "name": "Challenge_Untitled", "paloc_key": 43},
        {"key": 9, "name": "Quest_Other", "paloc_key": 44},
        {"key": 7, "name": "Challenge_Repeated_Key", "paloc_key": 42},
    ]
    assert challenges._dump(args, missions, {"42": "{StaticInfo:X#Into the Abyss}"}) == 0

    rows = [json.loads(line) for line in out.read_text(encoding="utf-8").splitlines()]
    assert [(r["key"], r["title"], r["tier"]) for r in rows] == [
        (7, "Into the Abyss", "I"),
        (8, None, None),
    ]


def test_dump_challenges_refuses_an_empty_table(
    challenges: ModuleType, tmp_path: Path
) -> None:
    out = tmp_path / "challenges.jsonl"
    args = challenges.build_parser().parse_args(["--out", str(out)])
    assert challenges._dump(args, [], {}) == 1
    assert not out.exists()
