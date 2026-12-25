"""Row emission and the command line of dump_save_fields.py."""

from __future__ import annotations

import io
import json
import re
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
    field,
    locator,
    object_list,
    run_main,
    scalar,
)


@pytest.fixture(scope="module")
def save_fields() -> ModuleType:
    return load_tool("analyze/dump_save_fields.py")


def _rows(tool: ModuleType, *blocks: dict[str, Any], arrays: bool = False) -> list[dict]:
    return list(tool.emit_rows(list(blocks), "slot0", arrays))


def _array_rows(tool: ModuleType, count: int, data: bytes) -> list[dict]:
    return _rows(tool, block("Top", dynamic_array("_ids", "ItemKey", count, data)), arrays=True)


def _touch_save(root: Path, slot: str) -> Path:
    path = root / slot / "save.save"
    path.parent.mkdir()
    path.write_bytes(b"save")
    return path


# ── Block walk ───────────────────────────────────────────────────────────────


def test_list_element_scalar_has_the_documented_row_shape(save_fields: ModuleType) -> None:
    element = block("MissionStateData", scalar("_key", "MissionKey", 7))
    rows = _rows(save_fields, block("QuestSaveData", object_list("_missionStateList", element)))
    assert rows == [{
        "save": "slot0",
        "top_block": 0,
        "top_class": "QuestSaveData",
        "class": "MissionStateData",
        "path": "_missionStateList[0]._key",
        "field": "_key",
        "type": "MissionKey",
        "prim": "u32",
        "kind": "fixed_prefix",
        "value": 7,
        "value_f": None,
        "value_hex": None,
    }]


def test_locator_child_scalars_carry_the_child_class(save_fields: ModuleType) -> None:
    child = block("StatusData", scalar("_level", "uint32", 3))
    rows = _rows(save_fields, block("Top", locator("_status", child), locator("_missing")))
    assert [(r["path"], r["class"], r["top_class"]) for r in rows] == [
        ("_status._level", "StatusData", "Top")]


def test_absent_and_inline_bytes_fields_emit_no_row(save_fields: ModuleType) -> None:
    rows = _rows(save_fields, block(
        "Top",
        absent("_gone"),
        field("_raw", "inline_bytes", "uint8", count=1, bytes=b"\x01"),
        scalar("_kept", "uint32", 1),
    ))
    assert [r["field"] for r in rows] == ["_kept"]


def test_rows_carry_their_top_level_block_index(save_fields: ModuleType) -> None:
    rows = _rows(
        save_fields,
        block("First", scalar("_a", "uint32", 1)),
        block("Second", scalar("_b", "uint32", 2)),
    )
    assert [(r["top_block"], r["top_class"]) for r in rows] == [(0, "First"), (1, "Second")]


# ── Dynamic arrays ───────────────────────────────────────────────────────────


def test_array_elements_are_opt_in(save_fields: ModuleType) -> None:
    array = block("Top", dynamic_array("_ids", "ItemKey", 1, b"\x01"))
    assert _rows(save_fields, array) == []
    assert _rows(save_fields, array, arrays=True) != []


def test_array_elements_are_unsigned_little_endian(save_fields: ModuleType) -> None:
    rows = _array_rows(save_fields, 2, b"\x01\x00\x00\x00\xfe\xff\xff\xff")
    assert [(r["path"], r["array_index"], r["value"]) for r in rows] == [
        ("_ids[0]", 0, 1), ("_ids[1]", 1, 0xFFFF_FFFE)]
    assert {(r["type"], r["prim"], r["kind"]) for r in rows} == {
        ("ItemKey", "u32", "dynamic_array_elem")}


@pytest.mark.parametrize("width", [1, 2, 4, 8])
def test_array_prim_follows_the_element_width(save_fields: ModuleType, width: int) -> None:
    # Only the last byte is set, so the value proves the whole width was read.
    rows = _array_rows(save_fields, 1, b"\x00" * (width - 1) + b"\x80")
    assert [(r["prim"], r["value"]) for r in rows] == [
        (f"u{8 * width}", 1 << (8 * width - 1))]


