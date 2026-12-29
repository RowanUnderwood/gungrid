"""Build game/assets/glyphs.png, the controller buttons, from Kenney's "Input Prompts Pixel 16x" (CC0).

    python tools/glyphs.py path/to/tilemap_packed.png

One row per controller family and one column per button, both in the order of the enums in game/src/Glyphs.cs.
Colours are reduced to the game's 16.
"""
import pathlib
import sys
from PIL import Image

OUT = pathlib.Path(__file__).resolve().parent.parent / "game/assets/glyphs.png"
LIME = (0x55, 0xFF, 0x55)
PALETTE = [(r, g, b) for v in (0, 0x55) for r in (v, v + 0xAA) for g in (v, v + 0xAA) for b in (v, v + 0xAA)] + [(0xAA, 0x55, 0)]
PALETTE.remove((0xAA, 0xAA, 0))  # not one of the 16
# A B X Y  LB RB LT RT  View Menu  LS RS R3  Pad Up Right Down Left Sideways. (column, row); a list is drawn on top of each other.
STICKS, PADS = [(15, 12), (15, 14), (16, 14)], lambda row: [(0, row), (1, row), (2, row), (3, row), (4, row), (5, row)]
SHOULDERS = [(19, 18), (20, 18), (17, 18), (18, 18)]
ROWS = [
    [(4, 0), (5, 0), (6, 0), (7, 0), (9, 16), (10, 16), (7, 16), (8, 16), (4, 18), (5, 18), *STICKS, *PADS(1)],
    [[(23, 16), (24, 16)], [(19, 16), (20, 16)], [(21, 16), (22, 16)], [(17, 16), (18, 16)], *SHOULDERS, (17, 20), (20, 22), *STICKS, *PADS(7)],
    [(13, 0), (14, 0), (15, 0), (16, 0), *SHOULDERS, (4, 18), (5, 18), *STICKS, *PADS(1)],
]

sheet = Image.open(sys.argv[1]).convert("RGBA")
out = Image.new("RGBA", (16 * len(ROWS[0]), 16 * len(ROWS)))
for y, row in enumerate(ROWS):
    for x, tiles in enumerate(row):
        for c, r in tiles if isinstance(tiles, list) else [tiles]:
            t = sheet.crop((c * 16, r * 16, c * 16 + 16, r * 16 + 16))
            out.alpha_composite(t, (x * 16, y * 16))
px = out.load()
for y in range(out.height):
    for x in range(out.width):
        r, g, b, a = px[x, y]
        if a < 200:
            px[x, y] = (0, 0, 0, 0)
            continue
        c = min(PALETTE, key=lambda p: (p[0] - r) ** 2 + (p[1] - g) ** 2 + (p[2] - b) ** 2)
        # Contrast: dark letters on the light buttons, black ones on Xbox's coloured four, whose A is green.
        if c == (0xAA,) * 3:
            c = (0x55,) * 3
        if y < 16 and x < 64:
            c = (0, 0, 0) if c == (0xFF,) * 3 else LIME if x < 16 and c != (0x55,) * 3 else c
        px[x, y] = (*c, 255)
out.save(OUT)
print(OUT, out.size)
