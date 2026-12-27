"""Balance report for a batch file written by `GunGrid.Headless batch N seed file`."""
import collections
import json
import sys

matches = [json.loads(line) for line in open(sys.argv[1], encoding="utf-8")]
done = [m for m in matches if m["winner"] in (0, 1)]
lengths = sorted(m["seconds"] / 60 for m in matches)
print(f"{len(matches)} matches, {len(matches) - len(done)} undecided, "
      f"team 0 won {sum(m['winner'] == 0 for m in done)}/{len(done)}")
print("length (min) p10/p50/p90: " + " / ".join(f"{lengths[int(len(lengths) * q)]:.1f}" for q in (.1, .5, .9)))

# Share of a side's units that carried each module, compared between winners and losers.
use = collections.defaultdict(lambda: [0.0, 0.0, 0])
for m in done:
    for i, t in enumerate(m["teams"]):
        won = i == m["winner"]
        for mod, n in t["fielded"].items():
            share = n / max(1, t["built"])
            use[mod][0 if won else 1] += share
            use[mod][2] += 1
print(f"\n{'module':16}{'in winners':>11}{'in losers':>11}{'ratio':>7}{'sides':>7}")
rows = [(k, w / len(done), l / len(done), n) for k, (w, l, n) in use.items()]
for k, w, l, n in sorted(rows, key=lambda r: -(r[1] + .01) / (r[2] + .01)):
    print(f"{k:16}{w:11.2f}{l:11.2f}{(w + .01) / (l + .01):7.2f}{n:7}")

for key in ("built", "lost", "modulesFound", "chests", "gathered", "heroDeaths"):
    a = sum(m["teams"][m["winner"]][key] for m in done) / len(done)
    b = sum(m["teams"][1 - m["winner"]][key] for m in done) / len(done)
    print(f"{key:14} winner {a:8.1f}   loser {b:8.1f}")
