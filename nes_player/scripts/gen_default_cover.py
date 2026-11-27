#!/usr/bin/env python3
"""
Generates ../res/default_cover_{nes,famicom,dendy}.png: the 128x128 menu
artwork used when no --image is given (NSF2NES.Core/ImageIncGenerator.cs
DefaultCoverPath, picked with --cover).

Each is a generic game cartridge with a black label and a beamed
eighth-note pair, drawn with hard edges in exact NES master-palette colors
(NSF2NES.Png2Chr/Imaging/NesPalette.cs). Every cover uses one shadow/body/
light color triple plus the black backdrop, i.e. a single NES palette, so
png2chr converts it with no attribute conflicts and no color loss.

Also writes the GUI's app icon from the NES cover
(nsf_converter/NSF2NES.Gui/Assets/app.ico).

Run from anywhere: `python3 gen_default_cover.py`.
"""

import struct
import zlib
from pathlib import Path

SIZE = 128
BLACK = (0x00, 0x00, 0x00)     # $0F

# (shadow, body, light) per cover.
NES_COLORS = ((0x54, 0x54, 0x54), (0x98, 0x96, 0x98), (0xEC, 0xEE, 0xEC))      # $00 $10 $30
FAMICOM_COLORS = ((0x54, 0x04, 0x00), (0x98, 0x22, 0x20), (0xEC, 0xB4, 0xB0))  # $06 $16 $36
DENDY_COLORS = ((0x78, 0x3C, 0x00), (0xD4, 0x88, 0x20), (0xE4, 0xC4, 0x90))    # $17 $27 $37 (the NES palette has no saturated yellow)


class Canvas:
    def __init__(self, colors):
        self.px = [[BLACK] * SIZE for _ in range(SIZE)]
        self.shadow, self.body, self.light = colors

    def fill(self, x0, y0, x1, y1, color):
        """Inclusive rectangle."""
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                self.px[y][x] = color

    def set(self, x, y, color):
        self.px[y][x] = color


def draw_note(c, ax, ay, color):
    """Beamed eighth-note pair; (ax, ay) is the left head's center.
    Spans x ax-4..ax+19, y ay-22..ay+4."""
    for hx, hy in ((ax, ay), (ax + 15, ay - 4)):
        for y in range(hy - 4, hy + 5):
            for x in range(hx - 4, hx + 5):
                if (x - hx) ** 2 + (y - hy) ** 2 <= 18:
                    c.set(x, y, color)
    c.fill(ax + 3, ay - 18, ax + 4, ay - 1, color)
    c.fill(ax + 18, ay - 22, ax + 19, ay - 5, color)
    for x in range(ax + 3, ax + 20):
        top = round(ay - 18 - 4 * (x - ax - 3) / 16)
        c.fill(x, top, x, top + 3, color)


def draw_label(c, x0, y0, x1, y1, frame):
    """Black label with 1px-rounded corners; frame=True adds a light outline."""
    if frame:
        c.fill(x0 - 1, y0 - 1, x1 + 1, y1 + 1, c.light)
        for x in (x0 - 1, x1 + 1):
            for y in (y0 - 1, y1 + 1):
                c.set(x, y, c.body)
    c.fill(x0, y0, x1, y1, BLACK)
    for x in (x0, x1):
        for y in (y0, y1):
            c.set(x, y, c.light if frame else c.body)


