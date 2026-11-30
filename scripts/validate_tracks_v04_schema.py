#!/usr/bin/env python3
"""v0.4 schema（Pitchの格子・texture/renderQueue/semanticトラック・Keyformの法線差分）を共有fixtureと構造の負対照で検証する。
意味の検証（格子のYaw列の一致・昇順・texturesの範囲・同じ適用先の重複）はC#（VlatV04Tests）で行う。"""
from copy import deepcopy
from pathlib import Path

from jsonschema import RefResolver
from validate_schema import ExactDraft202012Validator, load_json


def main() -> int:
    root = Path(__file__).resolve().parents[1]
    schema_path = root / "schema/vlat.tracks-v0.4.schema.json"
    schema = load_json(schema_path)
    ExactDraft202012Validator.check_schema(schema)
    names = ("schema/vlat.schema.json", "schema/vlat.keyform-v0.2.schema.json", "schema/vlat.tracks-v0.3.schema.json")
    store = {(root / name).as_uri(): load_json(root / name) for name in names}
    validator = ExactDraft202012Validator(schema, resolver=RefResolver(base_uri=schema_path.as_uri(), referrer=schema, store=store))
    fixture = load_json(root / "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/v04-all-features.vlat.json")
    validator.validate(fixture)
    tracks_only = deepcopy(fixture)
    for key in ("keyformGroups", "buffers", "bufferViews"):
        tracks_only.pop(key)
    validator.validate(tracks_only)
    keyform_only = deepcopy(fixture)
    keyform_only.pop("appearanceTracks")
    keyform_only.pop("textures")
    validator.validate(keyform_only)
    t = lambda d, i=0: d["appearanceTracks"][i]  # noqa: E731
    g = lambda d: d["keyformGroups"][0]  # noqa: E731
    mutations = [
        lambda d: d["vlat"].update(version="0.3.0"),
        lambda d: d.update(unknown=True),
        lambda d: d.update(angleBands=[{"id": "legacy"}]),
        lambda d: (d.pop("appearanceTracks"), d.pop("keyformGroups")),
        lambda d: t(d).pop("pitchSupportStart"),
        lambda d: t(d)["keys"][0].pop("pitch"),
        lambda d: t(d)["keys"][0].update(pitch=95),
        lambda d: t(d, 4)["keys"][0].update(pitch=0),
        lambda d: t(d, 4).update(pitchSupportStart=-10),
        lambda d: t(d).update(interpolation="yaw-pitch-linear"),
        lambda d: t(d, 1).update(blend="multiply"),
        lambda d: t(d, 1)["keys"][0].update(value=[0.5]),
        lambda d: t(d, 1)["keys"][0].update(value=[-2]),
        lambda d: t(d, 1).update(property="_MainTex"),
        lambda d: (t(d, 1).pop("semantic"), t(d, 1).pop("blend")),
        lambda d: t(d, 1).update(semantic="outline.width"),
        lambda d: t(d, 2).update(blend="switch"),
        lambda d: t(d, 2)["keys"][0].update(value=[10.5]),
        lambda d: t(d, 2)["keys"][0].update(value=[6000]),
        lambda d: t(d, 2)["target"].update(materialSlot=-1),
        lambda d: t(d, 2).update(semantic="render.depthOffset"),
        lambda d: t(d, 3).update(semantic="outline.width"),
        lambda d: t(d, 3)["target"].update(materialSlot=-1),
        lambda d: t(d, 4).update(semantic="outline.color"),
        lambda d: t(d, 4).update(semantic="unknown"),
        lambda d: t(d, 4).update(property="_OutlineWidth"),
        lambda d: g(d).pop("pitchSupportEnd"),
        lambda d: g(d)["keys"][0].pop("pitch"),
        lambda d: g(d).update(interpolation="yaw-smoothstep"),
        lambda d: g(d)["keys"][0].update(extra=1),
    ]
    for i, mutate in enumerate(mutations):
        candidate = deepcopy(fixture)
        mutate(candidate)
        if validator.is_valid(candidate):
            raise AssertionError(f"negative fixture {i} was accepted")
    for name in names:
        older = ExactDraft202012Validator(load_json(root / name), resolver=RefResolver(base_uri=(root / name).as_uri(), referrer=load_json(root / name), store=store))
        assert not older.is_valid(fixture), f"{name} must reject the v0.4 extension"
    # v0.3の文書は従来のschemaで検証する（v0.4のschemaは0.4.0だけを受け付ける）。
    v03 = load_json(root / "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/three-keys-with-tracks.vlat.json")
    assert not validator.is_valid(v03), "v0.4 schema must accept only version 0.4.0"
    print(f"PASS tracks v0.4 schema: 3 valid (all / tracks only / keyform only), {len(mutations)} negative mutations; "
          "v0.1/v0.2/v0.3 schemas reject v0.4")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
