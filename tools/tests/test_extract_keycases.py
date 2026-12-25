"""Case aggregation, filtering and the command line of extract_keycases.py."""

from __future__ import annotations

import contextlib
import io
import json
from pathlib import Path
from types import ModuleType
from typing import Any

import pytest
from conftest import load_tool
from save_blocks import (
    absent,
    block,
    dynamic_array,
    fake_save_decoder,
    locator,
    object_list,
    run_main,
    scalar,
)

NO_LIMIT = 100


@pytest.fixture(scope="module")
def keycases() -> ModuleType:
    return load_tool("analyze/extract_keycases.py")


def _bucket(occurrences: int = 1) -> dict[str, Any]:
    return {
        "total_occurrences": occurrences,
        "examples": [{"path": f"_list[{i}]._key"} for i in range(occurrences)],
    }


def _emit(
    tool: ModuleType, cases: dict, items: dict | None = None, paloc: dict | None = None,
    *, limit: int = NO_LIMIT, unresolved_only: bool = False,
) -> tuple[list[dict], tuple[int, int]]:
    sink = io.StringIO()
    counts = tool.emit_cases(cases, items or {}, paloc or {}, limit, unresolved_only, sink)
    return [json.loads(line) for line in sink.getvalue().splitlines()], counts


# ── Emission ─────────────────────────────────────────────────────────────────


def test_unresolved_only_drops_an_item_the_catalog_names(keycases: ModuleType) -> None:
    cases = {("ItemKey", 1): _bucket(), ("ItemKey", 2): _bucket()}
    rows, counts = _emit(keycases, cases, {1: "Sword"}, unresolved_only=True)
    assert [r["value"] for r in rows] == [2]
    assert counts == (1, 1)

    rows, counts = _emit(keycases, cases, {1: "Sword"})
    assert [r["resolves"]["iteminfo_id"] for r in rows] == ["Sword", None]
    assert counts == (2, 0)


@pytest.mark.parametrize("type_byte", [0x70, 0x30, 0x00, 0x93, 0xC1])
def test_a_hit_at_any_known_paloc_byte_counts_as_resolved(
    keycases: ModuleType, type_byte: int
) -> None:
    cases = {("KnowledgeKey", 5): _bucket()}
    rows, counts = _emit(keycases, cases, paloc={(type_byte, 5): "Name"}, unresolved_only=True)
    assert (rows, counts) == ([], (0, 1))


def test_example_cap_keeps_the_total_count(keycases: ModuleType) -> None:
    rows, _ = _emit(keycases, {("ItemKey", 1): _bucket(5)}, limit=3)
    assert [e["path"] for e in rows[0]["examples"]] == [
        "_list[0]._key", "_list[1]._key", "_list[2]._key"]
    assert rows[0]["total_occurrences"] == _bucket(5)["total_occurrences"]


def test_rows_are_ordered_by_type_then_numeric_value(keycases: ModuleType) -> None:
    cases = {("QuestKey", 1): _bucket(), ("ItemKey", 10): _bucket(), ("ItemKey", 2): _bucket()}
    rows, _ = _emit(keycases, cases)
    assert [(r["type"], r["value"]) for r in rows] == [
        ("ItemKey", 2), ("ItemKey", 10), ("QuestKey", 1)]


# ── Aggregation ──────────────────────────────────────────────────────────────


def test_case_carries_the_other_scalars_of_its_block(keycases: ModuleType) -> None:
    element = block(
        "MissionStateData",
        scalar("_key", "MissionKey", 7),
        scalar("_state", "QuestStateType", 5, "u8"),
    )
    cases = keycases.aggregate_cases(
        [block("Other"), block("QuestSaveData", object_list("_list", element))], None, NO_LIMIT)
    assert cases == {("MissionKey", 7): {"total_occurrences": 1, "examples": [{
        "path": "_list[0]._key",
        "block_class": "MissionStateData",
        "top_class": "QuestSaveData",
        "top_block_idx": 1,
        "siblings": {"_state": 5},
        "sibling_types": {"_state": "QuestStateType"},
    }]}}


def test_two_keys_in_one_block_are_each_others_sibling(keycases: ModuleType) -> None:
    cases = keycases.aggregate_cases(
        [block("Top", scalar("_a", "QuestKey", 1), scalar("_b", "MissionKey", 2))],
        None, NO_LIMIT)
    assert {k: v["examples"][0]["siblings"] for k, v in cases.items()} == {
        ("QuestKey", 1): {"_b": 2}, ("MissionKey", 2): {"_a": 1}}