@pytest.mark.parametrize(
    ("count", "data"),
    [(2, b"\x01" * 6), (2, b"\x01" * 7), (0, b""), (0, b"\x01")],
    ids=["three-byte elements", "not divisible", "empty", "leftover bytes"],
)
def test_array_without_a_uniform_integer_width_emits_nothing(
    save_fields: ModuleType, count: int, data: bytes
) -> None:
    assert _array_rows(save_fields, count, data) == []


# ── Value columns ────────────────────────────────────────────────────────────


@pytest.mark.xfail(
    strict=True, raises=AssertionError,
    reason="Known defect: a vector scalar is written to value_hex as its Python repr",
)
@pytest.mark.parametrize(
    ("prim", "raw"), [("f32x3", [1.0, 2.0, 3.0]), ("u32x4", [1, 2, 3, 4])]
)
def test_value_hex_never_holds_text_that_is_not_hex(
    save_fields: ModuleType, prim: str, raw: list
) -> None:
    value_hex = save_fields._split_typed_value(prim, raw)[2]
    assert value_hex is None or re.fullmatch(r"([0-9a-f]{2})*", value_hex)


@pytest.mark.xfail(
    strict=True, raises=ValueError,
    reason="Known defect: a non-finite float is written as a bare NaN / Infinity token",
)
@pytest.mark.parametrize("raw", [float("nan"), float("inf")])
def test_non_finite_floats_still_give_valid_json_lines(
    save_fields: ModuleType, raw: float
) -> None:
    def refuse(token: str) -> None:
        raise ValueError(f"{token} is not JSON")

    sink = io.StringIO()
    crimson_rs = fake_save_decoder(block("Top", scalar("_x", "float", raw, "f32")))
    save_fields.process_save(crimson_rs, Path("save.save"), "slot0", False, sink)
    lines = sink.getvalue().splitlines()
    assert len(lines) == 1
    json.loads(lines[0], parse_constant=refuse)


# ── Command line ─────────────────────────────────────────────────────────────


def test_save_id_is_the_parent_folder_or_the_file_stem(save_fields: ModuleType) -> None:
    assert save_fields.derive_save_id(Path("x/slot0/save.save")) == "slot0"
    assert save_fields.derive_save_id(Path("save.save")) == "save"


def test_several_saves_share_one_stream(
    save_fields: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    out = tmp_path / "deep" / "all.jsonl"
    code = run_main(
        monkeypatch, save_fields, fake_save_decoder(block("Top", scalar("_a", "uint32", 1))),
        "--save", _touch_save(tmp_path, "slot0"), "--save", _touch_save(tmp_path, "slot1"),
        "--out", out,
    )
    assert code == 0
    rows = [json.loads(line) for line in out.read_text(encoding="utf-8").splitlines()]
    assert [r["save"] for r in rows] == ["slot0", "slot1"]


def test_save_id_overrides_the_folder_name(
    save_fields: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    out = tmp_path / "one.jsonl"
    assert run_main(
        monkeypatch, save_fields, fake_save_decoder(block("Top", scalar("_a", "uint32", 1))),
        "--save", _touch_save(tmp_path, "slot0"), "--save-id", "before", "--out", out,
    ) == 0
    assert json.loads(out.read_text(encoding="utf-8"))["save"] == "before"


def test_a_missing_save_leaves_the_existing_output_alone(
    save_fields: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    out = tmp_path / "all.jsonl"
    out.write_text("kept", encoding="utf-8")
    assert run_main(
        monkeypatch, save_fields, fake_save_decoder(),
        "--save", _touch_save(tmp_path, "slot0"), "--save", tmp_path / "absent.save",
        "--out", out,
    ) == 1
    assert out.read_text(encoding="utf-8") == "kept"
