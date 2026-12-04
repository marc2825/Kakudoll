#!/usr/bin/env python3
"""VLP3 card: specification, encoder, synthetic renderer and image decoder (NumPy only).

The card replaces the frozen VLP2 card (raw IEEE-754 words + FNV checksum, 34 x 64 cells) with a quantised 240-bit payload,
CRC-32, three copies (one bit-reversed, one inverted) and an alignment frame, on a 38 x 28 grid (0.38 x 0.28 m, 10 mm cells).
The shader encoder (Overlay/ClientP3Card.cginc) implements the same specification; the Unity preflight checks that the two agree.

Layout (x right 0..37, y down 0..27, cell (x, y) spans [x, x+1] x [y, y+1]):
  corner blocks 2 x 2 cells: top-left red, top-right green, bottom-right blue, bottom-left yellow (orientation, mirror, colour reference)
  ring 0 (outermost) black; ring 1 timing (white where (x + y) is even)
  data 34 x 24 = 816 cells (x 2..35, y 2..25, row-major): copy A = bits 0..271, copy B = bit 271 - j, copy C = 1 - bit j
Bits: 240 payload bits (FIELDS, MSB first) + CRC-32 (zlib / IEEE 802.3) of the 30 payload bytes (MSB first). White = 1.
"""
from __future__ import annotations

import math
import struct
import zlib
from pathlib import Path

import numpy as np

GRID_W, GRID_H = 38, 28
DATA_X0, DATA_Y0, DATA_W, DATA_H = 2, 2, 34, 24
PAYLOAD_BITS, CRC_BITS = 240, 32
WORD_BITS = PAYLOAD_BITS + CRC_BITS                     # 272 per copy, 3 copies = 816 data cells
VERSION = 1
CORNERS = {"red": (1.0, 1.0), "green": (37.0, 1.0), "blue": (37.0, 27.0), "yellow": (1.0, 27.0)}   # block centres (grid units)
COLOURS = {"red": (255, 0, 0), "green": (0, 255, 0), "blue": (0, 0, 255), "yellow": (255, 255, 0)}

# (name, bits, kind). Kinds: int, log14 (log, step 0.27 %), angle_yaw, angle_pitch, dist12 (log, 1 um .. 100 m), time16.
FIELDS = [
    ("version", 4, "int"), ("card_id", 6, "int"),
    ("mirror_mode", 2, "int"), ("camera_mode", 2, "int"), ("face_mirror", 1, "int"), ("stereo", 1, "int"), ("eye_index", 2, "int"),
    ("view_valid", 1, "int"),
    ("col_x", 14, "log14"), ("col_y", 14, "log14"), ("col_z", 14, "log14"),
    ("normal_len", 14, "log14"), ("tangent_len", 14, "log14"), ("world_scale", 14, "log14"), ("s1_ratio", 14, "log14"),
    ("yaw", 12, "angle_yaw"), ("pitch", 12, "angle_pitch"),
    ("d_mirror", 12, "dist12"), ("d_screen", 12, "dist12"), ("d_photo", 12, "dist12"), ("d_mid_screen", 12, "dist12"), ("ipd", 12, "dist12"),
    ("status", 8, "int"), ("time", 16, "time16"), ("reserved", 15, "int"),
]
assert sum(f[1] for f in FIELDS) == PAYLOAD_BITS
LOG14_BASE = 1.0027
DIST_MIN, DIST_DECADES = 1e-6, 8.0
STATUS_BITS = {"stereo_macros": 0, "matrix_present": 1, "head_shrunk": 2, "view_valid": 3, "mirror_pos": 4, "screen_pos": 5, "material_contacts": 6}


# ---------------------------------------------------------------- quantisation (the shader uses the same formulas)

