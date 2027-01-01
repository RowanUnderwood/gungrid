"""Standalone GunGrid seamless texture generator & Tandy 16-color post-processor.

Submits prompts to a running ComfyUI instance (using native SeamlessTiling +
SeamlessTilingVAE with Krea 2 Turbo FP8 + qwen_image_vae) and post-processes
the outputs into GunGrid's strict Tandy 1000 / CGA 16-color palette while
respecting docs/ART.md (no 1-pixel high-contrast ground dither).

Supports map-specific biome presets (--map ceres_cut | vesta_cross | all).
Does not modify any files in game/ or sim/. Outputs default to .cache/textures/<map>/.
"""

from __future__ import annotations

import argparse
import copy
import io
import json
import os
import subprocess
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageEnhance, ImageFilter

# Exact Tandy 1000 / CGA 16-color palette from game/src/Palette.cs
TANDY = {
    "Black":    (0x00, 0x00, 0x00),
    "Blue":     (0x00, 0x00, 0xAA),
    "Green":    (0x00, 0xAA, 0x00),
    "Cyan":     (0x00, 0xAA, 0xAA),
    "Red":      (0xAA, 0x00, 0x00),
    "Magenta":  (0xAA, 0x00, 0xAA),
    "Brown":    (0xAA, 0x55, 0x00),
    "Grey":     (0xAA, 0xAA, 0xAA),
    "Dark":     (0x55, 0x55, 0x55),
    "LBlue":    (0x55, 0x55, 0xFF),
    "LGreen":   (0x55, 0xFF, 0x55),
    "LCyan":    (0x55, 0xFF, 0xFF),
    "LRed":     (0xFF, 0x55, 0x55),
    "LMagenta": (0xFF, 0x55, 0xFF),
    "Yellow":   (0xFF, 0xFF, 0x55),
    "White":    (0xFF, 0xFF, 0xFF),
}

# Strict Tandy palette-darken mapping for explored fog (replaces 1px black-out dither in docs/ART.md)
FOG_DARKEN = {
    "White":    "Grey",
    "Grey":     "Dark",
    "Brown":    "Dark",
    "Cyan":     "Blue",
    "Green":    "Dark",
    "Red":      "Dark",
    "Magenta":  "Dark",
    "Dark":     "Black",
    "Blue":     "Black",
    "Black":    "Black",
}

# Per-terrain muted sub-palettes (bright 8 colors stay reserved for units/shots/UI)
SUBPALETTES = {
    "ceres_low":   ["Black", "Dark", "Brown"],
    "ceres_high":  ["Black", "Dark", "Brown", "Grey"],
    "ceres_rough": ["Black", "Dark", "Brown", "Red"],
    "ceres_cliff": ["Black", "Dark", "Brown", "Grey"],
    "vesta_low":   ["Black", "Dark", "Green"],
    "vesta_high":  ["Black", "Dark", "Grey", "Green"],
    "vesta_rough": ["Black", "Dark", "Brown", "Green"],
    "vesta_cliff": ["Black", "Dark", "Grey", "Green"],
    "coolant":     ["Black", "Blue", "Cyan"],
}

