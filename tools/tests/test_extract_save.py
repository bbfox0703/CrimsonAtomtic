"""What extract_save.py writes, and when it refuses to."""

from __future__ import annotations

import json
from pathlib import Path
from types import ModuleType, SimpleNamespace

import pytest
from conftest import load_tool
from save_blocks import run_main

BODY = b"abc"
#: The published SHA-256 test vector for "abc".
BODY_SHA256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"


@pytest.fixture(scope="module")
def extract_save() -> ModuleType:
    return load_tool("extract/extract_save.py")


def _crimson_rs(*, hmac_ok: bool = True, body: bytes = BODY) -> SimpleNamespace:
    return SimpleNamespace(parse_save_from_file=lambda _path: {
        "version": 2, "flags": 0x80, "payload_size": 11, "uncompressed_size": len(body),
        "hmac_ok": hmac_ok, "body": body,
    })


def _save(root: Path, slot: str = "slot0") -> Path:
    path = root / slot / "save.save"
    path.parent.mkdir()
    path.write_bytes(b"save")
    return path


def test_writes_the_body_and_its_metadata(
    extract_save: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    save, out = _save(tmp_path), tmp_path / "deep" / "out"
    assert run_main(monkeypatch, extract_save, _crimson_rs(), "--save", save, "--out", out) == 0
    assert (out / "slot0.bin").read_bytes() == BODY
    assert json.loads((out / "slot0.json").read_text(encoding="utf-8")) == {
        "source": str(save),
        "slot": "slot0",
        "version": 2,
        "flags": 0x80,
        "payload_size": 11,
        "uncompressed_size": len(BODY),
        "hmac_ok": True,
        "body_sha256": BODY_SHA256,
        "body_path": str(out / "slot0.bin"),
    }


def test_a_failed_hmac_is_recorded_and_announced(
    extract_save: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path,
    capsys: pytest.CaptureFixture[str],
) -> None:
    out = tmp_path / "out"
    run_main(monkeypatch, extract_save, _crimson_rs(hmac_ok=False),
             "--save", _save(tmp_path), "--out", out)
    assert json.loads((out / "slot0.json").read_text(encoding="utf-8"))["hmac_ok"] is False
    assert "HMAC failed" in capsys.readouterr().out


@pytest.mark.parametrize("existing", ["slot0.bin", "slot0.json"])
def test_either_existing_output_blocks_both_without_force(
    extract_save: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path, existing: str
) -> None:
    save, out = _save(tmp_path), tmp_path / "out"
    out.mkdir()
    (out / existing).write_text("old", encoding="utf-8")
    argv = ("--save", save, "--out", out)

    assert run_main(monkeypatch, extract_save, _crimson_rs(), *argv) == 1
    assert [p.name for p in out.iterdir()] == [existing]
    assert (out / existing).read_text(encoding="utf-8") == "old"

    assert run_main(monkeypatch, extract_save, _crimson_rs(), *argv, "--force") == 0
    assert (out / "slot0.bin").read_bytes() == BODY
    summary = json.loads((out / "slot0.json").read_text(encoding="utf-8"))
    assert summary["body_sha256"] == BODY_SHA256


def test_different_slots_share_one_output_folder(
    extract_save: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    out = tmp_path / "out"
    for slot in ("slot0", "slot1"):
        assert run_main(monkeypatch, extract_save, _crimson_rs(body=slot.encode()),
                        "--save", _save(tmp_path, slot), "--out", out) == 0
    assert {p.name for p in out.iterdir()} == {
        "slot0.bin", "slot0.json", "slot1.bin", "slot1.json"}
    assert (out / "slot0.bin").read_bytes() == b"slot0"


def test_a_missing_save_creates_nothing(
    extract_save: ModuleType, monkeypatch: pytest.MonkeyPatch, tmp_path: Path
) -> None:
    out = tmp_path / "out"
    assert run_main(monkeypatch, extract_save, _crimson_rs(),
                    "--save", tmp_path / "absent.save", "--out", out) == 1
    assert not out.exists()
