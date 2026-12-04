#!/usr/bin/env python3
"""Fill the machine-readable parts of a P4 attestation from the capture files and the VRChat log.

    python3 fill_attestation_p4.py --capture1 c1.png --capture2 c2.png --capture3 c3.png \
        --log-dir "/mnt/c/Users/<you>/AppData/LocalLow/VRChat/VRChat" --scale 1.2 --operator owner --out attestation.json

Filled automatically:
  - each capture's time (from the file name, else the file's modification time), SHA-256 and image size
  - the date (of the first capture)
  - the client build, Unity version, store, platform, graphics API and XR device (from the log that covers the capture times)
  - Desktop or VR (XR device "None" or the --no-vr argument means Desktop)
  - the local Build & Test avatar (only names loaded as "local:sdk_...": your own test avatar, never another player's)

Never read or copied: PNG text chunks (VRChat photos carry the author and the world there), display names, user/world/avatar IDs,
world names, other avatars' names, hardware names. The log is read through a whitelist of keys, not copied.

Left for the operator (null): everything only a person can see (the head tilting in the mirror in capture 2, the visual items),
and the distance to the mirror. The output says which fields were filled and from where.
"""
from __future__ import annotations

import argparse
import copy
import datetime as dt
import hashlib
import json
import re
import struct
from pathlib import Path

HERE = Path(__file__).resolve().parent
CAPTURES = ("capture1", "capture2", "capture3", "capture4", "capture5a", "capture5b")
# Windows Snipping Tool ("Screenshot 2026-12-04 183155.png", localised prefix) and VRChat photos
# ("VRChat_2026-12-04_18-40-12.345_1920x1080.png", older "VRChat_1920x1080_2026-12-04_18-40-12.345.png").
NAME_TIME = re.compile(r"(\d{4})-(\d{2})-(\d{2})[ _](\d{2})[-:]?(\d{2})[-:]?(\d{2})")
LOG_TIME = re.compile(r"^(\d{4})\.(\d{2})\.(\d{2}) (\d{2}):(\d{2}):(\d{2})")
# The only environment keys copied from the log (no device model, processor or memory).
ENVIRONMENT_KEYS = ("VRChat Build", "Unity Version", "Store", "Platform", "Graphics Device Version", "XR Device")
LOCAL_TEST_AVATAR = re.compile(r"Loading Avatar Data:local:sdk_([A-Za-z0-9_.\-]+)\s*$")


def capture_time(path: Path) -> tuple[dt.datetime, str]:
    m = NAME_TIME.search(path.name)
    if m:
        return dt.datetime(*map(int, m.groups())), "file name"
    return dt.datetime.fromtimestamp(path.stat().st_mtime).replace(microsecond=0), "file modification time"


def png_size(path: Path) -> list[int] | None:
    """Width and height from the IHDR chunk only (no other chunk is read)."""
    head = path.read_bytes()[:24]
    if head[:8] != b"\x89PNG\r\n\x1a\n" or head[12:16] != b"IHDR":
        return None
    return list(struct.unpack(">II", head[16:24]))


def sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def log_span(path: Path) -> tuple[dt.datetime, dt.datetime] | None:
    first = last = None
    with path.open(encoding="utf-8", errors="replace") as f:
        for line in f:
            m = LOG_TIME.match(line)
            if m:
                t = dt.datetime(*map(int, m.groups()))
                first = first or t
                last = t
    return (first, last) if first else None


def find_log(log_dir: Path, times: list[dt.datetime]) -> Path | None:
    """The log whose first and last timestamps enclose every capture time."""
    for path in sorted(log_dir.glob("output_log_*.txt")):
        span = log_span(path)
        if span and all(span[0] <= t <= span[1] for t in times):
            return path
    return None


