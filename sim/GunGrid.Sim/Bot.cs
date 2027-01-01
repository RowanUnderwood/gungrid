using System.Numerics;

namespace GunGrid.Sim;

/// <summary>Builds legal layouts from a set of owned modules by random growth, and keeps the best one.</summary>
public static class DesignSearch
{
    public static List<Placement>? Best(IReadOnlyList<Module> pool, Module body, int grid, int attempts, int maxModules, Rng rng, Func<Design, float> score, IReadOnlyList<Placement>? fixedParts = null)
    {
        List<Placement>? found = null;
        foreach (int _ in Search(pool, body, grid, attempts, maxModules, rng, score, fixedParts, attempts, b => found = b)) { }
        return found;
    }

    /// <summary>The same search in portions of this many attempts, to be continued whenever there is time.</summary>
    public static IEnumerable<int> Search(IReadOnlyList<Module> pool, Module body, int grid, int attempts, int maxModules, Rng rng, Func<Design, float> score, IReadOnlyList<Placement>? fixedParts, int portion, Action<List<Placement>?> done)
    {
        List<Placement>? best = null;
        float bestScore = 0;
        for (int a = 0; a < attempts; a++)
        {
            if (a > 0 && a % portion == 0) yield return a;
            var list = Grow(pool, body, grid, maxModules, rng, fixedParts);
            var d = new Design(grid, list);
            if (!d.Valid) continue;
            float s = score(d);
            if (s > bestScore) { bestScore = s; best = list; }
        }
        done(best == null ? null : Prune(best, grid, score));
    }

    /// <summary>Removes connectors that add cost and weight but nothing else.</summary>
    static List<Placement> Prune(List<Placement> parts, int grid, Func<Design, float> score)
    {
        for (bool again = true; again;)
        {
            again = false;
            float now = score(new Design(grid, parts));
            for (int i = parts.Count - 1; i >= 0; i--)
            {
                if (parts[i].Def.Kind != ModuleKind.Connector) continue;
                var fewer = parts.Where((_, k) => k != i).ToList();
                var d = new Design(grid, fewer);
                if (!d.Valid || score(d) < now) continue;
                parts = fewer; again = true;
                break;
            }
        }
        return parts;
    }

    static List<Placement> Grow(IReadOnlyList<Module> pool, Module body, int grid, int maxModules, Rng rng, IReadOnlyList<Placement>? fixedParts)
    {
        var placed = new List<Placement>();
        // With an edge of one cell around the grid.
        var used = new bool[(grid + 2) * (grid + 2)];
        var keepClear = new bool[used.Length]; // cells in front of muzzles
        int At(Cell c) => (c.Y + 1) * (grid + 2) + c.X + 1;
        var open = new List<Port>(); var fits = new List<Port>();
        void Put(Placement p)
        {
            placed.Add(p);
            foreach (var c in p.CellArray) used[At(c)] = true;
            if (p.Def.Kind is ModuleKind.Body or ModuleKind.Connector) open.AddRange(p.PortArray);
            if (p.Def.Kind == ModuleKind.Weapon) keepClear[At(p.CellArray[0].Step(p.Facing))] = true;
        }
        if (fixedParts != null) foreach (var p in fixedParts) Put(p);
        else
        {
            int rot = rng.Next(4);
            int w = rot % 2 == 0 ? body.Def.Shape[0].Length : body.Def.Shape.Length, h = rot % 2 == 0 ? body.Def.Shape.Length : body.Def.Shape[0].Length;
            Put(new(body, rng.Next(grid - w + 1), rng.Next(grid - h + 1), rot));
        }

        var left = pool.Where(m => m != body && m.Def.Kind != ModuleKind.Body).ToList();
        rng.Shuffle(left);
        // Connectors first half of the time, since they open more places.
        if (rng.Next(2) == 0) left = [.. left.OrderBy(m => m.Def.Kind == ModuleKind.Connector ? 0 : 1)];
        int limit = 2 + rng.Next(Math.Max(1, maxModules - 1));
        bool mostlyForward = rng.Next(3) != 0;
        foreach (var m in left)
        {
            if (placed.Count >= limit) break;
            for (int t = 0; t < 14; t++)
            {
                if (open.Count == 0) return placed;
                var at = open[rng.Next(open.Count)];
                var cell = at.Cell.Step(at.Dir);
                if (used[At(cell)] || keepClear[At(cell)]) continue;
                int rot = m.Def.Kind == ModuleKind.Weapon && mostlyForward && t < 9 ? 0 : rng.Next(4);
                var ghost = new Placement(m, 0, 0, rot);
                fits.Clear();
                foreach (var q in ghost.PortArray) if (q.Dir == (at.Dir + 2) % 4) fits.Add(q);
                if (fits.Count == 0) continue;
                var via = fits[rng.Next(fits.Count)].Cell;
                var p = ghost with { X = cell.X - via.X, Y = cell.Y - via.Y };
                bool free = true;
                foreach (var c in p.CellArray) if (c.X < 0 || c.Y < 0 || c.X >= grid || c.Y >= grid || used[At(c)] || keepClear[At(c)]) { free = false; break; }
                if (!free) continue;
                if (m.Def.Kind == ModuleKind.Weapon && used[At(p.CellArray[0].Step(p.Facing))]) continue;
                Put(p);
                break;
            }
        }
        return placed;
    }

