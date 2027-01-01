using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using GunGrid.Sim;

// GunGrid.Headless batch [matches] [firstSeed] [outFile] [sides] [damage]   AI against AI, one JSON line per match; sides such as 0011, damage such as 1.5,1,1
// GunGrid.Headless idle [seeds]                            AI against a player who does nothing
// GunGrid.Headless siege [seeds] [firstSeed]               AI against idle units holding the high ground, as in playtest 9199
// GunGrid.Headless record [seed] [folder] [sides]          AI against AI, written as a match log
// GunGrid.Headless replay file [--from s] [--to s] [--step s]   runs a match log again; with a window, prints it in detail
// GunGrid.Headless bait                                    one fast unit teases idle units toward a larger force, as in playtest 49958
// GunGrid.Headless support [seeds] [module]                       armies of equal cost, with and without Medic and Time Bubble
// GunGrid.Headless map [name]                              prints a map as text
// GunGrid.Headless load [sides] [seed] [minutes]           time per tick with an AI for each player, such as 0011 or 01234567
// GunGrid.Headless serve [port]                            playtest bridge
string mode = args.ElementAtOrDefault(0) ?? "batch";
int Int(int i, int fallback) => int.TryParse(args.ElementAtOrDefault(i), out int v) ? v : fallback;

if (mode == "serve") { new Bridge(Int(1, 7777)).Run(); return; }

