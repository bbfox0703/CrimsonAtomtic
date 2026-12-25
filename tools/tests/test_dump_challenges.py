"""The save-state and IGN joins of dump_challenges.py."""

from __future__ import annotations

import json
from pathlib import Path
from types import ModuleType
from typing import Any

import pytest
from conftest import load_tool
from save_blocks import absent, block, fake_save_decoder, object_list, scalar

IGN_HEADER = "Combat List and Rewards\nSwordplay\nChallenge\tGoal\tReward\tCompleted\n"


@pytest.fixture(scope="module")
def challenges() -> ModuleType:
    return load_tool("analyze/dump_challenges.py")


def _mission_state(key: int, *fields: dict[str, Any]) -> dict[str, Any]:
    return block("MissionStateData", scalar("_key", "MissionKey", key), *fields)


def _quest_block(*elements: dict[str, Any]) -> dict[str, Any]:
    return block("QuestSaveData", object_list("_missionStateList", *elements))


def _walk(tool: ModuleType, *blocks: dict[str, Any]) -> dict[int, dict]:
    return tool.walk_save_mission_states(fake_save_decoder(*blocks), Path("save.save"))


def _mission(key: int, name: str) -> dict[str, Any]:
    return {"key": key, "name": name, "paloc_key": key}


def _dump(
    tool: ModuleType, tmp_path: Path, missions: list[dict], titles: dict[str, str],
    save_states: dict[int, dict] | None = None, *options: str,
) -> list[dict]:
    out = tmp_path / "challenges.jsonl"
    args = tool.build_parser().parse_args(["--out", str(out), *options])
    assert tool._dump(args, missions, titles, save_states) == 0
    return [json.loads(line) for line in out.read_text(encoding="utf-8").splitlines()]


# ── Save walk ────────────────────────────────────────────────────────────────


def test_completed_time_is_recorded_by_presence(challenges: ModuleType) -> None:
    state = scalar("_state", "QuestStateType", 5, "u8")
    states = _walk(challenges, _quest_block(
        _mission_state(7, state, absent("_completedTime")),
        # Zero is a stored timestamp, not a missing one.
        _mission_state(8, state, scalar("_completedTime", "uint64", 0, "u64")),
    ))
    assert states == {
        7: {"state": 5, "has_completed_time": False, "completed_time": None, "ui_state": None},
        8: {"state": 5, "has_completed_time": True, "completed_time": 0, "ui_state": None},
    }


def test_only_the_quest_blocks_mission_list_is_read(challenges: ModuleType) -> None:
    states = _walk(
        challenges,
        block("OtherSaveData", object_list("_missionStateList", _mission_state(1))),
        block(
            "QuestSaveData",
            object_list("_questStateList", _mission_state(2)),
            object_list("_missionStateList", _mission_state(3)),
        ),
    )
    assert list(states) == [3]


def test_a_mission_without_a_key_is_skipped(challenges: ModuleType) -> None:
    keyless = block("MissionStateData", absent("_key", "MissionKey"))
    assert list(_walk(challenges, _quest_block(keyless, _mission_state(4)))) == [4]


# ── Row building ─────────────────────────────────────────────────────────────


def test_save_columns_are_null_for_a_challenge_the_save_lacks(
    challenges: ModuleType, tmp_path: Path
) -> None:
    states = _walk(challenges, _quest_block(_mission_state(
        7,
        scalar("_state", "QuestStateType", 5, "u8"),
        scalar("_completedTime", "uint64", 99, "u64"),
    )))
    rows = _dump(
        challenges, tmp_path,
        [_mission(7, "Challenge_A"), _mission(8, "Challenge_B")], {}, states)
    columns = ("save_state", "save_has_completed_time", "save_completed_time")
    assert [tuple(r[c] for c in columns) for r in rows] == [(5, True, 99), (None, None, None)]


def test_ign_text_joins_across_numeral_and_apostrophe_styles(
    challenges: ModuleType, tmp_path: Path
) -> None:
    ign = tmp_path / "ign.txt"
    ign.write_text(
        IGN_HEADER
        + "Sword of Trials 1\tWin a duel\t100 Silver\t\n\nSword of Trials 1\n"
        + "Goyen's Advice\tListen\tA bow\t\n\nGoyen's Advice\n",
        encoding="utf-8",
    )
    rows = _dump(
        challenges, tmp_path,
        [_mission(n, f"Challenge_{n}_X") for n in (1, 2, 3)],
        {"1": "Sword of Trials I", "2": "Goyen\u2019s Advice", "3": "Sword of Trials II"},
        None, "--ign-text", str(ign),
    )
    assert [(r.get("ign_category"), r.get("ign_subcategory"), r.get("ign_goal"),
             r.get("ign_reward")) for r in rows] == [
        ("Combat", "Swordplay", "Win a duel", "100 Silver"),
        ("Combat", "Swordplay", "Listen", "A bow"),
        (None, None, None, None),
    ]


def test_rows_are_ordered_by_category_then_tier_then_key(
    challenges: ModuleType, tmp_path: Path
) -> None:
    rows = _dump(challenges, tmp_path, [
        _mission(1, "Challenge_B_I"),
        _mission(2, "Challenge_A_II"),
        _mission(9, "Challenge_A_I"),
        _mission(4, "Challenge_A_I"),
    ], {})
    assert [r["key"] for r in rows] == [4, 9, 2, 1]


def test_summary_survives_an_ign_file_without_rows(
    challenges: ModuleType, tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    ign = tmp_path / "ign.txt"
    ign.write_text("", encoding="utf-8")
    _dump(challenges, tmp_path, [_mission(1, "Challenge_A")], {}, None,
          "--ign-text", str(ign), "--summary")
    assert "0 of 0 IGN rows" in capsys.readouterr().err