    /// <summary>Combat value for the price. Rewards front damage most, other sides a little.</summary>
    public static float Score(Design d)
    {
        var s = d.Stats;
        if (s.Mounts.Length == 0) return 0;
        float main = 0, rest = 0;
        for (int i = 0; i < 4; i++)
        {
            float v = 0;
            foreach (var m in s.Mounts)
                if (m.Dir == i)
                    v += m.Dps * (0.55f + Math.Min(m.Range, 10) * 0.075f) * (1 + 0.2f * m.Chain + 0.12f * m.Pierce + (m.Def.Splash > 0 ? 0.35f : 0) + (m.Homing > 0 ? 0.15f : 0) + m.Def.Slow * 0.8f) * (m.Def.Lob ? 0.55f : 1);
            if (v > main) { rest += main; main = v; } else rest += v;
        }
        float hp = s.MaxHp + s.MaxShield * 1.4f;
        float speed = s.Body == BodyType.Structure ? 1 : (s.Body == BodyType.Flying ? 1.25f : 1) * (0.7f + 0.3f * Math.Min(1.4f, s.Speed / 2.6f));
        float extra = 1 + (s.Stealth ? 0.15f : 0) + (s.DetectRange > 0 ? 0.05f : 0) + (s.SightBonus > 0 ? 0.04f : 0) + (s.Anchor ? 0.2f : 0) + (s.ReplicateSeconds > 0 ? 0.3f : 0) + (s.BubbleMax > 0 ? 0.15f : 0);
        if (s.HealMax > 0) extra *= 0.9f; // healing keeps the guns silent, so a medic is better off without them
        return MathF.Sqrt((main + rest * 0.3f) * hp) * speed * extra / SimMath.Pow(60 + s.Carbon + s.Silicon * 1.3f, 0.55f);
    }

    /// <summary>Value of a support unit without guns for its price.</summary>
    public static float SupportScore(Design d)
    {
        var s = d.Stats;
        if (s.Mounts.Length > 0 || !s.Support || s.Body == BodyType.Structure) return 0;
        float power = s.HealMax / 400 + s.BubbleMax / 5 + (s.HealMax > 0 && s.BubbleMax > 0 ? 0.3f : 0);
        return power * MathF.Sqrt(s.MaxHp + s.MaxShield * 1.4f) * (0.7f + 0.3f * Math.Min(1.4f, s.Speed / 2.6f)) / SimMath.Pow(60 + s.Carbon + s.Silicon * 1.3f, 0.55f);
    }
}

/// <summary>
/// AI opponent. It uses the same commands as a player and only looks at entities its team can see. Like a player
/// who knows the map, it is told where chests, resources and the enemy start are, but not what is there now.
/// </summary>
public sealed partial class Bot
{
    readonly World _w;
    readonly Team _t;
    readonly Rng _rng;
    readonly int _workers, _firstWave;
    readonly float _shopping, _firstAttack;
    readonly HashSet<Vector2> _looted = [];
    int _wave, _launchCap, _main, _second, _turret, _mender, _lastDesignTick = -99999, _poolSeen = -1, _lastWaveTick;
    bool _attacking;
    HashSet<int> _strike = [];
    readonly HashSet<int> _claimed = [];
    Vector2 _home, _enemy, _muster;
    List<Vector2> _route = [], _launchRoute = [], _failRoute = [];

    // What it remembers about the enemy
    readonly SortedDictionary<int, Vector2> _known = [];  // buildings seen
    readonly float[] _seen = new float[4];                // value of units seen, by body type
    readonly List<Vector2> _outposts = [];                // expansion sites on its own side
    readonly List<Vector2> _enemyOutposts = [];
    Vector2? _raid;
    Vector2 _outpostGate => _home; // reachability is measured toward one fixed goal, so a single cached path field serves every candidate
    int _pioneers, _savingSince, _failCap, _fails, _need, _scout, _outpostRetry, _bodyLockUntil;
    BodyType? _avoidBody;
    bool _saving;
    // After a failed attack on the base
    bool _baseFailed, _blind, _coveting; // _blind: it died below high ground, which its units could not see
    bool _ambushed, _sneaking; // _ambushed: cloaked units have fired in its sight
    /// <summary>Attacks that set out under cloak, for tests.</summary>
    public int Sneaks { get; private set; }
    int _mainTick;                       // when a main design was last ordered, or saving for one began
    /// <summary>Attacks launched so far, for tests: what each aimed at and how large it was.</summary>
    public readonly List<(Vector2 goal, bool raid, Vector2? via, int cap)> Attacks = [];
    /// <summary>How each attack ended: where its last units were, when, and whether it failed.</summary>
    public readonly List<(Vector2 at, float seconds, bool failed)> Ends = [];
    public int Fails => _fails;
    public int Side => _t.Index;
    /// <summary>One line on what it is up to, for traces.</summary>
    public string Mind => $"need {_need} fails {_fails}{(_attacking ? " attacking" : "")}{(_saving ? " saving" : "")} looted {_looted.Count}";
    Vector2 _strikeAt;

    public Bot(World w, int team, ulong seed)
    {
        _w = w; _t = w.Teams[team];
        _rng = new Rng(seed * 31 + (ulong)team * 977 + 5);
        _workers = _rng.Range(12, 15);
        _firstWave = _rng.Range(20, 34);
        _firstAttack = _rng.Range(270f, 390f); // time for a player to find their feet
        _shopping = _rng.Range(0.7f, 1.6f);
        var bases = w.Map.Spots.Where(s => s.Kind == "base").Select(s => s.Pos).ToList();
        _home = bases[_t.Start]; _bases = bases;
        _many = w.Teams.Length > 2 || bases.Count > 2;
        if (_many) { Join(); return; }
        Aim();
        var nodes = w.Map.Spots.Where(s => s.Kind is "carbon" or "silicon" && bases.All(b => Vector2.Distance(b, s.Pos) > 12)).Select(s => s.Pos).ToList();
        while (nodes.Count > 0)
        {
            var near = nodes.Where(p => Vector2.Distance(p, nodes[0]) < 10).ToList();
            var mid = near.Aggregate(Vector2.Zero, (a, p) => a + p) / near.Count;
            bool own = bases.All(b => b == _home || Vector2.Distance(mid, _home) < Vector2.Distance(mid, b));
            (own ? _outposts : _enemyOutposts).Add(mid);
            nodes.RemoveAll(near.Contains);
        }
        _outposts.Sort((a, b) => Vector2.Distance(a, _home).CompareTo(Vector2.Distance(b, _home)));
    }

    readonly List<Vector2> _bases;
    int _target = -1; // the player it goes for

    /// <summary>Picks whom to attack: the nearest opponent still in the match with a base.</summary>
    void Aim()
    {
        if (_target >= 0 && !_w.Teams[_target].Out && _w.Find(_w.Teams[_target].BaseId) != null) return;
        var next = _w.Opponents(_t.Index).Where(t => _w.Find(t.BaseId) != null).OrderBy(t => Vector2.Distance(_bases[t.Start], _home)).ThenBy(t => t.Index).FirstOrDefault();
        if (next == null || next.Index == _target) return;
        _target = next.Index; _enemy = _bases[next.Start];
        _muster = _home + (_enemy - _home) * 0.13f;
        _failRoute = []; _baseFailed = false;
    }

