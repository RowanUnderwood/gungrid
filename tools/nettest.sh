#!/usr/bin/env bash
# Plays a multiplayer match between copies of the game on this computer and compares their logs.
#   bash tools/nettest.sh [seconds of play] [game program, default: the project in the editor]
# With HEADLESS=1 it opens no windows. PLAYERS=3 or 4 plays two against two; with 3 the AI has the last seat.
# With ROUTER=1 the host opens port 7780 on the router (UPnP) and the guest joins the public address, so the match goes
# through the router and back. That needs a router with NAT loopback. The port is closed again at the end.
cd "$(dirname "$0")/.." && . tools/env.sh || exit 1
seconds="${1:-30}"; out="$PWD/build/nettest"; port=$((20000 + RANDOM % 20000))
out="$(cygpath -m "$out" 2>/dev/null || echo "$out")" # Git Bash on Windows
players="${PLAYERS:-2}"; roles=(host guest guest2 guest3); roles=("${roles[@]:0:$players}")
rm -rf "$out"; for role in "${roles[@]}"; do mkdir -p "$out/$role"; done
if [ -n "$2" ]; then run=("$2"); else run=("$GODOT" --path game); fi
[ -n "$ROUTER" ] && port=7780
for role in "${roles[@]}"; do
  extra=("--players=$players")
  if [ -n "$ROUTER" ]; then
    if [ $role = host ]; then extra+=("--router=$out/address.txt")
    else
      while [ ! -f "$out/address.txt" ] && kill -0 $! 2>/dev/null; do sleep 0.5; done
      [ -f "$out/address.txt" ] || break
      extra+=("--address=$(cat "$out/address.txt")")
    fi
  fi
  "${run[@]}" ${HEADLESS:+--headless} -- --scene=net --role=$role --port=$port --seconds="$seconds" --log --logs="$out/$role" --shots="$out" --size=1280x800 "${extra[@]}" > "$out/$role.txt" 2>&1 &
  sleep 1
done
wait
grep -hE "^(ok|FAIL|NET|result|TEST)|ERROR|Exception" "$out"/*.txt
for role in "${roles[@]}"; do grep -q "NET TEST PASSED" "$out/$role.txt" || exit 1; done
# The first match was played to its end. The second was left early, where the guest is always a tick or two behind.
same=0
for f in $(ls "$out/host" | head -n 2); do for role in "${roles[@]:1}"; do cmp "$out/host/$f" "$out/$role/$f" || same=1; done; done
[ $same -eq 0 ] && echo "All logs of the finished match are the same"
exit $same
