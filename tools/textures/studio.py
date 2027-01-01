"""GunGrid Interactive Texture Studio — local web GUI + ComfyUI bridge.

Lets you edit texture prompts, generate seamless tiles via ComfyUI (Krea 2 Turbo FP8),
instantly toggle dither modes (Flat, Coarse 2x2, Bayer 4x4, Floyd-Steinberg) and tonal
sliders, preview the full 3D isometric Ceres Cut & Vesta Cross maps with EVERY structure
already built in real time (WebGL2), and export approved PNGs directly to
game/assets/textures/ without rebuilding Godot on every tweak.

Run with ComfyUI's venv Python:
    "H:\Stability Matrix\StabilityMatrix-win-x64\Data\Packages\ComfyUI\venv\Scripts\python.exe" tools/textures/studio.py
"""

from __future__ import annotations

import argparse
import copy
import io
import json
import math
import os
import shutil
import subprocess
import threading
import time
import urllib.parse
import urllib.request
import webbrowser
from http import HTTPStatus
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

import numpy as np
from PIL import Image, ImageEnhance, ImageFilter

from generate_textures import (
    FOG_DARKEN,
    TANDY,
    check_nodes,
    crop_center_3x3,
    measure_seam_delta,
    offset_tile_2x2,
    run_comfy_job,
    start_comfy_server,
    wait_for_server,
    wrap_3x3,
)

HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parent.parent
CACHE_ROOT = REPO_ROOT / ".cache" / "textures"
STUDIO_DIR = CACHE_ROOT / "studio"
RAW_DIR = STUDIO_DIR / "raw"
PROC_DIR = STUDIO_DIR / "processed"
STATE_PATH = STUDIO_DIR / "state.json"
GAME_TEX_DIR = REPO_ROOT / "game" / "assets" / "textures"

TANDY_NAMES = list(TANDY.keys())