# Map biome suites
MAP_JOBS: dict[str, list[dict]] = {
    "ceres_cut": [
        # Three distinct ground_low candidates designed to read cleanly in flat mode
        # AND stay visible through strict-Tandy fog (Brown -> Dark against Black).
        {
            "name": "ground_low_a",
            "kind": "ground",
            "palette": "ceres_low",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 201101,
            "value_range": (0.02, 0.56),
            "gamma": 1.15,
            "sat": 1.65,
            "prompt": (
                "Orthographic top-down flat game terrain texture of dark asteroid quarry ground "
                "combining large compacted charcoal basalt bedrock expanses with broad sweeping drifts "
                "of warm ochre-brown iron dust and dry rust-colored silt patches. Completely flat even "
                "diffuse overcast top-down lighting with zero directional cast shadows. Clean broad "
                "high-contrast organic shapes separating dark charcoal rock, deep black crevices, and "
                "muted warm brown dust patches, crisp 1990s sci-fi RTS ground tile, seamless repeating pattern."
            ),
        },
        {
            "name": "ground_low_b",
            "kind": "ground",
            "palette": "ceres_low",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 201202,
            "value_range": (0.02, 0.56),
            "gamma": 1.18,
            "sat": 1.65,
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
            "name": "ground_low_c",
            "kind": "ground",
            "palette": "ceres_low",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 201303,
            "value_range": (0.02, 0.56),
            "gamma": 1.15,
            "sat": 1.65,
            "prompt": (
                "Orthographic top-down flat game terrain texture of worn dark industrial mining floor "
                "cut into asteroid bedrock, featuring broad dark iron-grey stone plates, heavy recessed "
                "black expansion seams, and large patches of rusted ochre-brown ore dust and corroded "
                "plates. Completely flat diffuse lighting from straight above with no cast shadows. "
                "Clean chunky macro shapes, muted charcoal, black seams, and earthy rust-brown patches "
                "for a retro 16-color sci-fi RTS ground tile, seamless repeating texture."
            ),
        },
        # Kept from initial Ceres Cut run
        {
            "name": "ground_high",
            "kind": "ground",
            "palette": "ceres_high",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 100202,
            "value_range": (0.04, 0.62),
            "gamma": 1.35,
            "sat": 1.35,
            "prompt": (
                "Orthographic top-down flat game terrain texture of worn industrial asteroid plateau decking "
                "and light grey-brown fractured bedrock with large dusty stone plates and faint bolted mining "
                "platform seams embedded in the rock. Completely even flat diffuse top-down lighting with no "
                "directional shadows. Muted medium grey, slate, and warm dusty brown palette, clean broad forms "
                "suitable for a classic sci-fi RTS high-ground plateau tile, seamless repeating texture."
            ),
        },
        {
            "name": "rough_ground",
            "kind": "ground",
            "palette": "ceres_rough",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 100303,
            "value_range": (0.04, 0.64),
            "gamma": 1.05,
            "sat": 1.15,
            "prompt": (
                "Orthographic top-down flat game terrain texture of broken rusty slag gravel, jagged dark iron "
                "rubble, and cracked reddish-brown industrial scree that slows wheeled vehicles. Completely even "
                "flat diffuse top-down lighting without hard directional shadows. Bold clustered rust-brown, "
                "dark iron grey, and deep charcoal crevices with large chunky stones clearly readable at low "
                "resolution, seamless repeating RTS rough terrain tile."
            ),
        },
        {
            "name": "cliff_wall",
            "kind": "ground",
            "palette": "ceres_cliff",
            "tile_x": True,
            "tile_y": False,
            "size": 128,
            "seed": 100404,
            "value_range": (0.04, 0.64),
            "gamma": 1.15,
            "sat": 1.2,
            "prompt": (
                "Orthographic straight-on elevation texture of layered rocky cliff strata and cut industrial "
                "mining rock wall with horizontal sedimentary ledges, broad basalt blocks, and subtle vertical "
                "cracks. Even flat diffuse lighting with no dramatic shadows. Muted charcoal, slate grey, and "
                "ochre-brown rock bands, chunky readable forms for a retro sci-fi RTS cliff face, seamless "
                "horizontally."
            ),
        },
        {
            "name": "structure_plates",
            "kind": "structure",
            "palette": "structure",
            "tile_x": True,
            "tile_y": True,
            "size": 64,
            "seed": 100505,
            "value_range": (0.02, 0.96),
            "gamma": 1.1,
            "sat": 0.0,
            "prompt": (
                "Orthographic flat front view of sci-fi industrial armored hull plating and riveted metal wall "
                "panels with recessed maintenance hatches, clean geometric panel seams, and narrow louvered vents. "
                "Strictly neutral monochrome greyscale metal with flat even lighting and crisp dark seam lines, "
                "no rust, no text, no logos, bold simplified shapes readable at small pixel sizes, seamless tile."
            ),
        },
    ],
    "vesta_cross": [
        # Reclaimed industrial / weathered concrete & moss-cracked installation biome:
        # Distinct from Ceres Cut's warm basalt quarry; Green patches step down to Dark in fog.
        {
            "name": "ground_low",
            "kind": "ground",
            "palette": "vesta_low",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 301101,
            "value_range": (0.02, 0.56),
            "gamma": 1.15,
            "sat": 1.65,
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
            "name": "ground_high",
            "kind": "ground",
            "palette": "vesta_high",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 301202,
            "value_range": (0.04, 0.64),
            "gamma": 1.32,
            "sat": 1.45,
            "green_boost": 1.5,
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
            "name": "rough_ground",
            "kind": "ground",
            "palette": "vesta_rough",
            "tile_x": True,
            "tile_y": True,
            "size": 128,
            "seed": 301303,
            "value_range": (0.03, 0.62),
            "gamma": 1.12,
            "sat": 1.45,
            "green_boost": 3.5,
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
            "name": "cliff_wall",
            "kind": "ground",
            "palette": "vesta_cliff",
            "tile_x": True,
            "tile_y": False,
            "size": 128,
            "seed": 301404,
            "value_range": (0.04, 0.64),
            "gamma": 1.20,
            "sat": 1.45,
            "green_boost": 3.5,
            "prompt": (
                "Orthographic straight-on elevation texture of a monumental brutalist poured-concrete "
                "retaining wall and tiered industrial canal bulkhead with heavy horizontal structural "
                "ribs, weathered grey concrete blocks, recessed black drainage channels, and vertical "
                "streaks of dark green moss. Even flat diffuse lighting with no dramatic shadows. "
                "Chunky readable retro sci-fi RTS cliff bulkhead wall, seamless horizontally."
            ),
        },
    ],
}