// "0011" is two against two; damage factors may follow, separated by commas.
WorldOptions Match(ulong seed, string? sides, string? damage = null)
{
    sides ??= "01"; var x = damage?.Split(',').Select(d => float.Parse(d, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    return new() { Seed = seed, Map = sides.Length == 2 ? Map.Small : sides.Length <= 4 ? Map.Large : Map.Load, Players = [.. sides.Select((c, i) => new PlayerSetup(c - '0', x?[i] ?? 1))] };
}
Bot[] Ais(World w) => [.. w.Teams.Select(t => new Bot(w, t.Index, w.Options.Seed))];

if (mode == "record")
{
    var w = new World(Match((ulong)Int(1, 1), args.ElementAtOrDefault(3)));
    var bots = Ais(w);
    var log = new MatchLog(w, args.ElementAtOrDefault(2) ?? "playtests", [.. w.Teams.Select(t => $"AI-{t.Index}")]);
    while (w.Winner < 0 && w.Seconds < 2100) { foreach (var b in bots) b.Step(); w.Step(); log.Step(); }
    log.Close();
    Console.WriteLine(log.Failure ?? log.SummaryPath);
    return;
}

if (mode == "replay")
{
    if (args.Length < 2 || !File.Exists(args[1])) { Console.WriteLine("Give the .jsonl file of a match"); Environment.ExitCode = 1; return; }
    var r = MatchLog.Read(args[1]);
    float Option(string name, float fallback) { int i = Array.IndexOf(args, name); return i > 0 && i + 1 < args.Length ? float.Parse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture) : fallback; }
    float from = Option("--from", -1), to = Option("--to", from + 60), step = Option("--step", 5);
    if (r.Rules != MatchLog.Rules) Console.WriteLine($"WARNING: recorded with rules {r.Rules}, this build has {MatchLog.Rules}. The match may play out differently.");
    var w = new World(r.Options);
    var log = new MatchLog(w, null, r.Players, info: r.Info);
    int note = 0;
    void Notes() { while (note < r.Notes.Count && r.Notes[note].tick <= w.Tick) log.Note(r.Notes[note++].note); }
    Notes();
    bool Inside() => from >= 0 && w.Seconds >= from && w.Seconds <= to;
    string Name(Entity e) => e.Kind == Kind.Unit || e.Kind == Kind.Turret ? e.Design!.Name : e.Kind.ToString();
    w.Executing += c => { if (Inside()) Console.WriteLine($"{w.Seconds:0.0} {r.Players[c.Team]} {c.Type}{(c.Queue ? "+" : "")} {c.Text} units {c.Units.Length}{(c.Target != 0 && w.Find(c.Target) is { } t ? $" target {Name(t)}" : "")}{(c.X != 0 || c.Y != 0 ? $" at {c.X:0},{c.Y:0}" : "")}{(c.Arg != 0 ? $" arg {c.Arg}" : "")}"); };
    w.Died += e => { if (Inside() && e.Targetable) Console.WriteLine($"{w.Seconds:0.0} died: {(e.Team < World.Neutral ? r.Players[e.Team] : "Rogue")} {Name(e)} at {e.Pos.X:0},{e.Pos.Y:0}"); };
    int bad = MatchLog.Replay(r, w, _ =>
    {
        log.Step(); Notes();
        if (!Inside() || w.Tick % Math.Max(1, (int)(step * World.TicksPerSecond)) != 0) return;
        foreach (var t in w.Teams)
            Console.WriteLine($"{w.Seconds:0} {r.Players[t.Index]} C{t.Carbon} Si{t.Silicon} cap {t.CapUsed}/{t.CapMax}: " + string.Join("; ", w.Entities.Where(e => e.Team == t.Index && e.Kind is Kind.Unit or Kind.Hero && e.Team == t.Index)
                .GroupBy(e => (Name(e), e.Order.Type)).Select(g => $"{g.Count()}x {g.Key.Item1} {g.Key.Type} ({g.Average(e => e.Pos.X):0},{g.Average(e => e.Pos.Y):0}) hp {g.Sum(e => e.Hp) / g.Sum(e => e.MaxHp) * 100:0}%")));
    });
    if (from < 0) Console.WriteLine(log.Summary());
    Console.WriteLine(bad < 0 ? $"Replay matches the recording ({r.Marks.Count} checks, {r.Commands.Count} commands)." : $"Replay differs from the recording by {bad / World.TicksPerSecond} s.");
    if (bad >= 0) Environment.ExitCode = 2;
    return;
}

if (mode == "idle")
{
    // AI against a player who never gives an order: it must win, and soon.
    foreach (int seed in Enumerable.Range(1, Int(1, 8)))
    {
        var w = new World(new() { Seed = (ulong)seed }); var bot = new Bot(w, 1, (ulong)seed);
        while (w.Winner < 0 && w.Seconds < 2100) { bot.Step(); w.Step(); }
        Console.WriteLine($"seed {seed}: winner {w.Winner} at {w.Seconds / 60:0.0} min; idle side gathered {w.Teams[0].Gathered}; attacks {string.Join(" ", bot.Attacks.Select((a, i) => $"{(a.raid ? "raid" : "base")}:{a.cap}" + (a.via is { } v ? $">{v.X:0},{v.Y:0}" : ">mid") + (i < bot.Ends.Count ? $"@{bot.Ends[i].at.X:0},{bot.Ends[i].at.Y:0}" : "")))}");
    }
    return;
}

if (mode == "bait") { Bait.Run(); return; }
if (mode == "support") { Support.Run(Int(1, 20), args.ElementAtOrDefault(2) ?? "pas_"); return; }

if (mode == "load")
{
    int[] sides = [.. (args.ElementAtOrDefault(1) ?? "0123").Select(c => c - '0')];
    for (int warm = 1; warm >= 0; warm--) // a short match first, so that the compiler is done
    {
        var w = new World(Match((ulong)Int(2, 1), string.Concat(sides)));
        var bots = Ais(w);
        float minutes = warm == 1 ? 6 : Int(3, 20);
        var rows = new List<(double all, double bots, double vision, double units, double paths, double shots, int fields, int count, int tick, int gc)>();
        double Ms(long t) => t * 1000.0 / Stopwatch.Frequency;
        while (w.Winner < 0 && w.Seconds < minutes * 60)
        {
            var p = w.Profile = new Profile(); int gc = GC.CollectionCount(0);
            long a = Stopwatch.GetTimestamp(); foreach (var b in bots) b.Step();
            long c = Stopwatch.GetTimestamp(); long botPaths = p.Paths;
            w.Step(); long d = Stopwatch.GetTimestamp();
            rows.Add((Ms(d - a), Ms(c - a), Ms(p.Vision), Ms(p.Units - (p.Paths - botPaths)), Ms(p.Paths), Ms(p.Shots), p.Fields, w.Entities.Count(e => e.Kind is Kind.Unit or Kind.Hero && e.Team < World.Neutral), w.Tick, GC.CollectionCount(0) - gc));
        }
        if (warm == 1) continue;
        double At(IEnumerable<double> v, double q) { var l = v.Order().ToList(); return l[Math.Min(l.Count - 1, (int)(l.Count * q))]; }
        Console.WriteLine($"{sides.Length} players on {w.Options.Map}, seed {w.Options.Seed}, {w.Seconds / 60:0.0} min, winner {w.Winner}, most units {rows.Max(r => r.count)}, most path fields in a tick {rows.Max(r => r.fields)}");
        Console.WriteLine($"  ms per tick        average      p99    worst    over 8 ms   over 16 ms  (of {rows.Count})");
        void Line(string n, Func<(double all, double bots, double vision, double units, double paths, double shots, int fields, int count, int tick, int gc), double> f) =>
            Console.WriteLine($"  {n,-16}{rows.Average(f),10:0.00}{At(rows.Select(f), 0.99),9:0.00}{rows.Max(f),9:0.0}{rows.Count(r => f(r) > 8),13}{rows.Count(r => f(r) > 16),13}");
        Line("everything", r => r.all); Line("AIs", r => r.bots); Line("without AIs", r => r.all - r.bots); Line("vision", r => r.vision); Line("units", r => r.units); Line("paths", r => r.paths); Line("shots", r => r.shots);
        Console.WriteLine("  worst: " + string.Join("; ", rows.OrderByDescending(r => r.all).Take(5).Select(r => $"{r.tick / 1800f:0.0} min {r.all:0.0} (AI {r.bots:0.0}, paths {r.paths:0.0} for {r.fields}, units {r.units:0.0}, gc {r.gc})")));
    }
    return;
}

if (mode == "map")
{
    // The map as text: . ground, : rough, ~ water, # rock, / ramp, ^ high ground; B base, C S nodes, 1 2 3 chests, $ shop.
    var m = Map.Named(args.ElementAtOrDefault(1) ?? Map.Large);
    for (int y = 0; y < m.Size; y++)
        Console.WriteLine(string.Concat(Enumerable.Range(0, m.Size).Select(x => m.Spots.FirstOrDefault(s => (int)s.Pos.X == x && (int)s.Pos.Y == y) is { } s
            ? s.Kind switch { "base" => 'B', "carbon" => 'C', "silicon" => 'S', "shop" => '$', _ => (char)('0' + s.Tier) }
            : m.Terrain[m.Index(x, y)] switch { Terrain.Rough => ':', Terrain.Water => '~', Terrain.Rock => '#', Terrain.Ramp => '/', _ => m.Height[m.Index(x, y)] > 0 ? '^' : '.' })));
    return;
}

if (mode == "siege")
{
    int n = Int(1, 12), from = Int(2, 1);
    var report = new string[n]; var sum = new (bool won, bool hurt, float minutes)[n];
    Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
    {
        var w = new World(new() { Seed = (ulong)(from + i) }); var bot = new Bot(w, 1, w.Options.Seed);
        var army = Siege.Defenders(w);
        float hp = army.Sum(e => e.Hp), hurt = -1;
        while (w.Winner < 0 && w.Seconds < 3600)
        {
            bot.Step(); w.Step();
            // Early raids by the hero do not count: the question is whether waves hurt the defence.
            if (hurt < 0 && army.Sum(e => Math.Max(0, e.Hp)) < hp * 0.75f) hurt = w.Seconds / 60;
        }
        var t = w.Teams[1];
        sum[i] = (w.Winner == 1, hurt >= 0, w.Seconds / 60);
        report[i] = $"seed {w.Options.Seed}: {(w.Winner == 1 ? "AI won" : "HELD")} at {w.Seconds / 60:0.0} min; defenders lost {army.Count(e => !e.Alive)}/{army.Count}, a quarter of their hp gone at {(hurt < 0 ? "never" : $"{hurt:0.0} min")}; "
            + $"AI lost {t.UnitsLost}, attacks {bot.Attacks.Count}, built with flyer {t.Fielded.GetValueOrDefault("body_fly")}, mast {t.Fielded.GetValueOrDefault("pas_sight")}; designs {string.Join(", ", t.Tallies.Where(k => k.Key > 0).Select(k => $"#{k.Key} cost {k.Value.Cost} x{k.Value.Built}"))}";
    });
    foreach (var line in report) Console.WriteLine(line);
    Console.WriteLine($"{n} sieges: broken {sum.Count(s => s.won)}, defence hurt {sum.Count(s => s.hurt)}, median end {sum.Select(s => s.minutes).Order().ElementAt(n / 2):0.0} min");
    return;
}

