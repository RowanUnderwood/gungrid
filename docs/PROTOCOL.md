# Playtest bridge

`dotnet run -c Release --project sim/GunGrid.Headless -- serve 7777` listens on 127.0.0.1 only. Send one JSON object per line and read one JSON line back. Time passes only on `step`, so runs repeat exactly.

| Request | Effect |
|---|---|
| `{"op":"reset","seed":1,"arena":false,"sides":[0,1],"map":"Ceres Cut","bots":[1],"boost":[1,1]}` | New game. `sides` has the side of each player, so `[0,0,1,1]` is two against two; more than two players need the map `Vesta Cross`. `bots` lists the players run by the built-in AI, `boost` is a damage factor for each player. `team` in the other requests is a player. Replies with the map's known locations |
| `{"op":"observe","team":0}` | Everything that team can see |
| `{"op":"command","team":0,"commands":[...]}` | Queue commands for the next tick |
| `{"op":"step","team":0,"n":30}` | Advance `n` ticks (30 per second). Returns messages shown to that team |
| `{"op":"result"}` | Winner, length, state hash and statistics |
| `{"op":"modules"}` | Module data |
| `{"op":"quit"}` | Stop the server |

Replies carry `"ok": true`, or `"ok": false` with `error`. `winner` is a side, -1 while playing and 8 for a draw.

## Commands
Fields: `type`, `units` (ids), `target` (id), `x`, `y`, `arg`, `text`, `grid`, `layout`, `queue`. Types are listed in `sim/GunGrid.Sim/Commands.cs`. Invalid commands are ignored; most explain why through a message.

- `build`: `units` workers (the least busy one takes it), `text` is `depot`, `factory1` or `turret` (with `arg` = design id), `queue` to add it to the list
- `upgrade`: `units` factories, to the next tier; `cancelQueue` with `arg` -1 stops it and refunds
- `lock`: `units` with a Siege Anchor, `arg` 1 to lock and 0 to free
- Repair Beam and Time Bubble need no command. Own units that have them show what is left as `heal` (health) and `bubble` (seconds); designs show the full charge under the same names.
- `return`: `units` fall back to the nearest base or depot; those carrying modules take them to the main base
- `sneak`: `units` move to `x`, `y` together without firing and wait there for the next order
- `group`: `units` form control group `arg` (1 to 10); `target` 1 adds to it instead of replacing it. Idle members near each other help each other
- `surrender`: gives up. The side has lost once every person on it has; until then the AI may play on for this player
- `signal`: a quick message to the own side about `x`, `y`. `arg` 0 attack here, 1 help, 2 fall back, 3 on my way, 4 enemy here, 5 yes, 6 no, 7 thanks. AI team mates act on the first three
- `resurrect`: puts the hero in the main base queue
- `produce`: `units` factories, `arg` design id; goes to the factory that will finish first
- `saveDesign`: `grid` 4, 6 or 8, `layout` a list of `{uid, x, y, rot}`, `arg` an existing design id to replace it
- `equipHero`: like `saveDesign`, on the hero's 4x4 grid; the frame sits at (1,1) and is not listed
- `buy`: `arg` slot, `target` a Rogue shop id or 0 for the base shop
- `sell`: `arg` module uid

Grid directions: 0 front (up), 1 right, 2 rear, 3 left. A weapon with `rot` 0 fires forward.