def nes():
    """Gray cartridge: ridged grip on the left, label right, arrow below."""
    c = Canvas(NES_COLORS)
    bx0, bx1, by0, by1 = 16, 111, 18, 109
    wing_y1 = 90
    lx0, lx1 = 21, 106
    notches = ((21, 25), (102, 106))

    def silhouette(x, y):
        """True for pixels of the cartridge itself (the app icon's opaque area)."""
        if any(x0 <= x <= x1 and by0 <= y <= by0 + 1 for x0, x1 in notches):
            return False
        return ((bx0 <= x <= bx1 and by0 <= y <= wing_y1)
                or (lx0 <= x <= lx1 and wing_y1 < y <= by1))
    c.silhouette = silhouette

    c.fill(bx0, by0, bx1, wing_y1, c.body)
    c.fill(lx0, wing_y1 + 1, lx1, by1, c.body)
    c.fill(bx0, by0, bx1, by0, c.light)
    c.fill(bx0, by0, bx0, wing_y1, c.light)
    c.fill(lx0, wing_y1 + 1, lx0, by1, c.light)
    c.fill(bx1, by0 + 1, bx1, wing_y1, c.shadow)
    c.fill(lx1, wing_y1 + 1, lx1, by1, c.shadow)
    c.fill(bx0 + 1, wing_y1, lx0 - 1, wing_y1, c.shadow)
    c.fill(lx1 + 1, wing_y1, bx1, wing_y1, c.shadow)
    c.fill(lx0 + 1, by1, lx1, by1, c.shadow)
    for x0, x1 in notches:
        c.fill(x0, by0, x1, by0 + 1, BLACK)
        c.fill(x0, by0 + 2, x1, by0 + 2, c.light)

    gx0, gx1 = 29, 47
    c.fill(gx0, by0, gx0, by1, BLACK)
    c.fill(gx1, by0, gx1, by1, BLACK)
    for y in range(23, 102):
        phase = (y - 23) % 5
        color = {0: c.light, 3: c.shadow, 4: BLACK}.get(phase)
        if color:
            c.fill(gx0 + 1, y, gx1 - 1, y, color)

    lab = (51, 21, 100, 84)
    draw_label(c, *lab, frame=False)
    c.fill(lab[0] + 1, lab[1] - 1, lab[2] - 1, lab[1] - 1, c.shadow)
    c.fill(lab[0] + 1, lab[3] + 1, lab[2] - 1, lab[3] + 1, c.light)
    draw_note(c, 66, 61, c.body)

    acx, ay0, ah = 66, 91, 6
    for i in range(ah):
        half = ah - 1 - i
        c.fill(acx - half, ay0 + i, acx + half, ay0 + i, c.shadow)
        if i > 0:
            c.set(acx - half, ay0 + i, c.light)
            c.set(acx + half, ay0 + i, c.light)
    c.set(acx, ay0 + ah - 1, c.light)
    return c


def famicom():
    """Red-brown cartridge: chamfered light top band, framed wide label."""
    c = Canvas(FAMICOM_COLORS)
    bx0, bx1, by0, by1 = 12, 115, 33, 95
    wing_y1 = 85
    lx0, lx1 = 20, 107

    c.fill(bx0, by0 + 2, bx1, wing_y1, c.body)
    c.fill(lx0, wing_y1 + 1, lx1, by1, c.body)
    # Top band, chamfered at both corners.
    for i, y in enumerate(range(by0, by0 + 5)):
        inset = max(0, 2 - i)
        c.fill(bx0 + inset, y, bx1 - inset, y, c.light)
    # Diagonal slots in the band corners.
    for i in range(4):
        c.set(bx0 + 3 + i, by0 + 1 + i, c.shadow)
        c.set(bx1 - 3 - i, by0 + 1 + i, c.shadow)
    c.fill(bx0 + 4, by0 + 5, bx0 + 4, wing_y1 - 1, c.light)
    c.fill(bx1 - 4, by0 + 5, bx1 - 4, wing_y1 - 1, c.light)
    # Bottom shadows under the wings and the lower part.
    c.fill(bx0, wing_y1, lx0 - 1, wing_y1, c.shadow)
    c.fill(lx1 + 1, wing_y1, bx1, wing_y1, c.shadow)
    c.fill(lx0, wing_y1 + 1, lx0, by1 - 1, c.light)
    c.fill(lx1, wing_y1 + 1, lx1, by1, c.shadow)
    c.fill(lx0, by1, lx1, by1, c.shadow)

    draw_label(c, 22, 44, 105, 78, frame=True)
    draw_note(c, 56, 70, c.light)
    return c


