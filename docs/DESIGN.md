# Design as built

The brief is `../gungrid-game-design-prompt.md`. This lists what the prototype does and where it differs.

- **Grid:** a design is a connected set of modules on a 4x4, 6x6 or 8x8 grid (factory tier 1, 2, 3). Modules connect where connection points meet. Weapons fire away from the grid toward the side they face.
- **Connector groups:** a passive affects every weapon on the same connectors. The designer outlines the group under the mouse.
- **Facing:** units turn to use a better side only if it adds at least 25% DPS after turn time.
- **Workers:** four per node and side. Each one belongs to the nearest base or depot with explored nodes within 10 tiles and never moves to another site by itself; spare workers wait beside it. Buildings keep 2 tiles away from nodes.
- **Workers in danger:** at an expansion (over 14 tiles from the main base) they run toward the main base when an armed enemy in view comes within 7 tiles, and return after 5 quiet seconds. At the main base only a worker that was hit runs, so one raider cannot stop the whole income. An order gives them courage for 5 seconds; on STOP, HOLD or a move they never run. Depots have 800 health.
- **Idle units** start a fight only with enemies within their longest gun range + 1.5 tiles and follow at most 5 tiles from their post, so they cannot be lured away one by one. Against guns that far outrange them it is 9.
- **Groups help:** idle members of the same control group within 8 tiles join in, as long as the enemy stays where the unit that called can fight it. Calling them further made baiting work again (`GunGrid.Headless bait`). HOLD and SNEAK do not join.
- **Attack-moving units** go for everything in sight, but shoot workers only in passing. Chasing them takes an order.
- **Warnings** (screen only): what is under attack, and armed enemies within 12 tiles of a building or worker, when outside the view. Tab or D-pad right goes there.
- **Factories:** tiers 2 and 3 are upgrades (250/150 and 450/350). Higher tiers work 25% and 50% faster. Build time is the sum of the modules: body 6 s, weapon 4, passive 3, connector 2.
- **Ramps:** the lower half is open from the side, the upper half only from high ground.
- **High ground:** ground units cannot see up onto higher ground, so they cannot shoot at it either, unless a team mate sees it: a flyer, a unit on a ramp, or one with a Sensor Mast. Shots at ground units standing higher do 15% less damage. There is no bonus for shooting down.
- **Flyers in shops:** until the base shops (same offers for both sides) have offered a Flyer Chassis, its chance rises by 25% with every restock, up to certainty at minute 12. After that, normal odds. Rogue shops and chests are not affected.
- **Siege Anchor:** locks a walker or rover for +50% damage and +40% range. It gives no sight, so it needs a scout.
- **AI after a failed attack:** goes for outlying buildings it has seen; if there are none, it returns by another route, with other units, or stronger. It then saves for its new main design, buys the first Flyer Chassis or Sensor Mast on offer, and prefers designs with one if it died below high ground.
- **Cap:** body 1, weapon 2, passive 1, connector 0. Depots raise it.
- **Dismantling or changing a design:** removed modules come back at once; units already built stay, queued ones are refunded. The designer keeps one unsaved draft per design until the match ends. Hero gear needs no saving: it is put on when the player leaves the hero's grid.
- **Retreat:** units with loot go to the main base, all others to the nearest base or depot in a straight line.
- **Sneak:** a group with cloaks moves at the speed of its slowest unit and never fires, also when hit, then waits in ambush for the next order. Firing drops a cloak for 2 seconds, a hit for 1.
- **Ambush:** the first volley out of the cloak does 50% more damage, if the unit has not fired for 5 seconds and the target's side has not detected it.
- **AI and cloaks:** once cloaked units have fired in its sight, it buys the first Detector on offer and prefers designs with one. A wave made only of cloaked units sneaks.
- **Difficulty:** a factor on all damage the player deals: Normal 1, Easy 1.25, Very Easy 1.5. The AI is the same on every level. The designer shows figures without it.
- **Plans after a match:** every saved version of a design keeps its own results, since the AI replaces its designs many times in a match.
- **Abilities work by themselves.** New ones get no button unless there is a reason: the depth of the game is in the designer. SNEAK, HOLD and the Siege Anchor are orders and stay manual.
- **Repair Beam (Medic):** heals one unit, hero or worker of the own side within 4 tiles, from below 70% health up to 95%, at 60 per second. Never itself, never buildings, no shields. The guns of its unit are silent meanwhile. 400 health, then it is empty; 80 seconds to recharge, only while not in use, and it starts again at a quarter. More of them on one unit add up. Medics share out their patients.
- **Time Bubble:** radius 3 around its unit, 5 seconds, 60 to recharge, same quarter rule. Starts when an enemy shot or an armed enemy is inside. Enemies inside move, turn and fire at half speed; their shots fly at half speed and do 40% less damage if they hit there, since a shot that is only slow still does all its damage. Bubbles and Cryo Lances do not add up, and overlapping bubbles all drain, so one per group is best. A second module adds 5 seconds and half a tile.
- **Charge:** units from a factory come full. Copies and newly fitted hero gear come empty. Neither ability works while sneaking, and using one shows a cloaked unit.
- **Support units without guns** follow an attack behind the nearest armed unit, go to hurt units near by, and stop before enemies when alone. Idle ones help within 5 tiles of their post. Enemies pick them as targets like armed units. The AI builds one for every five fighters once it has the modules.
- **Self-Replicator:** copies use cap, cost resources and cannot copy themselves.
- **Loot:** decided when a chest is opened. Both sides walk through the same shuffled sequence.
- **Hero:** carries up to 6 modules; they count only once brought home. Death drops them. Bringing the hero back costs more each time and takes a place in the main base queue.
- **Mined-out deposits** still give a trickle, so a match cannot run dry.
- **Slow-mo:** 25% speed while the designer is open (T toggles).
- **Updates:** `sim/GunGrid.Net/Updater.cs` reads the list of releases on GitHub when the player asks, takes the newest with a package for this system, checks its SHA-256 against the one GitHub states, unpacks it in `.update` beside the game and swaps the files by renaming. Any failure puts the old files back. The new version deletes `.update` when it runs. The checksum finds damage, not a release by someone who took over the account. Package names (`GunGrid-VERSION-TARGET.zip` or `.tar.gz` with one folder `GunGrid`) and the "New in VERSION:" lists in the release notes are part of this and must stay.
- **Sides:** up to eight players in the rules, four in the lobby. A side shares sight and detection, and its units do not hurt each other. A main base that falls takes the hero's return and the place to bank loot with it, but the player fights on; the side is out with its last main base. Everything of a side that is out disappears.
- **Maps:** Ceres Cut (72x72, two players) and Vesta Cross (112x112, four). A quarter of the second is drawn and turned three times, so all corners are equal. Which corner a player gets is random, team mates beside each other. Unused corners serve as expansions.
- **AI in teams:** shares out expansions and chests, sends its army when a team mate's base is attacked, agrees with other AIs on one target, joins the attack of a person, and follows ATTACK HERE, HELP ME and FALL BACK. In a free-for-all each AI picks its own target: near, weak, or whoever hit it last.
- **Damage factor:** x1 to x2 for each player, AI included, set in the lobby. It helps in fights but not with income: in AI matches one player with x2 won 66% against two and 28% against three.
- **Multiplayer:** two to four people, `sim/GunGrid.Net`, protocol 2. All computers run the whole match and only orders travel (lockstep), all by way of the host. The host collects them into one turn per tick and holds its own back for the round trip of the slowest guest, up to 0.2 s, so that hosting is no advantage. The AIs run only on the host and give ordinary orders. Each computer's program knows the whole state, so a modified one could show the map. Not encrypted. No rejoining, no change of host.
- **Out of step:** every second all compare a hash of the state. A guest who differs has to leave and the AI takes over. With two players, or when several guests agree against the host, the match stops.
- **A guest who leaves** is replaced by the AI, except in a match of two, which stops. Surrender in a team hands the player to the AI; the side gives up when every person on it has.
- **In multiplayer** there is no slow-mo, and a pause stops everybody, three per player. With two players you always see yourself in cyan; with more, colours are the same on every screen.
- **Chat:** the host passes team messages only to that team, at most 100 plain characters, a burst of 4 and then one every 1.5 s. Typed text is no part of the match and not in the logs. Quick messages to the team are orders, because the AI reads them, and are logged.
- **Match logs:** every skirmish and multiplayer match is recorded in `playtests/`; see `PLAYTEST.md`. Surrender (pause screen) ends one with a proper result.
- **Simulation:** 30 ticks per second, seeded. Same seed and commands give the same match on Windows and Linux, x64 and ARM64, as long as the rules are the same. `SimMath` replaces the system's sine, arctangent and powers for this; `.github/workflows/determinism.yml` checks it.
- **Colours:** shaders output exact 16-colour Tandy values. Interface lines also use one extra dark grey (#333333).

**Not in this build:** drones, minelayer, melee, auto-buffs, luck, merchant's favor, campaign, other factions, procedural maps, music, generated art and voices.
