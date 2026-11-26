#!/usr/bin/env python3
"""
Generates ../res/scope_chr.s and ../res/scope_chr.inc: the waveform tiles of
the oscilloscope screen (core/scope.s).

Each channel strip is 2 tiles tall (16px, centre line at y=8) and made of one
repeating column of tiles (or two alternating ones, A/B), so a strip is
redrawn with nothing but nametable writes. Tiles come in top/bottom pairs:
tile k is a top half when k is even, a bottom half when k is odd.

Only bitplane 1 (the waveform) is produced, 8 bytes per tile. scope.s's
uploader writes it as both planes (colour 3, white) and adds a dotted centre
axis in plane 0 only (colour 1, dark gray) on row 0 of every bottom tile.
Pulse tiles are not stored at all, only the masks scope.s rebuilds them
from (see main()); the rest are stored as data.

Layout (k = tile index - SCOPE_TILE_BASE):
  pulse     k = ((duty*3 + amp-1)*4 + col)*2 + half         0..95
  triangle  k = 96 + col*2 + half                           96..103
  noise     k = 104 + ((amp-1)*2 + col)*2 + half           104..115
  silent    k = 116 (blank top), 117 (axis-only bottom)
col for pulse/triangle: 0/1 = A/B of a 16px cycle, 2 = 8px cycle,
3 = 4px cycle. Noise: col 0/1 = A/B of one 16px pattern.

Run from anywhere: `python3 gen_scope.py`.
"""

import random
from pathlib import Path

HEIGHT = 16
CENTER = 8
HALF_HEIGHTS = [2, 4, 7]        # amp 1..3 -> pixels above/below centre
DUTIES = [0.125, 0.25, 0.5, 0.75]
CYCLES = [(16, [0, 1]), (8, [2]), (4, [3])]   # cycle width -> cols it fills


def blank(width):
    return [[0] * width for _ in range(HEIGHT)]


def vline(img, x, y0, y1):
    for y in range(min(y0, y1), max(y0, y1) + 1):
        img[y][x] = 1


def draw_trace(img, ys):
    """Plots y per x, joining consecutive points (and the wrap-around) with verticals."""
    width = len(ys)
    for x in range(width):
        vline(img, x, ys[x - 1] if x > 0 else ys[-1], ys[x])


def pulse(width, duty, h):
    high = max(1, round(width * duty))
    return [CENTER - h if x < high else CENTER + h for x in range(width)]


def triangle(width, h):
    ys = []
    for x in range(width):
        p = x / width
        v = 1 - abs(2 * p - 1)          # 0 at the cycle ends, 1 in the middle
        ys.append(round(CENTER + h - v * 2 * h))
    return ys


def noise(h, rng):
    ys = []
    for _ in range(8):                  # 16px, a new random level every 2px
        y = CENTER + rng.randint(-h, h)
        ys += [y, y]
    return ys


def cut(img, col_x):
    """Returns (top, bottom) 8-byte bitplanes of the 8px column starting at col_x."""
    tiles = []
    for y0 in (0, 8):
        rows = []
        for y in range(y0, y0 + 8):
            byte = 0
            for x in range(8):
                byte = (byte << 1) | img[y][col_x + x]
            rows.append(byte)
        tiles.append(rows)
    return tiles