DEFAULT_SLOTS: list[dict] = [
    # ---- Ceres Cut terrain ----
    {
        "id": "ceres_low", "group": "Ceres Cut", "label": "Low Ground", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": True, "seed": 201202, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Brown"],
        "vmin": 0.02, "vmax": 0.56, "gamma": 1.18, "sat": 1.65, "median": 5, "green_boost": 0.0,
        "seed_raw": "ceres_cut/raw/ground_low_b_raw.png",
        "prompt": (
            "Orthographic top-down flat game terrain texture of ancient cracked volcanic asteroid "
            "crust with wide flat polygonal charcoal slate slabs, deep black fracture fissures, and "
            "broad weathered terracotta-brown mineral deposits collected across the flat surfaces. "
            "Completely even flat diffuse top-down lighting with no directional shadows. Bold simple "
            "macro shapes readable at low pixel resolution, dark grey charcoal, deep black cracks, "
            "and warm earthy brown mineral patches, classic sci-fi RTS ground tile, seamless repeat."
        ),
    },
    {
        "id": "ceres_high", "group": "Ceres Cut", "label": "High Ground", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": True, "seed": 100202, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Brown", "Grey"],
        "vmin": 0.04, "vmax": 0.62, "gamma": 1.35, "sat": 1.35, "median": 5, "green_boost": 0.0,
        "seed_raw": "ceres_cut/raw/ground_high_raw.png",
        "prompt": (
            "Orthographic top-down flat game terrain texture of worn industrial asteroid plateau decking "
            "and light grey-brown fractured bedrock with large dusty stone plates and faint bolted mining "
            "platform seams embedded in the rock. Completely even flat diffuse top-down lighting with no "
            "directional shadows. Muted medium grey, slate, and warm dusty brown palette, clean broad forms "
            "suitable for a classic sci-fi RTS high-ground plateau tile, seamless repeating texture."
        ),
    },
    {
        "id": "ceres_rough", "group": "Ceres Cut", "label": "Rough Ground", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": True, "seed": 100303, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Brown", "Red"],
        "vmin": 0.04, "vmax": 0.64, "gamma": 1.05, "sat": 1.15, "median": 5, "green_boost": 0.0,
        "seed_raw": "ceres_cut/raw/rough_ground_raw.png",
        "prompt": (
            "Orthographic top-down flat game terrain texture of broken rusty slag gravel, jagged dark iron "
            "rubble, and cracked reddish-brown industrial scree that slows wheeled vehicles. Completely even "
            "flat diffuse top-down lighting without hard directional shadows. Bold clustered rust-brown, "
            "dark iron grey, and deep charcoal crevices with large chunky stones clearly readable at low "
            "resolution, seamless repeating RTS rough terrain tile."
        ),
    },
    {
        "id": "ceres_cliff", "group": "Ceres Cut", "label": "Cliff & Rock", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": False, "seed": 100404, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Brown", "Grey"],
        "vmin": 0.04, "vmax": 0.64, "gamma": 1.15, "sat": 1.20, "median": 5, "green_boost": 0.0,
        "seed_raw": "ceres_cut/raw/cliff_wall_raw.png",
        "prompt": (
            "Orthographic straight-on elevation texture of layered rocky cliff strata and cut industrial "
            "mining rock wall with horizontal sedimentary ledges, broad basalt blocks, and subtle vertical "
            "cracks. Even flat diffuse lighting with no dramatic shadows. Muted charcoal, slate grey, and "
            "ochre-brown rock bands, chunky readable forms for a retro sci-fi RTS cliff face, seamless "
            "horizontally."
        ),
    },
    # ---- Vesta Cross terrain ----
    {
        "id": "vesta_low", "group": "Vesta Cross", "label": "Low Ground", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": True, "seed": 301101, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Green"],
        "vmin": 0.02, "vmax": 0.56, "gamma": 1.15, "sat": 1.65, "median": 5, "green_boost": 0.0,
        "seed_raw": "vesta_cross/raw/ground_low_raw.png",
        "prompt": (
            "Orthographic top-down flat game terrain texture of abandoned dark brutalist concrete "
            "courtyard slabs and weathered dark charcoal stone tiles with broad patches of deep "
            "forest-green moss and dark lichen growing across cracks and corners. Completely even "
            "flat diffuse overcast lighting from directly above with no cast shadows. Bold readable "
            "macro shapes in dark charcoal grey, deep black expansion joints, and muted dark green "
            "moss clusters, classic 1990s sci-fi RTS ground tile, seamless repeating pattern."
        ),
    },
    {
        "id": "vesta_high", "group": "Vesta Cross", "label": "High Ground", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": True, "seed": 301202, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Grey", "Green"],
        "vmin": 0.04, "vmax": 0.64, "gamma": 1.32, "sat": 1.45, "median": 5, "green_boost": 1.5,
        "seed_raw": "vesta_cross/raw/ground_high_raw.png",
        "prompt": (
            "Orthographic top-down flat game terrain texture of elevated sci-fi industrial landing "
            "platform made of large interlocking light grey concrete and weathered steel deck plates "
            "with recessed black seams, subtle bolted service hatches, and sparse tufts of dark green "
            "moss wedged in weathered joints. Completely flat even diffuse top-down lighting with zero "
            "directional shadows. Crisp geometric macro shapes in medium grey, dark charcoal, black "
            "seams, and muted dark green accents, retro RTS plateau tile, seamless repeating pattern."
        ),
    },
    {
        "id": "vesta_rough", "group": "Vesta Cross", "label": "Rough Ground", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": True, "seed": 301303, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Brown", "Green"],
        "vmin": 0.03, "vmax": 0.62, "gamma": 1.12, "sat": 1.45, "median": 5, "green_boost": 3.5,
        "seed_raw": "vesta_cross/raw/rough_ground_raw.png",
        "prompt": (
            "Orthographic top-down flat game terrain texture of broken rubble and industrial debris "
            "field with shattered dark concrete chunks, corroded brown scrap girders, muddy craters, "
            "and overgrown dark green moss patches that slow wheeled vehicles. Completely flat even "
            "diffuse top-down lighting without directional shadows. Bold chunky clusters in black "
            "crevices, dark grey rubble, earthy rust-brown scrap, and dark green moss, readable at "
            "low pixel resolution, seamless repeating RTS rough terrain tile."
        ),
    },
    {
        "id": "vesta_cliff", "group": "Vesta Cross", "label": "Cliff & Rock", "kind": "ground",
        "size": 128, "tile_x": True, "tile_y": False, "seed": 301404, "steps": 10,
        "dither": "flat", "dither_strength": 0.18,
        "palette": ["Black", "Dark", "Grey", "Green"],
        "vmin": 0.04, "vmax": 0.64, "gamma": 1.20, "sat": 1.45, "median": 5, "green_boost": 3.5,
        "seed_raw": "vesta_cross/raw/cliff_wall_raw.png",
        "prompt": (
            "Orthographic straight-on elevation texture of a monumental brutalist poured-concrete "
            "retaining wall and tiered industrial canal bulkhead with heavy horizontal structural "
            "ribs, weathered grey concrete blocks, recessed black drainage channels, and vertical "
            "streaks of dark green moss. Even flat diffuse lighting with no dramatic shadows. "
            "Chunky readable retro sci-fi RTS cliff bulkhead wall, seamless horizontally."
        ),
    },
    # ---- Separate per-building structure masks (4-level grayscale, team-tinted in shader) ----
    {
        "id": "struct_base", "group": "Structures", "label": "Command Base", "kind": "structure",
        "size": 64, "tile_x": True, "tile_y": True, "seed": 100505, "steps": 10,
        "dither": "flat", "dither_strength": 0.14,
        "palette": ["Black", "Dark", "Grey", "White"],
        "vmin": 0.02, "vmax": 0.96, "gamma": 1.10, "sat": 0.0, "median": 3, "green_boost": 0.0,
        "seed_raw": "ceres_cut/raw/structure_plates_raw.png",
        "prompt": (
            "Orthographic flat front view of sci-fi military command bunker armored hull plating with "
            "heavy octagonal bulkhead panels, reinforced corner bolts, and recessed command hatches. "
            "Strictly neutral monochrome greyscale metal with flat even lighting and crisp dark seam "
            "lines, no rust, no text, no logos, bold simplified shapes readable at small pixel sizes, seamless tile."
        ),
    },
    {
        "id": "struct_factory", "group": "Structures", "label": "Factory", "kind": "structure",
        "size": 64, "tile_x": True, "tile_y": True, "seed": 401202, "steps": 10,
        "dither": "flat", "dither_strength": 0.14,
        "palette": ["Black", "Dark", "Grey", "White"],
        "vmin": 0.02, "vmax": 0.96, "gamma": 1.10, "sat": 0.0, "median": 3, "green_boost": 0.0,
        "prompt": (
            "Orthographic flat front view of heavy sci-fi industrial factory exterior cladding with "
            "corrugated steel hangar shutter doors, thick vertical structural I-beam ribs, and horizontal "
            "louvered exhaust vent slats. Strictly neutral monochrome greyscale metal with flat even "
            "lighting and crisp black recess lines, no text, no logos, bold geometric shapes readable at "
            "64x64 pixel resolution, seamless repeating tile."
        ),
    },
    {
        "id": "struct_depot", "group": "Structures", "label": "Supply Depot", "kind": "structure",
        "size": 64, "tile_x": True, "tile_y": True, "seed": 401303, "steps": 10,
        "dither": "flat", "dither_strength": 0.14,
        "palette": ["Black", "Dark", "Grey", "White"],
        "vmin": 0.02, "vmax": 0.96, "gamma": 1.10, "sat": 0.0, "median": 3, "green_boost": 0.0,
        "prompt": (
            "Orthographic flat front view of sci-fi modular supply depot storage wall with interlocking "
            "ribbed cargo container panels, vertical reinforcement channels, and compact circular pressure "
            "valves and access latches. Strictly neutral monochrome greyscale metal with flat even lighting "
            "and sharp dark panel grooves, no text, no logos, bold chunky industrial pattern readable at "
            "64x64 pixels, seamless repeating tile."
        ),
    },
    {
        "id": "struct_shop", "group": "Structures", "label": "Rogue Shop", "kind": "structure",
        "size": 64, "tile_x": True, "tile_y": True, "seed": 401404, "steps": 10,
        "dither": "flat", "dither_strength": 0.14,
        "palette": ["Black", "Dark", "Grey", "White"],
        "vmin": 0.02, "vmax": 0.96, "gamma": 1.10, "sat": 0.0, "median": 3, "green_boost": 0.0,
        "prompt": (
            "Orthographic flat front view of cyberpunk scavenger outlaw trading post wall made of "
            "mismatched welded patchwork armor plates, diagonal cross-braced metal grilles, and bolted "
            "salvage panels of varied sizes. Strictly neutral monochrome greyscale metal with flat even "
            "lighting and crisp black weld seams, no text, no logos, bold graphic shapes readable at "
            "64x64 pixels, seamless repeating tile."
        ),
    },
]


