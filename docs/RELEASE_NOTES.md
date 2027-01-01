Prototype for playtesting. **All players of a multiplayer match need the same version.**

| Your computer | Download |
|---|---|
| Windows | `windows-x64.zip` |
| Windows on ARM (Snapdragon) | `windows-arm64.zip` |
| Linux, Steam Deck | `linux-x64.tar.gz` |

How to install, how to play together and how to send match logs: see the [README](https://github.com/RowanUnderwood/gungrid#install).

New in 0.4.0:
- Tiled ground art in the strict 16-colour Tandy palette, with distinct biomes for Ceres Cut (volcanic basalt and iron slag) and Vesta Cross (brutalist concrete and moss).
- Separate panel textures for each building type (Command Base, Factory, Supply Depot and Shop), tinted to each player's colour. Units stay untextured for combat readability.
- Redesigned Command Base: an asymmetric HQ compound with an octagonal reactor core, bridge visor, loading bay, comms spire and sensor annex.
- Explored fog now darkens terrain through the palette instead of blacking out pixels in a dither; scrolling returns to 1-pixel steps for LCD testing on laptops and Steam Deck.
- Use *Check for updates* in the main menu to update. Everybody in a multiplayer match needs the same version.

New in 0.3.1:
- A bunker with Self-Replicator makes its first copy only after it has been built. Before, the time already ran on the building site.
- At the maximum module cap of 200 the message says so, instead of asking for more depots.
- Everybody in a multiplayer match has to update.

New in 0.3.0:
- Repair Beam, a new passive: its unit heals hurt units near by, but cannot fire meanwhile. Build a medic without guns; it stays behind your army.
- Time Bubble, a new passive: slows enemies and their shots around its unit, and weakens those shots.
- Both work by themselves, run empty in a longer fight and recharge slowly. A bar above the unit shows what is left.
- The AI builds medics too.
- Everybody in a multiplayer match has to update. Match logs from older versions no longer replay exactly.

New in 0.2.1:
- Hero gear is put on when you leave the hero's grid, also without the button, which now says EQUIP. Before, parts taken off looked gone, but the hero kept using them until you pressed SAVE.
- To get this version from 0.1.3 or later, use *Check for updates* in the main menu. Everybody in a multiplayer match has to update.

New in 0.2.0:
- Multiplayer for two to four: two against two, free-for-all, or together against the AI. The host sets sides, colours and damage in the new lobby and can give any seat to the AI.
- A second map for it, Vesta Cross, with four bases.
- *Teams and free-for-all* in the main menu: the same matches against the AI alone, with an AI as team mate.
- Team mates see what the others see. A side loses with its last main base; until then a player without one fights on.
- When a guest leaves a match of three or more, the AI takes over and the match goes on.
- Damage of x1.25, x1.5 or x2 for a weaker player, visible to everybody in the lobby.
- Chat: Enter to the team, Shift+Enter to everybody. H, or a press on the left stick, opens quick messages such as ATTACK HERE and HELP ME, which AI team mates follow.

New in 0.1.4:
- *Open the port for me* now closes the port again when you quit right after hosting. Before, it could stay open on the router. If you used it in an older version, look for a leftover "GunGrid" rule for port 7780 in your router and remove it.
- From 0.1.3, *Check for updates* installs this version. From older versions, install it by hand.

New in 0.1.3:
- *Check for updates* in the main menu: the game downloads the newest version, puts it in place and restarts. This version still has to be installed by hand.

New in 0.1.2, from the first playtest:
- Idle units no longer run after every enemy they see. They stay near their post, and nearby members of their control group help.
- HOLD (D): stand and fire, never chase. It lights up while it is on.
- Warnings when something is attacked or enemies come near your buildings, now also with mouse and keyboard. Tab goes there.
- Workers run from expansions under threat and come back by themselves. Depots have twice the health.
- Versions cannot play each other, so both players need to update.

New in 0.1.1:
- The ground should flicker less while scrolling on laptop screens. The fix was only active on the Steam Deck before.

New in 0.1.0:
- Multiplayer for two over a local network or the internet, on any mix of these systems, with mouse and keyboard or controller.
- Match logs name the controls, system and connection of both players.
- Optional: *Settings > Play data* can send your match logs to the developer. Off unless you turn it on.
