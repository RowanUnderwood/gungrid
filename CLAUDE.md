# GunGrid

RTS prototype: players design units on a grid from looted modules. Design brief: `gungrid-game-design-prompt.md`.

## Rules
- **Never install or download anything large to C:.** The development machine's C: drive is full. Tools go in `.tools/`, caches and temp files in `.cache/`, builds in `build/` (all gitignored). If something can only go on C:, ask first.
- Before any build or download, dot-source `tools/env.ps1` (PowerShell) or `tools/env.sh` (Git Bash). They redirect the NuGet, .NET, pip, uv and temp folders to `.cache/`.
- All game rules live in `sim/GunGrid.Sim` (plain C#, no Godot reference). Godot only draws state and submits `Command` objects. `sim/GunGrid.Net` carries them between players.
- The sim must stay deterministic: seeded RNG streams, fixed 30 Hz tick, no wall clock, no iteration over unordered collections. Multiplayer depends on identical results on every platform: use `SimMath`, never `MathF.Sin` and the like.
- MIT license. Do not copy code from GPL projects.
- Do not depend on files in other projects on H:. Copy what is needed.
- Before adding ground art or changing terrain dither, fog or camera scrolling, read `docs/ART.md` (LCD flicker on Steam Deck and laptops).
- Tiled ground and structure textures live in `game/assets/textures/` (embedded lossless PNGs via `GunGrid.csproj` / `Textures.cs`, no Godot VRAM compression) and are authored with the standalone ComfyUI studio in `tools/textures/`.
