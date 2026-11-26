"""Minimal dependency-free SVG line / histogram charts for the E0 report (static research figures).

Follows the repository's dataviz conventions: categorical hues in a fixed order (never cycled), 2px lines,
>=8px markers with a 2px surface ring, hairline solid grid, legend for >=2 series, text in text inks only,
one y-axis. Each point carries an SVG <title> so browsers show the exact value on hover. The CSV next to each
figure is the table view.
"""
from __future__ import annotations

import math
from html import escape

SERIES = ["#257de0", "#f47230", "#00b894", "#f2a600", "#ee7fac", "#008a17", "#6a4ce2", "#ec4647"]
SURFACE = "#ffffff"
TEXT = "#191919"
TEXT2 = "#666666"
GRID = "#e6e6e6"


def _ticks_log(lo, hi):
    a, b = math.floor(math.log10(lo)), math.ceil(math.log10(hi))
    return [10.0 ** k for k in range(a, b + 1)]


def _ticks_lin(lo, hi, n=5):
    if hi <= lo:
        hi = lo + 1
    raw = (hi - lo) / n
    mag = 10 ** math.floor(math.log10(raw))
    step = min((m * mag for m in (1, 2, 2.5, 5, 10) if m * mag >= raw), default=raw)
    start = math.floor(lo / step) * step
    out = []
    v = start
    while v <= hi + 1e-12:
        out.append(round(v, 12))
        v += step
    return out


def _fmt(v):
    if v == 0:
        return "0"
    if abs(v) >= 1000 or abs(v) < 0.01:
        return f"{v:.0e}".replace("e-0", "e-").replace("e+0", "e")
    return f"{v:g}"


def line_chart(path, series, *, title, xlabel, ylabel, logx=False, logy=False, width=760, height=440,
               note=None, dashed=()):
    """series: list of (label, [(x, y), ...]). Labels in `dashed` are analytic bounds (drawn dashed, no markers)."""
    left, right, top, bottom = 78, 190, 54, 64
    pw, ph = width - left - right, height - top - bottom
    xs = [x for _, pts in series for x, _ in pts]
    ys = [y for _, pts in series for _, y in pts if (y > 0 or not logy)]
    xlo, xhi = min(xs), max(xs)
    ylo, yhi = (min(ys), max(ys)) if ys else (1e-12, 1)
    if logy:
        ylo, yhi = 10 ** math.floor(math.log10(ylo)), 10 ** math.ceil(math.log10(yhi))
    else:
        ylo = min(0.0, ylo)

    def fx(x):
        if logx:
            return left + (math.log10(x) - math.log10(xlo)) / (math.log10(xhi) - math.log10(xlo)) * pw
        return left + (x - xlo) / ((xhi - xlo) or 1) * pw

    def fy(y):
        if logy:
            y = max(y, ylo)
            return top + ph - (math.log10(y) - math.log10(ylo)) / (math.log10(yhi) - math.log10(ylo)) * ph
        return top + ph - (y - ylo) / ((yhi - ylo) or 1) * ph

    out = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}" '
           f'font-family="system-ui, sans-serif" font-size="12">',
           f'<rect width="{width}" height="{height}" fill="{SURFACE}"/>',
           f'<text x="{left}" y="24" font-size="15" font-weight="600" fill="{TEXT}">{escape(title)}</text>']
    if note:
        out.append(f'<text x="{left}" y="42" fill="{TEXT2}">{escape(note)}</text>')
    yt = _ticks_log(ylo, yhi) if logy else _ticks_lin(ylo, yhi)
    for v in yt:
        if v < ylo - 1e-15 or v > yhi * (1 + 1e-9) + 1e-15:
            continue
        y = fy(v)
        out.append(f'<line x1="{left}" x2="{left + pw}" y1="{y:.1f}" y2="{y:.1f}" stroke="{GRID}" stroke-width="1"/>')
        out.append(f'<text x="{left - 8}" y="{y + 4:.1f}" text-anchor="end" fill="{TEXT2}">{_fmt(v)}</text>')
    xt = _ticks_log(xlo, xhi) if logx else _ticks_lin(xlo, xhi)
    for v in xt:
        if v < xlo - 1e-12 or v > xhi + 1e-12:
            continue
        x = fx(v)
        out.append(f'<text x="{x:.1f}" y="{top + ph + 18}" text-anchor="middle" fill="{TEXT2}">{_fmt(v)}</text>')
    out.append(f'<line x1="{left}" x2="{left + pw}" y1="{top + ph}" y2="{top + ph}" stroke="{TEXT2}" stroke-width="1"/>')
    out.append(f'<text x="{left + pw / 2}" y="{height - 18}" text-anchor="middle" fill="{TEXT}">{escape(xlabel)}</text>')
    out.append(f'<text transform="translate(18 {top + ph / 2}) rotate(-90)" text-anchor="middle" fill="{TEXT}">'
               f'{escape(ylabel)}</text>')
    color_index = 0
    legend_y = top + 4
    for label, pts in series:
        pts = [(x, y) for x, y in pts if (y > 0 or not logy)]
        if label in dashed:
            color = TEXT2
        else:
            color = SERIES[color_index % len(SERIES)] if color_index < len(SERIES) else TEXT2
            color_index += 1
        if pts:
            d = " ".join(f"{'M' if i == 0 else 'L'}{fx(x):.1f},{fy(y):.1f}" for i, (x, y) in enumerate(pts))
            dash = ' stroke-dasharray="6 4"' if label in dashed else ""
            out.append(f'<path d="{d}" fill="none" stroke="{color}" stroke-width="2" stroke-linejoin="round" '
                       f'stroke-linecap="round"{dash}/>')
            if label not in dashed:
                for x, y in pts:
                    out.append(f'<circle cx="{fx(x):.1f}" cy="{fy(y):.1f}" r="4" fill="{color}" stroke="{SURFACE}" '
                               f'stroke-width="2"><title>{escape(label)}: x={x:g}, y={y:.4g}</title></circle>')
        lx = left + pw + 16
        if label in dashed:
            out.append(f'<line x1="{lx}" x2="{lx + 18}" y1="{legend_y}" y2="{legend_y}" stroke="{color}" '
                       f'stroke-width="2" stroke-dasharray="6 4"/>')
        else:
            out.append(f'<line x1="{lx}" x2="{lx + 18}" y1="{legend_y}" y2="{legend_y}" stroke="{color}" stroke-width="2"/>')
            out.append(f'<circle cx="{lx + 9}" cy="{legend_y}" r="4" fill="{color}" stroke="{SURFACE}" stroke-width="2"/>')
        out.append(f'<text x="{lx + 24}" y="{legend_y + 4}" fill="{TEXT}">{escape(label)}</text>')
        legend_y += 20
    out.append("</svg>")
    with open(path, "w", encoding="utf-8") as f:
        f.write("\n".join(out) + "\n")


def histogram(path, series, *, title, xlabel, bins, width=760, height=400, note=None):
    """Overlaid step histograms (fraction of vertices per bin). series: list of (label, counts list)."""
    pts = []
    for label, counts in series:
        total = sum(counts) or 1
        centers = [0.5 * (bins[i] + bins[i + 1]) for i in range(len(counts))]
        pts.append((label, [(c, n / total) for c, n in zip(centers, counts)]))
    line_chart(path, pts, title=title, xlabel=xlabel, ylabel="fraction of vertices", width=width,
               height=height, note=note)