if (mode == "trace")
{
    var w = new World(new() { Seed = (ulong)Int(1, 1) });
    Bot[] bots = args.Contains("idle") ? [new Bot(w, 1, w.Options.Seed)] : [new Bot(w, 0, w.Options.Seed), new Bot(w, 1, w.Options.Seed)];
    while (w.Winner < 0 && w.Seconds < 2100)
    {
        foreach (var b in bots) b.Step();
        w.Step();
        if (w.Tick % (Math.Max(1, Int(3, 90)) * World.TicksPerSecond) != 0) continue;
        Console.WriteLine($"{w.Seconds / 60:0.0} min");
        foreach (var t in w.Teams)
        {
            var own = w.Entities.Where(e => e.Team == t.Index).ToList();
            var army = own.Where(e => e.Kind == Kind.Unit).ToList();
            var mid = army.Count == 0 ? default : army.Aggregate(System.Numerics.Vector2.Zero, (s, e) => s + e.Pos) / army.Count;
            Console.WriteLine($"  T{t.Index} C{t.Carbon} S{t.Silicon} cap {t.CapUsed}/{t.CapMax} workers {own.Count(e => e.Kind == Kind.Worker)} fac {string.Join(",", own.Where(e => e.Kind == Kind.Factory).Select(f => $"{f.Tier}{(f.Done ? "" : "*")}q{f.Production.Count}"))} dep {own.Count(e => e.Kind == Kind.Depot)} turret {own.Count(e => e.Kind == Kind.Turret)} army {army.Count} at {mid.X:0},{mid.Y:0} orders {string.Join(" ", army.GroupBy(e => e.Order.Type).Select(g => $"{g.Key}:{g.Count()}"))} hero {(t.HeroId == 0 ? "dead" : w.Find(t.HeroId)!.Order.Type + " " + (int)w.Find(t.HeroId)!.Pos.X + "," + (int)w.Find(t.HeroId)!.Pos.Y)} {bots.FirstOrDefault(b => b.Side == t.Index)?.Mind} idleW {own.Count(e => e.Kind == Kind.Worker && e.Order.Type == OrderType.Idle)} post {own.Count(e => e.Kind == Kind.Depot && t.BaseId != 0 && System.Numerics.Vector2.Distance(e.Pos, w.Find(t.BaseId)?.Pos ?? default) > 16)} pool {t.Modules.Values.Count(o => o.State == ModuleState.Pool)}");
            foreach (var d in t.Designs.Values) Console.WriteLine($"     {d.Name} g{d.GridSize} cost {d.Stats.Carbon}/{d.Stats.Silicon} cap {d.Stats.Cap} hp {d.Stats.MaxHp} dps {string.Join("/", Enumerable.Range(0, 4).Select(i => (int)d.Stats.DisplayDps(i)))}: {string.Join(" ", d.Placements.Select(p => p.Def.Id))}");
        }
    }
    return;
}