def http_json(url: str, data: dict | None = None, timeout: float = 30.0) -> dict:
    body = json.dumps(data).encode("utf-8") if data is not None else None
    headers = {"Content-Type": "application/json"} if body is not None else {}
    req = urllib.request.Request(url, data=body, headers=headers)
    with urllib.request.urlopen(req, timeout=timeout) as resp:
        return json.loads(resp.read().decode("utf-8"))


def http_bytes(url: str, timeout: float = 60.0) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as resp:
        return resp.read()


def wait_for_server(base_url: str, timeout_s: float = 180.0) -> dict:
    deadline = time.time() + timeout_s
    last_err = None
    while time.time() < deadline:
        try:
            return http_json(f"{base_url}/system_stats", timeout=5.0)
        except Exception as e:
            last_err = e
            time.sleep(1.5)
    raise RuntimeError(f"ComfyUI at {base_url} did not respond within {timeout_s}s: {last_err}")


def check_nodes(base_url: str) -> None:
    for node_id in ("SeamlessTiling", "SeamlessTilingVAE", "UNETLoader", "CLIPLoader", "VAELoader"):
        info = http_json(f"{base_url}/object_info/{node_id}", timeout=15.0)
        if node_id not in info:
            raise RuntimeError(f"Required ComfyUI node missing: {node_id}")


