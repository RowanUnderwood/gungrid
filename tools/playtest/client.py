"""Playtest client for the GunGrid bridge (see docs/PROTOCOL.md). Standard library only.

    python tools/playtest/client.py [seed]     play a simple scripted match against the built-in AI
"""
import json
import math
import socket
import sys


class GunGrid:
    def __init__(self, port=7777, team=0):
        self.team = team
        self.sock = socket.create_connection(("127.0.0.1", port), timeout=300)
        self.file = self.sock.makefile("rw", encoding="utf-8", newline="\n")

    def call(self, op, **kw):
        self.file.write(json.dumps({"op": op, "team": self.team, **kw}) + "\n")
        self.file.flush()
        reply = json.loads(self.file.readline())
        if not reply["ok"]:
            raise RuntimeError(reply["error"])
        return reply

    def reset(self, seed=1, arena=False, bots=(1,)):
        return self.call("reset", seed=seed, arena=arena, bots=list(bots))

    def observe(self):
        return self.call("observe")["state"]

    def do(self, type, **kw):
        self.call("command", commands=[{"type": type, **kw}])

    def step(self, seconds=1.0):
        return self.call("step", n=max(1, round(seconds * 30)))


def mine(s, kind):
    return [e for e in s["entities"] if e["team"] == s["team"] and e["kind"] == kind]


def pool(s, kind):
    return [m["module"] for m in s["modules"] if m["state"] == "pool" and m["module"]["kind"] == kind]


def play(g, seed):
    """Deliberately simple: one cannon design, more factories, attack in waves."""
    spots = g.reset(seed)["spots"]
    bases = [p for p in spots if p["kind"] == "base"]
    home, foe = bases[g.team], bases[1 - g.team]
    s = g.observe()
    body = next(m for m in pool(s, "body") if m["id"] == "body_drive")
    guns = [m for m in pool(s, "weapon") if m["id"] == "wpn_cannon"]
    g.do("saveDesign", grid=4, text="Twin", layout=[
        {"uid": body["uid"], "x": 1, "y": 2, "rot": 0},
        {"uid": guns[0]["uid"], "x": 1, "y": 1, "rot": 0},
        {"uid": guns[1]["uid"], "x": 0, "y": 2, "rot": 0},
        {"uid": next(m for m in pool(s, "passive"))["uid"], "x": 2, "y": 2, "rot": 0}])
    sites = [(home["x"] + dx, home["y"] + dy) for dx, dy in
             ((6.5, -4.5), (6.5, 4.5), (1, -6), (4, -6), (8, 0), (-2, -6), (7, 8), (4, 7), (8, -8), (-5, -6))]
    nxt, wave = 0, 0
    while s["winner"] < 0 and s["seconds"] < 2400:
        for msg in g.step(3)["messages"]:
            if "hero" in msg:
                print(f"{s['seconds']:6.0f}s {msg}")
        s = g.observe()
        workers, facs, units = mine(s, "worker"), [f for f in mine(s, "factory") if f["done"]], mine(s, "unit")
        if len(workers) < 14:
            g.do("trainWorker")
        busy = any(w["order"] == "build" for w in workers)
        want = "factory1" if not mine(s, "factory") or (s["carbon"] > 350 and len(facs) < 4) else \
               "depot" if s["capMax"] - s["capUsed"] < 10 else None
        if want and not busy and workers and nxt < 40 and s["carbon"] >= 120:
            x, y = sites[nxt % len(sites)]
            nxt += 1
            g.do("build", units=[workers[0]["id"]], text=want, x=x, y=y)
        if facs and s["designs"]:
            g.do("produce", units=[f["id"] for f in facs if len(f["queue"]) < 2], arg=s["designs"][0]["id"])
        if len(units) >= 8 + wave * 3:
            wave += 1
            print(f"{s['seconds']:6.0f}s wave {wave}: {len(units)} units")
            g.do("attackMove", units=[u["id"] for u in units], x=foe["x"], y=foe["y"])
        elif wave and not units:
            wave = max(0, wave - 1)
        if not s["heroId"] and not s["heroQueued"]:
            g.do("resurrect")
        near = [e for e in s["entities"] if e["team"] == 1 - g.team and e["kind"] != "worker" and math.hypot(e["x"] - home["x"], e["y"] - home["y"]) < 16]
        if near:
            g.do("attackMove", units=[u["id"] for u in units if u["order"] == "idle"], x=near[0]["x"], y=near[0]["y"])
    return g.call("result")


if __name__ == "__main__":
    seed = int(sys.argv[1]) if len(sys.argv) > 1 else 1
    r = play(GunGrid(), seed)
    print("winner:", {0: "script", 1: "AI", 2: "draw", -1: "undecided"}[r["winner"]], f"after {r['seconds'] / 60:.1f} min, hash {r['hash']}")
