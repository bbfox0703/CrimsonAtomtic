"""Builders for the dicts `crimson_rs.decode_save_body_blocks` returns.

The shapes copy `block_to_py`, `field_to_py` and `fill_field_value` in
crimson-rs, so a tool can be driven without the native module or a save.
"""

from __future__ import annotations

import sys
from types import SimpleNamespace
from typing import Any

import pytest


def block(class_name: str, *fields: dict[str, Any], **extra: Any) -> dict[str, Any]:
    return {
        "class_index": 0,
        "class_name": class_name,
        "data_offset": 0,
        "data_size": 0,
        "mask_byte_count": 1,
        "mask_bytes": b"\x05",
        "reserved_u32": 0,
        "fields": list(fields),
        "undecoded_ranges": [],
        **extra,
    }


def field(name: str, kind: str, type_name: str = "", **slots: Any) -> dict[str, Any]:
    return {"name": name, "type_name": type_name, "present": True, "kind": kind, **slots}


def scalar(name: str, type_name: str, value: Any, prim: str = "u32") -> dict[str, Any]:
    return field(name, "fixed_prefix", type_name, value=value, value_type=prim)


def absent(name: str, type_name: str = "uint64") -> dict[str, Any]:
    """An absent field carries no value slots at all."""
    return {"name": name, "type_name": type_name, "present": False, "kind": "absent"}


def object_list(name: str, *elements: dict[str, Any]) -> dict[str, Any]:
    return field(name, "object_list", "Element", count=len(elements), header_variant="plain",
                 elements=list(elements))


def locator(name: str, child: dict[str, Any] | None = None) -> dict[str, Any]:
    slots = {} if child is None else {"child": child}
    return field(name, "object_locator", "Child", child_type_name="Child",
                 child_payload_offset=0, **slots)


def dynamic_array(name: str, type_name: str, count: int, data: bytes) -> dict[str, Any]:
    return field(name, "dynamic_array", type_name, count=count, bytes=data,
                 header_variant="plain")


def fake_save_decoder(*blocks: dict[str, Any]) -> SimpleNamespace:
    """A `crimson_rs` whose every save decodes to `blocks`."""
    return SimpleNamespace(
        parse_save_from_file=lambda _path: {"body": b"body"},
        decode_save_body_blocks=lambda _body: {"blocks": list(blocks)},
    )


def run_main(
    monkeypatch: pytest.MonkeyPatch, tool: Any, crimson_rs: Any, *argv: object
) -> int:
    """`tool.main()` as if started with `argv`, on a fake native module."""
    monkeypatch.setitem(sys.modules, "crimson_rs", crimson_rs)
    monkeypatch.setattr(sys, "argv", ["tool", *map(str, argv)])
    return tool.main()