    int Mirror => _t.Start % 2 == 0 ? 1 : -1;
    /// <summary>Where its orders go, if not straight into the world: for tests over a network.</summary>
    public Action<Command>? Divert { get; init; }
    void Do(Command c) { c.Team = _t.Index; if (Divert != null) Divert(c); else _w.Submit(c); }
    IEnumerable<Entity> Own(Kind k) => _w.Entities.Where(e => e.Team == _t.Index && e.Kind == k);
    IEnumerable<Entity> Enemies => _w.Entities.Where(e => e.Team < World.Neutral && e.Targetable && !_w.Allied(e.Team, _t.Index) && _w.CanSee(_t.Index, e));

    public void Step()
    {
        if (_w.Winner >= 0 || _w.Options.Arena || _t.Out) return;
        if (_search != null && !_search.MoveNext()) _search = null;
        int phase = (_w.Tick + _t.Index * 7) % 30;
        if (phase == 0) Economy();
        if (phase == 6) Designs();
        if (phase == 12) Production();
        if (phase == 18 || phase == 3) HeroThink();
        if (phase == 24) Army();
    }

    // ---------------------------------------------------------------- economy

    void Economy()
    {
        if (_w.Find(_t.BaseId) is not { } home) return;
        int workers = Own(Kind.Worker).Count();
        bool grown = _outposts.Any(Held);
        if (workers < (grown ? World.MaxWorkers : _workers) && home.Production.Count == 0 && (_t.Carbon >= World.WorkerCost || workers == 0)) Do(new() { Type = CommandType.TrainWorker });

        // Finish sites whose builder died.
        var building = Own(Kind.Worker).Where(e => e.Order.Type == OrderType.Build).ToList();
        foreach (var site in Own(Kind.Depot).Concat(Own(Kind.Factory)).Concat(Own(Kind.Turret)).Where(e => !e.Done))
            if (!building.Any(b => b.Order.Target == site.Id) && FreeWorker(site.Pos) is { } h) { Do(new() { Type = CommandType.Build, Units = [h.Id], Text = "depot", Target = site.Id }); return; }
        if (BuyAnswer()) return;
        if (building.Count >= 2) return;

        SendIdleWorkers();
        var fs = Own(Kind.Factory).ToList();
        int f1 = fs.Count, tier = fs.Count == 0 ? 0 : fs.Max(f => f.Tier);
        bool Pending(string what) => building.Any(b => b.Order.Build == what);
        int spare = _t.CapMax - _t.CapUsed;
        bool tight = spare < 8 + f1 * 3 || (_need > _t.CapMax * 0.85f && spare < 40);

        // Upgrades come first once it is time for them; production pauses to save up.
        bool upgrading = fs.Any(f => f.UpgradeLeft > 0);
        bool due = f1 > 0 && !upgrading && ((tier == 1 && _w.Seconds > 150) || (tier == 2 && _w.Seconds > 330));
        // Saving is limited in time, so a poor economy still fields an army.
        bool save = due && Own(Kind.Unit).Sum(e => e.Cap) >= 10;
        if (!save) _savingSince = _w.Tick;
        _saving = save && (_w.Tick - _savingSince) % (150 * World.TicksPerSecond) < 90 * World.TicksPerSecond;
        if (!upgrading && fs.Where(f => f.Done && f.Tier < 3).OrderByDescending(f => f.Tier).FirstOrDefault() is { } up)
        {
            var (uc, us, _) = World.UpgradeCost(up.Tier);
            if (_t.Carbon >= uc + (due ? 0 : _t.Designs.ContainsKey(_second) ? 200 : 50) && _t.Silicon >= us && (due || _w.Seconds > 330)) { Do(new() { Type = CommandType.Upgrade, Units = [up.Id] }); return; }
        }

        string? want = null; int arg = 0;
        if (f1 == 0) want = "factory1";
        else if (tight && _t.CapMax < World.MaxCap && !Pending("depot") && !Own(Kind.Depot).Any(d => !d.Done)) want = "depot";
        else if (!Pending("depot") && workers >= 11 && Outpost() is { } site)
        {
            if (_t.Carbon < 80) return;
            if (FreeWorker(site) is { } pioneer) { Do(new() { Type = CommandType.Build, Units = [pioneer.Id], Text = "depot", X = site.X, Y = site.Y }); _outpostRetry = _w.Tick + (60 + 60 * _pioneers++) * World.TicksPerSecond; }
            return;
        }
        else if (_saving) return;
        else if (_turret != 0 && _t.Designs.ContainsKey(_turret) && _w.Seconds > 200 && Own(Kind.Turret).Count() < 3 && spare > 12) { want = "turret"; arg = _turret; }
        else if (_t.Carbon > 300 && f1 < 4 && (f1 < 2 || _t.Designs.ContainsKey(_second))) want = "factory1";
        if (want == null || Pending(want)) { Shop(); return; }
        var (c, s, _) = World.BuildCost(_t, want, arg);
        if (_t.Carbon < c || _t.Silicon < s) return;
        if (FindSite(World.BuildSize(want), want == "turret") is { } spot && FreeWorker(spot) is { } b2)
            Do(new() { Type = CommandType.Build, Units = [b2.Id], Text = want, Arg = arg, X = spot.X, Y = spot.Y });
    }

    /// <summary>Whether an outpost has a depot of ours.</summary>
    bool Held(Vector2 outpost) => Own(Kind.Depot).Any(d => Vector2.Distance(d.Pos, outpost) < 10);

