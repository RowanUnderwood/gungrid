# Playtest notes, 27 December 2026 (second pass)

## Match logs
Each skirmish and multiplayer match writes two files to `playtests/`, updated every 30 seconds:
- **`DATE-SEED.md`**: summary of about 4,000 characters. Income, bank, cap, army and workers over time, events, the largest fights with value lost, results per design, purchases, idle worker time, time in the designer. Read this first.
- **`DATE-SEED.jsonl`**: seed and every command. `GunGrid.Headless replay FILE` runs the match again and checks it against the recording. `--from 300 --to 330` prints that window in detail.

The summary also names the controls of each player (*Mouse and keyboard*, *Xbox controller*, *PS5 controller*, *Steam Deck controls*) with their share of the match, the game version, all systems, LAN, VPN or internet, ping, and waits. In the `.jsonl` these are lines with `n`: what happened, for which side, on which tick. In multiplayer all computers write the same files. Only when a player leaves or the line breaks do the last ticks differ, as the guest is always a little behind.

The first line of the `.jsonl` also holds the map and each player's side, damage factor and start (`boost` in logs before 0.2.0), and a surrender is an ordinary command, so both are repeated.

A replay is exact only on the same rules, on any system. Each log stores a fingerprint of the rules and the replay warns when it differs.

## Results from automated matches
| Check | Result |
|---|---|
| 1,000 AI-vs-AI matches | 488 : 496 by side, 16 undecided at 35 minutes (1.6%), median 11.0 minutes |
| Tier 2 / Tier 3 reached (median) | 3.5 / 7.0 minutes |
| Income, full main base without outposts | about 670 per minute |
| Same 300 seeds twice | Identical results and state hashes |
| Player who does nothing (8 seeds) | Always loses: 5.6 to 10.9 minutes, and once 30.5 (seed 1) |
| Scripted player, one fixed design, no looting (3 seeds) | AI won 2 (10 and 31 minutes), 1 undecided at 40 |
| 200 units, up to 2,674 projectiles, RTX 5090 desktop | 1.0 ms average, 1.9 ms worst, no frame over 16.7 ms in 10 seconds |

Use by winners divided by use by losers, over 1,000 matches: Railgun 1.32, Chain 1.21 and Range 1.21 are highest; Crossfire 0.86 and Flamer 0.90 lowest; Siege Anchor 0.98, Sensor Mast 1.04. Correlation only.

## Found and fixed in this pass
- **One side earned 10% more.** Positions on whole numbers were rounded down when finding a path, which pointed the two mirrored sides at different tiles. A test now compares both sides.
- Diagonal steps next to ramps were blocked on one side of the map only.
- Two of the four river fords were closed by the map mirroring, so attacks had fewer routes than intended.
- Range Extender worked on the gun, but units with mixed guns walked in to their shortest range. That is now the rule on purpose: a unit closes in until every gun on its firing side reaches, unless it holds position.
- Chain and Homing did nothing on Howitzer shells. Acid damage was overstated in the designer.

## Third pass, 29 December 2026
Same 300 seeds before and after (instant modules, ambush bonus, AI Detectors and sneaking): wins by side 153 : 137 before, 142 : 147 after; undecided 10 and 11; median 10.4 and 10.1 minutes. AI against a held plateau, 60 seeds: broken 54 before, 55 after.

Not judged by a person: how sneaking feels, the size of the ambush bonus, the difficulty levels.

## Controller pass, 29 December 2026
- Shots at and by flyers are drawn along their real height. The 300 seeds used before end identically, with the same state hashes.
- New units and the hero join group 1; units put into another group leave it.
- Controller support is tested with made-up controller events (`--scene=pad`, also part of `--scene=ui`). Stress test on a Steam Deck unchanged: about 2.3 ms average.
- Not tried by hand yet: Deck controls and touchpads through Steam, real Xbox and PS5 controllers (cable and Bluetooth), rumble, pointer speed, a whole match without mouse and keyboard.

## Multiplayer pass, 30 December 2026
- Matches recorded on Linux x64 replay exactly on Windows x64, Windows ARM64 and Linux ARM64. Sine, arctangent and powers had to be replaced for it, so logs from before no longer replay. The 300 seeds: wins by side 145 : 148, median 10.5 minutes, as before.
- Two copies of the game on one computer play, pause, surrender and start again (`tools/nettest.sh`).
- Not tried yet: how lag feels, controller against mouse between people.
- 31 December: a match through the router and back works (`ROUTER=1 bash tools/nettest.sh`, 7 to 10 ms), and so does one over the internet with the guest on a phone hotspot. The test found that the game could quit before it had closed the port, because it searched for the router again first.
- 31 December: the Windows ARM64 build runs without problems on a real computer (NVIDIA RTX Spark laptop). It was the guest in the hotspot match, against a Steam Deck (Linux x64) as host. Before, ARM was only tested on GitHub's build machines.
- 31 December: the update to 0.1.4 from the main menu worked on four real computers: Steam Deck, RTX Spark laptop (Windows ARM64), Lenovo ThinkPad T450 (LMDE 7, Cinnamon) and Asus G750JZA (Pop!_OS 24.04).