def quantise(kind: str, bits: int, value) -> int:
    top = (1 << bits) - 1
    if kind == "int":
        return int(value) & top
    v = float(value)
    if kind == "log14":
        if not (v > 0 and math.isfinite(v)):
            return 0
        return min(max(int(math.floor(math.log(v) / math.log(LOG14_BASE) + 0.5)) + 8192, 1), 16383)
    if kind == "angle_yaw":
        return int(math.floor((v + 180.0) / 360.0 * 4096.0 + 0.5)) % 4096 if math.isfinite(v) else 0
    if kind == "angle_pitch":
        return min(max(int(math.floor((v + 90.0) / 180.0 * 4095.0 + 0.5)), 0), 4095) if math.isfinite(v) else 0
    if kind == "dist12":
        if not (v >= DIST_MIN and math.isfinite(v)):
            return 0
        return min(max(1 + int(math.floor(math.log(v / DIST_MIN) / math.log(10 ** DIST_DECADES) * 4094.0 + 0.5)), 1), 4095)
    if kind == "time16":
        return int(math.floor(v * 16.0 + 0.5)) % 65536 if math.isfinite(v) else 0
    raise ValueError(kind)


def dequantise(kind: str, q: int):
    if kind == "int":
        return q
    if kind == "log14":
        return None if q == 0 else LOG14_BASE ** (q - 8192)
    if kind == "angle_yaw":
        return q / 4096.0 * 360.0 - 180.0
    if kind == "angle_pitch":
        return q / 4095.0 * 180.0 - 90.0
    if kind == "dist12":
        return 0.0 if q == 0 else DIST_MIN * (10 ** DIST_DECADES) ** ((q - 1) / 4094.0)
    if kind == "time16":
        return q / 16.0
    raise ValueError(kind)


def pack(values: dict) -> list[int]:
    """Field values (physical units; missing = 0) -> 240 payload bits, MSB first."""
    bits = []
    for name, width, kind in FIELDS:
        value = values.get(name, 0 if kind in ("int", "time16") else float("nan") if kind == "log14" else 0.0)
        if name == "version" and name not in values:
            value = VERSION
        q = quantise(kind, width, value)
        bits.extend((q >> (width - 1 - i)) & 1 for i in range(width))
    return bits


def unpack(bits) -> dict:
    out, offset = {}, 0
    for name, width, kind in FIELDS:
        q = 0
        for i in range(width):
            q = (q << 1) | int(bits[offset + i])
        offset += width
        out[name] = dequantise(kind, q)
        out[name + "_q"] = q
    return out


def to_bytes(bits) -> bytes:
    return bytes(int("".join(str(int(b)) for b in bits[i:i + 8]), 2) for i in range(0, len(bits), 8))


def crc_bits(payload) -> list[int]:
    crc = zlib.crc32(to_bytes(payload)) & 0xFFFFFFFF
    return [(crc >> (31 - i)) & 1 for i in range(32)]


def word(payload) -> list[int]:
    return list(payload) + crc_bits(payload)


# ---------------------------------------------------------------- layout

def cell_kind(x: int, y: int):
    """('corner', name) / ('ring', bit) / ('data', index)."""
    for name, (cx, cy) in CORNERS.items():
        if abs(x + 0.5 - cx) < 1 and abs(y + 0.5 - cy) < 1:
            return "corner", name
    ring = min(x, y, GRID_W - 1 - x, GRID_H - 1 - y)
    if ring == 0:
        return "ring", 0
    if ring == 1:
        return "ring", 1 if (x + y) % 2 == 0 else 0
    return "data", (y - DATA_Y0) * DATA_W + (x - DATA_X0)


def data_cells(word_bits) -> np.ndarray:
    w = np.asarray(word_bits, dtype=np.uint8)
    assert w.size == WORD_BITS
    return np.concatenate([w, w[::-1], 1 - w])


def card_cells(word_bits) -> np.ndarray:
    """GRID_H x GRID_W x 3 uint8 colours of the card."""
    data = data_cells(word_bits)
    image = np.zeros((GRID_H, GRID_W, 3), np.uint8)
    for y in range(GRID_H):
        for x in range(GRID_W):
            kind, value = cell_kind(x, y)
            if kind == "corner":
                image[y, x] = COLOURS[value]
            elif kind == "ring":
                image[y, x] = 255 * value
            else:
                image[y, x] = 255 * data[value]
    return image


