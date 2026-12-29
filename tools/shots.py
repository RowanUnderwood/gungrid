"""Take test screenshots and check that the world only uses the 16 palette colours.

    python tools/shots.py name --scene=game --seconds=60 ...      (several shots: separate with +)
"""
import os
import pathlib
import subprocess
import sys
from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parent.parent
EDITOR = "Godot_*_mono_linux.x86_64" if sys.platform == "linux" else "Godot_*_mono_win64_console.exe"
GODOT = max((p for p in (ROOT / ".tools/godot").rglob(EDITOR) if p.is_file()), default=None)
OUT = ROOT / "build/shots"
DOTNET = ROOT / ".tools/dotnet"
ENV = dict(os.environ)
if DOTNET.is_dir():  # so it also works without tools/env.sh
    ENV.update(DOTNET_ROOT=str(DOTNET), PATH=f"{DOTNET}{os.pathsep}{ENV['PATH']}")
PALETTE = {(r, g, b) for v in (0, 0x55) for r in (v, v + 0xAA) for g in (v, v + 0xAA) for b in (v, v + 0xAA)} | {(0xAA, 0x55, 0)}
UI_GREY = {(51, 51, 51)}

if GODOT is None:
    sys.exit("No Godot editor for this system under .tools/godot")
if not (ROOT / "game/.godot/mono/temp/bin/Debug/GunGrid.dll").exists():
    sys.exit("Build the game first: dotnet build game/GunGrid.csproj")  # without it the editor waits forever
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
    r = subprocess.run([GODOT, "--path", ROOT / "game", "--", f"--shot={path.as_posix()}", *args], capture_output=True, text=True, timeout=180, env=ENV)
    bad = [l for l in (r.stdout + r.stderr).splitlines() if "ERROR" in l or "Exception" in l or "stress" in l or l.strip().startswith("at ")]
    print("\n".join(bad[:15]))
    if not path.exists():
        print(name, "no picture"); continue
    im = Image.open(path).convert("RGB")
    off = [(n, c) for n, c in im.getcolors(1 << 20) if c not in PALETTE | UI_GREY]
    print(name, im.size, "off-palette:", sorted(off, reverse=True)[:5] or "none")
    im.resize((im.width * 2, im.height * 2), 0).save(OUT / f"{name}@2.png")