# --------------------------------------------------------------------- Post-processing with 4 dither modes

BAYER_4X4 = np.array([
    [0,  8,  2, 10],
    [12, 4, 14,  6],
    [3, 11,  1,  9],
    [15, 7, 13,  5],
], dtype=np.float32) / 16.0 - 0.5

BAYER_2X2_COARSE = np.repeat(
    np.repeat(np.array([[0, 2], [3, 1]], dtype=np.float32) / 4.0 - 0.375, 2, axis=0),
    2, axis=1,
)


def prepare_rgb01(img: Image.Image, slot: dict) -> np.ndarray:
    size = int(slot["size"])
    tile_x = bool(slot["tile_x"])
    tile_y = bool(slot["tile_y"])
    median = int(slot.get("median", 5))
    sat = float(slot.get("sat", 1.0))
    gamma = float(slot.get("gamma", 1.0))
    vmin = float(slot.get("vmin", 0.02))
    vmax = float(slot.get("vmax", 0.62))
    green_boost = float(slot.get("green_boost", 0.0))

    tiled = wrap_3x3(img, tile_x, tile_y)
    mid = size * 2
    tiled = tiled.resize((mid * 3, mid * 3), Image.Resampling.LANCZOS)
    if median >= 3:
        m = median if median % 2 == 1 else median + 1
        tiled = tiled.filter(ImageFilter.MedianFilter(size=m))
    tiled = tiled.resize((size * 3, size * 3), Image.Resampling.BOX)
    center = crop_center_3x3(tiled)
    if sat != 1.0:
        center = ImageEnhance.Color(center).enhance(sat)

    arr = np.asarray(center, dtype=np.float32) / 255.0
    lo_p, hi_p = np.percentile(arr, [2.0, 98.0])
    if hi_p > lo_p + 1e-4:
        arr = np.clip((arr - lo_p) / (hi_p - lo_p), 0.0, 1.0)
    if gamma != 1.0:
        arr = np.power(arr, gamma)
    arr = np.clip(vmin + arr * (vmax - vmin), 0.0, 1.0)
    if green_boost > 0.0:
        g_excess = np.maximum(0.0, arr[:, :, 1] - np.maximum(arr[:, :, 0], arr[:, :, 2]))
        arr[:, :, 1] = np.clip(arr[:, :, 1] + g_excess * green_boost, 0.0, 1.0)
    return arr


def _quantize_floyd_wrapped(rgb01: np.ndarray, pal: np.ndarray, tile_x: bool, tile_y: bool,
                             strength: float) -> np.ndarray:
    """3x3-wrapped Floyd-Steinberg error diffusion so tile borders stay seamless."""
    h, w, _ = rgb01.shape
    if tile_x and tile_y:
        work = np.tile(rgb01, (3, 3, 1)).astype(np.float32)
    elif tile_x:
        work = np.tile(rgb01, (1, 3, 1)).astype(np.float32)
    elif tile_y:
        work = np.tile(rgb01, (3, 1, 1)).astype(np.float32)
    else:
        work = rgb01.copy().astype(np.float32)

    H, W, _ = work.shape
    idx = np.zeros((H, W), dtype=np.int32)
    weights = np.array([0.30, 0.59, 0.11], dtype=np.float32)
    s = float(np.clip(strength * 3.5, 0.0, 1.0))

    for y in range(H):
        row = work[y]
        for x in range(W):
            old = row[x]
            diff = pal - old
            best = int(np.argmin(np.sum(diff * diff * weights, axis=1)))
            idx[y, x] = best
            err = (old - pal[best]) * s
            if x + 1 < W:
                row[x + 1] = np.clip(row[x + 1] + err * (7.0 / 16.0), 0.0, 1.0)
            if y + 1 < H:
                nrow = work[y + 1]
                if x > 0:
                    nrow[x - 1] = np.clip(nrow[x - 1] + err * (3.0 / 16.0), 0.0, 1.0)
                nrow[x] = np.clip(nrow[x] + err * (5.0 / 16.0), 0.0, 1.0)
                if x + 1 < W:
                    nrow[x + 1] = np.clip(nrow[x + 1] + err * (1.0 / 16.0), 0.0, 1.0)

    y0 = h if tile_y else 0
    x0 = w if tile_x else 0
    return idx[y0:y0 + h, x0:x0 + w]