def run_comfy_job(base_url: str, template: dict, map_name: str, job: dict,
                  steps: int, width: int, height: int) -> Image.Image:
    wf = copy.deepcopy(template)
    wf["4"]["inputs"]["tile_x"] = bool(job.get("tile_x", True))
    wf["4"]["inputs"]["tile_y"] = bool(job.get("tile_y", True))
    wf["5"]["inputs"]["tile_x"] = bool(job.get("tile_x", True))
    wf["5"]["inputs"]["tile_y"] = bool(job.get("tile_y", True))
    wf["6"]["inputs"]["text"] = job["prompt"]
    wf["8"]["inputs"]["width"] = width
    wf["8"]["inputs"]["height"] = height
    wf["9"]["inputs"]["seed"] = int(job["seed"])
    wf["9"]["inputs"]["steps"] = int(steps)
    wf["11"]["inputs"]["filename_prefix"] = f"gungrid_tex/{map_name}_{job['name']}"

    res = http_json(f"{base_url}/prompt", {"prompt": wf}, timeout=30.0)
    prompt_id = res["prompt_id"]

    deadline = time.time() + 300.0
    while time.time() < deadline:
        hist = http_json(f"{base_url}/history/{prompt_id}", timeout=15.0)
        if prompt_id in hist:
            entry = hist[prompt_id]
            status = entry.get("status", {})
            if status.get("status_str") == "error":
                raise RuntimeError(f"ComfyUI execution failed for {map_name}/{job['name']}: {status}")
            outputs = entry.get("outputs", {})
            if "11" in outputs and outputs["11"].get("images"):
                img_info = outputs["11"]["images"][0]
                qs = urllib.parse.urlencode({
                    "filename": img_info["filename"],
                    "subfolder": img_info.get("subfolder", ""),
                    "type": img_info.get("type", "output"),
                })
                raw = http_bytes(f"{base_url}/view?{qs}")
                return Image.open(io.BytesIO(raw)).convert("RGB")
        time.sleep(1.0)
    raise TimeoutError(f"Timed out waiting for ComfyUI job {map_name}/{job['name']} ({prompt_id})")


# --------------------------------------------------------------------- seamless post-processing

def wrap_3x3(img: Image.Image, tile_x: bool, tile_y: bool) -> Image.Image:
    w, h = img.size
    arr = np.asarray(img)
    if tile_x:
        arr = np.concatenate([arr, arr, arr], axis=1)
    else:
        arr = np.concatenate([arr[:, :1].repeat(w, axis=1), arr, arr[:, -1:].repeat(w, axis=1)], axis=1)
    if tile_y:
        arr = np.concatenate([arr, arr, arr], axis=0)
    else:
        arr = np.concatenate([arr[:1, :].repeat(h, axis=0), arr, arr[-1:, :].repeat(h, axis=0)], axis=0)
    return Image.fromarray(arr)


def crop_center_3x3(img: Image.Image) -> Image.Image:
    w3, h3 = img.size
    w, h = w3 // 3, h3 // 3
    return img.crop((w, h, 2 * w, 2 * h))


def prepare_tile(img: Image.Image, target_size: int, tile_x: bool, tile_y: bool,
                 value_range: tuple[float, float], median_size: int = 5,
                 gamma: float = 1.0, sat: float = 1.0, green_boost: float = 0.0) -> np.ndarray:
    """Wrap 3x3 -> smooth -> downscale -> normalize tonal range -> crop center."""
    tiled = wrap_3x3(img, tile_x, tile_y)
    mid = target_size * 2
    tiled = tiled.resize((mid * 3, mid * 3), Image.Resampling.LANCZOS)
    if median_size >= 3:
        tiled = tiled.filter(ImageFilter.MedianFilter(size=median_size))
    tiled = tiled.resize((target_size * 3, target_size * 3), Image.Resampling.BOX)
    center = crop_center_3x3(tiled)
    if sat != 1.0:
        center = ImageEnhance.Color(center).enhance(sat)

    arr = np.asarray(center, dtype=np.float32) / 255.0
    lo_p, hi_p = np.percentile(arr, [2.0, 98.0])
    if hi_p > lo_p + 1e-4:
        arr = np.clip((arr - lo_p) / (hi_p - lo_p), 0.0, 1.0)
    if gamma != 1.0:
        arr = np.power(arr, gamma)
    vmin, vmax = value_range
    arr = np.clip(vmin + arr * (vmax - vmin), 0.0, 1.0)
    if green_boost > 0.0:
        # Lift muted olive/moss pixels (where G dominates R and B) so they map to Tandy Green (#00AA00)
        g_excess = np.maximum(0.0, arr[:, :, 1] - np.maximum(arr[:, :, 0], arr[:, :, 2]))
        arr[:, :, 1] = np.clip(arr[:, :, 1] + g_excess * green_boost, 0.0, 1.0)
    return arr


