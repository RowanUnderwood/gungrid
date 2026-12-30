#!/usr/bin/env bash
# Plays a multiplayer match between two copies of the game on this computer and compares both logs.
#   bash tools/nettest.sh [seconds of play] [game program, default: the project in the editor]
# With HEADLESS=1 it opens no windows.
cd "$(dirname "$0")/.." && . tools/env.sh || exit 1
seconds="${1:-30}"; out="$PWD/build/nettest"; port=$((20000 + RANDOM % 20000))
out="$(cygpath -m "$out" 2>/dev/null || echo "$out")" # Git Bash on Windows
rm -rf "$out"; mkdir -p "$out/host" "$out/guest"
if [ -n "$2" ]; then run=("$2"); else run=("$GODOT" --path game); fi
for role in host guest; do
  "${run[@]}" ${HEADLESS:+--headless} -- --scene=net --role=$role --port=$port --seconds="$seconds" --log --logs="$out/$role" --shots="$out" --size=1280x800 > "$out/$role.txt" 2>&1 &
  sleep 1
done
wait
grep -hE "^(ok|FAIL|NET|result|TEST)|ERROR|Exception" "$out"/*.txt
grep -q "NET TEST PASSED" "$out/host.txt" && grep -q "NET TEST PASSED" "$out/guest.txt" || exit 1
# The first match was played to its end. The second was left early, where the guest is always a tick or two behind.
same=0
for f in $(ls "$out/host" | head -n 2); do cmp "$out/host/$f" "$out/guest/$f" || same=1; done
[ $same -eq 0 ] && echo "Both logs of the finished match are the same"
exit $same
