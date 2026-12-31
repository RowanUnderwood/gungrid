#!/usr/bin/env bash
# Plays a multiplayer match between two copies of the game on this computer and compares both logs.
#   bash tools/nettest.sh [seconds of play] [game program, default: the project in the editor]
# With HEADLESS=1 it opens no windows.
# With ROUTER=1 the host opens port 7780 on the router (UPnP) and the guest joins the public address, so the match goes
# through the router and back. That needs a router with NAT loopback. The port is closed again at the end.
cd "$(dirname "$0")/.." && . tools/env.sh || exit 1
seconds="${1:-30}"; out="$PWD/build/nettest"; port=$((20000 + RANDOM % 20000))
out="$(cygpath -m "$out" 2>/dev/null || echo "$out")" # Git Bash on Windows
rm -rf "$out"; mkdir -p "$out/host" "$out/guest"
if [ -n "$2" ]; then run=("$2"); else run=("$GODOT" --path game); fi
[ -n "$ROUTER" ] && port=7780
for role in host guest; do
  extra=()
  if [ -n "$ROUTER" ]; then
    if [ $role = host ]; then extra=("--router=$out/address.txt")
    else
      while [ ! -f "$out/address.txt" ] && kill -0 $! 2>/dev/null; do sleep 0.5; done
      [ -f "$out/address.txt" ] || break
      extra=("--address=$(cat "$out/address.txt")")
    fi
  fi
  "${run[@]}" ${HEADLESS:+--headless} -- --scene=net --role=$role --port=$port --seconds="$seconds" --log --logs="$out/$role" --shots="$out" --size=1280x800 "${extra[@]}" > "$out/$role.txt" 2>&1 &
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
