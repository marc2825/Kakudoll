#!/usr/bin/env python3
"""VLP3 decoder acceptance sweep (synthetic images, NumPy only). Writes decoder-sweep.json to the given folder.

Criteria (fixed before the first measurement, audit 09 W9):
  * decode rate >= 99 % for every condition with >= 2.5 px per cell;
  * 0 wrong values accepted, at every px per cell and in 100,000 bit-level trials with heavy errors;
  * negative control: the same 100,000 trials decoded WITHOUT the CRC must accept wrong values (the CRC is what protects us).
Degradations per image (random, fixed seed): rotation U(-15, 15) deg, mirror 50 %, perspective jitter of the corners up to 2 % of the
card size, Gaussian blur sigma in {0, 0.5, 1.0} px, JPEG-like quality in {none, 90, 75} (4:2:0, standard tables), gain U(0.6, 1.0),
offset U(0, 40), noise sigma 2.

    python3 experiments/VRCClientValidationP3/sweep_decoder.py --out <folder> [--trials 300]
"""
from __future__ import annotations

import argparse
import json
import sys
import time
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import card_p3 as card  # noqa: E402

PX_PER_CELL = (1.5, 2.0, 2.5, 3.0, 4.0, 6.0, 8.0)
ACCEPT_FROM_PX = 2.5
MIN_DECODE_RATE = 0.99
FALSE_ACCEPT_TRIALS = 100_000
SEED = 20261202


def random_word(rng):
    payload = list(rng.integers(0, 2, card.PAYLOAD_BITS))
    payload[:4] = [0, 0, 0, 1]   # version 1
    return card.word(payload)


def degrade(word, px, rng):
    image = card.render(word, px, rotation_deg=rng.uniform(-15, 15), mirror=bool(rng.integers(0, 2)), jitter=rng.uniform(0, 0.02), rng=rng)
    condition = {"blur": float(rng.choice([0.0, 0.5, 1.0])), "jpeg": int(rng.choice([0, 90, 75]))}
    image = card.blur(image, condition["blur"])
    image = image * rng.uniform(0.6, 1.0) + rng.uniform(0, 40) + rng.normal(0, 2, image.shape)
    image = np.clip(image, 0, 255)
    if condition["jpeg"]:
        image = card.jpeg(image, condition["jpeg"])
    return image, condition


def image_sweep(trials, rng):
    rows = []
    for px in PX_PER_CELL:
        ok = wrong = 0
        failures = []
        start = time.time()
        for _ in range(trials):
            word = random_word(rng)
            image, condition = degrade(word, px, rng)
            result = card.decode_image(image)
            if result["accepted"] and list(result["bits"]) == word:
                ok += 1
            elif result["accepted"]:
                wrong += 1
            else:
                failures.append(condition)
        rows.append({"px_per_cell": px, "trials": trials, "decoded": ok, "wrong_accepted": wrong, "rate": ok / trials,
                     "seconds": round(time.time() - start, 1), "failed_conditions": failures[:20]})
        print(f"{px} px/cell: {ok}/{trials} decoded, {wrong} wrong accepted", flush=True)
    return rows


def bit_trials(n, rng, use_crc, chunk=10_000):
    """Heavy random errors on the soft values of all three copies (bit error rate per cell about 30-50 %)."""
    wrong = accepted = 0
    for start in range(0, n, chunk):
        m = min(chunk, n - start)
        truth = rng.integers(0, 2, (m, card.WORD_BITS))
        sign = truth * 2.0 - 1.0
        noise_level = rng.uniform(1.0, 6.0, (m, 1))
        copies = [sign + rng.normal(0, 1, sign.shape) * noise_level for _ in range(3)]
        for i in range(m):
            out = card.decide(copies[0][i], copies[1][i], copies[2][i], use_crc=use_crc)
            if out["accepted"]:
                accepted += 1
                if not np.array_equal(out["bits"], truth[i]):
                    wrong += 1
    return {"trials": n, "accepted": accepted, "wrong_accepted": wrong}


def main() -> int:
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--trials", type=int, default=300)
    a = p.parse_args()
    rng = np.random.default_rng(SEED)
    sweep = image_sweep(a.trials, rng)
    with_crc = bit_trials(FALSE_ACCEPT_TRIALS, rng, True)
    without_crc = bit_trials(FALSE_ACCEPT_TRIALS, rng, False)
    print("bit-level with CRC:", with_crc, "without CRC (negative control):", without_crc)
    verdicts = {
        "decode_rate": all(r["rate"] >= MIN_DECODE_RATE for r in sweep if r["px_per_cell"] >= ACCEPT_FROM_PX),
        "no_wrong_accept_images": all(r["wrong_accepted"] == 0 for r in sweep),
        "no_wrong_accept_bits": with_crc["wrong_accepted"] == 0,
        "negative_control_detects": without_crc["wrong_accepted"] > 0,
    }
    a.out.mkdir(parents=True, exist_ok=True)
    (a.out / "decoder-sweep.json").write_text(json.dumps({
        "criteria": {"accept_from_px_per_cell": ACCEPT_FROM_PX, "min_decode_rate": MIN_DECODE_RATE, "wrong_accepted": 0,
                     "false_accept_trials": FALSE_ACCEPT_TRIALS, "negative_control": "without CRC must accept wrong values"},
        "seed": SEED, "images": sweep, "bits_with_crc": with_crc, "bits_without_crc": without_crc, "verdicts": verdicts,
        "pass": all(verdicts.values())}, indent=2) + "\n")
    print("PASS" if all(verdicts.values()) else "FAIL", verdicts)
    return 0 if all(verdicts.values()) else 1


if __name__ == "__main__":
    raise SystemExit(main())