int count = Int(1, 20), first = Int(2, 1);
const int limit = 35 * 60 * World.TicksPerSecond;
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
var lines = new string[count];
var results = new (int winner, float minutes, double ms)[count];
var corners = new (int[] start, int[] side, int[] outAt, int joined, int helped)[count];
var notes = new ((float t2, float t3, float income)[] teams, int attacks, int raids)[count];
Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
{
    ulong seed = (ulong)(first + i);
    var clock = Stopwatch.StartNew();
    var w = new World(Match(seed, args.ElementAtOrDefault(4), args.ElementAtOrDefault(5)));
    var bots = Ais(w);
    while (w.Winner < 0 && w.Tick < limit) { foreach (var b in bots) b.Step(); w.Step(); }
    results[i] = (w.Winner, w.Seconds / 60, clock.Elapsed.TotalMilliseconds);
    notes[i] = (w.Teams.Select(t => (t.Tier2Tick / 1800f, t.Tier3Tick / 1800f, t.Gathered / (w.Seconds / 60))).ToArray(), bots.Sum(b => b.Attacks.Count), bots.Sum(b => b.Attacks.Count(a => a.raid)));
    corners[i] = ([.. w.Teams.Select(t => t.Start)], [.. w.Teams.Select(t => t.Side)], [.. w.Teams.Where(t => t.Out).Select(t => t.OutTick)], bots.Sum(b => b.Joined), bots.Sum(b => b.Helped));
    lines[i] = JsonSerializer.Serialize(new { seed, winner = w.Winner, seconds = w.Seconds, hash = w.Hash().ToString("x16"), teams = w.Teams.Select(MatchReport.Of) }, json);
});
if (args.ElementAtOrDefault(3) is { } path) File.WriteAllLines(path, lines);
int W(int t) => results.Count(r => r.winner == t);
var times = results.Select(r => r.minutes).Order().ToList();
Console.WriteLine($"{count} matches: {string.Join(", ", corners[0].side.Distinct().Select(s => $"team{s} {W(s)}"))}, draw {W(World.Draw)}, timeout {W(-1)}");
Console.WriteLine($"length min/median/max: {times[0]:0.0} / {times[count / 2]:0.0} / {times[^1]:0.0} min; {results.Average(r => r.ms) / 1000:0.0} s of CPU each");
if (corners[0].side.Length > 2)
{
    var byStart = new int[corners.Max(c => c.start.Max()) + 1];
    for (int i = 0; i < count; i++) for (int p = 0; p < corners[i].start.Length; p++) if (corners[i].side[p] == results[i].winner) byStart[corners[i].start[p]]++;
    var gone = corners.Where(c => c.outAt.Length > 0).Select(c => c.outAt.Min() / 1800f).Order().ToList();
    Console.WriteLine($"winners by corner {string.Join(" ", byStart)}; first player out at median {(gone.Count == 0 ? 0 : gone[gone.Count / 2]):0.0} min; attacks joined {corners.Average(c => c.joined):0.0}, help sent {corners.Average(c => c.helped):0.0} per match");
}
string Mid(IEnumerable<float> v) { var l = v.Where(x => x > 0).Order().ToList(); return l.Count == 0 ? "-" : $"{l[l.Count / 10]:0.0}/{l[l.Count / 2]:0.0}/{l[l.Count * 9 / 10]:0.0} ({l.Count})"; }
var all = notes.SelectMany(n => n.teams).ToList();
Console.WriteLine($"p10/p50/p90: tier 2 min {Mid(all.Select(t => t.t2))}, tier 3 min {Mid(all.Select(t => t.t3))}, gathered per min {Mid(all.Select(t => t.income))}; attacks {notes.Average(n => n.attacks):0.0}, raids {notes.Average(n => n.raids):0.0} per match");

