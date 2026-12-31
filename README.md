# GunGrid

RTS prototype: loot modules, assemble units on a grid, and fight an AI or another player with them. MIT license.

## Install
Get the newest version from the **[Releases page](https://github.com/RowanUnderwood/gungrid/releases)** (under *Assets*). Nothing else is needed. Unpack it to a folder of your own, such as Documents or the desktop, not *Program Files*: the game keeps its settings and match logs beside itself.

| Computer | File | Start |
|---|---|---|
| Windows | `...-windows-x64.zip` | Right-click the zip, *Extract All*, then `GunGrid.exe` |
| Windows on ARM (Snapdragon) | `...-windows-arm64.zip` | The same |
| Linux | `...-linux-x64.tar.gz` | Unpack, then `GunGrid.x86_64` |
| Steam Deck | `...-linux-x64.tar.gz` | See below |

**"Windows protected your PC"** appears because the game is not signed. Choose *More info*, then *Run anyway*. If you would rather not, build it yourself (see *Build*).

**Steam Deck:** in desktop mode, download the file, right-click it and choose *Extract*. In Steam: *Games > Add a Non-Steam Game > Browse*, pick `GunGrid.x86_64`. Then start it from Steam, also in Gaming Mode; started any other way, the controls act as a mouse. Pick the *Gamepad with Mouse Trackpad* layout if you want the touchpad as a pointer.

**New version:** *Check for updates* in the main menu (from 0.1.3 on) downloads the newest version, puts it in place and restarts the game. Settings and match logs stay. The game asks GitHub only when you press it. By hand: unpack the new version over the old one.

## Play
**Skirmish vs AI** is the full game. **Multiplayer** is the same against another player. **Design Arena** unlocks every module so you can design units and fight them at once. Controls are under *How to play* and in the menu during a match. F11 switches full screen.

### Multiplayer
Two players, any mix of Windows, Windows on ARM, Linux and Steam Deck, mouse or controller. **Both need the same version**, shown at the bottom left of the menu.

**Same network:** one chooses *Multiplayer > Host a game*, the other *Join a game* and picks it from the list. If it is not listed, type the address the host sees. Then both press *Ready*. Allow GunGrid through the firewall if the system asks; on Windows tick *Private networks*.

**Over the internet,** the host has to let the other player in:
1. *Host a game*, then **Open the port for me**. If your router allows it, the game shows the address to pass on, and you are done.
2. Otherwise open your router's settings, usually at the address of your gateway such as `192.168.0.1`, and find *port forwarding*. Forward **TCP port 7780** to the address the game shows for your computer.
3. Look up your internet address (search for "what is my IP") and give it to the other player, who types it under *Join a game*. Give it only to people you know, and remove the rule when you are done.

**It does not connect?** Some providers share one address between many customers (CGNAT), and then no forwarding helps. Let the other player host, or both install a VPN such as [Tailscale](https://tailscale.com) and use the address it gives the host. Port 7780 taken? *Change port*, and add it to the address: `192.168.0.12:7790`.

Pausing stops the match for both, and either can go on. There is no slow-mo. If the connection breaks for 15 seconds, the match ends without a winner. The connection is not encrypted.

### Match logs
Every skirmish and multiplayer match writes a log to the `playtests` folder beside the game. The `.md` file is a short summary; the `.jsonl` file can be replayed (see `docs/PLAYTEST.md`). In multiplayer both computers get the same files. They hold every order, the names entered, the systems, the controls used and the ping.

**Sending them:** *Settings > Play data* can send each log to the developer when a match ends. It is off unless you turn it on, and greyed out in versions that have no address to send to. Against other players, their name and orders are included.

**By hand:** *Settings > Play data > Open log folder*. Attach the newest `.md` and `.jsonl` files to a mail or message to whoever invited you to test. Please do not post logs publicly if they contain another player's name.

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

## Build
Everything stays inside this folder (see `CLAUDE.md`). `.tools/` holds the Godot 4.8 .NET editor for your system (`tools/env.sh` finds it and sets `$GODOT`), its export templates and the .NET 10 SDK; it is not in git.

```bash
. tools/env.sh                                   # always first
dotnet test sim/GunGrid.Sim.Tests                # rules
dotnet test sim/GunGrid.Net.Tests                # multiplayer
dotnet build game/GunGrid.csproj                 # game
"$GODOT" --path game
bash tools/export.sh                             # Windows x64, Linux x64, Windows ARM64 into build/
bash tools/export.sh linux-x64                   # only one of them
```

**Releases:** raise `config/version` in `game/project.godot`, update `docs/RELEASE_NOTES.md`, commit, then push a tag with the same number (`git tag v0.1.0 && git push origin v0.1.0`). GitHub tests, builds, plays a match with each download and publishes.

## Test without playing
```bash
dotnet run -c Release --project sim/GunGrid.Headless -- batch 300 1 build/b.jsonl   # AI against AI
python tools/playtest/report.py build/b.jsonl                                       # balance table
dotnet run -c Release --project sim/GunGrid.Headless -- siege 60                    # AI against idle units on the high ground
dotnet run -c Release --project sim/GunGrid.Headless -- bait                        # what a bait costs idle units
dotnet run -c Release --project sim/GunGrid.Headless -- serve                       # bridge; see docs/PROTOCOL.md
dotnet run -c Release --project sim/GunGrid.Headless -- replay playtests/FILE.jsonl # run a logged match again
python tools/playtest/client.py 1                                                   # scripted player over the bridge
python tools/shots.py name --scene=game --seconds=120 --autoplay                    # screenshot + palette check
"$GODOT" --path game -- --scene=ui                                                  # interface test
bash tools/nettest.sh 60                                                            # multiplayer match between two copies of the game
ROUTER=1 bash tools/nettest.sh 60                                                   # the same through your router and its public address
python tools/updatetest.py UNPACKED_GAME PACKAGE                                     # update a real build through its menu
"$GODOT" --path game -- --scene=pad                                                 # its controller part only
```
`--scene=stress` runs 200 units with over 2,000 projectiles and prints frame times. `tools/shots.py` needs Pillow. `--pad=xbox|ps5|deck` with `--at=X,Y` or `--wheel=commands|general|groups|designer --pick=0..7` shows the controller interface. Button pictures: Kenney's Input Prompts Pixel 16x (CC0), made with `tools/glyphs.py`.