def read_log(path: Path, before: dt.datetime) -> dict:
    """Whitelisted environment keys, Desktop/VR, and the last local Build & Test avatar loaded before `before`."""
    environment, no_vr, avatar = {}, False, None
    now = None
    with path.open(encoding="utf-8", errors="replace") as f:
        for line in f:
            m = LOG_TIME.match(line)
            if m:
                now = dt.datetime(*map(int, m.groups()))
            stripped = line.strip()
            for key in ENVIRONMENT_KEYS:
                if stripped.startswith(key + ":") and key not in environment:
                    environment[key] = stripped[len(key) + 1:].strip()
            if stripped.endswith("Arg: --no-vr"):
                no_vr = True
            a = LOCAL_TEST_AVATAR.search(line)
            if a and now is not None and now <= before:
                avatar = {"name": "SDK: " + a.group(1), "loaded_at": now.isoformat()}
    xr = environment.get("XR Device")
    mode = "Desktop" if no_vr or xr in (None, "None") else "VR (XR device: %s)" % xr
    return {"environment": environment, "no_vr_argument": no_vr, "mode": mode, "local_test_avatar": avatar}


def fill(template: dict, files: dict[str, Path], log_dir: Path | None, scale: float | None, operator: str | None,
         deviations: str | None) -> dict:
    out = copy.deepcopy(template)
    filled = []
    times = {}
    for name, path in files.items():
        t, source = capture_time(path)
        times[name] = t
        out[name].update({"file_name": path.name, "file_sha256": sha256(path), "image_size": png_size(path),
                          "captured_at": t.isoformat(), "captured_at_source": source})
        filled += ["%s.%s" % (name, k) for k in ("file_name", "file_sha256", "image_size", "captured_at")]
    if times:
        out["date"] = min(times.values()).date().isoformat()
        filled.append("date")
    log = find_log(log_dir, list(times.values())) if log_dir and times else None
    if log:
        info = read_log(log, max(times.values()))
        env = info["environment"]
        out["client_build"] = "%s (Unity %s, %s, %s, %s)" % tuple(env.get(k, "?") for k in ENVIRONMENT_KEYS[:5])
        filled.append("client_build")
        for name in files:
            key = "vr_or_desktop" if name == "capture4" else "mode"
            if name in ("capture5a", "capture5b") and "headset" in out[name] and info["mode"] != "Desktop":
                out[name]["headset"] = env.get("XR Device")
                filled.append(name + ".headset")
            out[name][key] = info["mode"]
            filled.append("%s.%s" % (name, key))
        if info["local_test_avatar"]:
            out["avatar"] = "%s (Build & Test, local:sdk_, not uploaded)" % info["local_test_avatar"]["name"]
            filled.append("avatar")
        out["metadata"] = {"log_file": log.name, **info}
    if scale is not None:
        out["capture1"]["avatar_scale_setting"] = scale
        filled.append("capture1.avatar_scale_setting (operator's value)")
    if operator:
        out["operator"] = operator
        filled.append("operator (operator's value)")
    if deviations:
        out["deviations_from_procedure"] = deviations
        filled.append("deviations_from_procedure (operator's value)")
    out["filled_by"] = {"script": "experiments/VRCClientValidationP4/fill_attestation_p4.py",
                        "fields": filled,
                        "not_filled": "fields only the operator can see or know stay null (visual items, head tilt in capture 2, distances)"}
    return out


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for name in CAPTURES:
        p.add_argument("--" + name, type=Path)
    p.add_argument("--log-dir", type=Path, help="VRChat's log folder (…/AppData/LocalLow/VRChat/VRChat)")
    p.add_argument("--scale", type=float, help="the avatar scale set in VRChat (operator's value)")
    p.add_argument("--operator")
    p.add_argument("--deviations")
    p.add_argument("--template", type=Path, default=HERE / "attestation-template.json")
    p.add_argument("--out", type=Path, required=True)
    a = p.parse_args()
    files = {n: getattr(a, n) for n in CAPTURES if getattr(a, n)}
    out = fill(json.loads(a.template.read_text(encoding="utf-8")), files, a.log_dir, a.scale, a.operator, a.deviations)
    a.out.write_text(json.dumps(out, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print("filled:", ", ".join(out["filled_by"]["fields"]))
    if a.log_dir and "metadata" not in out:
        print("no VRChat log covers the capture times; client_build and mode are not filled")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
