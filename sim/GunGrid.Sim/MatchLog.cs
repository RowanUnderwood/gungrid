using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GunGrid.Sim;

/// <summary>
/// Records a match in two files. The .md is a short summary to read when looking for balance or gameplay problems. The .jsonl
/// holds the seed and every command, which is enough to run the whole match again (GunGrid.Headless replay).
/// It only watches: a match with a log runs exactly like one without.
/// </summary>
public sealed class MatchLog
{
    const int Interval = 30 * World.TicksPerSecond, MaxRows = 16, MaxFights = 12;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

    /// <summary>Fingerprint of the rules (sources and module data). A replay is only exact on the same rules.</summary>
    public static readonly string Rules = typeof(World).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "Rules")?.Value is { Length: > 12 } v ? v[..12].ToLowerInvariant() : "unknown";

    sealed record Side(int Carbon, int Silicon, int Gathered, int Cap, int CapMax, int Army, int Units, int Workers, int IdleWorkers, int Depots, string Factories);
    sealed class Fight { public int Start, End, Deaths; public Vector2 At; public int[] Lost = new int[2]; public int[] Units = new int[2]; public string Note = ""; }

    readonly World _w;
    readonly string[] _players;
    readonly List<(int tick, Side[] sides)> _rows = [];
    readonly List<Fight> _fights = [];
    readonly List<string> _events = [];
    readonly SortedDictionary<string, int>[] _bought = [new(), new()];
    readonly int[] _spent = new int[2], _sold = new int[2], _commands = new int[2], _tier = [1, 1];
    readonly float[] _idleWorkerSeconds = new float[2];
    readonly bool[] _baseHit = new bool[2];
    readonly StringBuilder _pending = new();
    readonly string? _stem;
    bool _started, _ended;

    /// <summary>Real time the player spent in the designer and paused. The simulation does not know, so the game reports it.</summary>
    public double DesignerSeconds, PausedSeconds;
    public int DesignerOpens;
    /// <summary>Set when the files could not be written.</summary>
    public string? Failure { get; private set; }
    public string? SummaryPath => _stem == null ? null : _stem + ".md";

    /// <param name="folder">Where to write, or null to keep the summary in memory.</param>
    public MatchLog(World w, string? folder, string player0, string player1, DateTime? when = null)
    {
        _w = w; _players = [player0, player1];
        w.Executing += OnCommand; w.Died += OnDeath;
        if (folder != null) _stem = Path.Combine(folder, $"{when ?? DateTime.Now:yyyy-MM-dd-HHmmss}-{w.Options.Seed}");
        Line(new { seed = w.Options.Seed, rules = Rules, players = _players, boost = Boosted ? w.Options.DamageBoost : null });
        Sample();
    }

    bool Boosted => _w.Options.DamageBoost.Any(b => b != 1);

    void Line(object o) => _pending.AppendLine(JsonSerializer.Serialize(o, Json));

    void OnCommand(Command c)
    {
        Line(new { t = _w.Tick, c });
        if (c.Team is < 0 or > 1) return;
        _commands[c.Team]++;
        var t = _w.Teams[c.Team];
        if (c.Type == CommandType.Surrender && _w.Winner < 0) Event($"{Who(c.Team)} surrendered");
        if (c.Type == CommandType.Buy)
        {
            var from = c.Target == 0 ? t.Shop : _w.Find(c.Target)?.Offers ?? [];
            if (c.Arg >= 0 && c.Arg < from.Length && from[c.Arg] is { } o && t.Carbon >= o.Carbon && t.Silicon >= o.Silicon)
            {
                _bought[c.Team][o.Module.Def.Name] = _bought[c.Team].GetValueOrDefault(o.Module.Def.Name) + 1;
                _spent[c.Team] += o.Carbon + o.Silicon;
            }
        }
        if (c.Type == CommandType.Sell && t.Modules.TryGetValue(c.Arg, out var s) && s.State == ModuleState.Pool) _sold[c.Team]++;
    }

    void OnDeath(Entity e)
    {
        if (e.Team is not (0 or 1) || !e.Targetable) return;
        int value = World.ValueOf(e);
        var f = _fights.LastOrDefault(f => _w.Tick - f.End < 15 * World.TicksPerSecond && Vector2.Distance(f.At, e.Pos) < 12);
        if (f == null) _fights.Add(f = new Fight { Start = _w.Tick, At = e.Pos });
        f.End = _w.Tick; f.Deaths++;
        f.At += (e.Pos - f.At) / f.Deaths;
        f.Lost[e.Team] += value; f.Units[e.Team]++;
        if (e.Kind == Kind.Hero) { f.Note += $" {Who(e.Team)} hero died."; Event($"{Who(e.Team)} hero died"); }
        if (e.Kind is Kind.Factory or Kind.Depot or Kind.Base) { f.Note += $" {Who(e.Team)} {e.Kind.ToString().ToLowerInvariant()} destroyed."; Event($"{Who(e.Team)} lost a {e.Kind.ToString().ToLowerInvariant()}"); }
    }

    string Who(int team) => _players[team];
    void Event(string s) => _events.Add($"{Clock(_w.Tick)} {s}");
    static string Clock(int tick) { int s = tick / World.TicksPerSecond; return $"{s / 60}:{s % 60:00}"; }

    /// <summary>Call after every World.Step.</summary>
    public void Step()
    {
        if (_ended) return;
        foreach (var t in _w.Teams)
        {
            if (_w.Find(t.BaseId) is { } b && !_baseHit[t.Index] && b.Hp < b.MaxHp) { _baseHit[t.Index] = true; Event($"{Who(t.Index)} base first damaged"); }
            if (_w.Tick % 30 == 0)
            {
                _idleWorkerSeconds[t.Index] += _w.Entities.Count(e => Idle(e, t.Index));
                int tier = _w.Entities.Where(e => e.Team == t.Index && e.Kind == Kind.Factory && e.Done).Select(e => e.Tier).DefaultIfEmpty(0).Max();
                if (tier > _tier[t.Index]) { _tier[t.Index] = tier; Event($"{Who(t.Index)} reached tier {tier}"); }
            }
        }
        if (_w.Winner >= 0) { _ended = true; Sample(); Mark(); Write(); }
        else if (_w.Tick % Interval == 0) { Sample(); Mark(); Write(); }
    }

    static bool Idle(Entity e, int team) => e.Kind == Kind.Worker && e.Team == team && e.Order.Type is OrderType.Idle or OrderType.Hold;

    /// <summary>Call when the player leaves before the end.</summary>
    public void Close() { if (!_ended) { _ended = true; Sample(); Mark(); Write(); } }

    void Mark() => Line(new { t = _w.Tick, hash = _w.Hash().ToString("x16"), winner = _w.Winner >= 0 ? _w.Winner.ToString() : null });

    void Sample()
    {
        if (_rows.Count > 0 && _rows[^1].tick == _w.Tick) return;
        _rows.Add((_w.Tick, [.. _w.Teams.Select(t =>
        {
            var own = _w.Entities.Where(e => e.Team == t.Index).ToList();
            var army = own.Where(e => e.Kind == Kind.Unit).ToList();
            return new Side(t.Carbon, t.Silicon, t.Gathered, t.CapUsed, t.CapMax, army.Sum(World.ValueOf), army.Count, own.Count(e => e.Kind == Kind.Worker), own.Count(e => Idle(e, t.Index)), own.Count(e => e.Kind == Kind.Depot), string.Join("/", own.Where(e => e.Kind == Kind.Factory).Select(e => e.Tier)));
        })]));
    }

    void Write()
    {
        if (_stem == null || Failure != null) { _pending.Clear(); return; }
        try
        {
            if (!_started) { Directory.CreateDirectory(Path.GetDirectoryName(_stem)!); _started = true; }
            File.AppendAllText(_stem + ".jsonl", _pending.ToString());
            _pending.Clear();
            File.WriteAllText(_stem + ".md", Summary());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failure = e.Message; }
    }

    // ---------------------------------------------------------------- summary

    public string Summary()
    {
        var s = new StringBuilder();
        string result = _w.Winner switch { 0 or 1 => $"{Who(_w.Winner)} won", 2 => "draw", _ => "unfinished" } + (_w.Surrendered >= 0 ? $", {Who(_w.Surrendered)} surrendered," : "");
        s.AppendLine($"# GunGrid match, seed {_w.Options.Seed}: {result} at {Clock(_w.Tick)}");
        s.AppendLine($"Rules {Rules}. Left number {Who(0)}, right number {Who(1)}. Costs and values are carbon + silicon. Map 72x72, {Who(0)} base (10,60), {Who(1)} base (62,12).");
        if (Boosted) s.AppendLine($"Difficulty: {Who(0)} deals x{_w.Options.DamageBoost[0]:0.##} damage, {Who(1)} x{_w.Options.DamageBoost[1]:0.##}.");
        s.AppendLine();
        s.AppendLine("## Economy and army");
        s.AppendLine("time | income/min | bank C+Si | cap used/max | army value | units | workers (idle) | depots | factory tiers");
        s.AppendLine("---|---|---|---|---|---|---|---|---");
        int stride = Math.Max(1, (int)Math.Ceiling((_rows.Count - 1) / (float)MaxRows));
        var rows = _rows.Where((_, i) => i % stride == 0 || i == _rows.Count - 1).ToList();
        for (int i = 1; i < rows.Count; i++)
        {
            var (a, b) = (rows[i].sides[0], rows[i].sides[1]);
            float min = Math.Max(1, rows[i].tick - rows[i - 1].tick) / 1800f;
            string Rate(int k) => $"{(rows[i].sides[k].Gathered - rows[i - 1].sides[k].Gathered) / min:0}";
            string Tiers(Side x) => x.Factories == "" ? "none" : x.Factories;
            s.AppendLine($"{Clock(rows[i].tick)} | {Rate(0)}, {Rate(1)} | {a.Carbon}+{a.Silicon}, {b.Carbon}+{b.Silicon} | {a.Cap}/{a.CapMax}, {b.Cap}/{b.CapMax} | {a.Army}, {b.Army} | {a.Units}, {b.Units} | {a.Workers} ({a.IdleWorkers}), {b.Workers} ({b.IdleWorkers}) | {a.Depots}, {b.Depots} | {Tiers(a)}, {Tiers(b)}");
        }
        s.AppendLine();
        s.AppendLine("## Events");
        var events = _events.Count > 40 ? [.. _events.Take(20), $"({_events.Count - 40} more)", .. _events.TakeLast(20)] : _events;
        s.AppendLine(events.Count == 0 ? "none" : string.Join("; ", events) + ".");
        s.AppendLine();
        s.AppendLine($"## Fights: value lost by each side (largest {MaxFights} of {_fights.Count})");
        foreach (var f in _fights.OrderByDescending(f => f.Lost.Sum()).Take(MaxFights).OrderBy(f => f.Start))
            s.AppendLine($"- {Clock(f.Start)} to {Clock(f.End)} at ({f.At.X:0},{f.At.Y:0}): {f.Lost[0]} ({f.Units[0]}), {f.Lost[1]} ({f.Units[1]}).{f.Note}");
        foreach (var t in _w.Teams)
        {
            s.AppendLine();
            s.AppendLine($"## {Who(t.Index)}: designs by damage");
            s.AppendLine("design | cost | built | lost | kills | damage per cost | parts");
            s.AppendLine("---|---|---|---|---|---|---");
            foreach (var (id, y) in t.Tallies.Where(k => k.Value.Built > 0 || k.Value.Damage > 0).OrderByDescending(k => k.Value.Damage).Take(8))
            {
                var d = id == -1 ? t.HeroDesign : t.Designs.GetValueOrDefault(id);
                string parts = d == null ? "(dismantled)" : string.Join(" ", d.Placements.GroupBy(p => p.Def.Id).Select(g => (g.Count() > 1 ? g.Count() + "x" : "") + g.Key[(g.Key.IndexOf('_') + 1)..]));
                float spent = Math.Max(1, y.Cost) * Math.Max(1, y.Built);
                s.AppendLine($"{(y.Name == "" ? id == -1 ? "Hero" : "other" : y.Name)} | {y.Cost} | {y.Built} | {y.Lost} | {y.Kills} (worth {y.KillValue}) | {(y.Cost == 0 ? $"{y.Damage:0} total" : $"{y.Damage / spent:0.0}")} | {parts}");
            }
            int minutes = Math.Max(1, _w.Tick / 1800);
            s.AppendLine($"Bought for {_spent[t.Index]}: {(_bought[t.Index].Count == 0 ? "nothing" : string.Join(", ", _bought[t.Index].Select(b => (b.Value > 1 ? b.Value + "x " : "") + b.Key)))}. Sold {_sold[t.Index]}. Looted {t.ModulesFound} from {t.ChestsOpened} chests. Hero died {t.HeroDeaths} times. Orders per minute {_commands[t.Index] / minutes}. Idle worker time {_idleWorkerSeconds[t.Index]:0} worker-seconds.");
        }
        if (DesignerSeconds > 0 || PausedSeconds > 0) { s.AppendLine(); s.AppendLine($"The player opened the designer {DesignerOpens} times for {DesignerSeconds:0} s in all and paused for {PausedSeconds:0} s (real time)."); }
        return s.ToString();
    }

    // ---------------------------------------------------------------- replay

    public sealed record Recording(ulong Seed, string Rules, string[] Players, List<(int tick, Command command)> Commands, List<(int tick, string hash)> Marks, float[]? Boost = null)
    {
        /// <summary>Settings for a world that repeats this match.</summary>
        public WorldOptions Options => new() { Seed = Seed, DamageBoost = Boost ?? [1, 1] };
    }

    sealed class Row { public ulong? Seed { get; init; } public string? Rules { get; init; } public string[]? Players { get; init; } public float[]? Boost { get; init; } public int T { get; init; } public Command? C { get; init; } public string? Hash { get; init; } }

    /// <summary>Reads a .jsonl file. A line cut short by a crash ends the recording there.</summary>
    public static Recording Read(string path)
    {
        ulong seed = 0; string rules = "unknown"; string[] players = ["side 0", "side 1"];
        var commands = new List<(int, Command)>(); var marks = new List<(int, string)>();
        bool head = false; float[]? boost = null;
        foreach (var line in File.ReadLines(path))
        {
            Row? r;
            try { r = JsonSerializer.Deserialize<Row>(line, Json); } catch (JsonException) { break; }
            if (r == null) continue;
            if (r.Players != null) { seed = r.Seed ?? 0; rules = r.Rules ?? rules; players = r.Players; boost = r.Boost is { Length: 2 } ? r.Boost : null; head = true; }
            else if (r.C != null) commands.Add((r.T, r.C));
            else if (r.Hash != null) marks.Add((r.T, r.Hash));
        }
        if (!head) throw new InvalidDataException("Not a GunGrid match log");
        return new(seed, rules, players, commands, marks, boost);
    }

    /// <summary>Runs a recording again. Each step is reported; returns the tick of the first mismatch, or -1 when every mark agrees.</summary>
    public static int Replay(Recording r, World w, Action<World>? each = null)
    {
        int next = 0, mark = 0, end = r.Marks.Count > 0 ? r.Marks[^1].tick : r.Commands.Count > 0 ? r.Commands[^1].tick + 1 : 0;
        while (w.Tick < end)
        {
            while (next < r.Commands.Count && r.Commands[next].tick == w.Tick) w.Submit(r.Commands[next++].command);
            w.Step();
            each?.Invoke(w);
            if (mark < r.Marks.Count && r.Marks[mark].tick == w.Tick && w.Hash().ToString("x16") != r.Marks[mark++].hash) return w.Tick;
        }
        return -1;
    }
}
