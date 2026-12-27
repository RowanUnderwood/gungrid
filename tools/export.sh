#!/usr/bin/env bash
# Builds release versions for all platforms into build/. Run from Git Bash.
cd "$(dirname "$0")/.." && . tools/env.sh
G=.tools/godot/Godot_v4.8-stable_mono_win64_console.exe
for t in "Windows x64:windows-x64" "Linux x64:linux-x64" "Windows ARM64:windows-arm64"; do
  dir="build/${t#*:}"; rm -rf "$dir"; mkdir -p "$dir"
  "$G" --headless --path game --export-release "${t%%:*}" 2>&1 | grep -iE 'error|fail' 
  ls "$dir" >/dev/null && du -sh "$dir"
done
