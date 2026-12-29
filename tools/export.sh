#!/usr/bin/env bash
# Builds release versions into build/. Works on Linux and in Git Bash.
#   bash tools/export.sh               all platforms
#   bash tools/export.sh linux-x64     only the ones named: windows-x64, linux-x64, windows-arm64
cd "$(dirname "$0")/.." && . tools/env.sh || exit 1
[ -n "$GODOT" ] || { echo "No Godot editor for this system under .tools/godot"; exit 1; }
[ $# -gt 0 ] || set -- windows-x64 linux-x64 windows-arm64
failed=0
for t in "$@"; do
  case "$t" in
    windows-x64) preset="Windows x64" file=GunGrid.exe ;;
    linux-x64) preset="Linux x64" file=GunGrid.x86_64 ;;
    windows-arm64) preset="Windows ARM64" file=GunGrid.exe ;;
    *) echo "Unknown platform: $t"; exit 1 ;;
  esac
  dir="build/$t"; rm -rf "$dir"; mkdir -p "$dir"
  log="$("$GODOT" --headless --path game --export-release "$preset" 2>&1)"; code=$?
  grep -iE 'error|fail|template' <<< "$log"
  if [ $code -eq 0 ] && [ -f "$dir/$file" ]; then du -sh "$dir"; else echo "FAILED: $t (exit $code)"; failed=1; fi
done
exit $failed