def timing_cells():
    xs, ys, expected = [], [], []
    for y in range(GRID_H):
        for x in range(GRID_W):
            kind, value = cell_kind(x, y)
            if kind == "ring":
                xs.append(x + 0.5); ys.append(y + 0.5); expected.append(value)
    return np.array(xs), np.array(ys), np.array(expected, np.float64)


def data_centres():
    idx = np.arange(DATA_W * DATA_H)
    return DATA_X0 + idx % DATA_W + 0.5, DATA_Y0 + idx // DATA_W + 0.5


# ---------------------------------------------------------------- geometry

def homography(src, dst) -> np.ndarray:
    """3x3 H with dst ~ H src (4+ point DLT)."""
    rows = []
    for (x, y), (u, v) in zip(src, dst):
        rows.append([x, y, 1, 0, 0, 0, -u * x, -u * y, -u])
        rows.append([0, 0, 0, x, y, 1, -v * x, -v * y, -v])
    _, _, vt = np.linalg.svd(np.asarray(rows, np.float64))
    h = vt[-1].reshape(3, 3)
    return h / h[2, 2]


def apply(h, xs, ys):
    p = h @ np.vstack([xs, ys, np.ones_like(xs)])
    return p[0] / p[2], p[1] / p[2]


# ---------------------------------------------------------------- synthetic rendering and degradations (tests)

def render(word_bits, px_per_cell: float, rotation_deg: float = 0.0, mirror: bool = False, jitter: float = 0.0,
           rng: np.random.Generator | None = None, supersample: int = 4, margin: int = 12, background: int = 90) -> np.ndarray:
    """Render the card (H x W x 3 float 0..255) with rotation, optional mirror and perspective jitter of the corners."""
    rng = rng or np.random.default_rng(0)
    cells = card_cells(word_bits).astype(np.float64)
    w, h = GRID_W * px_per_cell, GRID_H * px_per_cell
    corners = np.array([[0, 0], [w, 0], [w, h], [0, h]], np.float64) - [w / 2, h / 2]
    if mirror:
        corners[:, 0] *= -1
    a = math.radians(rotation_deg)
    rot = np.array([[math.cos(a), -math.sin(a)], [math.sin(a), math.cos(a)]])
    corners = corners @ rot.T + rng.uniform(-jitter, jitter, (4, 2)) * max(w, h)
    lo = corners.min(0) - margin
    corners -= lo
    size = np.ceil(corners.max(0) + margin).astype(int)
    grid = np.array([[0, 0], [GRID_W, 0], [GRID_W, GRID_H], [0, GRID_H]], np.float64)
    inv = homography(corners, grid)
    s = supersample
    yy, xx = np.mgrid[0:size[1] * s, 0:size[0] * s]
    gx, gy = apply(inv, (xx.ravel() + 0.5) / s, (yy.ravel() + 0.5) / s)
    inside = (gx >= 0) & (gx < GRID_W) & (gy >= 0) & (gy < GRID_H)
    noise = background + rng.normal(0, 25, (size[1] * s * size[0] * s, 3))
    out = np.clip(noise, 0, 255)
    out[inside] = cells[np.floor(gy[inside]).astype(int), np.floor(gx[inside]).astype(int)]
    return out.reshape(size[1], s, size[0], s, 3).mean(axis=(1, 3))


def blur(image: np.ndarray, sigma: float) -> np.ndarray:
    if sigma <= 0:
        return image
    r = int(math.ceil(3 * sigma))
    k = np.exp(-0.5 * (np.arange(-r, r + 1) / sigma) ** 2)
    k /= k.sum()
    out = image
    for axis in (0, 1):
        pad = [(0, 0)] * 3
        pad[axis] = (r, r)
        p = np.pad(out, pad, mode="edge")
        out = sum(k[i] * np.take(p, np.arange(i, i + image.shape[axis]), axis=axis) for i in range(2 * r + 1))
    return out


_DCT = np.array([[math.sqrt((1 if k == 0 else 2) / 8) * math.cos((2 * n + 1) * k * math.pi / 16) for n in range(8)] for k in range(8)])
_QL = np.array([16, 11, 10, 16, 24, 40, 51, 61, 12, 12, 14, 19, 26, 58, 60, 55, 14, 13, 16, 24, 40, 57, 69, 56, 14, 17, 22, 29, 51, 87, 80, 62,
                18, 22, 37, 56, 68, 109, 103, 77, 24, 35, 55, 64, 81, 104, 113, 92, 49, 64, 78, 87, 103, 121, 120, 101, 72, 92, 95, 98, 112, 100, 103, 99],
               np.float64).reshape(8, 8)