    /// <summary>A place for a depot at the nearest free outpost whose guards are gone.</summary>
    Vector2? Outpost()
    {
        if (_w.Tick < _outpostRetry || _w.Seconds < 120) return null;
        foreach (var o in _outposts)
        {
            if (Held(o) || _w.Map.Spots.Any(s => s.Kind == "chest" && !_looted.Contains(s.Pos) && Vector2.Distance(s.Pos, o) < 10)) continue;
            Vector2? best = null; float bd = float.MaxValue;
            for (int y = -7; y <= 7; y++)
                for (int x = -7; x <= 7; x++)
                {
                    var p = new Vector2(MathF.Round(o.X) + x * Mirror, MathF.Round(o.Y) + y * Mirror);
                    float d = Vector2.Distance(p, o) + Vector2.Distance(p, _home) * 0.1f;
                    if (d < bd && _w.BuildProblem(_t.Index, "depot", p) == null && _w.Paths.Distance(p, _outpostGate, BodyType.Walking) < 1000) { bd = d; best = p; }
                }
            if (best != null) return best;
        }
        return null;
    }

    /// <summary>Workers never change site by themselves, so the AI orders its spare ones to an outpost.</summary>
    void SendIdleWorkers()
    {
        var idle = Own(Kind.Worker).Where(e => e.Order.Type == OrderType.Idle).ToList();
        if (idle.Count == 0) return;
        foreach (var o in _outposts)
        {
            if (!Own(Kind.Depot).Any(d => d.Done && Vector2.Distance(d.Pos, o) < 10)) continue;
            foreach (var r in _w.Entities.Where(r => r.Kind == Kind.Resource && r.Amount > 0 && Vector2.Distance(r.Pos, o) < 8 && _t.Explored[_w.Map.IndexOf(r.Pos)]))
                if (Own(Kind.Worker).Count(e => e.Order.Type == OrderType.Gather && e.Order.Target == r.Id) < World.NodeSlots) { Do(new() { Type = CommandType.Gather, Units = [idle[0].Id], Target = r.Id }); return; }
        }
    }

    Entity? FreeWorker(Vector2 near) => Own(Kind.Worker).Where(e => e.Order.Type is OrderType.Gather or OrderType.Idle).MinBy(e => Vector2.Distance(e.Pos, near) + (e.Cargo > 0 ? 3 : 0));

    Vector2? FindSite(int size, bool forward)
    {
        var dir = Vector2.Normalize(_enemy - _home);
        for (int i = 0; i < 150; i++)
        {
            float a = _rng.Range(0, MathF.Tau), r = _rng.Range(4.5f, 9f + i * 0.06f); // look further out as the base fills up
            var p = _home + (forward ? dir * 4 : dir * 1.5f) + new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * r;
            p = new(MathF.Round(p.X), MathF.Round(p.Y));
            float off = size % 2 == 1 ? 0.5f : 0;
            p += new Vector2(off);
            int x = (int)MathF.Round(p.X - size / 2f) - 1, y = (int)MathF.Round(p.Y - size / 2f) - 1;
            if (!_w.Map.CanPlace(x, y, size + 2)) continue; // leave walking room
            if (_w.BuildProblem(_t.Index, size == 3 ? "factory1" : "depot", p) != null || _w.Entities.Any(e => e.Kind == Kind.Resource && Vector2.Distance((e.Pos + _home) / 2, p) < 3f)) continue;
            return p;
        }
        return null;
    }

    bool Owns(string id) => _t.Modules.Values.Any(o => o.Module.Def.Id == id);

    /// <summary>Whether a module answers something that has hurt it: high ground after a failed attack on the base, or cloaked units.</summary>
    bool Answers(string id) => !Owns(id) && ((_baseFailed && (id is "body_fly" or "pas_sight")) || (_ambushed && id is "pas_detect"));

    /// <summary>Such a module on offer comes before anything else. True while it has a claim on the money.</summary>
    bool BuyAnswer()
    {
        _coveting = false;
        if (ThreatAtHome()) return false;
        int i = Array.FindIndex(_t.Shop, o => o != null && Answers(o.Module.Def.Id));
        if (i < 0) return false;
        _coveting = true;
        if (_t.Carbon < _t.Shop[i]!.Carbon || _t.Silicon < _t.Shop[i]!.Silicon) return true;
        Do(new() { Type = CommandType.Buy, Arg = i });
        _bodyLockUntil = 0; _lastDesignTick = -99999; _poolSeen = -1; // redesign with it at once
        return true;
    }

    bool ThreatAtHome() => Enemies.Any(e => e.Kind != Kind.Worker && Vector2.Distance(e.Pos, _home) < 18);

    void Shop()
    {
        if (_t.Designs.Count == 0) return;
        for (int i = 0; i < _t.Shop.Length; i++)
            if (_t.Shop[i] is { } o && (o.Module.Def.Kind != ModuleKind.Body || (o.Module.Def.Body == BodyType.Flying && !Owns(o.Module.Def.Id))) && _t.Carbon > (o.Carbon + 130) * _shopping && _t.Silicon > (o.Silicon + 60) * _shopping && !_saving)
            {
                int have = _t.Modules.Values.Count(m => m.State == ModuleState.Pool && m.Module.Def.Kind == o.Module.Def.Kind);
                if (have >= 3) continue;
                Do(new() { Type = CommandType.Buy, Arg = i });
                return;
            }
    }

    // ---------------------------------------------------------------- designs

    int _saves, _saveTick = -1;
    IEnumerator<int>? _search; // under way, some of it each tick

    void Designs()
    {
        if (_search != null) return;
        if (_many) Adopt();
        int pool = _t.Modules.Values.Count(o => o.State == ModuleState.Pool);
        int tier = Own(Kind.Factory).Where(f => f.Done).Select(f => f.Tier).DefaultIfEmpty(1).Max();
        int grid = World.GridForTier(tier);
        // The second design fits the smallest factory, so none stands idle.
        int small = World.GridForTier(Own(Kind.Factory).Where(f => f.Done).Select(f => f.Tier).DefaultIfEmpty(1).Min());
        bool first = !_t.Designs.ContainsKey(_main);
        if (!first && (_w.Tick - _lastDesignTick < 45 * World.TicksPerSecond || pool + grid * 100 == _poolSeen)) return;
        _lastDesignTick = _w.Tick;
        _poolSeen = pool + grid * 100;

        _claimed.Clear();
        var search = Redesign(first, grid, small).GetEnumerator();
        if (_many) _search = search; else while (search.MoveNext()) { }
    }

