"""Older and unknown install layouts, and the language table's C# twin."""

from __future__ import annotations

import re
import sys
from pathlib import Path
from types import SimpleNamespace

import pytest
from conftest import TOOLS_DIR, load_tool

from common import gamedata_layout

LEGACY_DIR = "gamedata/binary__/client/bin"
PROVIDER = TOOLS_DIR.parent / "src/CrimsonAtomtic.Ui/Services/LocalizationProvider.cs"


def _install(
    monkeypatch: pytest.MonkeyPatch, tmp_path: Path, *directories: dict[str, object]
) -> Path:
    monkeypatch.setitem(sys.modules, "crimson_rs", SimpleNamespace(
        parse_pamt_bytes=lambda _data: {"directories": list(directories)}))
    (tmp_path / "0008").mkdir()
    (tmp_path / "0008" / "0.pamt").write_bytes(b"pamt")
    return tmp_path


# The resolver accepts either spelling of a manifest's directory key.
@pytest.mark.parametrize("key", ["path", "name"])
def test_a_kept_older_install_still_resolves(
    monkeypatch: pytest.MonkeyPatch, tmp_path: Path, key: str
) -> None:
    game = _install(monkeypatch, tmp_path, {key: LEGACY_DIR, "files": []})
    layout = gamedata_layout.resolve_bin_layout(game)
    assert layout.dir == LEGACY_DIR
    assert (layout.body("skill"), layout.header("skill")) == ("skill.pabgb", "skill.pabgh")


def test_an_unknown_layout_names_the_table_to_extend(
    monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    game = _install(monkeypatch, tmp_path, {"path": "gamedata/moved/bin", "files": []})
    with pytest.raises(LookupError, match="BIN_LAYOUTS"):
        gamedata_layout.resolve_bin_layout(game)


def test_language_groups_match_the_editor() -> None:
    source = PROVIDER.read_text(encoding="utf-8")
    table = re.search(r"KnownLanguageCodes =\s*\[(.*?)\];", source, re.DOTALL)
    assert table is not None
    editor = dict(re.findall(r'"([a-z-]+)",\s*// group (\d{4})', table[1]))
    # Every entry must have been read, or a reworded comment would hide a language.
    assert len(editor) == len(re.findall(r'^\s*"', table[1], re.MULTILINE))
    assert editor == load_tool("analyze/dump_catalogs.py").LANG_TO_GROUP