/// <summary>The defence that nothing could break in playtest 9199: seven flak rovers and two howitzer rovers on the base plateau.</summary>
static class Siege
{
    static Placement P(string id, int x, int y, int rot = 0)
    {
        var d = ModuleDb.Get(id);
        return new(d.Kind == ModuleKind.Connector ? new Module(0, d, d.Edges) : Module.Create(0, d, new Rng(1)), x, y, rot);
    }

    static readonly Design Flak = new(6, [P("body_drive", 2, 3), P("con_i4", 1, 2), P("wpn_flak", 1, 1), P("wpn_flak", 2, 1), P("wpn_cannon", 3, 1), P("wpn_acid", 4, 1), P("pas_rate", 1, 3), P("pas_crit", 3, 3)], "FlakRover");
    static readonly Design Acid = new(8, [P("body_drive", 3, 5), P("con_i4", 1, 4), P("con_i3", 5, 4), P("wpn_flak", 1, 3), P("wpn_arty", 2, 3), P("wpn_ap", 3, 3), P("wpn_acid", 4, 3), P("wpn_acid", 5, 3), P("wpn_ice", 6, 3),
        P("pas_crit", 1, 5), P("pas_crit", 2, 5), P("pas_chain", 4, 5), P("pas_servo", 5, 5), P("pas_anchor", 6, 5)], "AcidRover");