_QC = np.full((8, 8), 99.0)
_QC[:4, :4] = [[17, 18, 24, 47], [18, 21, 26, 66], [24, 26, 56, 99], [47, 66, 99, 99]]


def jpeg(image: np.ndarray, quality: int) -> np.ndarray:
    """Baseline-JPEG-like degradation: YCbCr, 4:2:0 chroma, 8x8 DCT quantisation with the standard tables (no entropy coding)."""
    scale = 5000 / quality if quality < 50 else 200 - 2 * quality

    def q(table):
        return np.clip(np.floor((table * scale + 50) / 100), 1, 255)

    def code(plane, table):
        hgt, wid = plane.shape
        ph, pw = -hgt % 8, -wid % 8
        p = np.pad(plane - 128, ((0, ph), (0, pw)), mode="edge")
        b = p.reshape(p.shape[0] // 8, 8, p.shape[1] // 8, 8).transpose(0, 2, 1, 3)
        c = np.einsum("ij,abjk,lk->abil", _DCT, b, _DCT)
        c = np.round(c / table) * table
        r = np.einsum("ji,abjk,kl->abil", _DCT, c, _DCT)
        return r.transpose(0, 2, 1, 3).reshape(p.shape)[:hgt, :wid] + 128

    rgb = np.clip(image, 0, 255)
    y = 0.299 * rgb[..., 0] + 0.587 * rgb[..., 1] + 0.114 * rgb[..., 2]
    cb = 128 - 0.168736 * rgb[..., 0] - 0.331264 * rgb[..., 1] + 0.5 * rgb[..., 2]
    cr = 128 + 0.5 * rgb[..., 0] - 0.418688 * rgb[..., 1] - 0.081312 * rgb[..., 2]
    hgt, wid = y.shape
    y = code(y, q(_QL))
    chroma = []
    for plane in (cb, cr):
        p = np.pad(plane, ((0, hgt % 2), (0, wid % 2)), mode="edge")
        small = p.reshape(p.shape[0] // 2, 2, p.shape[1] // 2, 2).mean(axis=(1, 3))
        small = code(small, q(_QC))
        chroma.append(np.repeat(np.repeat(small, 2, 0), 2, 1)[:hgt, :wid])
    cb, cr = chroma
    out = np.stack([y + 1.402 * (cr - 128), y - 0.344136 * (cb - 128) - 0.714136 * (cr - 128), y + 1.772 * (cb - 128)], -1)
    return np.clip(np.round(out), 0, 255)


# ---------------------------------------------------------------- decoder

def _classify(image: np.ndarray) -> dict:
    r, g, b = image[..., 0], image[..., 1], image[..., 2]
    top = np.maximum(np.maximum(r, g), b)
    low = np.minimum(np.minimum(r, g), b)
    chroma = top - low
    strong = (chroma > 0.45 * top) & (top > 50)
    return {
        "red": strong & (r == top) & (g < r * 0.55) & (b < r * 0.55),
        "green": strong & (g == top) & (r < g * 0.6) & (b < g * 0.6),
        "blue": strong & (b == top) & (r < b * 0.6) & (g < b * 0.6),
        "yellow": strong & (np.minimum(r, g) > 0.65 * top) & (b < 0.5 * np.minimum(r, g)),
    }


def _components(mask: np.ndarray):
    """4-connected components (pure NumPy/Python; masks are small)."""
    labels = np.zeros(mask.shape, np.int32)
    out, current = [], 0
    ys, xs = np.nonzero(mask)
    for sy, sx in zip(ys, xs):
        if labels[sy, sx]:
            continue
        current += 1
        stack, pixels = [(sy, sx)], []
        labels[sy, sx] = current
        while stack:
            y, x = stack.pop()
            pixels.append((y, x))
            for ny, nx in ((y - 1, x), (y + 1, x), (y, x - 1), (y, x + 1)):
                if 0 <= ny < mask.shape[0] and 0 <= nx < mask.shape[1] and mask[ny, nx] and not labels[ny, nx]:
                    labels[ny, nx] = current
                    stack.append((ny, nx))
        out.append(np.array(pixels, np.float64))
    return out


def find_corners(image: np.ndarray):
    """Centroids (x, y) of the four corner blocks: the largest component of each colour. None if a colour is missing."""
    found = {}
    for name, mask in _classify(image).items():
        parts = _components(mask)
        if not parts:
            return None
        best = max(parts, key=len)
        found[name] = (best[:, 1].mean() + 0.5, best[:, 0].mean() + 0.5)
    return found


def decode_all(image: np.ndarray, min_area: int = 4, tolerance: float = 0.3) -> list:
    """Decode every card in a capture. For each red/green blob pair (36 cells apart) whose blob areas fit a 2 x 2-cell corner,
    predict where yellow and blue must be (26 cells along the perpendicular, either side, so mirrored cards are found too),
    take the nearest blobs of the right size within 30 % of the card height, and keep the quadruples that pass the CRC.
    Blobs from the world or other objects in corner colours are skipped by size and position. Duplicates are reported once."""
    image = np.asarray(image, np.float64)
    blobs = {}
    for name, mask in _classify(image).items():
        blobs[name] = [(p[:, 1].mean() + 0.5, p[:, 0].mean() + 0.5, len(p)) for p in _components(mask) if len(p) >= min_area]
    found, seen = [], set()

    def fits(area, cell):
        expected = (2 * cell) ** 2
        return 0.2 * expected <= area <= 3.0 * expected

    def nearest(name, point, radius, cell):
        best, best_d = None, radius
        for x, y, area in blobs[name]:
            d = math.dist((x, y), point)
            if d <= best_d and fits(area, cell):
                best, best_d = (x, y), d
        return best

    for rx, ry, ra in blobs["red"]:
        for gx, gy, ga in blobs["green"]:
            cell = math.dist((rx, ry), (gx, gy)) / 36.0
            if cell < 0.8 or not fits(ra, cell) or not fits(ga, cell):
                continue
            vx, vy = (gx - rx) * 26 / 36, (gy - ry) * 26 / 36
            for sx, sy in ((-vy, vx), (vy, -vx)):
                yellow = nearest("yellow", (rx + sx, ry + sy), tolerance * 26 * cell, cell)
                blue = nearest("blue", (gx + sx, gy + sy), tolerance * 26 * cell, cell)
                if yellow is None or blue is None:
                    continue
                corners = {"red": (rx, ry), "green": (gx, gy), "blue": blue, "yellow": yellow}
                result = decode_image(image, corners=corners)
                if not result["accepted"]:
                    continue
                key = to_bytes(result["bits"]).hex()
                if key in seen:
                    continue
                seen.add(key)
                result["corners"] = corners
                found.append(result)
    return found


def _bilinear(lum: np.ndarray, xs, ys):
    x = np.clip(xs - 0.5, 0, lum.shape[1] - 1.001)
    y = np.clip(ys - 0.5, 0, lum.shape[0] - 1.001)
    x0, y0 = np.floor(x).astype(int), np.floor(y).astype(int)
    fx, fy = x - x0, y - y0
    return (lum[y0, x0] * (1 - fx) * (1 - fy) + lum[y0, x0 + 1] * fx * (1 - fy)
            + lum[y0 + 1, x0] * (1 - fx) * fy + lum[y0 + 1, x0 + 1] * fx * fy)


def _sample(lum, h, cx, cy, spread=0.18):
    total = 0
    for dx, dy in ((0, 0), (-spread, -spread), (spread, -spread), (-spread, spread), (spread, spread)):
        px, py = apply(h, cx + dx, cy + dy)
        total = total + _bilinear(lum, px, py)
    return total / 5


def _timing_score(lum, h):
    tx, ty, expected = timing_cells()
    v = _sample(lum, h, tx, ty)
    e = expected - expected.mean()
    v = v - v.mean()
    return float((v * e).sum() / (np.sqrt((v * v).sum() * (e * e).sum()) + 1e-12)), v


def decode_image(image: np.ndarray, corners: dict | None = None, use_crc: bool = True, refine: bool = True) -> dict:
    """Decode a card from an RGB image (float or uint8). Returns {'accepted', 'payload' (dict), 'bits', 'mirrored', ...}."""
    image = np.asarray(image, np.float64)
    corners = corners or find_corners(image)
    if corners is None:
        return {"accepted": False, "reason": "corner blocks not found"}
    names = list(CORNERS)
    h = homography([CORNERS[n] for n in names], [corners[n] for n in names])
    lum = 0.299 * image[..., 0] + 0.587 * image[..., 1] + 0.114 * image[..., 2]
    result = _decode_with(lum, h, use_crc)
    if refine and not result["accepted"]:
        # Align on the timing ring: coordinate search over the four image-corner points (0.5 px, then 0.25 px).
        pts = np.array([corners[n] for n in names], np.float64)
        best, _ = _timing_score(lum, h)
        for step in (0.5, 0.25):
            improved = True
            while improved:
                improved = False
                for i in range(4):
                    for axis in (0, 1):
                        for sign in (-1, 1):
                            trial = pts.copy()
                            trial[i, axis] += sign * step
                            ht = homography([CORNERS[n] for n in names], trial)
                            score, _ = _timing_score(lum, ht)
                            if score > best + 1e-6:
                                best, pts, h, improved = score, trial, ht, True
        result = _decode_with(lum, h, use_crc)
        result["refined"] = True
    a = h[:2, :2]
    result["mirrored"] = bool(np.linalg.det(a) < 0)
    result["px_per_cell"] = float(math.sqrt(abs(np.linalg.det(a))))
    return result


def _decode_with(lum, h, use_crc):
    tx, ty, expected = timing_cells()
    ring = _sample(lum, h, tx, ty)
    white = ring[expected == 1].mean()
    black = ring[expected == 0].mean()
    if not white > black + 10:
        return {"accepted": False, "reason": "no contrast on the timing ring"}
    cx, cy = data_centres()
    soft = (_sample(lum, h, cx, cy) - (white + black) / 2) / (white - black)
    result = _split(soft, use_crc)
    if result["accepted"] or not use_crc:
        return result
    # Second attempt: equalise the blur between neighbouring cells (every attempt must still pass the CRC).
    equalised = _split(_equalise(lum, h, white, black), use_crc)
    equalised["equalised"] = True
    return equalised if equalised["accepted"] else result


def _split(soft, use_crc):
    return decide(soft[:WORD_BITS], soft[WORD_BITS:2 * WORD_BITS][::-1], -soft[2 * WORD_BITS:], use_crc)


def _known_grid():
    """Known cell values (luminance 0..1) of the frame and corners; NaN for data cells."""
    known = np.full((GRID_H, GRID_W), np.nan)
    for y in range(GRID_H):
        for x in range(GRID_W):
            kind, value = cell_kind(x, y)
            if kind == "corner":
                r, g, b = COLOURS[value]
                known[y, x] = (0.299 * r + 0.587 * g + 0.114 * b) / 255
            elif kind == "ring":
                known[y, x] = value
    return known


def _equalise(lum, h, white, black, iterations=6):
    """Decision-directed 3x3 equaliser on the cell-centre samples. Returns soft data values (positive = 1)."""
    gx, gy = np.meshgrid(np.arange(GRID_W) + 0.5, np.arange(GRID_H) + 0.5)
    px, py = apply(h, gx.ravel(), gy.ravel())
    y = ((_bilinear(lum, px, py) - black) / (white - black)).reshape(GRID_H, GRID_W)
    known = _known_grid()
    data = np.isnan(known)
    value = np.where(data, np.clip(y, 0, 1), known)
    offsets = [(dy, dx) for dy in (-1, 0, 1) for dx in (-1, 0, 1)]
    inner = (slice(1, GRID_H - 1), slice(1, GRID_W - 1))
    for _ in range(iterations):
        hard = np.where(data, (value > 0.5).astype(np.float64), known)
        features = [hard[1 + dy:GRID_H - 1 + dy, 1 + dx:GRID_W - 1 + dx].ravel() for dy, dx in offsets]
        design = np.column_stack(features + [np.ones(features[0].size)])
        theta, *_ = np.linalg.lstsq(design, y[inner].ravel(), rcond=None)
        centre = theta[4]
        if not centre > 0.05:
            break
        others = sum(theta[k] * value[1 + dy:GRID_H - 1 + dy, 1 + dx:GRID_W - 1 + dx] for k, (dy, dx) in enumerate(offsets) if k != 4)
        z = (y[inner] - theta[9] - others) / centre
        update = value.copy()
        update[inner] = np.clip(z, -0.25, 1.25)
        value = np.where(data, update, known)
    sx = (np.arange(DATA_W * DATA_H) % DATA_W) + DATA_X0
    sy = (np.arange(DATA_W * DATA_H) // DATA_W) + DATA_Y0
    return value[sy, sx] - 0.5


def decide(a, b, c, use_crc=True) -> dict:
    """Soft majority of the three copies (positive = 1), then CRC-32. use_crc=False is the negative control."""
    total = np.asarray(a) + np.asarray(b) + np.asarray(c)
    bits = (total > 0).astype(np.uint8)
    payload, crc = bits[:PAYLOAD_BITS], bits[PAYLOAD_BITS:]
    ok = (not use_crc) or list(crc) == crc_bits(payload)
    out = {"accepted": bool(ok), "bits": bits, "margin": float(np.min(np.abs(total)))}
    if ok:
        out["payload"] = unpack(payload)
    else:
        out["reason"] = "CRC mismatch"
    return out


# ---------------------------------------------------------------- PNG (8-bit RGB/RGBA, non-interlaced)

def read_png(path: Path) -> np.ndarray:
    data = Path(path).read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG")
    offset, packed, header = 8, bytearray(), None
    while offset < len(data):
        length = struct.unpack_from(">I", data, offset)[0]
        kind = data[offset + 4:offset + 8]
        payload = data[offset + 8:offset + 8 + length]
        if kind == b"IHDR":
            header = struct.unpack(">IIBBBBB", payload)
        elif kind == b"IDAT":
            packed.extend(payload)
        elif kind == b"IEND":
            break
        offset += 12 + length
    width, height, depth, colour, _, _, interlace = header
    if depth != 8 or colour not in (2, 6) or interlace:
        raise ValueError("only 8-bit RGB/RGBA non-interlaced PNG")
    ch = 3 if colour == 2 else 4
    raw = np.frombuffer(zlib.decompress(bytes(packed)), np.uint8).reshape(height, width * ch + 1)
    out = np.zeros((height, width * ch), np.int32)
    prior = np.zeros(width * ch, np.int32)
    for y in range(height):
        f, row = raw[y, 0], raw[y, 1:].astype(np.int32)
        if f == 0:
            cur = row
        elif f == 2:
            cur = (row + prior) & 255
        else:
            cur = np.zeros_like(row)
            for x in range(width * ch):
                left = cur[x - ch] if x >= ch else 0
                up, ul = prior[x], (prior[x - ch] if x >= ch else 0)
                if f == 1:
                    pred = left
                elif f == 3:
                    pred = (left + up) // 2
                else:
                    p = left + up - ul
                    pa, pb, pc = abs(p - left), abs(p - up), abs(p - ul)
                    pred = left if pa <= pb and pa <= pc else (up if pb <= pc else ul)
                cur[x] = (row[x] + pred) & 255
        out[y] = cur
        prior = cur
    return out.reshape(height, width, ch)[..., :3].astype(np.float64)


def write_png(path: Path, image: np.ndarray) -> None:
    rgb = np.clip(np.round(image), 0, 255).astype(np.uint8)
    h, w, _ = rgb.shape
    raw = b"".join(b"\x00" + rgb[y].tobytes() for y in range(h))

    def chunk(kind, payload):
        return struct.pack(">I", len(payload)) + kind + payload + struct.pack(">I", zlib.crc32(kind + payload) & 0xFFFFFFFF)

    Path(path).write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0))
                          + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))
