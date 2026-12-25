"""JSON and console rendering of decoded blocks in inspect_save_section.py."""

from __future__ import annotations

import copy
import json
from pathlib import Path
from types import ModuleType, SimpleNamespace
from typing import Any

import pytest
from conftest import load_tool
from save_blocks import absent, block, dynamic_array, locator, object_list, run_main, scalar


@pytest.fixture(scope="module")
def section() -> ModuleType:
    return load_tool("inspect/inspect_save_section.py")


def _nested_block() -> dict[str, Any]:
    def leaf() -> dict[str, Any]:
        return block(
            "Leaf",
            scalar("_blob", "Blob", b"\xff", "bytes"),
            dynamic_array("_keys", "ItemKey", 2, b"\x01\x02"),
        )

    return block("Top", locator("_child", leaf()), object_list("_list", leaf()))


@pytest.mark.parametrize(
    ("mode", "expected"), [("hex", "01ff"), ("base64", "Af8="), ("drop", None)]
)
def test_encode_bytes_modes(section: ModuleType, mode: str, expected: str | None) -> None:
    assert section._encode_bytes(b"\x01\xff", mode) == expected
    assert section._encode_bytes("text", mode) == "text"


def test_encode_block_converts_bytes_at_every_depth(section: ModuleType) -> None:
    encoded = json.loads(json.dumps(section.encode_block_for_json(_nested_block(), "hex")))

    assert encoded["mask_bytes"] == "05"
    child_field, list_field = encoded["fields"]
    for leaf in (child_field["child"], *list_field["elements"]):
        assert leaf["mask_bytes"] == "05"
        assert leaf["fields"][0]["value"] == "ff"
        assert leaf["fields"][1]["bytes"] == "0102"


def test_encode_block_leaves_the_input_alone(section: ModuleType) -> None:
    original = _nested_block()
    before = copy.deepcopy(original)
    section.encode_block_for_json(original, "drop")
    assert original == before


@pytest.mark.xfail(
    strict=True, raises=TypeError,
    reason="Known defect: trailing_pad stays bytes, so --json cannot serialise the block",
)
def test_encode_block_converts_the_trailing_pad(section: ModuleType) -> None:
    encoded = section.encode_block_for_json(block("Top", trailing_pad=b"\x01\x00"), "hex")
    assert json.loads(json.dumps(encoded))["trailing_pad"] == "0100"


@pytest.mark.xfail(
    strict=True, raises=ValueError,
    reason="Known defect: --json writes a non-finite float as a bare Infinity token",
)
def test_json_of_a_non_finite_float_is_valid_json(
    section: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    def refuse(token: str) -> None:
        raise ValueError(f"{token} is not JSON")

    top = block("Top", scalar("_power", "float", float("inf"), "f32"))
    top |= {"class_index": 0, "data_offset": 0, "data_size": 4, "undecoded_ranges": []}
    stats = {"block_count": 1, "decoded_fields": 1, "present_fields": 1,
             "undecoded_bytes": 0, "total_block_bytes": 4}
    decoder = SimpleNamespace(
        decode_save_body_blocks=lambda _body: {"stats": stats, "blocks": [top]})
    body = tmp_path / "body.bin"
    body.write_bytes(b"body")
    out = tmp_path / "blocks.json"

    assert run_main(monkeypatch, section, decoder, "--body", body, "--toc-index", 0,
                    "--json", out) == 0

    json.loads(out.read_text(encoding="utf-8"), parse_constant=refuse)


def test_pretty_print_shows_the_mask_and_the_present_fields(
    section: ModuleType, capsys: pytest.CaptureFixture[str]
) -> None:
    section.print_block_pretty(block("Top", scalar("_key", "ItemKey", 7), absent("_gone")))
    out = capsys.readouterr().out
    assert "mask=05" in out
    assert "_key" in out
    assert "_gone" not in out
    assert "trailing_pad" not in out


@pytest.mark.xfail(
    strict=True, raises=TypeError,
    reason="Known defect: --pretty formats the bytes trailing_pad as an integer",
)
def test_pretty_print_shows_the_trailing_pad(
    section: ModuleType, capsys: pytest.CaptureFixture[str]
) -> None:
    section.print_block_pretty(block("Top", trailing_pad=b"\x01\x00"))
    assert "0100" in capsys.readouterr().out