def quantize_palette(rgb01: np.ndarray, color_names: list[str], mode: str = "flat",
                     dither_strength: float = 0.16) -> tuple[np.ndarray, np.ndarray]:
    """Map float RGB [0,1] to exact Tandy palette entries."""
    pal = np.array([TANDY[n] for n in color_names], dtype=np.float32) / 255.0
    h, w, _ = rgb01.shape
    work = rgb01.copy()

    if mode == "coarse2x2":
        b2 = np.array([[0, 2], [3, 1]], dtype=np.float32) / 4.0 - 0.375
        b2_block = np.repeat(np.repeat(b2, 2, axis=0), 2, axis=1)  # 4x4 pixels
        yy = np.arange(h) % 4
        xx = np.arange(w) % 4
        bias = b2_block[np.ix_(yy, xx)][:, :, None] * dither_strength
        work = np.clip(work + bias, 0.0, 1.0)

    weights = np.array([0.30, 0.59, 0.11], dtype=np.float32)
    diff = work[:, :, None, :] - pal[None, None, :, :]
    dist2 = np.sum((diff * diff) * weights[None, None, None, :], axis=-1)
    idx = np.argmin(dist2, axis=-1)

    out = (pal[idx] * 255.0 + 0.5).astype(np.uint8)
    return out, idx


def apply_fog_palette_swap(idx: np.ndarray, color_names: list[str]) -> np.ndarray:
    """Preview strict-Tandy explored fog by swapping each ground color to a darker palette color."""
    fog_pal = np.array([TANDY[FOG_DARKEN[n]] for n in color_names], dtype=np.uint8)
    return fog_pal[idx]


def quantize_structure_mask(rgb01: np.ndarray) -> np.ndarray:
    """Convert structure panel texture into 4 crisp value levels (0, 85, 170, 255)."""
    luma = rgb01[:, :, 0] * 0.30 + rgb01[:, :, 1] * 0.59 + rgb01[:, :, 2] * 0.11
    q = np.digitize(luma, [0.22, 0.52, 0.82])
    vals = np.array([0, 85, 170, 255], dtype=np.uint8)
    return vals[q]


def tint_structure_preview(mask_u8: np.ndarray, team_light: str, team_dark: str) -> np.ndarray:
    ramp = np.array([
        TANDY["Black"],
        TANDY["Dark"],
        TANDY[team_dark],
        TANDY[team_light],
    ], dtype=np.uint8)
    idx = (mask_u8.astype(np.int32) * 3 + 127) // 255
    return ramp[idx]


