using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using GunGrid.Sim;

// GunGrid.Headless batch [matches] [firstSeed] [outFile]   AI against AI, one JSON line per match
// GunGrid.Headless idle [seeds]                            AI against a player who does nothing
// GunGrid.Headless siege [seeds] [firstSeed]               AI against idle units holding the high ground, as in playtest 9199
// GunGrid.Headless record [seed] [folder]                  AI against AI, written as a match log
// GunGrid.Headless replay file [--from s] [--to s] [--step s]   runs a match log again; with a window, prints it in detail
// GunGrid.Headless serve [port]                            playtest bridge
string mode = args.ElementAtOrDefault(0) ?? "batch";
int Int(int i, int fallback) => int.TryParse(args.ElementAtOrDefault(i), out int v) ? v : fallback;

if (mode == "serve") { new Bridge(Int(1, 7777)).Run(); return; }

if (mode == "record")
{
    var w = new World(new() { Seed = (ulong)Int(1, 1) });
    var bots = new[] { new Bot(w, 0, w.Options.Seed), new Bot(w, 1, w.Options.Seed) };
    var log = new MatchLog(w, args.ElementAtOrDefault(2) ?? "playtests", "AI-0", "AI-1");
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
    var log = new MatchLog(w, null, r.Players[0], r.Players[1], info: r.Info);
    int note = 0;
    void Notes() { while (note < r.Notes.Count && r.Notes[note].tick <= w.Tick) log.Note(r.Notes[note++].note); }
    Notes();
    bool Inside() => from >= 0 && w.Seconds >= from && w.Seconds <= to;
    string Name(Entity e) => e.Kind == Kind.Unit || e.Kind == Kind.Turret ? e.Design!.Name : e.Kind.ToString();
    w.Executing += c => { if (Inside()) Console.WriteLine($"{w.Seconds:0.0} {r.Players[c.Team]} {c.Type}{(c.Queue ? "+" : "")} {c.Text} units {c.Units.Length}{(c.Target != 0 && w.Find(c.Target) is { } t ? $" target {Name(t)}" : "")}{(c.X != 0 || c.Y != 0 ? $" at {c.X:0},{c.Y:0}" : "")}{(c.Arg != 0 ? $" arg {c.Arg}" : "")}"); };
    w.Died += e => { if (Inside() && e.Targetable) Console.WriteLine($"{w.Seconds:0.0} died: {(e.Team < 2 ? r.Players[e.Team] : "Rogue")} {Name(e)} at {e.Pos.X:0},{e.Pos.Y:0}"); };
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
var notes = new ((float t2, float t3, float income)[] teams, int attacks, int raids)[count];
Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
{
    ulong seed = (ulong)(first + i);
    var clock = Stopwatch.StartNew();
    var w = new World(new() { Seed = seed });
    var bots = new[] { new Bot(w, 0, seed), new Bot(w, 1, seed) };
    while (w.Winner < 0 && w.Tick < limit) { foreach (var b in bots) b.Step(); w.Step(); }
    results[i] = (w.Winner, w.Seconds / 60, clock.Elapsed.TotalMilliseconds);
    notes[i] = (w.Teams.Select(t => (t.Tier2Tick / 1800f, t.Tier3Tick / 1800f, t.Gathered / (w.Seconds / 60))).ToArray(), bots.Sum(b => b.Attacks.Count), bots.Sum(b => b.Attacks.Count(a => a.raid)));
    lines[i] = JsonSerializer.Serialize(new { seed, winner = w.Winner, seconds = w.Seconds, hash = w.Hash().ToString("x16"), teams = w.Teams.Select(MatchReport.Of) }, json);
});
if (args.ElementAtOrDefault(3) is { } path) File.WriteAllLines(path, lines);
int W(int t) => results.Count(r => r.winner == t);
var times = results.Select(r => r.minutes).Order().ToList();
Console.WriteLine($"{count} matches: team0 {W(0)}, team1 {W(1)}, draw {W(2)}, timeout {W(-1)}");
Console.WriteLine($"length min/median/max: {times[0]:0.0} / {times[count / 2]:0.0} / {times[^1]:0.0} min; {results.Average(r => r.ms) / 1000:0.0} s of CPU each");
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
