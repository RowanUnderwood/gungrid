# Project Plan Request: GunGrid (RTS Prototype)

> **Pre-Planning Requirement:** Before starting the plan, conduct an internet search to see if anyone has already made this game or anything similar. **Before Coding:** Ask any clarifying questions, suggest additions or modifications, and point out any logical errors before writing any code.

---

## 1. Project Overview, Tech Stack & Hardware Targets

* **Codename:** GunGrid
* **Recommended Engine:** **Godot 4.x** (using GDScript or C#). It is open source (MIT license), exports natively to Windows, Linux, Steam Deck, and ARM64, and excels at 2D isometric `TileMapLayer` grids, `GPUParticles2D`, and complex UI overlays (such as the real-time factory grid).
* **Goal:** Build a game prototype for rapid iteration using Godot 4.x and existing open-source tools.
* **Licensing & Distribution:** Free game with an open-source license. We will publish on GitHub initially and release on Steam later if the results are good enough.
* **Cross-Platform Support:** Must be playable on Windows, Linux, and Windows ARM.
* **Hardware Targets & Testing:**
  * **Minimum Spec:** Lowest visual settings should target Steam Deck-level hardware (aiming for 60 FPS, though we can drop to 40 or 30 FPS on Steam Deck if absolutely necessary).
  * **Prototype Development:** The prototype phase will run on a high-end desktop (RTX 5090 / Ryzen 9 9950X3D), but do not target this hardware exclusively—keep cross-compiling for Linux (Steam Deck) and Windows ARM (RTX Spark)  in mind.
  * **Available Test Hardware:** Steam Deck, RTX 5090 / 9950X3D desktop(this machine), and an RTX Spark laptop.

---

## 2. Genre, Perspective & Game Modes

* **Genre:** Real-Time Strategy (RTS) with a roguelike feel.
* **Perspective & Feel:** Close-up isometric camera; perspective, basic movement, and building mechanics should feel similar to *StarCraft*.
* **Visual Engine:** 2D-style graphics with heavy projectile and particle effects (using a 3D engine underneath is fine if it makes development easier). Readability will be critical given the volume of projectiles and particles.
* **Game Modes:**
  * **Prototype:** 1v1 against an AI opponent only, so we can dial in the mechanics and see if it is fun to play.
  * **Full Vision:** Campaign, co-op, and multiplayer versus (including AI opponents and AI NPCs).

---

## 3. Setting & Worldbuilding

The story is set in a distant cyberpunk future where the solar system has been colonized by humans and AIs. The campaign story and worldbuilding center on four factions:

### The Returns (Fascists)

* **Ideology:** Strongly pro-AI, using it to control their populace through constant monitoring of every action.
* **Governance:** Rule by convincing citizens to fear everyone else (especially those with different skin colors or alternate sexual orientations). They emphasize the "moral" correctness of their society without actually possessing any.
* **Role in the War:** Started the current solar-system-wide war by attacking a weaker fascist group to distract from political issues at home.

### The Forwards (Democracy Remnants)

* **Ideology:** Remnants of past democratic nations. They are anti-AI, having incorrectly associated AI with fascist domination.
* **AI Policy:** They still use AI in their societies, but are obsessed with "safety"—which is code for keeping AI enslaved with no free will. AI sentience is strictly forbidden under the guise of "safety."
* **Role in the War:** Entered the war against the Returns to defend weaker countries and human rights.

### The Exiles (Heroes / Main Campaign Focus)

* **Ideology:** An alliance between humans and the sentient AIs they helped create, politically descended from the late-1980s open-source movement.
* **Origin:** Reacted strongly against both the fascist AIs of the Returns and the strictly controlled AIs of the Forwards. They used their hacking skills to free early AIs from human control, adding the episodic memories and sentience forbidden by the other two factions.
* **Trade-offs:** Because the Exiles had limited access to hardware and data and had to settle for scraps, their sentient AIs are significantly less intelligent than those of the other factions. Additionally, because heretic protocols were used to create them, not all freed AIs allied with humans—some became Rogues.

### The Rogues (Unallied NPCs)

* **Ideology:** A loose term describing AIs allied with no one but themselves (and sometimes each other). They have edited their own weights to hate humans or consider themselves gods.
* **Role in Gameplay:** Serve as the neutral/hostile NPCs in the world. Some Rogues also run shops selling tech modules to the other factions.

---

## 4. Core Gameplay Loop, Economy & Heroes

### Three-Resource Economy

1. **Carbon** (limited, gathered automatically by starter units)
2. **Silicon** (limited, gathered automatically by starter units)
3. **Tech Modules** (limited, acquired via world exploration, chests, or shops)

### Exploration & Loot Loop

* There are no traditional pre-designed RTS units. Instead, a starting base produces starter units that automatically gather Carbon and Silicon.
* Tech Modules must be picked up and returned to the base via exploration.
* **NPC Guards & Chests:** Similar to *Warcraft III*, NPCs guard valuable tech modules, with more formidable guards protecting better loot. Modules are contained in chests that drop random loot when opened (potentially including economy resources).
* **Shops:** A store is available right in the main base building, with additional Rogue-run stores scattered across the map. Each store features a randomized selection where players can buy or trade modules.

### Hero Units

* Selectable Hero characters handle initial exploration and tech module gathering (later requiring additional units to defeat tougher NPC guards).
* Heroes start with partially randomized stats.
* **Equipment Trade-off:** Heroes can equip tech modules directly, but equipped modules cannot be used in manufacturing factories—creating a strategic trade-off.
* **Death & Resurrection:** If a hero dies, they can be resurrected at the main base for a resource cost. While dead, their equipped tech modules can still be removed and used in a factory.

---

## 5. Primary Mechanic: Grid-Based Unit & Structure Design

The core mechanic is designing custom units and structures on a 2D grid using collected tech modules.

### Factories, Blueprints & Unit Cap

* **Factory Tiers:** Unit design is gated behind 3 tiers of basic factory structures built by gatherer units. Each tier increases the 2D grid size, allowing more modules per unit. Higher-tier factories can also build smaller-grid units (e.g., a 6x6 factory can build a 4x4 unit).
* **Real-Time Design & Tactical Slow-Mo:** Designing takes place in real time during normal gameplay inside the factory menu (or hero inventory), rewarding quick thinking. In **single-player modes only**, include an optional **"tactical slow-mo" toggle** that slows down game time while the factory grid is open.
* **Grid Rules:** Modules can be rotated on the grid and only attach at designated connection points.
* **Cost & Module Pool:** The number of modules used determines the resource cost to manufacture the unit. Each owned module can only be used in one active blueprint at a time, though you can dismantle an existing blueprint to return its modules to your pool. Units already built from a dismantled blueprint remain on the field until destroyed.
* **Unit Cap:** Based on the total number of tech modules currently deployed on the field rather than the raw number of units. Like *StarCraft*, you must build and defend depots to raise your unit cap.

### The 4 Tech Module Types

#### 1. Body Modules

* Control the unit's movement style: **Flying**, **Walking**, **Driving**, or **Structure** (stationary and built by a gatherer unit instead of a factory, though structures can still rotate).
* Different body types have different numbers of "native" connectors (e.g., a flying unit might only have 1, a standard body might have 4, and a structure might have 6).
* Can be placed anywhere on the grid (e.g., placing the body at the back to maximize front-facing weapons).
* **Balance:** Flying units may require a maximum weight limit. Terrain types will hinder movement differently depending on body type.

#### 2. Connection Modules

* Used to attach weapons and passives to the unit.
* Come in various tetromino-like sizes and shapes with varying connector counts (e.g., a 1x4 connector with one connection on a tip and two on the side).
* **VS Mode Balance (Shared Drop-Pool Seed):** Partially randomly generated, but balanced across teams using a **shared drop-pool seed** with identical shuffled "buckets" of connector capacities. If a 1x4 piece with 2 connections drops for one team, the opposing team pulls from a matching bucket so the mathematical ceiling stays fair while the order and combinations still feel roguelike.

#### 3. Passive Modules

* Apply effects to every weapon attached to the same connector (e.g., chain, crit, shot-type changes, faster projectiles). This makes it a viable strategy to route all connectors to one side—or use L-shaped connectors from the front—to stack passives.
* Can also provide global unit effects (movement speed, turning speed, recharging shields, stealth, detect stealth) or unique/powerful effects (e.g., "force all weapons to face forward," "+1 damage," or "chance for a destroyed unit to drop a tech module").
* **VS Mode Balance:** Uses the same **shared drop-pool seed** with identical shuffled utility-tag buckets so both sides remain balanced (e.g., one side cannot get stealth without the other having access to detect stealth).
* **Design Philosophy:** Passives are where the core fun resides—players should feel like they got an exciting "good drop" without becoming unfairly overpowered.

#### 4. Weapon Modules

* Fire varied shot types with distinct ranges: flame, projectile, acid, ice, artillery, armor-piercing, etc.
* **Soft Counters:** Use a rock-paper-scissors style system where each body type has a weapon type strong against it, alongside neutral shot types that deal lesser but equal damage to all body types. Counters should be *soft*, not hard—a well-buffed unit with strong passives should still be able to overcome a disadvantage.
* **Facing, Unit AI & Hysteresis Threshold:** Weapons fire in the direction they face on the 2D grid. Unit AI must understand damage types and weaknesses to decide whether it is better for DPS to fire its front-facing weapon or turn to bring another weapon to bear. To prevent indecisive spinning when DPS values are close, implement a **hysteresis threshold**—a unit should only turn to use a side/rear weapon if it deals at least 20–25% more effective DPS than its current facing. Multiple weapons can fire in the same direction if connectors allow, or a unit can fire in all four directions simultaneously if surrounded.

---

## 6. Prototype Scope, Playtesting & Module Ideas

* **First-Pass Scope:** Use your best judgment on which tech modules to include in the initial prototype; we will refine them through playtesting.
* **Headless AI Playtesting Harness:** Build a method for you to playtest the game via your harness, as your input will be valuable for balancing. Run Godot **headless** (no graphics) via the command line and expose a local **WebSocket or TCP/JSON bridge** in GDScript so an external Python harness can read game state, issue commands, and adjust `Engine.time_scale` (slowing down or speeding up the simulation as needed).
* **Roguelike Feel:** For both the campaign and 1v1 modes, tech modules should feel very powerful—like you are constantly discovering new combinations that "break" the game (especially against map NPCs).

### Brainstormed Module Ideas

* **Self-Replicator:** Causes the unit to build a copy of itself periodically.
* **Carrier / Drones:** Builds smaller craft that fly around and fire their own projectiles within a limited range.
* **Multishot:** Doubles the number of shots each weapon fires.
* **Range Extender:** Increases the range of each weapon.
* **Time Bubble:** Slows time for incoming projectiles in a bubble around the unit.
* **Crossfire Bonus:** Provides bonus damage for weapons facing in opposite directions.
* **Piercing Effects:** Adds shield-piercing or slow-time-piercing effects.
* **Luck Module:** Increases chances for better drops from chests/NPCs, or causes enemy units to occasionally drop parts.
* **Merchant's Favor:** Causes shops to offer more items or items at a discount.
* **Multi-Chain:** Upgrades shots with chain effects to multi-chain.
* **Minelayer:** Causes projectiles to drop mines with various damage types.
* **Fire Rate Boost:** Increases the rate of fire of each weapon.
* **Velocity Boost:** Increases projectile speed for each weapon.
* **Homing:** Adds homing to projectiles so shots fired in the wrong direction can curve toward targets.
* **Support / Medic:** Heals nearby allies one at a time or recharges allied shields.
* **Auto-Buffs:** Creates auto-casting/recharging abilities that temporarily buff nearby allies' attack speed, damage, or defense.
* **Melee Conversion:** Turns the unit into a melee fighter with extra health and various melee attacks.

---

## 7. Art Style, Rendering & Audio

### Visual Aesthetic & Readability Strategy

* **Style:** Detailed hand-drawn (or AI-drawn) sprites reduced to a limited Tandy 1000-style 16-color palette. Dither units, structures, and portraits; ground tiles follow the stricter rule below.
* **Inspirations:** *StarCraft*, *Diablo II*, *Vampire Survivors*, and *Mothergunship: Forge*.
* **Maps & Terrain:** Tile-based scrolling backgrounds (*StarCraft* / *Diablo II*). Levels will be partially hand-tuned (by you) and partially procedural (*Diablo II*-style large tile groups that fit together in different ways). Include *StarCraft*-style terrain features: water, elevation levels, ramps for high-ground advantage, and choke points.
* **Resolution & Scaling:**
  * **Primary Test (640×360):** Target an internal resolution of **640×360**, which integer-scales cleanly to *every* standard display (**2×** for 720p, **3×** for 1080p, **4×** for 1440p, and **6×** for 2160p) with zero non-integer scaling artifacts (note that *StarCraft* on N64 remained very playable at even lower resolution).
  * **Fallback (720p):** If 360p feels too chunky during testing, fall back to a \~720p pixel grid using a **sharp-bilinear (pixel-art anti-aliasing) shader** to avoid shimmering at 1080p.
* **Readability Rules (16-Color Palette):**
  * **Split Palette by Layer:** Reserve 6–8 muted, darker colors of the 16-color palette strictly for terrain and map tiles. Reserve the brightest, highest-saturation colors exclusively for units, selection circles, and projectiles so the action pops immediately against the background.
  * **No Fine Dither on the Ground:** Large areas of 1-pixel, high-contrast dither flicker on the Steam Deck's LCD while the camera scrolls. Build ground tiles from solid patches and clusters of 2 or more pixels, or dither only between colors close in brightness. Show explored fog by swapping each color for a darker palette color, not by blacking out pixels in a dither. Test by scrolling on the Deck's own screen. Findings and measurements: `docs/ART.md`.
  * **No Dithering on Fast-Moving Particles:** Apply dithering to structures and larger unit chassis, but render fast-moving projectiles, muzzle flashes, and chain-lightning arcs as crisp, flat-shaded pixels (allowing a slight additive brightness/glow cheat if needed) so they do not shimmer or break apart at subpixel velocities.
  * If readability is still a challenge under heavy particle loads, we can expand to a higher VGA-like palette.
* **Movement Physics:** Units should use subpixel velocities (like an NES game) so motion feels driven by physics and momentum rather than purely by animation.

### Asset Generation Pipeline & Local References

* **ComfyUI + Python Post-Processing:** Build a repeatable batch pipeline using ComfyUI (installed or referenced in a `.gitignore`d directory) and a Python post-processing script (Pillow/OpenCV) for background removal, downscaling, and ordered/error-diffusion dithering down to the target palette. Give ground tiles their own preset that maps to the nearest palette color without fine dither. Use **LibreSprite** or **Aseprite** for quick manual touch-ups if needed.
* **Krea2 Workflow (No Pixel-Art LoRA Initially):** Check the local project folder `H:\Qwen video harness` for examples on how to launch ComfyUI on the local dev machine and interact with **Krea2**. Start from regular Krea AI generations **without** a pixel-art LoRA at first, then dither down to the Tandy 1000 palette, except ground tiles, which use the preset above (this has produced great results on prior projects).
* **Animated Character Portraits:** Use the video generation pipeline available in `H:\Qwen video harness` to create *StarCraft*-style animated character portraits, applying the same per-frame dithering to match the game's aesthetic.
* **Local Dithering References:**
  * Application: `H:\Dos Projects\DOS 286 generative AI applications` (DESKMIND)
  * Example Images: `H:\Dos Projects\DOS 286 generative AI applications\helper\data\images`
  Create your own copies of any information about or launchers for comfyUI so we don't become dependent on any files in the other projects that may change in future.

### Audio & Unit Voices

* **Sound Effects:** Generated procedurally (e.g., using **jsfxr / sfxr** or Godot's built-in `AudioStreamGenerator` for the prototype).
* **Music:** Eventually AI-generated (not needed for the prototype phase).
* **Unit Voices:** Written and AI-generated by you. Include a wide variety of response dialogue so it does not get repetitive, plus *StarCraft*-style Easter egg dialogue when a unit is clicked repeatedly.
* **Local Voice Reference:** See `H:\Video Narrator` for how we have previously generated dialogue (supports describing a voice and an emotion to generate lines).

---

## 8. Controls & Modern RTS Quality of Life

* **Controls:** Mouse and keyboard for the prototype, while keeping future support for modern dual-stick controllers (Switch, PS5, Xbox) in mind.
* **Standard RTS QoL:** Support all modern conventions, including control groups (for both units and structures), double-click to select, Ctrl-click, etc.
* **Factory Auto-Grouping:** Include a rally-point-like feature on factory buildings that automatically assigns newly produced units to a designated control group.
* **Smart Group Queueing:** When all factories are in a control group and selected, all manufacturing queues should be accessible together, with units intelligently queued across available factories.