def offset_tile_2x2(img: Image.Image, tile_x: bool = True, tile_y: bool = True, scale: int = 1) -> Image.Image:
    """Shift by 50% (so seams sit dead center) and repeat 2x2 for visual seam inspection."""
    arr = np.asarray(img)
    h, w = arr.shape[:2]
    if tile_x:
        arr = np.roll(arr, w // 2, axis=1)
    if tile_y:
        arr = np.roll(arr, h // 2, axis=0)
    rep = np.tile(arr, (2, 2, 1)) if arr.ndim == 3 else np.tile(arr, (2, 2))
    out = Image.fromarray(rep)
    if scale > 1:
        out = out.resize((out.width * scale, out.height * scale), Image.Resampling.NEAREST)
    return out


def make_contact_sheet(rows: list[tuple[str, list[tuple[str, Image.Image]]]], cell_px: int = 256) -> Image.Image:
    pad = 12
    label_h = 22
    cols = max(len(items) for _, items in rows)
    width = pad + cols * (cell_px + pad)
    height = pad + len(rows) * (cell_px + label_h + pad)
    sheet = Image.new("RGB", (width, height), (20, 20, 24))
    draw = ImageDraw.Draw(sheet)

    for r_i, (row_title, items) in enumerate(rows):
        y0 = pad + r_i * (cell_px + label_h + pad)
        for c_i, (col_title, im) in enumerate(items):
            x0 = pad + c_i * (cell_px + pad)
            fitted = im.convert("RGB").resize((cell_px, cell_px), Image.Resampling.NEAREST)
            sheet.paste(fitted, (x0, y0 + label_h))
            draw.rectangle([x0 - 1, y0 + label_h - 1, x0 + cell_px, y0 + label_h + cell_px], outline=(70, 70, 80))
            draw.text((x0 + 2, y0 + 4), f"{row_title}: {col_title}", fill=(230, 230, 235))
    return sheet


def measure_seam_delta(img: Image.Image, tile_x: bool, tile_y: bool) -> tuple[float, float]:
    """Mean abs RGB diff across the wrap seam vs. average interior 1px step (ratio ~1.0 = invisible seam)."""
    arr = np.asarray(img, dtype=np.float32)
    dx_ratio = 0.0
    dy_ratio = 0.0
    if tile_x:
        seam_x = np.mean(np.abs(arr[:, 0] - arr[:, -1]))
        inner_x = np.mean(np.abs(arr[:, 1:] - arr[:, :-1])) + 1e-5
        dx_ratio = float(seam_x / inner_x)
    if tile_y:
        seam_y = np.mean(np.abs(arr[0, :] - arr[-1, :]))
        inner_y = np.mean(np.abs(arr[1:, :] - arr[:-1, :])) + 1e-5
        dy_ratio = float(seam_y / inner_y)
    return dx_ratio, dy_ratio


def start_comfy_server(comfy_dir: Path, port: int, log_path: Path) -> subprocess.Popen:
    python_exe = comfy_dir / "venv" / "Scripts" / "python.exe"
    if not python_exe.exists():
        raise FileNotFoundError(f"ComfyUI venv python not found at {python_exe}")
    user_dir = comfy_dir / "user_gungrid"
    user_dir.mkdir(parents=True, exist_ok=True)
    log_path.parent.mkdir(parents=True, exist_ok=True)
    log_file = open(log_path, "w", encoding="utf-8", errors="replace")
    env = os.environ.copy()
    env["CUDA_DEVICE_ORDER"] = "PCI_BUS_ID"
    cmd = [
        str(python_exe),
        "main.py",
        "--port", str(port),
        "--cuda-device", "0",
        "--use-sage-attention",
        "--reserve-vram", "0.9",
        "--disable-all-custom-nodes",
        "--user-directory", str(user_dir),
        "--database-url", "sqlite:///user_gungrid/comfyui_gungrid.db",
    ]
    print(f"Launching ComfyUI on RTX 5090 (port {port}); log -> {log_path}")
    return subprocess.Popen(cmd, cwd=str(comfy_dir), env=env, stdout=log_file, stderr=subprocess.STDOUT)


def process_map(map_name: str, jobs: list[dict], out_dir: Path, base_url: str,
                template: dict, args: argparse.Namespace) -> None:
    raw_dir = out_dir / "raw"
    proc_dir = out_dir / "processed"
    raw_dir.mkdir(parents=True, exist_ok=True)
    proc_dir.mkdir(parents=True, exist_ok=True)

    sheet_rows = []
    report = []

    print(f"\n=== Map: {map_name} -> {out_dir} ===")
    for job in jobs:
        name = job["name"]
        raw_path = raw_dir / f"{name}_raw.png"
        if (args.reprocess_only or args.skip_existing) and raw_path.exists():
            print(f"Reusing existing raw {map_name}/{raw_path.name}")
            raw_img = Image.open(raw_path).convert("RGB")
        else:
            t0 = time.time()
            print(f"Generating {map_name}/{name} ({args.gen_size}x{args.gen_size}, {args.steps} steps, tile_x={job['tile_x']}, tile_y={job['tile_y']}) ...")
            raw_img = run_comfy_job(base_url, template, map_name, job, args.steps, args.gen_size, args.gen_size)
            raw_img.save(raw_path)
            print(f"  saved {raw_path.name} in {time.time() - t0:.1f}s")

        rx, ry = measure_seam_delta(raw_img, job["tile_x"], job["tile_y"])
        print(f"  raw seam ratio (1.0 = seamless): x={rx:.2f}, y={ry:.2f}")

        prepared = prepare_tile(
            raw_img,
            target_size=job["size"],
            tile_x=job["tile_x"],
            tile_y=job["tile_y"],
            value_range=job["value_range"],
            median_size=5 if job["kind"] == "ground" else 3,
            gamma=job.get("gamma", 1.0),
            sat=job.get("sat", 1.0),
            green_boost=job.get("green_boost", 0.0),
        )

        raw_seam = offset_tile_2x2(raw_img.resize((128, 128), Image.Resampling.LANCZOS), job["tile_x"], job["tile_y"])

        if job["kind"] == "ground":
            colors = SUBPALETTES[job["palette"]]
            flat_rgb, flat_idx = quantize_palette(prepared, colors, mode="flat")
            coarse_rgb, _ = quantize_palette(prepared, colors, mode="coarse2x2", dither_strength=0.18)
            fog_rgb = apply_fog_palette_swap(flat_idx, colors)

            # Report color share + fog non-black share so we can verify fog readability objectively
            counts = {colors[i]: round(float(np.mean(flat_idx == i) * 100.0), 1) for i in range(len(colors))}
            fog_visible_pct = round(float(np.mean(np.any(fog_rgb > 0, axis=-1)) * 100.0), 1)
            print(f"  flat palette %: {counts} | fog visible %: {fog_visible_pct}%")

            flat_im = Image.fromarray(flat_rgb)
            coarse_im = Image.fromarray(coarse_rgb)
            fog_im = Image.fromarray(fog_rgb)

            flat_im.save(proc_dir / f"{name}_flat_{job['size']}.png")
            coarse_im.save(proc_dir / f"{name}_coarse2x2_{job['size']}.png")
            fog_im.save(proc_dir / f"{name}_fog_{job['size']}.png")

            sheet_rows.append((name, [
                ("Raw 2x2 (seam center)", raw_seam),
                ("Flat 2x2 (LCD-safe)", offset_tile_2x2(flat_im, job["tile_x"], job["tile_y"])),
                ("Coarse 2x2 block dither", offset_tile_2x2(coarse_im, job["tile_x"], job["tile_y"])),
                ("Strict Tandy Fog", offset_tile_2x2(fog_im, job["tile_x"], job["tile_y"])),
            ]))
            report.append({
                "name": name,
                "seam_x": round(rx, 3),
                "seam_y": round(ry, 3),
                "colors": counts,
                "fog_visible_pct": fog_visible_pct,
            })
        else:
            mask = quantize_structure_mask(prepared)
            mask_im = Image.fromarray(mask, mode="L")
            cyan_im = Image.fromarray(tint_structure_preview(mask, "LCyan", "Cyan"))
            red_im = Image.fromarray(tint_structure_preview(mask, "LRed", "Red"))

            mask_im.save(proc_dir / f"{name}_mask_{job['size']}.png")
            cyan_im.save(proc_dir / f"{name}_cyan_{job['size']}.png")
            red_im.save(proc_dir / f"{name}_red_{job['size']}.png")

            sheet_rows.append((name, [
                ("Raw 2x2 (seam center)", raw_seam),
                ("4-level mask 2x2", offset_tile_2x2(mask_im.convert("RGB"), True, True)),
                ("Team Cyan tint", offset_tile_2x2(cyan_im, True, True)),
                ("Team Red tint", offset_tile_2x2(red_im, True, True)),
            ]))
            report.append({"name": name, "seam_x": round(rx, 3), "seam_y": round(ry, 3), "levels": 4})

    sheet = make_contact_sheet(sheet_rows, cell_px=256)
    sheet_path = out_dir / "contact_sheet.png"
    sheet.save(sheet_path)
    (out_dir / "report.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"Contact sheet saved to: {sheet_path}")


def main() -> None:
    parser = argparse.ArgumentParser(description="Generate & quantize GunGrid seamless map textures via ComfyUI.")
    parser.add_argument("--map", default="all", choices=["ceres_cut", "vesta_cross", "all"], help="Which map suite to run")
    parser.add_argument("--url", default="http://127.0.0.1:8192", help="ComfyUI server base URL")
    parser.add_argument("--port", type=int, default=8192, help="Port used with --launch")
    parser.add_argument("--launch", action="store_true", help="Launch local ComfyUI 5090 instance and shut it down when finished")
    parser.add_argument("--comfy-dir", default=r"H:\Stability Matrix\StabilityMatrix-win-x64\Data\Packages\ComfyUI", help="ComfyUI install directory")
    parser.add_argument("--out-root", default=None, help="Root output directory (default: <repo>/.cache/textures)")
    parser.add_argument("--steps", type=int, default=10, help="Krea 2 Turbo sampling steps")
    parser.add_argument("--gen-size", type=int, default=1024, help="Generation width/height in ComfyUI")
    parser.add_argument("--only", nargs="*", help="Only run specific job names")
    parser.add_argument("--skip-existing", action="store_true", help="Reuse existing raw PNGs instead of regenerating them")
    parser.add_argument("--reprocess-only", action="store_true", help="Skip ComfyUI completely and re-quantize existing raw PNGs")
    args = parser.parse_args()

    here = Path(__file__).resolve().parent
    repo_root = here.parent.parent
    out_root = Path(args.out_root) if args.out_root else repo_root / ".cache" / "textures"

    template = json.loads((here / "krea2_seamless.api.json").read_text(encoding="utf-8"))
    map_names = list(MAP_JOBS.keys()) if args.map == "all" else [args.map]

    # Determine if any job actually needs ComfyUI
    selected: list[tuple[str, list[dict], Path]] = []
    needs_comfy = False
    for m in map_names:
        jobs = [j for j in MAP_JOBS[m] if not args.only or j["name"] in args.only]
        if not jobs:
            continue
        out_dir = out_root / m
        selected.append((m, jobs, out_dir))
        if not args.reprocess_only:
            for j in jobs:
                if not (args.skip_existing and (out_dir / "raw" / f"{j['name']}_raw.png").exists()):
                    needs_comfy = True

    base_url = f"http://127.0.0.1:{args.port}" if args.launch else args.url
    proc: subprocess.Popen | None = None
    try:
        if needs_comfy:
            if args.launch:
                proc = start_comfy_server(Path(args.comfy_dir), args.port, out_root / "comfy_server.log")
            print(f"Connecting to ComfyUI at {base_url} ...")
            stats = wait_for_server(base_url, timeout_s=180.0)
            dev = stats.get("devices", [{}])[0].get("name", "unknown GPU")
            print(f"Connected: {dev}")
            check_nodes(base_url)
            print("Verified native SeamlessTiling and SeamlessTilingVAE nodes.")

        for m, jobs, out_dir in selected:
            process_map(m, jobs, out_dir, base_url, template, args)
    finally:
        if proc is not None and proc.poll() is None:
            print("Stopping ComfyUI instance ...")
            proc.terminate()
            try:
                proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                proc.kill()


if __name__ == "__main__":
    main()
