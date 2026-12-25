"""The iteminfo and PALOC dumps of dump_catalogs.py, on a fake install."""

from __future__ import annotations

import json
import sys
from pathlib import Path
from types import ModuleType, SimpleNamespace
from typing import Any

import pytest
from conftest import load_tool

BIN_DIR = "gamedata/binarystaticinfo__/bin"
PALOC_DIR = "gamedata/stringtable/binary__/eng"


class FakeArchive:
    """A `crimson_rs` over one manifest, recording what is extracted.

    Each file extracts to its own name as bytes, so a parser's input shows
    which file it was given.
    """

    def __init__(self, items: list[dict] | None = None,
                 paloc: dict[str, list[dict]] | None = None) -> None:
        self.items = items or []
        self.paloc = paloc or {}
        self.extracted: list[tuple[str, str, str]] = []
        self.iteminfo_input: tuple[bytes, bytes] | None = None

    def parse_pamt_bytes(self, _data: bytes) -> dict[str, Any]:
        return {"directories": [
            {"path": BIN_DIR, "files": []},
            {"path": PALOC_DIR, "files": [{"name": n} for n in self.paloc]},
        ]}

    def extract_file(self, _game: str, group: str, directory: str, name: str) -> bytes:
        self.extracted.append((group, directory, name))
        return name.encode()

    def parse_iteminfo_from_bytes(self, body: bytes, header: bytes) -> list[dict]:
        self.iteminfo_input = (body, header)
        return self.items

    def parse_paloc_bytes(self, data: bytes) -> list[dict]:
        return self.paloc[data.decode()]


@pytest.fixture(scope="module")
def catalogs() -> ModuleType:
    return load_tool("analyze/dump_catalogs.py")


@pytest.fixture
def game(tmp_path: Path) -> Path:
    root = tmp_path / "game"
    for group in ("0008", "0020"):
        (root / group).mkdir(parents=True)
        (root / group / "0.pamt").write_bytes(b"pamt")
    return root


def _install(monkeypatch: pytest.MonkeyPatch, archive: FakeArchive) -> FakeArchive:
    # The layout helpers load the module by name rather than taking it.
    monkeypatch.setitem(sys.modules, "crimson_rs", SimpleNamespace(
        parse_pamt_bytes=archive.parse_pamt_bytes))
    return archive


def _read(path: Path) -> list[dict]:
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]


# ── iteminfo ─────────────────────────────────────────────────────────────────


def test_iteminfo_parses_the_body_with_its_header(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path
) -> None:
    archive = _install(monkeypatch, FakeArchive([{"key": 1, "string_key": "Sword"}]))
    out = tmp_path / "iteminfo.jsonl"
    assert catalogs.dump_iteminfo(archive, game, out, False) == 1
    assert set(archive.extracted) == {
        ("0008", BIN_DIR, "iteminfo.staticinfobody"),
        ("0008", BIN_DIR, "iteminfo.staticinfoheader"),
    }
    assert archive.iteminfo_input == (b"iteminfo.staticinfobody", b"iteminfo.staticinfoheader")


def test_iteminfo_rows_hex_bytes_and_keep_cjk_text(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path
) -> None:
    archive = _install(monkeypatch, FakeArchive(
        [{"key": 1, "string_key": "Sword", "name": "長劍", "raw": [b"\x01\xff"]}]))
    out = tmp_path / "iteminfo.jsonl"
    catalogs.dump_iteminfo(archive, game, out, False)
    assert _read(out) == [{"key": 1, "string_key": "Sword", "name": "長劍", "raw": ["01ff"]}]
    assert "長劍" in out.read_text(encoding="utf-8")


def test_iteminfo_without_any_name_is_refused(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
) -> None:
    archive = _install(monkeypatch, FakeArchive([{"key": 1, "string_key": ""}]))
    fresh = tmp_path / "fresh.jsonl"
    assert catalogs.dump_iteminfo(archive, game, fresh, False) == -1
    assert not fresh.exists()
    assert "string_key" in capsys.readouterr().err

    good = tmp_path / "good.jsonl"
    good.write_text("good", encoding="utf-8")
    assert catalogs.dump_iteminfo(archive, game, good, True) == -1
    assert good.read_text(encoding="utf-8") == "good"