def test_repeated_values_share_one_case(keycases: ModuleType) -> None:
    elements = [block("Entry", scalar("_key", "ItemKey", 7)) for _ in range(2)]
    child = block("Entry", scalar("_key", "ItemKey", 7))
    cases = keycases.aggregate_cases(
        [block("Top", object_list("_list", *elements), locator("_one", child))], None, NO_LIMIT)
    paths = [e["path"] for e in cases[("ItemKey", 7)]["examples"]]
    assert paths == ["_list[0]._key", "_list[1]._key", "_one._key"]
    assert cases[("ItemKey", 7)]["total_occurrences"] == len(paths)


def test_siblings_stub_compounds_and_omit_unhelpful_fields(keycases: ModuleType) -> None:
    owner = block(
        "Top",
        scalar("_key", "ItemKey", 7),
        object_list("_list", block("E"), block("E"), block("E")),
        dynamic_array("_ids", "uint32", 2, b"\x01\x02"),
        locator("_child", block("ChildClass")),
        scalar("_flag", "bool", True, "bool"),
        absent("_gone"),
        scalar("_ratio", "float", 1.5, "f32"),
        scalar("_blob", "Blob", b"\x01", "bytes"),
    )
    siblings, types = keycases.collect_block_siblings(owner, 0, NO_LIMIT)
    assert siblings == {
        "_list": "<object_list, 3 elements>",
        "_ids": "<dynamic_array, 2 elements>",
        "_child": "<locator -> ChildClass>",
        "_flag": 1,
    }
    assert types.keys() == siblings.keys()


def test_sibling_cap_reports_how_many_were_left_out(keycases: ModuleType) -> None:
    owner = block("Top", scalar("_key", "ItemKey", 7), *(
        scalar(name, "uint32", 1) for name in ("_a", "_b", "_c")))
    siblings, types = keycases.collect_block_siblings(owner, 0, 1)
    assert siblings == {"_a": 1, "__truncated__": 2}
    assert types == {"_a": "uint32"}


def test_only_requested_key_types_are_collected(keycases: ModuleType) -> None:
    blocks = [block(
        "Top",
        scalar("_a", "QuestKey", 1),
        scalar("_b", "MissionKey", 2),
        scalar("_c", "KeyState", 3),
    )]
    assert keycases.aggregate_cases(blocks, None, NO_LIMIT).keys() == {
        ("QuestKey", 1), ("MissionKey", 2)}
    assert keycases.aggregate_cases(blocks, {"QuestKey"}, NO_LIMIT).keys() == {("QuestKey", 1)}


# ── Command line ─────────────────────────────────────────────────────────────


def _worklist(
    tool: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> list[int]:
    """The values `--unresolved-only` writes for a save holding item keys 1, 2 and 3."""
    save = tmp_path / "save.save"
    save.write_bytes(b"save")
    out = tmp_path / "out" / "cases.jsonl"
    decoder = fake_save_decoder(
        block("Top", *(scalar(f"_{n}", "ItemKey", n) for n in (1, 2, 3))))
    # A refusal may be a return code or an exit; either way nothing is written.
    with contextlib.suppress(SystemExit):
        run_main(monkeypatch, tool, decoder, "--save", save, "--catalogs", tmp_path,
                 "--unresolved-only", "--out", out)
    if not out.exists():
        return []
    return [json.loads(line)["value"] for line in out.read_text(encoding="utf-8").splitlines()]


def test_worklist_joins_both_catalog_files(
    keycases: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    (tmp_path / "iteminfo.jsonl").write_text('{"key":2,"string_key":"Bow"}', encoding="utf-8")
    (tmp_path / "paloc_eng.jsonl").write_text(
        '{"key":1,"type_byte":112,"value":"Sword"}', encoding="utf-8")
    assert _worklist(keycases, monkeypatch, tmp_path) == [3]


@pytest.mark.parametrize("missing", ["iteminfo.jsonl", "paloc_eng.jsonl"])
def test_worklist_is_refused_without_one_of_the_catalogs(
    keycases: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path,
    capsys: pytest.CaptureFixture[str], missing: str,
) -> None:
    for name in {"iteminfo.jsonl", "paloc_eng.jsonl"} - {missing}:
        (tmp_path / name).write_text("", encoding="utf-8")
    assert _worklist(keycases, monkeypatch, tmp_path) == []
    assert missing in capsys.readouterr().err
    assert not (tmp_path / "out").exists()