    IEnumerable<int> Redesign(bool first, int grid, int small)
    {
        foreach (int i in Improve(_main, grid, false, 1.2f, first ? 1 : 0, id => _main = id)) yield return i;
        if (first) yield break;
        if (Fighters() >= FightersPerMender) foreach (int i in Improve(_mender, grid, false, 1.3f, 0, id => _mender = id, support: true)) yield return i;
        if (_t.Modules.Values.Count(o => o.State == ModuleState.Pool && o.Module.Def.Kind == ModuleKind.Weapon) > 0) foreach (int i in Improve(_second, small, false, 1.3f, 0, id => _second = id)) yield return i;
        else if (_w.Seconds > 150) foreach (int i in Improve(_turret, 4, true, 1.5f, 0, id => _turret = id)) yield return i;
    }

    /// <summary>Searches for a better version of a design using its own modules plus the pool.</summary>
    IEnumerable<int> Improve(int id, int grid, bool structure, float needed, int reserve, Action<int> done, bool support = false)
    {
        Func<Design, float> value = support ? DesignSearch.SupportScore : Value;
        var old = _t.Designs.GetValueOrDefault(id);
        var mods = _t.Modules.Values.Where(o => !_claimed.Contains(o.Module.Uid)).Where(o => o.State == ModuleState.Pool || (old != null && o.State == ModuleState.Used && o.DesignId == id)).Select(o => o.Module).ToList();
        if (reserve > 0) { var g = mods.Where(m => m.Def.Kind == ModuleKind.Weapon).Skip(1).FirstOrDefault(); if (g != null) mods.Remove(g); }
        List<Placement>? best = null; float score = old == null || old.GridSize > grid ? 0 : value(old) * needed;
        if (support)
        {
            mods.RemoveAll(m => m.Def.Kind == ModuleKind.Weapon || (m.Def.Kind == ModuleKind.Passive && !m.Def.Global));
            if (!mods.Any(m => m.Def.Effect is Effect.Medic or Effect.Bubble)) yield break;
        }
        var bodies = mods.Where(m => m.Def.Kind == ModuleKind.Body && (m.Def.Body == BodyType.Structure) == structure).ToList();
        if (id == _main && old != null && !structure)
        {
            // After a failed attack, try another kind of unit even if it looks somewhat weaker, and give it time to prove itself.
            if (_avoidBody is { } bad)
            {
                _avoidBody = null;
                if (bodies.Any(b => b.Def.Body != bad)) { bodies.RemoveAll(b => b.Def.Body == bad); score *= 0.6f; _bodyLockUntil = _w.Tick + 180 * World.TicksPerSecond; }
            }
            else if (_w.Tick < _bodyLockUntil) bodies.RemoveAll(b => b.Def.Body != old.Body);
        }
        foreach (var body in bodies)
        {
            List<Placement>? b = null;
            foreach (int i in DesignSearch.Search(mods, body, grid, 160, grid switch { 4 => 9, 6 => 14, _ => 20 }, _rng, value, null, 40, x => b = x)) yield return i;
            yield return 160;
            if (b == null) continue;
            float s = value(new Design(grid, b));
            if (s > score) { score = s; best = b; }
        }
        if (best == null) yield break;
        _claimed.UnionWith(best.Select(p => p.Module.Uid)); // saved next tick, so keep the other searches away from them
        Do(new() { Type = CommandType.SaveDesign, Arg = old == null ? 0 : id, Grid = grid, Text = support ? "Mender" : structure ? "Bulwark" : "Mk " + (_w.Tick / 1800 + 1), Layout = [.. best.Select(p => new LayoutItem(p.Module.Uid, p.X, p.Y, p.Rot))] });
        if (old != null) yield break;
        // Two new designs can go out on one tick; they are numbered in that order.
        _saves = _saveTick == _w.Tick ? _saves + 1 : 0; _saveTick = _w.Tick;
        done(_w.PeekDesignId + _saves);
    }

    /// <summary>Design score, weighted by how well its guns suit the enemy units seen so far.</summary>
    float Value(Design d)
    {
        float s = DesignSearch.Score(d), seen = _seen.Sum(), dps = d.Stats.Mounts.Sum(m => m.Dps);
        if (_blind && (d.Body == BodyType.Flying || d.Stats.SeesUp)) s *= 1.3f;
        if (_ambushed && d.Stats.DetectRange > 0) s *= 1.3f;
        if (seen < 200 || dps <= 0) return s;
        float fit = 0;
        for (int b = 0; b < 4; b++) fit += _seen[b] / seen * d.Stats.Mounts.Sum(m => m.Dps * ModuleDb.Multiplier(m.Def.DamageType, (BodyType)b)) / dps;
        return s * SimMath.Pow(Math.Max(0.1f, fit), 1.5f);
    }

    const int FightersPerMender = 5;
    int Fighters() => Own(Kind.Unit).Count(e => e.Mounts.Length > 0);
    int Menders() => Own(Kind.Unit).Count(e => e.Aide) + Own(Kind.Factory).Sum(f => f.Production.Count(i => i == _mender));

