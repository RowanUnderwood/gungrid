@echo off
REM ============================================================
REM  ComfyUI - GunGrid texture generation instance on RTX 5090
REM ============================================================
REM  Uses port 8192 (or pass a port as %1) with its own user dir
REM  and SQLite DB so it never collides with Stability Matrix
REM  (8188) or other local ComfyUI instances (8189/8190).
REM  CUDA_DEVICE_ORDER=PCI_BUS_ID matches nvidia-smi: 0 = 5090.
REM ============================================================
setlocal
set "COMFY_DIR=H:\Stability Matrix\StabilityMatrix-win-x64\Data\Packages\ComfyUI"
set "PORT=%~1"
if "%PORT%"=="" set "PORT=8192"
set "CUDA_DEV=0"
set "CUDA_DEVICE_ORDER=PCI_BUS_ID"

if not exist "%COMFY_DIR%\main.py" (
    echo ERROR: ComfyUI not found at %COMFY_DIR%
    exit /b 1
)
cd /d "%COMFY_DIR%"
if not exist "user_gungrid" mkdir "user_gungrid"
title ComfyUI GunGrid Textures - port %PORT% - RTX 5090
echo Starting ComfyUI GunGrid instance on port %PORT%, CUDA device %CUDA_DEV% (RTX 5090)
venv\Scripts\python.exe main.py ^
    --port %PORT% ^
    --cuda-device %CUDA_DEV% ^
    --use-sage-attention ^
    --reserve-vram 0.9 ^
    --disable-all-custom-nodes ^
    --user-directory "%COMFY_DIR%\user_gungrid" ^
    --database-url "sqlite:///user_gungrid/comfyui_gungrid.db"
endlocal
