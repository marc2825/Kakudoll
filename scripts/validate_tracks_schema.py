#!/usr/bin/env python3
"""v0.3 外観トラック schema と共有 fixture・構造負対照を検証する。意味の検証（参照先・override の重複・昇順）は C# で行う。"""
from copy import deepcopy
from pathlib import Path

from jsonschema import RefResolver
from validate_schema import ExactDraft202012Validator, load_json


def main() -> int:
    root = Path(__file__).resolve().parents[1]
    schema_path = root / "schema/vlat.tracks-v0.3.schema.json"
    schema = load_json(schema_path)
    ExactDraft202012Validator.check_schema(schema)
    store = {(root / name).as_uri(): load_json(root / name)
             for name in ("schema/vlat.schema.json", "schema/vlat.keyform-v0.2.schema.json")}
    validator = ExactDraft202012Validator(schema, resolver=RefResolver(base_uri=schema_path.as_uri(), referrer=schema, store=store))
    fixture = load_json(root / "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/three-keys-with-tracks.vlat.json")
    validator.validate(fixture)
    tracks_only = deepcopy(fixture)
    for key in ("keyformGroups", "buffers", "bufferViews"):
        tracks_only.pop(key)
    validator.validate(tracks_only)
    t = lambda d, i=0: d["appearanceTracks"][i]  # noqa: E731
    mutations = [
        lambda d: d["vlat"].update(version="0.2.0"),
        lambda d: d.update(unknown=True),
        lambda d: d.update(appearanceTracks=[]),
        lambda d: d.update(appearanceTracks=[t(d)] * 65),
        lambda d: t(d).update(kind="texture"),
        lambda d: t(d).update(enabled="true"),
        lambda d: t(d).pop("enabled"),
        lambda d: t(d).update(property="_Color"),
        lambda d: t(d).update(blend="multiply"),
        lambda d: t(d)["keys"][0].update(value=[0.5]),
        lambda d: t(d)["keys"][0].update(value=[0, 0]),
        lambda d: t(d).update(keys=[]),
        lambda d: t(d).update(interpolation="linear"),
        lambda d: t(d)["target"].pop("materialSlot"),
        lambda d: t(d)["target"].update(extra=0),
        lambda d: t(d, 1).pop("blend"),
        lambda d: t(d, 1).update(blend="screen"),
        lambda d: t(d, 1).update(property="_Main Color"),
        lambda d: t(d, 1)["target"].update(materialSlot=-1),
        lambda d: t(d, 1)["keys"][0].update(value=[1, 1, 1]),
        lambda d: t(d, 2)["keys"][0].update(value=[1.5]),
        lambda d: t(d, 2)["target"].update(materialSlot=-1),
        lambda d: t(d, 3)["keys"][0].update(value=[1, 2]),
        lambda d: t(d, 3)["keys"][0].update(value=[1e7]),
        lambda d: d.update(angleBands=[{"id": "legacy"}]),
    ]
    for i, mutate in enumerate(mutations):
        candidate = deepcopy(fixture)
        mutate(candidate)
        if validator.is_valid(candidate):
            raise AssertionError(f"negative fixture {i} was accepted")
    for name in ("schema/vlat.schema.json", "schema/vlat.keyform-v0.2.schema.json"):
        older = ExactDraft202012Validator(load_json(root / name), resolver=RefResolver(base_uri=(root / name).as_uri(), referrer=load_json(root / name), store=store))
        assert not older.is_valid(fixture), f"{name} must reject the v0.3 extension"
    print(f"PASS tracks schema: 2 valid (with/without Keyform), {len(mutations)} negative mutations; v0.1/v0.2 schemas reject v0.3")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
