# Notes for ground art

## Fine dither flickers on slow LCDs: Steam Deck and laptops (found December 2026)

**Symptom:** the ground flickered between bright and dark while scrolling, first seen on the Deck's built-in screen, at both 40 and 60 fps,
then on laptop LCDs in the first 0.1.0 playtest.
It was steady when the camera was still, and fine on a monitor.

**Cause:** the terrain is a 1-pixel black and colour dither locked to the world. When the camera moves by an odd number of game pixels,
most dark and lit ground pixels swap at once. The rendered frames keep the same average brightness, but the LCD seems too slow to finish
the swap within a frame, so the whole ground dips darker. The swaps are measured; the panel's part is inferred from a video of the
screen and from the fix helping. It was not vsync, frame rate or scaling (1280x800 is exactly 2x the 640x400 view).

**Fix in place:** `CameraStep` in `game/src/WorldView.cs` moves the camera 2 game pixels at a time, on every computer (0.1.0: only on a Deck).
On the Deck and on a laptop the flicker is much reduced, but not proven gone. Look at it again once real ground art is in.

Ground pixels that switch between dark and lit per moving frame, at 1280x800:

| Scroll speed (game pixels per second) | 1-pixel steps | 2-pixel steps (in use) | Dither fixed to the screen |
|---|---|---|---|
| 60 | 69% | 12% | 2% |
| 200 | 49% | 7% | 3% |
| 520 | 50% | 10% | 7% |

Fixing the dither to the screen is the fallback. Its cost is that the ground appears to slide under a fixed mesh.

## When adding ground art

- **No large areas of 1-pixel checkerboard or other fine, high-contrast dither.** The design brief (section 7) has the same
  rule. For ground tiles, use solid patches, clusters of 2 or more pixels, or dither only between colours close in brightness.
- **Change how explored fog is drawn.** `terrain.gdshader` blacks out about half the pixels in a dither. Dark ground mostly hides it
  today, but over brighter art it would probably flicker. Swap each colour for a darker palette colour instead.
- **Test by scrolling on the Deck's own screen and a laptop,** slowly and at full speed. Screenshots and recordings do not show this flicker.
- **Then try `CameraStep` at 1 again.** Without fine dither in the art and fog, the 2-pixel step should not be needed.
