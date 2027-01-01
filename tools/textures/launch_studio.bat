@echo off
REM Launch GunGrid Interactive Texture Studio (http://127.0.0.1:8195)
setlocal
set "PY=H:\Stability Matrix\StabilityMatrix-win-x64\Data\Packages\ComfyUI\venv\Scripts\python.exe"
if not exist "%PY%" (
    echo ERROR: ComfyUI venv Python not found at %PY%
    pause
    exit /b 1
)
"%PY%" "%~dp0studio.py" %*
endlocal
