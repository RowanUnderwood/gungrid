# GunGrid

RTS prototype: loot modules, assemble units on a grid, and fight an AI with them. MIT license.

## Play
Run `build/windows-x64/GunGrid.exe`, or `build/linux-x64/GunGrid.x86_64` on Linux. It starts full screen on a Steam Deck; F11 switches. **Design Arena** unlocks every module so you can design units and fight them at once. **Skirmish vs AI** is the full game. Controls are under *How to play* and on the pause screen.

Every skirmish writes a log to `playtests/`. The `.md` file is a short summary to read or hand to an assistant; the `.jsonl` file can be replayed (see `docs/PLAYTEST.md`).

### Controller
Xbox, PS5 and Steam Deck controls work, with matching button pictures. PS5 and Deck buttons sit in the same places as the Xbox ones named here.

| Button | In a match | In the designer |
|---|---|---|
| Left stick, right stick | Pointer; scroll (with LT: zoom) | Pointer; scroll the parts |
| A | Select. Twice: same type. Hold and move: box | Pick up, place |
| X | Move, attack, gather, open, rally | Remove a part |
| Y | Attack-move | Save |
| B | Back, deselect | Drop, close |
| LB, RB | All fighters, those on screen. Twice: go there | Turn a part |
| RT (hold) | Command wheel for the selection; menu wheel without one | Tool wheel |
| LT (hold) | Add to the selection, queue orders, place several | |
| LT + RT | Group wheel | |
| D-pad | Hero, idle worker, base and factories, last attack | Step between buttons, also in every menu |
| View, Menu | Designer, pause. LT + View: shop | Close |

On a wheel: point with a stick and let go of RT, or press A to do it and stay. New units and the hero join group 1, the main army; they leave it when put into another group.

**Steam Deck controls need Steam.** Started from the desktop, Steam turns them into a mouse and keys. Add `GunGrid.x86_64` in Steam under *Games > Add a Non-Steam Game*, start it from there, and choose the *Gamepad with Mouse Trackpad* layout if you want the touchpad as a pointer.

## Build
Everything stays inside this folder (see `CLAUDE.md`). `.tools/` holds the Godot 4.8 .NET editor for your system (`tools/env.sh` finds it and sets `$GODOT`), its export templates and the .NET 10 SDK; it is not in git.

```bash
. tools/env.sh                                   # always first
dotnet test sim/GunGrid.Sim.Tests                # rules
dotnet build game/GunGrid.csproj                 # game
"$GODOT" --path game
bash tools/export.sh                             # Windows x64, Linux x64, Windows ARM64 into build/
bash tools/export.sh linux-x64                   # only one of them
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
"$GODOT" --path game -- --scene=ui                                                  # interface test
"$GODOT" --path game -- --scene=pad                                                 # its controller part only
```
`--scene=stress` runs 200 units with over 2,000 projectiles and prints frame times. `tools/shots.py` needs Pillow. `--pad=xbox|ps5|deck` with `--at=X,Y` or `--wheel=commands|general|groups|designer --pick=0..7` shows the controller interface. Button pictures: Kenney's Input Prompts Pixel 16x (CC0), made with `tools/glyphs.py`.
