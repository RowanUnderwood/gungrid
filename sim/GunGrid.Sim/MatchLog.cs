using System.Numerics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GunGrid.Sim;

/// <summary>Controls: a player's control scheme is Text from now on. Designer: Value seconds in it, noted on closing. Resume: the pause took Value
/// seconds. Ping: Value ms. Stall: this side kept the other waiting for Value seconds. Stopped: the match ended without a winner because of Text.</summary>
public enum NoteKind { Controls, Designer, Pause, Resume, Ping, Stall, Stopped }

/// <summary>Something worth recording that is no part of the simulation, such as a change from mouse to controller.</summary>
public sealed record MatchNote(NoteKind Kind, int Team, float Value = 0, string? Text = null);

/// <summary>What the log says about the game around the match. Connection is null against the AI.</summary>
public sealed record MatchInfo(string? Version = null, string[]? Platforms = null, string? Connection = null);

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
    sealed class Fight { public int Start, End, Deaths; public Vector2 At; public required int[] Lost, Units; public string Note = ""; }

    readonly World _w;
    readonly string[] _players;
    readonly List<(int tick, Side[] sides)> _rows = [];
    readonly List<Fight> _fights = [];
    readonly List<string> _events = [];
    readonly SortedDictionary<string, int>[] _bought;
    readonly int[] _spent, _sold, _commands, _tier;
    readonly float[] _idleWorkerSeconds;
    readonly bool[] _baseHit, _out;
    readonly StringBuilder _pending = new();
    readonly string? _stem;
    bool _started, _ended;

    readonly MatchInfo _info;
    readonly string?[] _scheme;
    readonly int[] _schemeSince, _designerOpens, _pauses, _stalls;
    readonly SortedDictionary<string, int>[] _schemeTicks;
    readonly float[] _designerSeconds, _stallSeconds;
    float _pausedSeconds, _pingSum, _pingWorst; int _pings;
    string? _stopped;
    /// <summary>Set when the files could not be written.</summary>
    public string? Failure { get; private set; }
    public string? SummaryPath => _stem == null ? null : _stem + ".md";

    /// <param name="folder">Where to write, or null to keep the summary in memory.</param>
    public MatchLog(World w, string? folder, string player0, string player1, DateTime? when = null, MatchInfo? info = null) : this(w, folder, [player0, player1], when, info) { }

    /// <param name="players">A name for each player.</param>
    public MatchLog(World w, string? folder, string[] players, DateTime? when = null, MatchInfo? info = null)
    {
        int n = w.Teams.Length;
        if (players.Length != n) throw new ArgumentException("Every player needs a name");
        SortedDictionary<string, int>[] Counts() => [.. players.Select(_ => new SortedDictionary<string, int>(StringComparer.Ordinal))];
        (_bought, _schemeTicks) = (Counts(), Counts());
        (_spent, _sold, _commands, _tier) = (new int[n], new int[n], new int[n], [.. players.Select(_ => 1)]);
        (_schemeSince, _designerOpens, _pauses, _stalls) = (new int[n], new int[n], new int[n], new int[n]);
        (_idleWorkerSeconds, _designerSeconds, _stallSeconds) = (new float[n], new float[n], new float[n]);
        (_baseHit, _out, _scheme) = (new bool[n], new bool[n], new string?[n]);
        _w = w; _players = players; _info = info ?? new();
        w.Executing += OnCommand; w.Died += OnDeath;
        if (folder != null) _stem = Path.Combine(folder, $"{(when ?? DateTime.Now).ToString("yyyy-MM-dd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)}-{w.Options.Seed}");
        Line(new { seed = w.Options.Seed, rules = Rules, players = _players, map = w.Options.Map, seats = w.Teams.Select(t => new Seat { Side = t.Side, Damage = w.Options.Players[t.Index].Damage, Human = w.Options.Players[t.Index].Human, Start = t.Start }), info });
        Sample();
    }

    bool Boosted => _w.Options.Players.Any(p => p.Damage != 1);
    bool Duel => _w.Teams.Length == 2;

    void Line(object o) => _pending.AppendLine(JsonSerializer.Serialize(o, Json));

    void OnCommand(Command c)
    {
        Line(new { t = _w.Tick, c });
        if (c.Team < 0 || c.Team >= _players.Length) return;
        _commands[c.Team]++;
        var t = _w.Teams[c.Team];
        if (c.Type == CommandType.Surrender && _w.Winner < 0) Event($"{Who(c.Team)} surrendered");
        if (c.Type == CommandType.Signal && Enum.IsDefined((Signal)c.Arg) && _w.Teams[c.Team].Human) Event($"{Who(c.Team)} to the team: {(Signal)c.Arg} at {c.X:0},{c.Y:0}");
        if (c.Type == CommandType.Leave) Event($"{Who(c.Team)} left{(c.Text == null ? "" : $" ({c.Text})")}, the AI plays on");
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
        if (e.Team >= World.Neutral || !e.Targetable) return;
        int value = World.ValueOf(e);
        var f = _fights.LastOrDefault(f => _w.Tick - f.End < 15 * World.TicksPerSecond && Vector2.Distance(f.At, e.Pos) < 12);
        if (f == null) _fights.Add(f = new Fight { Start = _w.Tick, At = e.Pos, Lost = new int[_players.Length], Units = new int[_players.Length] });
        f.End = _w.Tick; f.Deaths++;
        f.At += (e.Pos - f.At) / f.Deaths;
        f.Lost[e.Team] += value; f.Units[e.Team]++;
        if (e.Kind == Kind.Hero) { f.Note += $" {Who(e.Team)} hero died."; Event($"{Who(e.Team)} hero died"); }
        if (e.Kind is Kind.Factory or Kind.Depot or Kind.Base) { f.Note += $" {Who(e.Team)} {e.Kind.ToString().ToLowerInvariant()} destroyed."; Event($"{Who(e.Team)} lost a {e.Kind.ToString().ToLowerInvariant()}"); }
    }

    string Who(int team) => _players[team];
    string Names(IEnumerable<Team> teams) => string.Join(", ", teams.Select(t => Who(t.Index)));
    List<Vector2> Bases => [.. _w.Map.Spots.Where(x => x.Kind == "base").Select(x => x.Pos)];
    void Event(string s) => _events.Add($"{Clock(_w.Tick)} {s}");
    static string Clock(int tick) { int s = tick / World.TicksPerSecond; return $"{s / 60}:{s % 60:00}"; }

    /// <summary>Records something the simulation does not know about. In a multiplayer match both sides get the same notes at the same tick.</summary>
    public void Note(MatchNote n)
    {
        if (_ended || n.Team < 0 || n.Team >= _players.Length) return;
        Line(new { t = _w.Tick, n });
        int k = n.Team;
        switch (n.Kind)
        {
            case NoteKind.Controls when n.Text != null && n.Text != _scheme[k]:
                CountScheme(k);
                if (_scheme[k] != null) Event($"{Who(k)} switched to {n.Text}");
                _scheme[k] = n.Text;
                break;
            case NoteKind.Designer: _designerOpens[k]++; _designerSeconds[k] += n.Value; break;
            case NoteKind.Pause: _pauses[k]++; break;
            case NoteKind.Resume: _pausedSeconds += n.Value; break;
            case NoteKind.Ping: _pings++; _pingSum += n.Value; _pingWorst = Math.Max(_pingWorst, n.Value); break;
            case NoteKind.Stall: _stalls[k]++; _stallSeconds[k] += n.Value; break;
            case NoteKind.Stopped: _stopped = n.Text; break;
        }
    }

    void CountScheme(int k)
    {
        if (_scheme[k] is { } s) _schemeTicks[k][s] = _schemeTicks[k].GetValueOrDefault(s) + _w.Tick - _schemeSince[k];
        _schemeSince[k] = _w.Tick;
    }

    /// <summary>Call after every World.Step.</summary>
    public void Step()
    {
        if (_ended) return;
        foreach (var t in _w.Teams)
        {
            if (t.Out && !_out[t.Index]) { _out[t.Index] = true; if (!Duel) Event($"{Who(t.Index)} is out"); }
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
            File.AppendAllText(_stem + ".jsonl", _pending.ToString().ReplaceLineEndings("\n")); // the same file on every system
            _pending.Clear();
            File.WriteAllText(_stem + ".md", Summary().ReplaceLineEndings("\n"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Failure = e.Message; }
    }

    // ---------------------------------------------------------------- summary

    public string Summary()
    {
        var s = new StringBuilder();
        string result = _w.Winner switch { World.Draw => "draw", >= 0 => $"{Names(_w.Teams.Where(t => t.Side == _w.Winner))} won", _ => _stopped == null ? "unfinished" : $"stopped ({_stopped})" } + (_w.Surrendered >= 0 ? $", {Who(_w.Surrendered)} surrendered," : "");
        s.AppendLine($"# GunGrid match, seed {_w.Options.Seed}: {result} at {Clock(_w.Tick)}");
        s.AppendLine($"Rules {Rules}. {(Duel ? $"Left number {Who(0)}, right number {Who(1)}" : $"Numbers in the order {Names(_w.Teams)}")}. Costs and values are carbon + silicon. Map {(Duel ? "" : _w.Options.Map + " ")}{_w.Map.Size}x{_w.Map.Size}, {string.Join(", ", _w.Teams.Select(t => $"{Who(t.Index)} base ({Bases[t.Start].X:0},{Bases[t.Start].Y:0})"))}.");
        if (!Duel) s.AppendLine($"Sides: {string.Join(" against ", _w.Teams.GroupBy(t => t.Side).Select(g => string.Join(" + ", g.Select(t => Who(t.Index)))))}.");
        if (Boosted) s.AppendLine($"Difficulty: {string.Join(", ", _w.Teams.Select(t => $"{Who(t.Index)}{(t.Index == 0 ? " deals" : "")} x{_w.Options.Players[t.Index].Damage:0.##}{(t.Index == 0 ? " damage" : "")}"))}.");
        if (_info.Version != null) s.AppendLine($"Game {_info.Version}{(_info.Connection == null ? "" : $", multiplayer over {_info.Connection}")}.{(_info.Platforms is not { Length: > 0 } on ? "" : " " + string.Join(", ", on.Take(_players.Length).Select((p, k) => (p, k)).Where(x => !string.IsNullOrEmpty(x.p)).Select(x => $"{Who(x.k)} on {x.p}")) + ".")}");
        for (int k = 0; k < _players.Length; k++)
        {
            CountScheme(k);
            if (_scheme[k] == null) continue;
            float all = Math.Max(1, _schemeTicks[k].Values.Sum());
            s.AppendLine($"Controls of {Who(k)}: {(_schemeTicks[k].Count(x => x.Value > 0) < 2 ? _scheme[k] : string.Join(", ", _schemeTicks[k].Where(x => x.Value > 0).OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value / all * 100:0}%")))}.");
        }
        if (_pings > 0) s.AppendLine($"Ping {_pingSum / _pings:0} ms on average, {_pingWorst:0} at worst. Waits: {(_stalls.Sum() == 0 ? "none" : string.Join(", ", Enumerable.Range(0, _players.Length).Where(k => _stalls[k] > 0).Select(k => $"{_stalls[k]} for {Who(k)}, {_stallSeconds[k]:0.0} s")))}.");
        s.AppendLine();
        s.AppendLine("## Economy and army");
        s.AppendLine("time | income/min | bank C+Si | cap used/max | army value | units | workers (idle) | depots | factory tiers");
        s.AppendLine("---|---|---|---|---|---|---|---|---");
        int stride = Math.Max(1, (int)Math.Ceiling((_rows.Count - 1) / (float)MaxRows));
        var rows = _rows.Where((_, i) => i % stride == 0 || i == _rows.Count - 1).ToList();
        for (int i = 1; i < rows.Count; i++)
        {
            var row = rows[i].sides; string All(Func<Side, string> what) => string.Join(", ", row.Select(what));
            float min = Math.Max(1, rows[i].tick - rows[i - 1].tick) / 1800f;
            string Rate(int k) => $"{(rows[i].sides[k].Gathered - rows[i - 1].sides[k].Gathered) / min:0}";
            string Tiers(Side x) => x.Factories == "" ? "none" : x.Factories;
            s.AppendLine($"{Clock(rows[i].tick)} | {string.Join(", ", row.Select((_, k) => Rate(k)))} | {All(x => $"{x.Carbon}+{x.Silicon}")} | {All(x => $"{x.Cap}/{x.CapMax}")} | {All(x => $"{x.Army}")} | {All(x => $"{x.Units}")} | {All(x => $"{x.Workers} ({x.IdleWorkers})")} | {All(x => $"{x.Depots}")} | {All(Tiers)}");
        }
        s.AppendLine();
        s.AppendLine("## Events");
        var events = _events.Count > 40 ? [.. _events.Take(20), $"({_events.Count - 40} more)", .. _events.TakeLast(20)] : _events;
        s.AppendLine(events.Count == 0 ? "none" : string.Join("; ", events) + ".");
        s.AppendLine();
        s.AppendLine($"## Fights: value lost by each side (largest {MaxFights} of {_fights.Count})");
        foreach (var f in _fights.OrderByDescending(f => f.Lost.Sum()).Take(MaxFights).OrderBy(f => f.Start))
            s.AppendLine($"- {Clock(f.Start)} to {Clock(f.End)} at ({f.At.X:0},{f.At.Y:0}): {string.Join(", ", f.Lost.Select((v, k) => $"{v} ({f.Units[k]})"))}.{f.Note}");
        foreach (var t in _w.Teams)
        {
            s.AppendLine();
            s.AppendLine($"## {Who(t.Index)}: designs by damage");
            s.AppendLine("design | cost | built | lost | kills | damage per cost | healed | parts");
            s.AppendLine("---|---|---|---|---|---|---|---");
            foreach (var (id, y) in t.Tallies.Where(k => k.Value.Built > 0 || k.Value.Damage > 0 || k.Value.Healed > 0).OrderByDescending(k => k.Value.Damage).Take(8))
            {
                var d = id == -1 ? t.HeroDesign : t.Designs.GetValueOrDefault(id);
                string parts = d == null ? "(dismantled)" : string.Join(" ", d.Placements.GroupBy(p => p.Def.Id).Select(g => (g.Count() > 1 ? g.Count() + "x" : "") + g.Key[(g.Key.IndexOf('_') + 1)..]));
                float spent = Math.Max(1, y.Cost) * Math.Max(1, y.Built);
                s.AppendLine($"{(y.Name == "" ? id == -1 ? "Hero" : "other" : y.Name)} | {y.Cost} | {y.Built} | {y.Lost} | {y.Kills} (worth {y.KillValue}) | {(y.Cost == 0 ? $"{y.Damage:0} total" : $"{y.Damage / spent:0.0}")} | {y.Healed:0} | {parts}");
            }
            int minutes = Math.Max(1, _w.Tick / 1800);
            s.AppendLine($"Bought for {_spent[t.Index]}: {(_bought[t.Index].Count == 0 ? "nothing" : string.Join(", ", _bought[t.Index].Select(b => (b.Value > 1 ? b.Value + "x " : "") + b.Key)))}. Sold {_sold[t.Index]}. Looted {t.ModulesFound} from {t.ChestsOpened} chests. Hero died {t.HeroDeaths} times. Orders per minute {_commands[t.Index] / minutes}. Idle worker time {_idleWorkerSeconds[t.Index]:0} worker-seconds.");
        }
        var designer = Enumerable.Range(0, _players.Length).Where(k => _designerOpens[k] > 0).Select(k => $"{Who(k)} opened the designer {_designerOpens[k]} times for {_designerSeconds[k]:0} s in all.").ToList();
        if (_pauses.Sum() > 0) designer.Add($"Paused {string.Join(", ", Enumerable.Range(0, _players.Length).Where(k => _pauses[k] > 0).Select(k => $"{_pauses[k]} times by {Who(k)}"))}, {_pausedSeconds:0} s in all.");
        if (designer.Count > 0) { s.AppendLine(); s.AppendLine(string.Join(" ", designer) + " (real time)"); }
        return s.ToString();
    }

    // ---------------------------------------------------------------- replay

    public sealed record Recording(ulong Seed, string Rules, string[] Players, List<(int tick, Command command)> Commands, List<(int tick, string hash)> Marks)
    {
        public MatchInfo? Info { get; init; }
        public List<(int tick, MatchNote note)> Notes { get; init; } = [];
        /// <summary>Settings for a world that repeats this match.</summary>
        public required WorldOptions Options { get; init; }
    }

    /// <summary>How a player takes part, with the base they drew. No default differs from zero, because the log leaves zeros out.</summary>
    sealed class Seat { public int Side { get; init; } public float Damage { get; init; } public bool Human { get; init; } public int Start { get; init; } }

    sealed class Row { public ulong? Seed { get; init; } public string? Rules { get; init; } public string[]? Players { get; init; } public float[]? Boost { get; init; } public string? Map { get; init; } public Seat[]? Seats { get; init; } public int T { get; init; } public Command? C { get; init; } public MatchNote? N { get; init; } public MatchInfo? Info { get; init; } public string? Hash { get; init; } }

    /// <summary>Reads a .jsonl file. A line cut short by a crash ends the recording there.</summary>
    public static Recording Read(string path)
    {
        ulong seed = 0; string rules = "unknown"; string[] players = ["side 0", "side 1"];
        var commands = new List<(int, Command)>(); var marks = new List<(int, string)>(); var notes = new List<(int, MatchNote)>(); MatchInfo? info = null;
        bool head = false; PlayerSetup[] seats = [new(0), new(1)]; string map = Map.Small;
        foreach (var line in File.ReadLines(path))
        {
            Row? r;
            try { r = JsonSerializer.Deserialize<Row>(line, Json); } catch (JsonException) { break; }
            if (r == null) continue;
            if (r.Players != null) { seed = r.Seed ?? 0; rules = r.Rules ?? rules; players = r.Players; map = r.Map ?? map;
                seats = r.Seats is { Length: > 0 } on ? [.. on.Select(x => new PlayerSetup(x.Side, x.Damage, x.Human, x.Start))] : r.Boost is [var a, var b] ? [new(0, a), new(1, b)] : seats; // Boost: up to 0.1.4
                info = r.Info; head = true; }
            else if (r.C != null) commands.Add((r.T, r.C));
            else if (r.N != null) notes.Add((r.T, r.N));
            else if (r.Hash != null) marks.Add((r.T, r.Hash));
        }
        if (!head) throw new InvalidDataException("Not a GunGrid match log");
        return new(seed, rules, players, commands, marks) { Options = new() { Seed = seed, Map = map, Players = seats }, Info = info, Notes = notes };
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