def test_iteminfo_without_rows_is_refused(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
) -> None:
    archive = _install(monkeypatch, FakeArchive([]))
    good = tmp_path / "good.jsonl"
    good.write_text("good", encoding="utf-8")
    assert catalogs.dump_iteminfo(archive, game, tmp_path / "fresh.jsonl", False) == -1
    assert not (tmp_path / "fresh.jsonl").exists()
    assert "no rows" in capsys.readouterr().err
    assert catalogs.dump_iteminfo(archive, game, good, True) == -1
    assert good.read_text(encoding="utf-8") == "good"


@pytest.mark.parametrize("catalog", ["iteminfo", "paloc"])
def test_existing_output_is_replaced_only_with_force(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path,
    catalog: str,
) -> None:
    archive = _install(monkeypatch, FakeArchive(
        [{"key": 1, "string_key": "Sword"}], {"a.paloc": [{"string_key": "1"}]}))
    out = tmp_path / "catalog.jsonl"
    out.write_text("old", encoding="utf-8")

    def dump(force: bool) -> int:
        if catalog == "iteminfo":
            return catalogs.dump_iteminfo(archive, game, out, force)
        return catalogs.dump_paloc(archive, game, "eng", out, force)

    assert dump(False) == -1
    assert out.read_text(encoding="utf-8") == "old"
    assert archive.extracted == []
    assert dump(True) == 1
    assert out.read_text(encoding="utf-8") != "old"


# ── PALOC ────────────────────────────────────────────────────────────────────


def test_paloc_merges_every_namespace_file_in_order(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path
) -> None:
    archive = _install(monkeypatch, FakeArchive(paloc={
        "b.paloc": [{"string_key": "3", "string_value": "three"}],
        "a.paloc": [{"string_key": "1", "string_value": "one"},
                    {"string_key": "2", "string_value": "two"}],
    }))
    out = tmp_path / "paloc_eng.jsonl"
    values = ["one", "two", "three"]
    assert catalogs.dump_paloc(archive, game, "eng", out, False) == len(values)
    assert [r["value"] for r in _read(out)] == values
    assert archive.extracted == [
        ("0020", PALOC_DIR, "a.paloc"), ("0020", PALOC_DIR, "b.paloc")]


def test_paloc_rows_carry_the_decomposed_key(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path
) -> None:
    numeric = str((1000 << 32) | (5 << 8) | 0x70)
    archive = _install(monkeypatch, FakeArchive(paloc={"a.paloc": [
        {"unk_id": 9, "string_key": numeric, "string_value": "Sword"},
        {"unk_id": 9, "string_key": "UI_Title", "string_value": "Menu"},
    ]}))
    out = tmp_path / "paloc_eng.jsonl"
    catalogs.dump_paloc(archive, game, "eng", out, False)
    assert _read(out) == [
        {"lang": "eng", "unk_id": 9, "string_key": numeric,
         "key": 1000, "type_byte": 0x70, "mid": 5, "value": "Sword"},
        {"lang": "eng", "unk_id": 9, "string_key": "UI_Title",
         "key": None, "type_byte": None, "mid": None, "value": "Menu"},
    ]


def test_unknown_language_code_lists_the_known_ones(
    catalogs: ModuleType, game: Path, tmp_path: Path, capsys: pytest.CaptureFixture[str]
) -> None:
    out = tmp_path / "paloc_fra.jsonl"
    assert catalogs.dump_paloc(FakeArchive(), game, "fra", out, False) == -1
    err = capsys.readouterr().err
    assert "'fra'" in err
    assert "fre" in err
    assert not out.exists()


def test_language_missing_from_the_install_is_reported(
    catalogs: ModuleType, monkeypatch: pytest.MonkeyPatch, game: Path, tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
) -> None:
    archive = _install(monkeypatch, FakeArchive())
    out = tmp_path / "paloc_eng.jsonl"
    assert catalogs.dump_paloc(archive, game, "eng", out, False) == -1
    err = capsys.readouterr().err
    assert "'eng'" in err
    assert "0020" in err
    assert not out.exists()


# ── PALOC string keys ────────────────────────────────────────────────────────


def test_split_paloc_string_key_covers_the_whole_u64_range(catalogs: ModuleType) -> None:
    assert catalogs.split_paloc_string_key("0") == (0, 0, 0)
    assert catalogs.split_paloc_string_key(str(2**64 - 1)) == (0xFFFF_FFFF, 0xFF, 0xFF_FFFF)


@pytest.mark.parametrize("text", ["1_000", "+5", " 7 ", "\uff11\uff12"])
def test_split_paloc_string_key_refuses_loose_integers(
    catalogs: ModuleType, text: str
) -> None:
    assert catalogs.split_paloc_string_key(text) == (None, None, None)