    void Production()
    {
        bool threat = ThreatAtHome();
        if ((_saving || _coveting) && !threat) return;
        var fs = Own(Kind.Factory).Where(f => f.Done).ToList();
        if (fs.Count == 0) return;
        // Save up for a fallen hero once there is some army to defend with.
        var (hc, hs) = _w.ResurrectCost(_t);
        if (_t.HeroId == 0 && !_w.HeroQueued(_t) && (_t.Carbon < hc || _t.Silicon < hs) && hc <= 400 && Own(Kind.Unit).Sum(e => e.Cap) >= 30) return;
        // A failed attack changed the main design. Save for it rather than spend everything on the cheaper second one,
        // but not for so long that no army grows.
        DesignStats? next = _baseFailed && !threat && _t.Designs.TryGetValue(_main, out var md) && fs.Any(f => World.GridForTier(f.Tier) >= md.GridSize) ? md.Stats : null;
        if (next != null && _w.Tick - _mainTick > 90 * World.TicksPerSecond) next = null;
        foreach (var f in fs)
        {
            if (f.Production.Count > 1) continue;
            var options = new[] { _main, _second }.Where(i => _t.Designs.TryGetValue(i, out var d) && d.GridSize <= World.GridForTier(f.Tier)).ToList();
            if (options.Count == 0) continue;
            int pick = options[options.Count > 1 && _rng.Next(3) == 0 ? 1 : 0];
            if (next == null && _t.Designs.TryGetValue(_mender, out var aide) && aide.GridSize <= World.GridForTier(f.Tier) && (Menders() + 1) * FightersPerMender <= Fighters()) pick = _mender;
            var s = _t.Designs[pick].Stats;
            if (next != null && pick != _main && (_t.Carbon < s.Carbon + next.Carbon || _t.Silicon < s.Silicon + next.Silicon))
            {
                if (!options.Contains(_main)) continue;
                pick = _main; s = next;
            }
            if (_t.CapUsed + s.Cap > _t.CapMax && f.Production.Count > 0) continue;
            if (_t.Carbon < s.Carbon + (_t.CapMax - _t.CapUsed < 8 ? 80 : 0) || _t.Silicon < s.Silicon) continue;
            Do(new() { Type = CommandType.Produce, Units = [f.Id], Arg = pick });
            if (pick == _main || next == null) _mainTick = _w.Tick;
            return;
        }
    }

    // ---------------------------------------------------------------- hero

    void HeroThink()
    {
        if (_t.HeroId == 0)
        {
            if (_many && _w.Find(_t.BaseId) == null) return;
            var (c, s) = _w.ResurrectCost(_t);
            if (!_w.HeroQueued(_t) && _t.Carbon >= c && _t.Silicon >= s) Do(new() { Type = CommandType.Resurrect });
            return;
        }
        var h = _w.Find(_t.HeroId)!;
        // Give the hero one spare weapon early on.
        if (_search == null && _t.HeroDesign.Placements.Count == 1 && _t.Designs.ContainsKey(_main) && _t.Modules.Values.FirstOrDefault(o => o.State == ModuleState.Pool && o.Module.Def.Kind == ModuleKind.Weapon && !o.Module.Def.Lob) is { } gun)
            Do(new() { Type = CommandType.EquipHero, Layout = [new(gun.Module.Uid, 1, 0, 0)] });

        bool hurt = h.Hp < h.MaxHp * 0.4f;
        if (hurt || h.Carried.Count >= 2 || (h.Carried.Count > 0 && NextChest(h) == null))
        {
            if (Vector2.Distance(h.Pos, _home) > 4.5f) { if (h.Order.Type != OrderType.Move || Vector2.Distance(h.Order.Pos, _home) > 6) Do(new() { Type = CommandType.Move, Units = [h.Id], X = _home.X + Math.Sign(_enemy.X - _home.X) * 3.2f, Y = _home.Y }); return; }
            if (hurt || h.Hp < h.MaxHp * 0.85f) return;
        }
        else if (Vector2.Distance(h.Pos, _home) < 6 && h.Hp < h.MaxHp * 0.85f) return;

        if (_w.Entities.Where(e => e.Kind == Kind.Item && _w.CanSee(_t.Index, e) && Vector2.Distance(e.Pos, h.Pos) < 12).MinBy(e => Vector2.Distance(e.Pos, h.Pos)) is { } item && h.TargetId == 0)
        {
            if (h.Order.Type != OrderType.Pickup) Do(new() { Type = CommandType.Pickup, Units = [h.Id], Target = item.Id });
            return;
        }
        if (NextChest(h) is not { } spot)
        {
            if (h.Order.Type == OrderType.Idle) Do(new() { Type = CommandType.AttackMove, Units = [h.Id], X = _muster.X, Y = _muster.Y });
            return;
        }
        var chest = _w.Entities.FirstOrDefault(e => e.Kind == Kind.Chest && e.Pos == spot.Pos);
        bool seen = _t.Visible[_w.Map.IndexOf(spot.Pos)];
        if (seen && chest == null) { _looted.Add(spot.Pos); return; }
        if (chest != null && seen && !_w.ChestGuarded(chest)) { if (h.Order.Type != OrderType.OpenChest) Do(new() { Type = CommandType.OpenChest, Units = [h.Id], Target = chest.Id }); }
        else if (h.Order.Type != OrderType.AttackMove || Vector2.Distance(h.Order.Pos, spot.Pos) > 2) Do(new() { Type = CommandType.AttackMove, Units = [h.Id], X = spot.Pos.X, Y = spot.Pos.Y });
    }

    MapSpot? NextChest(Entity h)
    {
        // Only units at home can escort; a wave under way does not count.
        int army = Own(Kind.Unit).Where(e => !_attacking || !_strike.Contains(e.Id)).Sum(e => e.Cap);
        return _w.Map.Spots.Where(s => s.Kind == "chest" && !_looted.Contains(s.Pos) && (s.Tier == 1 || army >= (s.Tier == 2 ? 24 : 60)))
            .Where(s => !_many || Mine(s.Pos))
            .Where(s => Vector2.Distance(s.Pos, _home) < (_many ? Rival(s.Pos) : Vector2.Distance(s.Pos, _enemy)) + (army > 40 ? 12 : 2))
            .MinBy(s => Vector2.Distance(s.Pos, h.Pos) + Vector2.Distance(s.Pos, _home) * 0.6f + s.Tier * 6);
    }

    // ---------------------------------------------------------------- army

    /// <summary>Notes enemy buildings and units in view, and forgets buildings that turn out to be gone.</summary>
    void Remember()
    {
        foreach (var e in Enemies)
        {
            if (e.Stealth && !_ambushed && _w.Tick - e.LastShotTick <= 60) { _ambushed = true; _lastDesignTick = -99999; _poolSeen = -1; }
            if (e.IsBuilding) { _known[e.Id] = e.Pos; if (_many) _owner[e.Id] = e.Team; }
            if (e.Kind == Kind.Unit) _seen[(int)e.Body] += World.ValueOf(e) * 0.02f;
            if (e.Kind == Kind.Turret) _seen[(int)BodyType.Structure] += World.ValueOf(e) * 0.01f;
        }
        for (int b = 0; b < 4; b++) _seen[b] *= 0.998f;
        foreach (var id in _known.Where(k => _t.Visible[_w.Map.IndexOf(k.Value)] && _w.Find(k.Key) == null).Select(k => k.Key).ToList()) _known.Remove(id);
    }