def dendy():
    """Yellow cartridge: ridges across the top, hatched window top-right."""
    c = Canvas(DENDY_COLORS)
    bx0, bx1, by0, by1 = 14, 113, 33, 94
    wing_y1 = 84
    lx0, lx1 = 21, 106

    c.fill(bx0, by0, bx1, wing_y1, c.body)
    c.fill(lx0, wing_y1 + 1, lx1, by1, c.body)
    for x, y in ((bx0, by0), (bx1, by0)):
        c.set(x, y, BLACK)
    c.fill(bx0 + 1, by0, bx1 - 1, by0, c.light)
    c.fill(bx0, by0 + 1, bx0, wing_y1, c.light)
    c.fill(bx1, by0 + 1, bx1, wing_y1, c.shadow)
    c.fill(bx0, wing_y1, lx0 - 1, wing_y1, c.shadow)
    c.fill(lx1 + 1, wing_y1, bx1, wing_y1, c.shadow)
    c.fill(lx0, wing_y1 + 1, lx0, by1 - 1, c.light)
    c.fill(lx1, wing_y1 + 1, lx1, by1, c.shadow)
    c.fill(lx0, by1, lx1, by1, c.shadow)

    # Ridges: light line over a shadow line, every 3 rows; a short set
    # continues past the window on the right edge.
    for y in range(36, 45, 3):
        c.fill(bx0, y, 83, y, c.light)
        c.fill(bx0, y + 1, 83, y + 1, c.shadow)
        c.fill(109, y, bx1, y, c.light)
        c.fill(109, y + 1, bx1, y + 1, c.shadow)

    # Hatched window: parallelogram, left side slanted.
    wy0, wy1, wx1 = 35, 45, 107
    for y in range(wy0, wy1 + 1):
        x0 = 88 + (wy1 - y) // 2
        for x in range(x0, wx1 + 1):
            edge = y in (wy0, wy1) or x in (x0, wx1)
            if edge:
                c.set(x, y, c.shadow)
            else:
                c.set(x, y, c.light if (x + y) % 3 == 0 else c.body)
    c.fill(84, wy1 + 1, wx1, wy1 + 1, c.light)

    draw_label(c, 20, 49, 107, 79, frame=True)
    draw_note(c, 56, 72, c.light)
    return c


def encode_png(rows):
    """rows: equal-length lists of RGB or RGBA tuples."""
    channels = len(rows[0][0])
    raw = b"".join(b"\x00" + bytes(v for px in row for v in px) for row in rows)

    def chunk(kind, data):
        body = kind + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xFFFFFFFF)

    color_type = 6 if channels == 4 else 2
    png = b"\x89PNG\r\n\x1a\n"
    png += chunk(b"IHDR", struct.pack(">IIBBBBB", len(rows[0]), len(rows), 8, color_type, 0, 0, 0))
    png += chunk(b"IDAT", zlib.compress(raw, 9))
    png += chunk(b"IEND", b"")
    return png


# App icon: the NES cover cropped to the cartridge (96x96, cart at x 16-111,
# y 18-109) with a transparent background. Integer scale factors only, so
# the pixel art stays crisp at 96/192 and evenly box-filtered below that.
ICON_CROP = (16, 16, 96)        # x0, y0, size
ICON_SIZES = (16, 24, 32, 48, 96, 256)


def icon_image(c, size):
    x0, y0, crop = ICON_CROP
    rgba = [[c.px[y0 + y][x0 + x] + ((255,) if c.silhouette(x0 + x, y0 + y) else (0,))
             for x in range(crop)] for y in range(crop)]
    if size == 256:
        # 2x pixels centered with a 32px transparent margin.
        out = [[(0, 0, 0, 0)] * 256 for _ in range(256)]
        for y in range(192):
            for x in range(192):
                out[32 + y][32 + x] = rgba[y // 2][x // 2]
        return out
    if size >= crop:
        k = size // crop
        return [[rgba[y // k][x // k] for x in range(size)] for y in range(size)]
    k = crop // size
    out = []
    for y in range(size):
        row = []
        for x in range(size):
            block = [rgba[y * k + j][x * k + i] for j in range(k) for i in range(k)]
            a = sum(p[3] for p in block)
            if a == 0:
                row.append((0, 0, 0, 0))
                continue
            # Alpha-weighted average, so transparent pixels don't darken edges.
            rgb = tuple(round(sum(p[ch] * p[3] for p in block) / a) for ch in range(3))
            row.append(rgb + (round(a / len(block)),))
        out.append(row)
    return out


def write_ico(path, c):
    images = [encode_png(icon_image(c, size)) for size in ICON_SIZES]
    ico = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    for size, data in zip(ICON_SIZES, images):
        dim = 0 if size == 256 else size
        ico += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    path.write_bytes(ico + b"".join(images))


def main():
    root = Path(__file__).resolve().parent.parent.parent
    res = root / "nes_player" / "res"
    for name, draw in (("nes", nes), ("famicom", famicom), ("dendy", dendy)):
        out = res / f"default_cover_{name}.png"
        out.write_bytes(encode_png(draw().px))
        print(f"Wrote {out}")
    ico = root / "nsf_converter" / "NSF2NES.Gui" / "Assets" / "app.ico"
    ico.parent.mkdir(exist_ok=True)
    write_ico(ico, nes())
    print(f"Wrote {ico}")


if __name__ == "__main__":
    main()
