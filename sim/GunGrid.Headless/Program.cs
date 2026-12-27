using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using GunGrid.Sim;

// GunGrid.Headless batch [matches] [firstSeed] [outFile]   AI against AI, one JSON line per match
// GunGrid.Headless idle [seeds]                            AI against a player who does nothing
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
    var w = new World(new() { Seed = r.Seed });
    var log = new MatchLog(w, null, r.Players[0], r.Players[1]);
    bool Inside() => from >= 0 && w.Seconds >= from && w.Seconds <= to;
    string Name(Entity e) => e.Kind == Kind.Unit || e.Kind == Kind.Turret ? e.Design!.Name : e.Kind.ToString();
    w.Executing += c => { if (Inside()) Console.WriteLine($"{w.Seconds:0.0} {r.Players[c.Team]} {c.Type}{(c.Queue ? "+" : "")} {c.Text} units {c.Units.Length}{(c.Target != 0 && w.Find(c.Target) is { } t ? $" target {Name(t)}" : "")}{(c.X != 0 || c.Y != 0 ? $" at {c.X:0},{c.Y:0}" : "")}{(c.Arg != 0 ? $" arg {c.Arg}" : "")}"); };
    w.Died += e => { if (Inside() && e.Targetable) Console.WriteLine($"{w.Seconds:0.0} died: {(e.Team < 2 ? r.Players[e.Team] : "Rogue")} {Name(e)} at {e.Pos.X:0},{e.Pos.Y:0}"); };
    int bad = MatchLog.Replay(r, w, _ =>
    {
        log.Step();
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