def columns(ys_for_width):
    """Tiles for cols 0..3 of one pulse/triangle shape, ys_for_width(width) -> y list."""
    out = []
    for width, cols in CYCLES:
        img = blank(width * (8 // width) if width < 8 else width)
        ys = ys_for_width(width)
        reps = max(1, 8 // width)
        draw_trace(img, ys * reps)
        for i, _ in enumerate(cols):
            out.append((cut(img, i * 8), f"{width}px"))
    return out


def main():
    tiles = []   # (8 bytes, comment)

    for d, duty in enumerate(DUTIES):
        for a, h in enumerate(HALF_HEIGHTS, start=1):
            for col, ((top, bottom), what) in enumerate(columns(lambda w: pulse(w, duty, h))):
                tiles.append((top, f"pulse duty {d} amp {a} col {col} ({what}) top"))
                tiles.append((bottom, f"pulse duty {d} amp {a} col {col} ({what}) bottom"))

    for col, ((top, bottom), what) in enumerate(columns(lambda w: triangle(w, HALF_HEIGHTS[-1]))):
        tiles.append((top, f"triangle col {col} ({what}) top"))
        tiles.append((bottom, f"triangle col {col} ({what}) bottom"))

    rng = random.Random(2003)
    for a, h in enumerate(HALF_HEIGHTS, start=1):
        img = blank(16)
        draw_trace(img, noise(h, rng))
        for col in (0, 1):
            top, bottom = cut(img, col * 8)
            tiles.append((top, f"noise amp {a} col {col} top"))
            tiles.append((bottom, f"noise amp {a} col {col} bottom"))

    tiles.append(([0] * 8, "silent top (blank)"))
    tiles.append(([0] * 8, "silent bottom (axis only)"))

    assert len(tiles) == 118, len(tiles)

    # Pulse tiles aren't stored: scope.s rebuilds each row as
    #   (y == hi ? H : 0) | (y == lo ? ~H : 0) | (hi <= y <= lo ? V : 0)
    # from per-(duty, col) masks: H = columns in the high state, V = columns
    # with an edge. Check the rule reproduces every rendered tile.
    masks = []
    for duty in DUTIES:
        for col in range(4):
            width = 16 if col < 2 else 8 if col == 2 else 4
            high = max(1, round(width * duty))
            h_mask = v_mask = 0
            for bit in range(8):
                phase = (col * 8 + bit if col < 2 else bit) % width
                h_mask = (h_mask << 1) | (phase < high)
                v_mask = (v_mask << 1) | (phase in (0, high))
            masks.append((h_mask, v_mask))
    for d in range(4):
        for a, h in enumerate(HALF_HEIGHTS, start=1):
            hi, lo = CENTER - h, CENTER + h
            for col in range(4):
                h_mask, v_mask = masks[d * 4 + col]
                for half in (0, 1):
                    k = ((d * 3 + a - 1) * 4 + col) * 2 + half
                    for r in range(8):
                        y = half * 8 + r
                        row = (h_mask if y == hi else 0) | (~h_mask & 0xFF if y == lo else 0) \
                            | (v_mask if hi <= y <= lo else 0)
                        assert row == tiles[k][0][r], (d, a, col, half, r)

    stored = tiles[96:]
    res = Path(__file__).resolve().parent.parent / "res"
    lines = [
        "; Generated by scripts/gen_scope.py - do not edit by hand.",
        "; Oscilloscope waveform tiles, bitplane 1 only (see gen_scope.py).",
        "",
        ".export scope_chr, scope_pulse_high, scope_pulse_edge, scope_amp_hi, scope_amp_lo",
        "",
        ".segment \"CODE\"",
        "; Pulse masks, index duty * 4 + col.",
        "scope_pulse_high: .byte " + ", ".join(f"${m[0]:02X}" for m in masks),
        "scope_pulse_edge: .byte " + ", ".join(f"${m[1]:02X}" for m in masks),
        "; Waveform y of the high / low level per amplitude 1-3 (index amp - 1).",
        "scope_amp_hi: .byte " + ", ".join(str(CENTER - h) for h in HALF_HEIGHTS),
        "scope_amp_lo: .byte " + ", ".join(str(CENTER + h) for h in HALF_HEIGHTS),
        "",
        "; Stored tiles, from SCOPE_STORED_BASE.",
        "scope_chr:",
    ]
    for k, (rows, comment) in enumerate(stored, start=96):
        data = ", ".join(f"${b:02X}" for b in rows)
        lines.append(f"    .byte {data} ; ${0x80 + k:02X} {comment}")
    (res / "scope_chr.s").write_text("\n".join(lines) + "\n")

    inc = [
        "; Generated by scripts/gen_scope.py - do not edit by hand.",
        "; Tile layout in BG pattern table 1 (see gen_scope.py).",
        "",
        "SCOPE_TILE_BASE    = $80",
        "SCOPE_PULSE_BASE   = $80",
        "SCOPE_PULSE_COUNT  = 96",
        f"SCOPE_STORED_BASE  = ${0x80 + 96:02X}",
        f"SCOPE_STORED_COUNT = {len(stored)}",
        f"SCOPE_TRI_BASE     = ${0x80 + 96:02X}",
        f"SCOPE_NOISE_BASE   = ${0x80 + 104:02X}",
        f"SCOPE_SILENT_TOP   = ${0x80 + 116:02X}",
        f"SCOPE_SILENT_BOT   = ${0x80 + 117:02X}",
        "",
        ".import scope_chr, scope_pulse_high, scope_pulse_edge, scope_amp_hi, scope_amp_lo",
    ]
    (res / "scope_chr.inc").write_text("\n".join(inc) + "\n")


if __name__ == "__main__":
    main()
