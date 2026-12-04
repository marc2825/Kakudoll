#!/usr/bin/env python3
"""v0.5 schema（拡張の入れ物・視点の枠・直線の補間・vrmVersion の省略）を共有 fixture と構造の負対照で検証する。
意味の検証（必須の拡張を知らない・回転が単位長でない・切り替えの規則）は C#（VlatV05Tests）で行う。"""
from copy import deepcopy
from pathlib import Path

from jsonschema import RefResolver
from validate_schema import ExactDraft202012Validator, load_json


def main() -> int:
    root = Path(__file__).resolve().parents[1]
    schema_path = root / "schema/vlat.tracks-v0.5.schema.json"
    schema = load_json(schema_path)
    ExactDraft202012Validator.check_schema(schema)
    names = ("schema/vlat.schema.json", "schema/vlat.keyform-v0.2.schema.json", "schema/vlat.tracks-v0.3.schema.json",
             "schema/vlat.tracks-v0.4.schema.json")
    store = {(root / name).as_uri(): load_json(root / name) for name in names}
    validator = ExactDraft202012Validator(schema, resolver=RefResolver(base_uri=schema_path.as_uri(), referrer=schema, store=store))
    fixture = load_json(root / "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/v05-all-features.vlat.json")
    validator.validate(fixture)
    plain = deepcopy(fixture)
    for key in ("extensions",):
        plain.pop(key)
    plain["vlat"]["targetAvatar"].pop("viewFrame")
    plain["vlat"]["targetAvatar"]["vrmVersion"] = "1.0"
    validator.validate(plain)
    with_required = deepcopy(fixture)
    with_required["extensionsRequired"] = ["x.vendor.note"]
    validator.validate(with_required)   # structurally valid; C# refuses it because the extension is unknown
    t = lambda d, i=0: d["appearanceTracks"][i]  # noqa: E731
    a = lambda d: d["vlat"]["targetAvatar"]  # noqa: E731
    mutations = [
        lambda d: d["vlat"].update(version="0.4.0"),
        lambda d: d.update(extensions=[1]),
        lambda d: d.update(extensionsRequired=[]),
        lambda d: d.update(extensionsRequired=[""]),
        lambda d: d.update(extensionsRequired=["a", "a"]),
        lambda d: a(d)["viewFrame"].update(rotation=[0, 0, 1]),
        lambda d: a(d)["viewFrame"].update(origin=[0, 0, 2]),
        lambda d: a(d)["viewFrame"].update(extra=1),
        lambda d: a(d)["viewFrame"].pop("origin"),
        lambda d: a(d).update(vrmVersion="2.0"),
        lambda d: a(d).update(unknown=True),
        lambda d: t(d).update(interpolation="yaw-cubic"),
        lambda d: t(d).update(interpolation="yaw-linear"),   # grid keys with a Yaw-only interpolation
        lambda d: d.update(unknown=True),
    ]
    for i, mutate in enumerate(mutations):
        candidate = deepcopy(fixture)
        mutate(candidate)
        if validator.is_valid(candidate):
            raise AssertionError(f"negative fixture {i} was accepted")
    for name in names:
        older = ExactDraft202012Validator(load_json(root / name), resolver=RefResolver(base_uri=(root / name).as_uri(), referrer=load_json(root / name), store=store))
        assert not older.is_valid(fixture), f"{name} must reject the v0.5 additions"
    v04 = load_json(root / "Packages/jp.vlat.core/Tests/EditMode/Fixtures/Tracks/v04-all-features.vlat.json")
    assert not validator.is_valid(v04), "v0.5 schema must accept only version 0.5.0"
    print(f"PASS format v0.5 schema: 3 valid (all / without additions / with a required extension), {len(mutations)} negative mutations; "
          "v0.1-v0.4 schemas reject v0.5")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