    public static List<Entity> Defenders(World w)
    {
        if (Flak.Error != null || Acid.Error != null) throw new InvalidOperationException(Flak.Error ?? Acid.Error);
        var list = new List<Entity>();
        for (int i = 0; i < 7; i++) list.Add(w.SpawnUnit(0, Flak, new(19 + i % 2 * 1.6f, 52 + i * 1.1f)));
        for (int i = 0; i < 2; i++) list.Add(w.SpawnUnit(0, Acid, new(16.5f + i * 2, 52)));
        w.Submit(new Command { Type = CommandType.Lock, Team = 0, Units = [list[^1].Id], Arg = 1 });
        return list;
    }
}

/// <summary>Eight idle units of one group, one bait that shoots, runs and comes back, and twelve units on HOLD waiting for whoever follows.</summary>
static class Bait
{
    public static void Run()
    {
        foreach (string gun in new[] { "wpn_cannon", "wpn_flame", "wpn_ap" })
            foreach (string body in new[] { "body_walk", "body_drive" })
            {
                int lost = 0, taken = 0; float furthest = 0; const int seeds = 10;
                for (ulong seed = 1; seed <= seeds; seed++)
                {
                    var w = new World(new() { Seed = seed, Arena = true });
                    Design D(string b, string g) => new(4, [P(b, 1, 2), P(g, 1, 1)], "x");
                    var post = new System.Numerics.Vector2(7, 18);
                    var idle = Enumerable.Range(0, 8).Select(i => w.SpawnUnit(0, D(body, gun), post + new System.Numerics.Vector2(i / 4 * 1.3f, (i % 4 - 1.5f) * 1.3f))).ToList();
                    var trap = Enumerable.Range(0, 12).Select(i => w.SpawnUnit(1, D("body_walk", "wpn_cannon"), new(20.5f + i / 4 * 1.3f, 18 + (i % 4 - 1.5f) * 1.3f))).ToList();
                    var bait = w.SpawnUnit(1, D("body_drive", "wpn_cannon"), new(22, 18));
                    if (Enum.TryParse<CommandType>("Group", out var group)) w.Submit(new() { Type = group, Units = [.. idle.Select(e => e.Id)], Arg = 1 });
                    w.Submit(new() { Type = CommandType.Hold, Team = 1, Units = [.. trap.Select(e => e.Id)] });
                    while (w.Seconds < 120)
                    {
                        if (w.Tick % 6 == 0 && bait.Alive)
                        {
                            float near = idle.Where(e => e.Alive).Select(e => System.Numerics.Vector2.Distance(e.Pos, bait.Pos)).DefaultIfEmpty(99).Min();
                            // In until they react or its own gun reaches, then back behind the trap.
                            bool seen = idle.Any(e => e.Alive && e.TargetId != 0);
                            w.Submit(new() { Type = CommandType.Move, Team = 1, Units = [bait.Id], X = seen || near < 6 ? Math.Max(bait.Pos.X, 12) + 4 : post.X, Y = 18 });
                        }
                        w.Step();
                        foreach (var e in idle) if (e.Alive) furthest = Math.Max(furthest, e.Pos.X - e.Home.X);
                    }
                    lost += idle.Count(e => !e.Alive); taken += trap.Count(e => !e.Alive) + (bait.Alive ? 0 : 1);
                }
                Console.WriteLine($"{body} {gun}: lost {lost / (float)seeds:0.0} of 8, took {taken / (float)seeds:0.0} of 13, went {furthest:0.0} tiles from the post");
            }
    }
    static Placement P(string id, int x, int y) => new(Module.Create(0, ModuleDb.Get(id), new Rng(1)), x, y, 0);
}