## Defence pass, 31 December 2026
From the first match between two people (seed 49958, 30 minutes): armies were lured off in pieces, and buildings fell unnoticed. Neither player had used HOLD, and "under attack" was shown only with a controller.
- Bait test, eight idle units against one fast unit and a trap of twelve: before, most designs lost 3 to 8 of the 8 and went up to 10 tiles from their post. Now 0 to 1 and at most 6.7 tiles, including the run-out. Railguns lost 0 and 3 before, 0 now.
- 300 AI matches: wins by side 141 : 151, 8 undecided, median 11.9 minutes (before 145 : 148, 7, 10.5). Depot health is not the reason for the longer matches: with 400 the median is the same.
- 60 sieges of a held plateau: broken 54 (before 55).
- Not judged by a person yet: whether baiting still works, whether warnings come in time or too often, how running workers feel. The main base (1,800 health) still falls in seconds to a large army.

## Four players, 31 December 2026
- One against one is unchanged: the same 300 seeds give the same results as in 0.1.4.
- 2 v 2, 300 AI matches: 125 : 154 by side, 21 undecided. Free-for-all, 500 matches: wins by corner 118, 118, 106, 120, 38 undecided; the first player is out after about 7 minutes.
- One AI alone, by damage factor x1, 1.25, 1.5, 2: against two it won 11, 28, 39 and 66%; against three 6% with x1.5 and 28% with x2.
- Load on a Steam Deck: four AIs take 0.2 ms per tick on average and 15 ms at worst, eight take 0.5 and 21 ms. A tick may take 33 ms. The game drew 800 units in 7.4 ms on average, 14.5 at worst.
- Four copies on one Steam Deck, with windows, played to the end with identical logs. Leaving, AI takeover, chat, pause and surrender in teams are part of `PLAYERS=4 tools/nettest.sh`.
- First match by a person (seed 53554, 2 v 2 with an AI team mate, both at x2 damage): won at 6:56. The team mate built 20 units to the player's 10.
- First match on four real computers (seed 78005, free-for-all on Vesta Cross, LAN): one with Windows x64, a Steam Deck and two with Linux x64. It ran for 62:25 with a ping of 4 ms on average, 57 at worst, and one wait of 0.5 s for each guest.
- That match showed that the hero kept using gear that was taken off the grid but not saved. Since 0.2.1 the gear is put on when the player leaves the hero's grid. Confirmed by hand.
- The update from 0.2.0 to 0.2.1 from the main menu worked on all the test computers.
- Not tried yet: how the map and the AI team mate feel, chat with Steam's keyboard, flicker on the new map.

## Medic and Time Bubble, 1 January 2027
Armies of equal cost, five guns, two bodies, 5 to 20 fighters, 720 fights each (`GunGrid.Headless support 12`). Share won against guns only:

| | One per five fighters, without guns | The same with two modules | On every gun unit |
|---|---|---|---|
| Repair Beam | 63% | 84% | 43% |
| Time Bubble | 61% | 51% | 46% |

- So a specialist pays and putting the module on everything does not. Two Repair Beams on one medic are the strongest choice; watch whether that is too much.
- In fights of 30 seconds or more the charge always ran out, in those under 10 seconds in 18% (medic) and 43% (bubble).
- With both modules left out of the loot, the 300 reference seeds ended exactly as in 0.2.1.
- 900 AI duels: 439 : 438 by side, 23 undecided, median 11.4 minutes (before 141 : 151 of 300, 8, 11.9). 300 matches 2 v 2: 138 : 149, 13 undecided (before 125 : 154, 21). Sieges broken: 55 of 60 (before 54).
- First match with 0.3.0 on four computers (seed 65206, free-for-all on Vesta Cross, LAN, one person playing): 22:38, ping 3 ms on average, 16 at worst, no waits. Eleven Repair Beam scouts healed 2,900 health.
- That match showed two faults, fixed in 0.3.1: a bunker with Self-Replicator could make its copy before it was built, and at the maximum module cap of 200 the message still asked for more depots.
- 0.3.1 works on all the test computers.
- Not judged by a person yet: whether beam and ring are clear in a crowd, and whether the abilities feel right without a button.

## Open
- The interface test that sometimes failed is fixed (1 January 2027); the faults were in the test, not in the game. Slow frames let an enemy fire before the check, and the real mouse moved the pointer during the test's clicks. The test now counts frames and hears only its own input. It passes at 9 frames per second and with `--stray=2`, which moves the mouse at random.
- Not judged by a person: edge scrolling feel, economy pace, AI difficulty.
- Linux build on a Steam Deck (LCD, docked, 29 December 2026): interface test passes; 200 units, up to 2,522 projectiles, 2.5 ms average, 5.9 ms worst. Not tried: Gaming Mode, built-in screen.
- The AI can still need long to break a passive opponent on some seeds (seed 1: 30.5 minutes).