def process_slot_image(raw_img: Image.Image, slot: dict) -> tuple[Image.Image, dict]:
    arr = prepare_rgb01(raw_img, slot)
    mode = slot.get("dither", "flat")
    strength = float(slot.get("dither_strength", 0.18))
    h, w, _ = arr.shape
    rx, ry = measure_seam_delta(raw_img, bool(slot["tile_x"]), bool(slot["tile_y"]))

    if slot["kind"] == "structure":
        # 4-level grayscale mask (0, 85, 170, 255) for team-tinting in unit.gdshader
        luma = arr[:, :, 0] * 0.30 + arr[:, :, 1] * 0.59 + arr[:, :, 2] * 0.11
        if mode == "coarse2x2":
            bias = BAYER_2X2_COARSE[np.ix_(np.arange(h) % 4, np.arange(w) % 4)] * strength
            luma = np.clip(luma + bias, 0.0, 1.0)
            q = np.digitize(luma, [0.22, 0.52, 0.82])
        elif mode == "bayer4x4":
            bias = BAYER_4X4[np.ix_(np.arange(h) % 4, np.arange(w) % 4)] * strength
            luma = np.clip(luma + bias, 0.0, 1.0)
            q = np.digitize(luma, [0.22, 0.52, 0.82])
        elif mode == "floyd":
            pal = np.array([[0.0, 0.0, 0.0], [1/3, 1/3, 1/3], [2/3, 2/3, 2/3], [1.0, 1.0, 1.0]], dtype=np.float32)
            q = _quantize_floyd_wrapped(np.repeat(luma[:, :, None], 3, axis=2), pal, bool(slot["tile_x"]), bool(slot["tile_y"]), strength)
        else:
            q = np.digitize(luma, [0.22, 0.52, 0.82])
        vals = np.array([0, 85, 170, 255], dtype=np.uint8)
        out_im = Image.fromarray(vals[q], mode="L")
        stats = {"seam_x": round(rx, 2), "seam_y": round(ry, 2), "fog_visible_pct": None}
        return out_im, stats

    color_names = [c for c in slot.get("palette", ["Black", "Dark", "Brown"]) if c in TANDY]
    if not color_names:
        color_names = ["Black", "Dark"]
    pal = np.array([TANDY[n] for n in color_names], dtype=np.float32) / 255.0

    if mode == "floyd":
        idx = _quantize_floyd_wrapped(arr, pal, bool(slot["tile_x"]), bool(slot["tile_y"]), strength)
    else:
        work = arr.copy()
        if mode == "coarse2x2":
            bias = BAYER_2X2_COARSE[np.ix_(np.arange(h) % 4, np.arange(w) % 4)][:, :, None] * strength
            work = np.clip(work + bias, 0.0, 1.0)
        elif mode == "bayer4x4":
            bias = BAYER_4X4[np.ix_(np.arange(h) % 4, np.arange(w) % 4)][:, :, None] * strength
            work = np.clip(work + bias, 0.0, 1.0)
        weights = np.array([0.30, 0.59, 0.11], dtype=np.float32)
        diff = work[:, :, None, :] - pal[None, None, :, :]
        dist2 = np.sum((diff * diff) * weights[None, None, None, :], axis=-1)
        idx = np.argmin(dist2, axis=-1)

    rgb_u8 = (pal[idx] * 255.0 + 0.5).astype(np.uint8)
    fog_pal = np.array([TANDY[FOG_DARKEN[n]] for n in color_names], dtype=np.uint8)
    fog_rgb = fog_pal[idx]
    fog_visible_pct = round(float(np.mean(np.any(fog_rgb > 0, axis=-1)) * 100.0), 1)
    counts = {color_names[i]: round(float(np.mean(idx == i) * 100.0), 1) for i in range(len(color_names))}
    stats = {"seam_x": round(rx, 2), "seam_y": round(ry, 2), "fog_visible_pct": fog_visible_pct, "colors": counts}
    return Image.fromarray(rgb_u8, mode="RGB"), stats


# --------------------------------------------------------------------- Exact Map Geometry (from sim/GunGrid.Sim/Map.cs)

TERRAIN_GROUND = 0
TERRAIN_ROUGH = 1
TERRAIN_WATER = 2
TERRAIN_RAMP = 3
TERRAIN_ROCK = 4