    /// <summary>Known enemy buildings away from the main base, nearest first.</summary>
    Vector2? Outlying() => _known.Where(k => !_many || _owner[k.Key] == _target).Select(k => k.Value).Where(p => Vector2.Distance(p, _enemy) > 16).OrderBy(p => Vector2.Distance(p, _home)).Select(p => (Vector2?)p).FirstOrDefault();

    /// <summary>Whether there is ground above this spot from which a unit there could be shot unseen.</summary>
    bool HighGroundNear(Vector2 at)
    {
        const int r = 10;
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
                if (dx * dx + dy * dy <= r * r && _w.Map.HeightAt(at + new Vector2(dx, dy)) > _w.Map.HeightAt(at)) return true;
        return false;
    }

    void EndAttack(bool failed)
    {
        _attacking = _sneaking = false; _lastWaveTick = _w.Tick;
        Ends.Add((_strikeAt, _w.Seconds, failed));
        if (failed && _spot == null)
        {
            _fails++; _failCap = _launchCap; _failRoute = _launchRoute;
            if (_raid == null)
            {
                _baseFailed = true; _mainTick = _w.Tick;
                _blind = HighGroundNear(_strikeAt);
                _avoidBody = _t.Designs.GetValueOrDefault(_main)?.Body; _lastDesignTick = -99999; _poolSeen = -1;
            }
        }
        _raid = _spot = null; _route = [];
        if (_many) { Reconsider(); _nextLook = _w.Tick + 60 * World.TicksPerSecond; }
    }

    void Army()
    {
        if (_many) Look(); else Aim();
        Remember();
        if (_many) Observe();
        var army = Own(Kind.Unit).Where(e => e.Id != _scout).ToList();
        if (_scout != 0 && (_w.Find(_scout) is not { } sc || sc.Order.Type == OrderType.Idle)) _scout = 0;
        if (_attacking && !army.Any(e => _strike.Contains(e.Id))) EndAttack(true);
        if (army.Count == 0) return;
        if (!_sneaking) UseAnchors(army); // locking would end the sneak
        // New units gather at home and join the next wave instead of trickling after the current one.
        var reserve = army;
        if (_attacking) { reserve = [.. army.Where(e => !_strike.Contains(e.Id))]; army = [.. army.Where(e => _strike.Contains(e.Id))]; }
        int cap = army.Sum(e => e.Cap);
        int[] ids = [.. army.Select(e => e.Id)];

        var posts = Own(Kind.Depot).Where(d => Vector2.Distance(d.Pos, _home) > 14).Select(d => d.Pos).ToList();
        var threat = Enemies.Where(e => e.Kind != Kind.Worker && (Vector2.Distance(e.Pos, _home) < 18 || posts.Any(p => Vector2.Distance(p, e.Pos) < 9))).MinBy(e => Vector2.Distance(e.Pos, _home));
        if (_many)
        {
            if (threat == null && HelpMate(_attacking ? reserve : army)) { if (!_attacking) return; }
            else if (_attacking) Send(reserve, threat?.Pos ?? _muster);
        }
        else if (_attacking) Send(reserve, threat?.Pos ?? _muster);
        if (threat != null && !_attacking) { Send(army, threat.Pos); return; }
        if (_many && !_attacking && (Waits(army) || JoinMate(army, cap))) return;

        if (_attacking)
        {
            if (cap < _launchCap * 0.3f) { EndAttack(true); Do(new() { Type = CommandType.Move, Units = ids, X = _muster.X, Y = _muster.Y }); return; }
            // Keep the wave together: leaders wait for the middle of the group.
            var mid = army.Aggregate(Vector2.Zero, (s, e) => s + e.Pos) / army.Count;
            _strikeAt = mid;
            Vector2 goal;
            if (_spot is { } place)
            {
                var near = Enemies.Where(e => Vector2.Distance(e.Pos, place) < 14).MinBy(e => Vector2.Distance(e.Pos, mid) - (e.IsBuilding ? 20 : 0));
                if ((near == null && Vector2.Distance(mid, place) < 6) || _w.Tick - _lastWaveTick > 240 * World.TicksPerSecond) { EndAttack(false); Send(army, _muster); return; }
                goal = near?.Pos ?? place;
            }
            else if (_raid != null)
            {
                if (Outlying() is not { } next) { EndAttack(false); Send(army, _muster); return; } // nothing left out there: regroup
                _raid = goal = next;
            }
            else goal = Enemies.Where(e => e.IsBuilding && (!_many || Vector2.Distance(e.Pos, _enemy) < 25 || Vector2.Distance(e.Pos, mid) < 20)).MinBy(e => Vector2.Distance(e.Pos, mid) - (e.Kind == Kind.Base ? 4 : 0))?.Pos ?? _enemy;
            while (_route.Count > 0 && Vector2.Distance(mid, _route[0]) < 5) _route.RemoveAt(0);
            if (_route.Count > 0) goal = _route[0];
            // The cloak has done its work once they stand before the target, or are found out.
            if (_sneaking && ((_route.Count == 0 && Vector2.Distance(mid, goal) < 9) || army.Any(e => _w.Tick - e.LastHitTick < 45))) _sneaking = false;
            Send(army.Where(e => e.TargetId == 0 || e.Order.Type == OrderType.Idle).ToList(), goal, _sneaking);
            return;
        }

        // Once an attack on the base has failed: first outlying buildings, then a larger army by another way with other units.
        var prey = _fails > 0 ? Outlying() : null;
        if (_fails > 0 && prey == null && _scout == 0 && _w.Tick - _lastWaveTick is > 300 and < 340 && army.Where(e => !e.Aide).OrderByDescending(e => e.Speed).FirstOrDefault() is { } runner)
        {
            _scout = runner.Id;
            var look = _many ? [.. _enemyOutposts.OrderBy(p => Vector2.Distance(p, _enemy)).Take(4)] : _enemyOutposts;
            for (int i = 0; i < look.Count; i++) Do(new() { Type = CommandType.Move, Units = [_scout], X = look[i].X, Y = look[i].Y, Queue = i > 0 });
        }
        float waited = (_w.Tick - _lastWaveTick) * World.Dt;
        float bar = Math.Min(_firstWave + _wave * 8, Math.Min(110, _t.CapMax * 0.7f)) * Math.Clamp(1.5f - waited / 240f, 0.6f, 1f);
        if (_fails > 0) bar = prey != null ? Math.Max(10, bar * 0.6f) : Math.Max(bar, Math.Min(_failCap * 1.5f, World.MaxCap * 0.8f) * Math.Clamp(1.3f - waited / 600f, 0.75f, 1f));
        _need = (int)bar;
        if (_w.Seconds >= _firstAttack && (cap >= _need || _t.CapUsed > World.MaxCap * 0.85f))
        {
            Launch(army, cap, prey ?? _enemy, prey);
            if (prey == null) Announce();
            return;
        }
        // Between waves, escort the hero to better loot.
        var hero = _w.Find(_t.HeroId);
        if (hero != null && (hero.Order.Type is OrderType.AttackMove or OrderType.OpenChest) && NextChest(hero) is { Tier: > 1 } spot) Send(army, spot.Pos);
        else Send(army, _muster);
    }

