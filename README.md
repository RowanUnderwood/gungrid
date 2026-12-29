# GunGrid

RTS prototype: loot modules, assemble units on a grid, and fight an AI with them. MIT license.

## Play
Run `build/windows-x64/GunGrid.exe`. **Design Arena** unlocks every module so you can design units and fight them at once. **Skirmish vs AI** is the full game. Controls are under *How to play* and on the pause screen.

Every skirmish writes a log to `playtests/`. The `.md` file is a short summary to read or hand to an assistant; the `.jsonl` file can be replayed (see `docs/PLAYTEST.md`).

## Build
Everything stays inside this folder (see `CLAUDE.md`). `.tools/` holds the Godot 4.8 .NET editor, its export templates and the .NET 10 SDK; it is not in git.

```bash
. tools/env.sh                                   # always first
dotnet test sim/GunGrid.Sim.Tests                # rules
dotnet build game/GunGrid.csproj                 # game
.tools/godot/Godot_v4.8-stable_mono_win64.exe --path game
bash tools/export.sh                             # Windows x64, Linux x64, Windows ARM64 into build/
```

## Test without playing
```bash
dotnet run -c Release --project sim/GunGrid.Headless -- batch 300 1 build/b.jsonl   # AI against AI
python tools/playtest/report.py build/b.jsonl                                       # balance table
dotnet run -c Release --project sim/GunGrid.Headless -- siege 60                    # AI against idle units on the high ground
dotnet run -c Release --project sim/GunGrid.Headless -- serve                       # bridge; see docs/PROTOCOL.md
dotnet run -c Release --project sim/GunGrid.Headless -- replay playtests/FILE.jsonl # run a logged match again
python tools/playtest/client.py 1                                                   # scripted player over the bridge
python tools/shots.py name --scene=game --seconds=120 --autoplay                    # screenshot + palette check
.tools/godot/Godot_v4.8-stable_mono_win64_console.exe --path game -- --scene=ui     # interface test
```
`--scene=stress` runs 200 units with over 2,000 projectiles and prints frame times. `tools/shots.py` needs Pillow.
