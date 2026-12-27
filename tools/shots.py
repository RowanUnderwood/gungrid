"""Take test screenshots and check that the world only uses the 16 palette colours.

    python tools/shots.py name --scene=game --seconds=60 ...      (several shots: separate with +)
"""
import pathlib
import subprocess
import sys
from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
GODOT = ROOT / ".tools/godot/Godot_v4.8-stable_mono_win64_console.exe"
OUT = ROOT / "build/shots"
PALETTE = {(r, g, b) for v in (0, 0x55) for r in (v, v + 0xAA) for g in (v, v + 0xAA) for b in (v, v + 0xAA)} | {(0xAA, 0x55, 0)}
UI_GREY = {(51, 51, 51)}

OUT.mkdir(parents=True, exist_ok=True)
runs, cur = [], []
for a in sys.argv[1:]:
    if a == "+":
        runs.append(cur); cur = []
    else:
        cur.append(a)
runs.append(cur)
for name, *args in runs:
    path = OUT / f"{name}.png"
    path.unlink(missing_ok=True)
    r = subprocess.run([GODOT, "--path", ROOT / "game", "--", f"--shot={path.as_posix()}", *args], capture_output=True, text=True, timeout=180)
    bad = [l for l in (r.stdout + r.stderr).splitlines() if "ERROR" in l or "Exception" in l or "stress" in l or l.strip().startswith("at ")]
    print("\n".join(bad[:15]))
    if not path.exists():
        print(name, "no picture"); continue
    im = Image.open(path).convert("RGB")
    off = [(n, c) for n, c in im.getcolors(1 << 20) if c not in PALETTE | UI_GREY]
    print(name, im.size, "off-palette:", sorted(off, reverse=True)[:5] or "none")
    im.resize((im.width * 2, im.height * 2), 0).save(OUT / f"{name}@2.png")