class SimMap:
    def __init__(self, size: int):
        self.size = size
        self.terrain = [TERRAIN_GROUND] * (size * size)
        self.height = [0] * (size * size)
        self.corner = [0.0] * (size * size * 4)
        self.spots: list[tuple[str, float, float, int]] = []

    def idx(self, x: int, y: int) -> int:
        return y * self.size + x

    def inside(self, x: int, y: int) -> bool:
        return 0 <= x < self.size and 0 <= y < self.size

    def rect(self, x0: int, y0: int, x1: int, y1: int, t: int, h: int = 0) -> None:
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                i = self.idx(x, y)
                self.terrain[i] = t
                self.height[i] = h

    def spot(self, kind: str, x: float, y: float, tier: int = 0) -> None:
        self.spots.append((kind, float(x), float(y), tier))

    def shape_ramps(self) -> None:
        for y in range(self.size):
            for x in range(self.size):
                i4 = self.idx(x, y) * 4
                i = i4 // 4
                if self.terrain[i] != TERRAIN_RAMP:
                    h = float(self.height[i])
                    self.corner[i4:i4 + 4] = [h, h, h, h]
                    continue

                def end(dx: int, dy: int) -> tuple[int, float]:
                    d = 1
                    while self.inside(x + dx * d, y + dy * d) and self.terrain[self.idx(x + dx * d, y + dy * d)] == TERRAIN_RAMP:
                        d += 1
                    if self.inside(x + dx * d, y + dy * d):
                        return d, float(self.height[self.idx(x + dx * d, y + dy * d)])
                    return d, 0.0

                w, wh = end(-1, 0)
                e, eh = end(1, 0)
                n, nh = end(0, -1)
                s, sh = end(0, 1)
                if wh != eh:
                    length = w + e - 1
                    a = wh + (eh - wh) * (w - 1) / length
                    b = wh + (eh - wh) * w / length
                    self.corner[i4:i4 + 4] = [a, b, b, a]
                else:
                    length = n + s - 1
                    a = nh + (sh - nh) * (n - 1) / length
                    b = nh + (sh - nh) * n / length
                    self.corner[i4:i4 + 4] = [a, a, b, b]

    def mirror(self) -> None:
        n = self.size
        for y in range(n):
            for x in range(n):
                if y > x or (y == x and y < n // 2):
                    src = self.idx(x, y)
                    dst = self.idx(n - 1 - x, n - 1 - y)
                    self.terrain[dst] = self.terrain[src]
                    self.height[dst] = self.height[src]
        self.shape_ramps()
        orig = list(self.spots)
        for kind, px, py, tier in orig:
            self.spots.append((kind, n - px, n - py, tier))

    def turn(self) -> None:
        n = self.size
        for y in range(n // 2, n):
            for x in range(n // 2):
                px, py = x, y
                for _ in range(3):
                    src = self.idx(px, py)
                    px, py = n - 1 - py, px
                    dst = self.idx(px, py)
                    self.terrain[dst] = self.terrain[src]
                    self.height[dst] = self.height[src]
        self.shape_ramps()
        orig = list(self.spots)
        self.spots.clear()
        for group_bases in (True, False):
            subset = [s for s in orig if (s[0] == "base") == group_bases]
            for k in range(4):
                for kind, px, py, tier in subset:
                    qx, qy = px, py
                    for _ in range(k):
                        qx, qy = n - qy, qx
                    self.spots.append((kind, qx, qy, tier))

    def height_at(self, px: float, py: float) -> float:
        step = 0.9
        x = max(0, min(self.size - 1, int(px)))
        y = max(0, min(self.size - 1, int(py)))
        i = self.idx(x, y)
        if self.terrain[i] == TERRAIN_WATER:
            return -0.18
        u = max(0.0, min(1.0, px - x))
        v = max(0.0, min(1.0, py - y))
        c = self.corner[i * 4:i * 4 + 4]
        h = ((c[0] * (1 - u) + c[1] * u) * (1 - v) + (c[3] * (1 - u) + c[2] * u) * v)
        return h * step


def build_ceres_cut() -> SimMap:
    m = SimMap(72)
    last = 71
    for y in range(72):
        for x in range(72):
            if abs(x - y) <= 1:
                m.terrain[m.idx(x, y)] = TERRAIN_WATER
    for c in (14, 24, 47, 57):
        m.rect(c - 2, c - 3, c + 2, c + 3, TERRAIN_GROUND)
    m.rect(30, 30, 41, 41, TERRAIN_GROUND, 1)
    m.rect(27, 36, 29, 39, TERRAIN_RAMP)
    m.rect(32, 42, 35, 44, TERRAIN_RAMP)
    m.rect(2, 50, 21, 69, TERRAIN_GROUND, 1)
    m.rect(22, 57, 24, 61, TERRAIN_RAMP)
    m.rect(9, 47, 13, 49, TERRAIN_RAMP)
    m.rect(30, 52, 31, 58, TERRAIN_ROCK); m.rect(30, 63, 31, 68, TERRAIN_ROCK)
    m.rect(3, 40, 7, 41, TERRAIN_ROCK); m.rect(14, 40, 19, 41, TERRAIN_ROCK)
    m.rect(22, 44, 23, 47, TERRAIN_ROCK); m.rect(46, 60, 47, 63, TERRAIN_ROCK)
    m.rect(33, 53, 41, 57, TERRAIN_ROUGH); m.rect(9, 30, 15, 34, TERRAIN_ROUGH)
    m.rect(17, 30, 22, 36, TERRAIN_ROUGH); m.rect(50, 64, 56, 68, TERRAIN_ROUGH)
    m.rect(2, 22, 9, 28, TERRAIN_GROUND, 1)
    m.rect(10, 24, 12, 26, TERRAIN_RAMP)
    m.rect(0, 0, last, 0, TERRAIN_ROCK); m.rect(0, 0, 0, last, TERRAIN_ROCK)
    m.spot("base", 10, 60, 0)
    m.spot("carbon", 4, 58, 0); m.spot("carbon", 4, 62, 0); m.spot("silicon", 10, 67, 0)
    m.spot("carbon", 35, 66, 0); m.spot("carbon", 38, 67, 0); m.spot("silicon", 41, 67, 0)
    m.spot("carbon", 4, 36, 0); m.spot("silicon", 4, 33, 0)
    m.spot("chest", 18, 45, 1); m.spot("chest", 27, 50, 1); m.spot("chest", 10, 37, 1); m.spot("chest", 27, 66, 1)
    m.spot("chest", 37, 61, 2); m.spot("chest", 20, 33, 2); m.spot("chest", 5, 24, 2); m.spot("chest", 54, 66, 2)
    m.spot("chest", 33, 38, 3)
    m.spot("shop", 46, 56, 0)
    m.mirror()
    return m


def build_vesta_cross() -> SimMap:
    m = SimMap(112)
    m.rect(0, 56, 55, 57, TERRAIN_WATER); m.rect(54, 56, 55, 111, TERRAIN_WATER)
    for c in (10, 32):
        m.rect(c - 3, 56, c + 3, 57, TERRAIN_GROUND)
        m.rect(54, 111 - c - 3, 55, 111 - c + 3, TERRAIN_GROUND)
    m.rect(46, 56, 55, 65, TERRAIN_GROUND, 1)
    m.rect(43, 59, 45, 62, TERRAIN_RAMP)
    m.rect(49, 66, 52, 68, TERRAIN_RAMP)
    m.rect(2, 90, 21, 109, TERRAIN_GROUND, 1)
    m.rect(22, 97, 24, 101, TERRAIN_RAMP)
    m.rect(9, 87, 13, 89, TERRAIN_RAMP)
    m.rect(30, 92, 31, 98, TERRAIN_ROCK); m.rect(30, 103, 31, 110, TERRAIN_ROCK)
    m.rect(1, 80, 7, 81, TERRAIN_ROCK); m.rect(14, 80, 19, 81, TERRAIN_ROCK)
    m.rect(23, 84, 24, 87, TERRAIN_ROCK); m.rect(36, 80, 37, 86, TERRAIN_ROCK)
    m.rect(45, 92, 46, 97, TERRAIN_ROCK); m.rect(15, 62, 20, 63, TERRAIN_ROCK)
    m.rect(42, 71, 43, 74, TERRAIN_ROCK)
    m.rect(27, 76, 31, 79, TERRAIN_WATER); m.rect(28, 75, 30, 80, TERRAIN_WATER)
    m.rect(34, 91, 42, 96, TERRAIN_ROUGH); m.rect(9, 70, 15, 74, TERRAIN_ROUGH)
    m.rect(18, 67, 23, 73, TERRAIN_ROUGH); m.rect(43, 78, 50, 83, TERRAIN_ROUGH)
    m.rect(36, 61, 40, 66, TERRAIN_ROUGH)
    m.rect(26, 64, 33, 71, TERRAIN_GROUND, 1)
    m.rect(34, 67, 36, 69, TERRAIN_RAMP)
    m.rect(0, 56, 0, 111, TERRAIN_ROCK); m.rect(0, 111, 55, 111, TERRAIN_ROCK)
    m.spot("base", 10, 100, 0)
    m.spot("carbon", 4, 98, 0); m.spot("carbon", 4, 102, 0); m.spot("silicon", 10, 107, 0)
    m.spot("carbon", 37, 106, 0); m.spot("carbon", 40, 107, 0); m.spot("silicon", 43, 107, 0)
    m.spot("carbon", 4, 76, 0); m.spot("carbon", 4, 70, 0); m.spot("silicon", 4, 73, 0)
    m.spot("chest", 18, 85, 1); m.spot("chest", 27, 90, 1); m.spot("chest", 10, 77, 1); m.spot("chest", 27, 106, 1)
    m.spot("chest", 38, 100, 2); m.spot("chest", 20, 75, 2); m.spot("chest", 28, 67, 2); m.spot("chest", 50, 92, 2)
    m.spot("chest", 50, 60, 3)
    m.spot("shop", 42, 88, 0)
    m.turn()
    return m


def serialize_map(name: str) -> dict:
    m = build_vesta_cross() if name == "vesta" else build_ceres_cut()
    n = m.size
    step = 0.9

    # Build demo entities: every base + factory T1/T2/T3 + depots + shop + hero + workers + resources + chests
    entities: list[dict] = []
    base_idx = 0
    team_colors = [0, 1, 2, 3]
    for kind, px, py, tier in m.spots:
        y = m.height_at(px, py)
        if kind == "base":
            team = team_colors[base_idx % len(team_colors)]
            entities.append({"kind": "base", "x": px, "y": y, "z": py, "team": team})
            # Place every structure around each base plateau so every building type is visible immediately!
            dx = 1 if px < n / 2 else -1
            dz = -1 if py > n / 2 else 1
            for k, ox, oz in [
                ("factory3", dx * 6.0, dz * 3.5),
                ("factory2", dx * 6.0, dz * -1.0),
                ("factory1", dx * 1.5, dz * 6.0),
                ("depot",    dx * 6.0, dz * 7.2),
                ("depot",    dx * 9.0, dz * 3.5),
                ("shop",     dx * -3.5, dz * 6.0),
                ("hero",     dx * 3.2, dz * 2.0),
                ("worker",   dx * -2.2, dz * -1.0),
                ("worker",   dx * 1.5, dz * -2.8),
                ("unit",     dx * 4.5, dz * 1.2),
                ("unit",     dx * 5.2, dz * -3.2),
            ]:
                ex, ez = px + ox, py + oz
                if 1 < ex < n - 1 and 1 < ez < n - 1:
                    entities.append({"kind": k, "x": ex, "y": m.height_at(ex, ez), "z": ez, "team": 4 if k == "shop" else team})
            base_idx += 1
        elif kind == "shop":
            entities.append({"kind": "shop", "x": px, "y": y, "z": py, "team": 4})
        elif kind == "chest":
            entities.append({"kind": f"chest{tier}", "x": px, "y": y, "z": py, "team": 4})
        elif kind in ("carbon", "silicon"):
            entities.append({"kind": kind, "x": px, "y": y, "z": py, "team": 4})

    return {
        "name": name,
        "size": n,
        "step": step,
        "terrain": m.terrain,
        "height": m.height,
        "corner": [round(v * step, 4) for v in m.corner],
        "entities": entities,
    }


# --------------------------------------------------------------------- Studio State & ComfyUI Manager

class Studio:
    def __init__(self, comfy_dir: Path, comfy_port: int):
        self.comfy_dir = comfy_dir
        self.comfy_port = comfy_port
        self.comfy_url = f"http://127.0.0.1:{comfy_port}"
        self.comfy_proc: subprocess.Popen | None = None
        self.lock = threading.Lock()
        self.gen_busy: str | None = None
        self.template = json.loads((HERE / "krea2_seamless.api.json").read_text(encoding="utf-8"))
        self.maps = {"ceres": serialize_map("ceres"), "vesta": serialize_map("vesta")}

        RAW_DIR.mkdir(parents=True, exist_ok=True)
        PROC_DIR.mkdir(parents=True, exist_ok=True)

        self.slots: dict[str, dict] = {}
        self.stats: dict[str, dict] = {}
        self._load_state()
        self._reprocess_all_existing()

    def _load_state(self) -> None:
        saved = {}
        if STATE_PATH.exists():
            try:
                saved = json.loads(STATE_PATH.read_text(encoding="utf-8"))
            except Exception:
                saved = {}
        for default in DEFAULT_SLOTS:
            sid = default["id"]
            slot = copy.deepcopy(default)
            if sid in saved:
                slot.update({k: v for k, v in saved[sid].items() if k in slot})
            self.slots[sid] = slot
            raw_path = RAW_DIR / f"{sid}_raw.png"
            if not raw_path.exists() and slot.get("seed_raw"):
                src = CACHE_ROOT / slot["seed_raw"]
                if src.exists():
                    shutil.copy2(src, raw_path)

    def save_state(self) -> None:
        STATE_PATH.write_text(json.dumps(self.slots, indent=2), encoding="utf-8")

    def _reprocess_all_existing(self) -> None:
        for sid, slot in self.slots.items():
            raw_path = RAW_DIR / f"{sid}_raw.png"
            if raw_path.exists():
                self.reprocess_slot(sid)
            else:
                # Fallback placeholder so WebGL always has a valid texture before first ComfyUI run
                proc_path = PROC_DIR / f"{sid}.png"
                if not proc_path.exists():
                    if slot["kind"] == "structure":
                        # Reuse struct_base raw if present so structures look good immediately
                        base_raw = RAW_DIR / "struct_base_raw.png"
                        if base_raw.exists():
                            im, st = process_slot_image(Image.open(base_raw).convert("RGB"), slot)
                            im.save(proc_path)
                            self.stats[sid] = st
                            continue
                        Image.new("L", (slot["size"], slot["size"]), 170).save(proc_path)
                    else:
                        Image.new("RGB", (slot["size"], slot["size"]), TANDY["Dark"]).save(proc_path)

    def reprocess_slot(self, sid: str) -> dict:
        slot = self.slots[sid]
        raw_path = RAW_DIR / f"{sid}_raw.png"
        if not raw_path.exists():
            # Fallback to struct_base if structure slot has no raw yet
            if slot["kind"] == "structure" and (RAW_DIR / "struct_base_raw.png").exists():
                raw_img = Image.open(RAW_DIR / "struct_base_raw.png").convert("RGB")
            else:
                return {"has_raw": False}
        else:
            raw_img = Image.open(raw_path).convert("RGB")

        out_im, st = process_slot_image(raw_img, slot)
        out_im.save(PROC_DIR / f"{sid}.png")
        st["has_raw"] = raw_path.exists()
        self.stats[sid] = st
        return st

    def comfy_status(self) -> dict:
        running = False
        device = None
        try:
            req = urllib.request.Request(f"{self.comfy_url}/system_stats")
            with urllib.request.urlopen(req, timeout=1.2) as resp:
                data = json.loads(resp.read().decode("utf-8"))
                running = True
                device = data.get("devices", [{}])[0].get("name", "GPU")
        except Exception:
            running = False
        return {"running": running, "device": device, "port": self.comfy_port, "busy": self.gen_busy}

    def ensure_comfy(self) -> None:
        if self.comfy_status()["running"]:
            return
        if self.comfy_proc is None or self.comfy_proc.poll() is not None:
            self.comfy_proc = start_comfy_server(self.comfy_dir, self.comfy_port, STUDIO_DIR / "comfy_server.log")
        wait_for_server(self.comfy_url, timeout_s=180.0)
        check_nodes(self.comfy_url)

    def stop_comfy(self) -> bool:
        if self.comfy_proc is not None and self.comfy_proc.poll() is None:
            self.comfy_proc.terminate()
            try:
                self.comfy_proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                self.comfy_proc.kill()
            self.comfy_proc = None
            return True
        return False

    def generate_slot(self, sid: str) -> dict:
        with self.lock:
            self.gen_busy = sid
            try:
                self.ensure_comfy()
                slot = self.slots[sid]
                t0 = time.time()
                raw_img = run_comfy_job(
                    self.comfy_url,
                    self.template,
                    "studio",
                    {
                        "name": sid,
                        "prompt": slot["prompt"],
                        "seed": int(slot["seed"]),
                        "tile_x": bool(slot["tile_x"]),
                        "tile_y": bool(slot["tile_y"]),
                    },
                    steps=int(slot.get("steps", 10)),
                    width=1024,
                    height=1024,
                )
                raw_img.save(RAW_DIR / f"{sid}_raw.png")
                st = self.reprocess_slot(sid)
                st["elapsed_s"] = round(time.time() - t0, 1)
                return st
            finally:
                self.gen_busy = None

    def export_to_game(self) -> list[str]:
        GAME_TEX_DIR.mkdir(parents=True, exist_ok=True)
        exported = []
        for sid in self.slots:
            src = PROC_DIR / f"{sid}.png"
            if src.exists():
                shutil.copy2(src, GAME_TEX_DIR / f"{sid}.png")
                exported.append(f"{sid}.png")
        return exported


# --------------------------------------------------------------------- HTTP Server

def make_handler(studio: Studio):
    html_path = HERE / "studio.html"

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):
            pass  # keep terminal clean

        def _send_json(self, obj: dict, status: int = 200) -> None:
            data = json.dumps(obj).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(data)

        def _send_bytes(self, data: bytes, ctype: str, status: int = 200) -> None:
            self.send_response(status)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(data)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(data)

        def _read_json(self) -> dict:
            n = int(self.headers.get("Content-Length", "0"))
            return json.loads(self.rfile.read(n).decode("utf-8")) if n > 0 else {}

        def do_GET(self):
            parsed = urllib.parse.urlparse(self.path)
            path = parsed.path

            if path in ("/", "/index.html"):
                self._send_bytes(html_path.read_bytes(), "text/html; charset=utf-8")
                return

            if path == "/api/state":
                self._send_json({
                    "slots": [studio.slots[d["id"]] for d in DEFAULT_SLOTS],
                    "stats": studio.stats,
                    "tandy": TANDY,
                    "comfy": studio.comfy_status(),
                })
                return

            if path.startswith("/api/map/"):
                mname = path.split("/")[-1]
                if mname in studio.maps:
                    self._send_json(studio.maps[mname])
                    return
                self._send_json({"error": "unknown map"}, 404)
                return

            if path.startswith("/api/tex/"):
                sid = path.split("/")[-1]
                p = PROC_DIR / f"{sid}.png"
                if p.exists():
                    self._send_bytes(p.read_bytes(), "image/png")
                    return
                self._send_json({"error": "not found"}, 404)
                return

            if path.startswith("/api/preview2x2/"):
                sid = path.split("/")[-1]
                p = PROC_DIR / f"{sid}.png"
                if p.exists() and sid in studio.slots:
                    slot = studio.slots[sid]
                    im = Image.open(p).convert("RGB")
                    tiled = offset_tile_2x2(im, bool(slot["tile_x"]), bool(slot["tile_y"]))
                    tiled = tiled.resize((256, 256), Image.Resampling.NEAREST)
                    buf = io.BytesIO(); tiled.save(buf, format="PNG")
                    self._send_bytes(buf.getvalue(), "image/png")
                    return
                self._send_json({"error": "not found"}, 404)
                return

            if path.startswith("/api/raw2x2/"):
                sid = path.split("/")[-1]
                p = RAW_DIR / f"{sid}_raw.png"
                if not p.exists() and sid.startswith("struct_"):
                    p = RAW_DIR / "struct_base_raw.png"
                if p.exists() and sid in studio.slots:
                    slot = studio.slots[sid]
                    im = Image.open(p).convert("RGB").resize((128, 128), Image.Resampling.LANCZOS)
                    tiled = offset_tile_2x2(im, bool(slot["tile_x"]), bool(slot["tile_y"]))
                    buf = io.BytesIO(); tiled.save(buf, format="PNG")
                    self._send_bytes(buf.getvalue(), "image/png")
                    return
                self._send_json({"error": "not found"}, 404)
                return

            self.send_error(HTTPStatus.NOT_FOUND)

        def do_POST(self):
            parsed = urllib.parse.urlparse(self.path)
            path = parsed.path
            try:
                body = self._read_json()

                if path == "/api/reprocess":
                    sid = body.get("id")
                    if sid and sid in studio.slots:
                        slot = studio.slots[sid]
                        for k in ("prompt", "seed", "steps", "tile_x", "tile_y", "dither", "dither_strength",
                                  "palette", "vmin", "vmax", "gamma", "sat", "median", "green_boost"):
                            if k in body:
                                slot[k] = body[k]
                        studio.save_state()
                        st = studio.reprocess_slot(sid)
                        self._send_json({"ok": True, "slot": slot, "stats": st})
                        return
                    self._send_json({"error": "unknown slot"}, 400)
                    return

                if path == "/api/global_dither":
                    mode = body.get("dither", "flat")
                    kind = body.get("kind", "ground")
                    updated = {}
                    for sid, slot in studio.slots.items():
                        if kind == "all" or slot["kind"] == kind:
                            slot["dither"] = mode
                            updated[sid] = studio.reprocess_slot(sid)
                    studio.save_state()
                    self._send_json({"ok": True, "dither": mode, "stats": updated})
                    return

                if path == "/api/generate":
                    sid = body.get("id")
                    if sid not in studio.slots:
                        self._send_json({"error": "unknown slot"}, 400)
                        return
                    slot = studio.slots[sid]
                    for k in ("prompt", "seed", "steps", "tile_x", "tile_y", "dither", "dither_strength",
                              "palette", "vmin", "vmax", "gamma", "sat", "median", "green_boost"):
                        if k in body:
                            slot[k] = body[k]
                    studio.save_state()
                    st = studio.generate_slot(sid)
                    self._send_json({"ok": True, "slot": slot, "stats": st, "comfy": studio.comfy_status()})
                    return

                if path == "/api/comfy/start":
                    studio.ensure_comfy()
                    self._send_json({"ok": True, "comfy": studio.comfy_status()})
                    return

                if path == "/api/comfy/stop":
                    stopped = studio.stop_comfy()
                    self._send_json({"ok": True, "stopped": stopped, "comfy": studio.comfy_status()})
                    return

                if path == "/api/export":
                    files = studio.export_to_game()
                    self._send_json({"ok": True, "exported": files, "dir": str(GAME_TEX_DIR)})
                    return

                self.send_error(HTTPStatus.NOT_FOUND)
            except Exception as e:
                self._send_json({"ok": False, "error": str(e)}, 500)

    return Handler


def main() -> None:
    parser = argparse.ArgumentParser(description="GunGrid Interactive Texture Studio")
    parser.add_argument("--port", type=int, default=8195, help="Studio web UI port")
    parser.add_argument("--comfy-port", type=int, default=8192, help="ComfyUI port")
    parser.add_argument("--comfy-dir", default=r"H:\Stability Matrix\StabilityMatrix-win-x64\Data\Packages\ComfyUI")
    parser.add_argument("--no-browser", action="store_true", help="Do not auto-open browser")
    parser.add_argument("--generate-missing-structures", action="store_true", help="Batch-generate missing structure raw textures then exit")
    args = parser.parse_args()

    studio = Studio(Path(args.comfy_dir), args.comfy_port)

    if args.generate_missing_structures:
        try:
            for sid in ("struct_factory", "struct_depot", "struct_shop"):
                if not (RAW_DIR / f"{sid}_raw.png").exists():
                    print(f"Generating {sid} ...")
                    st = studio.generate_slot(sid)
                    print(f"  done: {st}")
            exported = studio.export_to_game()
            print(f"Exported to {GAME_TEX_DIR}: {exported}")
        finally:
            studio.stop_comfy()
        return

    server = ThreadingHTTPServer(("127.0.0.1", args.port), make_handler(studio))
    url = f"http://127.0.0.1:{args.port}"
    print(f"GunGrid Texture Studio running at {url}")
    print("Press Ctrl+C to stop (also stops any ComfyUI instance started by the studio).")
    if not args.no_browser:
        threading.Timer(0.6, lambda: webbrowser.open(url)).start()
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\nShutting down ...")
    finally:
        studio.stop_comfy()
        server.server_close()


if __name__ == "__main__":
    main()