    void Launch(List<Entity> army, int cap, Vector2 goal, Vector2? raid)
    {
        _attacking = true; _launchCap = cap; _strike = [.. army.Select(e => e.Id)]; _lastWaveTick = _w.Tick; _wave++;
        _raid = raid;
        _launchRoute = PlanRoute(goal);
        _route = [.. _launchRoute];
        Attacks.Add((goal, raid != null, _launchRoute.Count > 0 ? _launchRoute[_launchRoute.Count / 2] : null, cap));
        _sneaking = army.All(e => e.Stealth);
        if (_sneaking) Sneaks++;
        Send(army, _route.Count > 0 ? _route[0] : goal, _sneaking);
    }

    /// <summary>Locks Siege Anchors while something is within their longer reach. Any new move order unlocks them.</summary>
    void UseAnchors(List<Entity> army)
    {
        foreach (var e in army)
            if (e.CanLock && !e.LockWanted && e.Mounts.Length > 0 && Enemies.Any(o => Vector2.Distance(o.Pos, e.Pos) < e.Mounts.Max(m => m.Range) * World.LockRange * 0.9f))
                Do(new() { Type = CommandType.Lock, Units = [e.Id], Arg = 1 });
    }

    /// <summary>
    /// Waypoints for a wave: the cheapest way to the goal, where ground in sight of uncleared camps costs extra, and so
    /// does the route of the last failed attack. Units attack any guard they see, so passing one is a fight.
    /// </summary>
    List<Vector2> PlanRoute(Vector2 goal)
    {
        var map = _w.Map; int n = map.Size;
        var cost = new float[n * n]; Array.Fill(cost, 1f);
        void Add(Vector2 at, float r, float extra)
        {
            for (int y = Math.Max(0, (int)(at.Y - r)); y <= Math.Min(n - 1, (int)(at.Y + r)); y++)
                for (int x = Math.Max(0, (int)(at.X - r)); x <= Math.Min(n - 1, (int)(at.X + r)); x++)
                    if (Vector2.Distance(at, new(x + .5f, y + .5f)) < r) cost[map.Index(x, y)] += extra;
        }
        foreach (var s in map.Spots) if (s.Kind == "chest" && !_looted.Contains(s.Pos)) Add(s.Pos, 10.5f, s.Tier * s.Tier * 0.4f);
        foreach (var p in _failRoute) if (Vector2.Distance(p, _home) > 18 && Vector2.Distance(p, goal) > 14) Add(p, 6, 0.8f);

        int from = map.IndexOf(_muster), to = map.IndexOf(goal);
        var dist = new float[n * n]; Array.Fill(dist, float.MaxValue);
        var prev = new int[n * n];
        var open = new PriorityQueue<int, (float, int)>();
        int m = Mirror; // equal choices are broken the same way on both sides of the map
        dist[from] = 0; prev[from] = -1; open.Enqueue(from, (0, from * m));
        int end = from; float near = float.MaxValue;
        while (open.TryDequeue(out int cur, out var pri))
        {
            if (pri.Item1 > dist[cur]) continue;
            int cx = cur % n, cy = cur / n;
            float left = Vector2.Distance(new(cx, cy), goal);
            if (left < near) { near = left; end = cur; }
            if (left < 3.5f) break; // beside the target building
            for (int dy = -m; dy != 2 * m; dy += m)
                for (int dx = -m; dx != 2 * m; dx += m)
                {
                    if ((dx, dy) == (0, 0) || !map.Inside(cx + dx, cy + dy) || !map.CanStep(cx, cy, cx + dx, cy + dy, BodyType.Walking)) continue;
                    int i = map.Index(cx + dx, cy + dy);
                    float d = dist[cur] + cost[i] * (dx != 0 && dy != 0 ? 1.414f : 1);
                    if (d < dist[i]) { dist[i] = d; prev[i] = cur; open.Enqueue(i, (d, i * m)); }
                }
        }
        var tiles = new List<Vector2>();
        for (int i = end; i >= 0; i = prev[i]) tiles.Add(new(i % n + .5f, i / n + .5f));
        tiles.Reverse();
        return [.. tiles.Where((_, i) => i % 7 == 6 && i < tiles.Count - 7)];
    }

    void Send(List<Entity> who, Vector2 to, bool sneak = false)
    {
        var how = sneak ? OrderType.Sneak : OrderType.AttackMove;
        int[] ids = [.. who.Where(e => e.TargetId == 0 && (e.Order.Type != how || Vector2.Distance(e.Order.Pos, to) > 5) && (Vector2.Distance(e.Pos, to) > 4 || (!sneak && e.Order.Type == OrderType.Sneak))).Select(e => e.Id)];
        if (ids.Length > 0) Do(new() { Type = sneak ? CommandType.Sneak : CommandType.AttackMove, Units = ids, X = to.X, Y = to.Y });
    }
}
