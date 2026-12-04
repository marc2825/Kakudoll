#!/usr/bin/env python3
"""P4 の隔離プロジェクトの VRChat SDK を 3.10.6 以上に差し替える（Material Contacts の MC-1〜MC-4 のため。未実施の手順）。

P4 の prepare は SDK 3.10.5 に固定している（凍結済みの土台が 3.10.5 で作られたため）。Material Contacts は SDK 3.10.6 からなので、
prepare した**別の**隔離プロジェクトで、SDK のパッケージ 2 つ（com.vrchat.base・com.vrchat.avatars）だけを、3.10.6 以上の SDK が入った
プロジェクトのものに置き換える。SDK の取得元からは Packages の 2 つのフォルダだけを読み、Assets・設定・アバターは読まない・変えない。
Unity は 2022.3.22f1 のまま（VRChat は Unity 6 からのアップロードを受け付けない）。差し替えの前に、そのプロジェクトを開いた Unity を閉じる。

    python3 experiments/VRCClientValidationP4/use_sdk_for_material_contacts.py \
        --sdk-project <SDK 3.10.6 以上のプロジェクト> --project <prepare した P4 の隔離プロジェクト>

差し替えた版と、元・後のパッケージの SHA-256 を <project>/material-contacts-sdk.json に書く。Contact Receiver は付けない（手で付ける）。
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import shutil
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
PACKAGES = ("com.vrchat.base", "com.vrchat.avatars")
MINIMUM = (3, 10, 6)
CONTACTS_INCLUDE = "com.vrchat.base/ShaderLibrary/VRCContacts.cginc"   # documented include for Material Contacts


def version_of(package: Path) -> str:
    return json.loads((package / "package.json").read_text(encoding="utf-8-sig"))["version"]


def parse(version: str) -> tuple[int, int, int]:
    m = re.match(r"(\d+)\.(\d+)\.(\d+)", version)
    if not m:
        raise SystemExit(f"cannot read SDK version {version!r}")
    return tuple(map(int, m.groups()))


def tree_sha256(folder: Path) -> str:
    h = hashlib.sha256()
    for path in sorted(p for p in folder.rglob("*") if p.is_file()):
        h.update(path.relative_to(folder).as_posix().encode() + b"\0" + hashlib.sha256(path.read_bytes()).digest())
    return h.hexdigest()


def use_sdk(sdk_project: Path, project: Path) -> dict:
    sdk_project, project = sdk_project.resolve(), project.resolve()
    if sdk_project == project:
        raise SystemExit("the SDK source and the P4 project must be different folders")
    if project == REPO or REPO in project.parents:
        raise SystemExit("the P4 project must be outside the repository")
    if not (project / "client-p4-inputs.json").is_file():
        raise SystemExit(f"{project} is not a project made by prepare_client_p4_project.py (no client-p4-inputs.json)")
    source_versions = {}
    for name in PACKAGES:
        if not (sdk_project / "Packages" / name / "package.json").is_file():
            raise SystemExit(f"{sdk_project} has no Packages/{name}")
        source_versions[name] = version_of(sdk_project / "Packages" / name)
    if len(set(source_versions.values())) != 1 or parse(source_versions[PACKAGES[0]]) < MINIMUM:
        raise SystemExit(f"need com.vrchat.base and com.vrchat.avatars of the same version, 3.10.6 or later; got {source_versions}")
    before = {name: {"version": version_of(project / "Packages" / name), "tree_sha256": tree_sha256(project / "Packages" / name)}
              for name in PACKAGES}
    for name in PACKAGES:
        shutil.rmtree(project / "Packages" / name)
        shutil.copytree(sdk_project / "Packages" / name, project / "Packages" / name)
    after = {name: {"version": version_of(project / "Packages" / name), "tree_sha256": tree_sha256(project / "Packages" / name)}
             for name in PACKAGES}
    for name in PACKAGES:
        if after[name]["tree_sha256"] != tree_sha256(sdk_project / "Packages" / name):
            raise SystemExit(f"SDK copy mismatch: {name}")
    record = {"purpose": "Material Contacts (MC-1..MC-4) for P4 card 24; NOT RUN until a Contact Receiver is added and captured",
              "sdk_before": before, "sdk_after": after,
              "contacts_include_present": (project / "Packages" / CONTACTS_INCLUDE).is_file(),
              "unity": "2022.3.22f1 (unchanged)", "contact_receiver": "not added (manual step, CAPTURE_PROCEDURE.md)"}
    (project / "material-contacts-sdk.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    return record


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--sdk-project", type=Path, required=True, help="a Unity 2022.3.22f1 project with VRChat SDK 3.10.6 or later")
    p.add_argument("--project", type=Path, required=True, help="a P4 project made by prepare_client_p4_project.py")
    a = p.parse_args()
    record = use_sdk(a.sdk_project, a.project)
    print("SDK", record["sdk_before"]["com.vrchat.base"]["version"], "->", record["sdk_after"]["com.vrchat.base"]["version"])
    if not record["contacts_include_present"]:
        print("warning: Packages/" + CONTACTS_INCLUDE + " not found; check the SDK's Material Contacts documentation")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
