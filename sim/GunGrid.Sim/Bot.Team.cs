using System.Numerics;

namespace GunGrid.Sim;

/// <summary>
/// The AIs of a match: for every player who is not human, and for those who have left or given up while their side fights on.
/// In a multiplayer match only the host has them.
/// </summary>
public sealed class Crew(World w, Action<Command>? submit = null)
{
    readonly Bot?[] _bots = new Bot?[w.Teams.Length];
    /// <summary>Call after every World.Step or before it, but always at the same point.</summary>
    public void Step()
    {
        foreach (var t in w.Teams)
            if (!t.Out && (!t.Human || t.GaveUp)) (_bots[t.Index] ??= new Bot(w, t.Index, w.Options.Seed) { Divert = submit }).Step();
    }
}

/// <summary>
/// What the AI does with more than one opponent or with team mates: choosing whom to attack, sharing out the map, helping
/// and joining team mates, and acting on their quick messages. None of it is used in a duel on a map with two bases.
/// </summary>
public sealed partial class Bot
{
    readonly bool _many;
    /// <summary>What it learned from attacks on one opponent.</summary>
    sealed class Lesson { public int Fails, FailCap; public bool BaseFailed, Blind; public List<Vector2> Route = []; }
    Lesson[] _lessons = [];
    float[] _taste = [], _force = []; // a lasting preference for some opponents over others; value of the army last seen
    int[] _grudge = [], _heard = [];  // when each opponent last hit it; the last message heard from each mate
    readonly Dictionary<int, int> _owner = []; // of known buildings
    int _nextLook, _living, _holdUntil = -1, _aidUntil = -1;
    Vector2 _aid;
    (Vector2 at, int until, bool human)? _call;
    Vector2? _spot; // a place a team mate wants attacked, away from any main base
    /// <summary>For tests: attacks joined and times it went to help.</summary>
    public int Joined { get; private set; }
    public int Helped { get; private set; }
    public int Target => _target;

    const int Second = World.TicksPerSecond;
    IEnumerable<Team> Mates => _w.Teams.Where(t => t.Index != _t.Index && !t.Out && t.Side == _t.Side);
    bool HasBase(Team t) => _w.Find(t.BaseId) != null;

    void Join()
    {
        int n = _w.Teams.Length;
        _lessons = [.. _w.Teams.Select(_ => new Lesson())];
        _taste = [.. _w.Teams.Select(_ => _rng.Range(0, 0.35f))];
        (_force, _grudge, _heard) = (new float[n], new int[n], new int[n]);
        Array.Fill(_grudge, -100000);
        ShareOut();
        Reconsider();
    }

    /// <summary>Expansion sites it may claim: nearer to it than to any other player. Corners without a player count too.</summary>
    void ShareOut()
    {
        _living = _w.Teams.Count(HasBase);
        _outposts.Clear(); _enemyOutposts.Clear();
        var taken = _w.Teams.Where(t => t == _t || HasBase(t)).ToList();
        var nodes = _w.Map.Spots.Where(s => s.Kind is "carbon" or "silicon" && taken.All(t => Vector2.Distance(_bases[t.Start], s.Pos) > 12)).Select(s => s.Pos).ToList();
        while (nodes.Count > 0)
        {
            var near = nodes.Where(p => Vector2.Distance(p, nodes[0]) < 10).ToList();
            var mid = near.Aggregate(Vector2.Zero, (a, p) => a + p) / near.Count;
            nodes.RemoveAll(near.Contains);
            var owner = taken.OrderBy(t => MathF.Round(Vector2.Distance(_bases[t.Start], mid))).ThenBy(t => t.Index).First();
            float d = Vector2.Distance(mid, _home);
            if (owner == _t || (owner.Side != _t.Side && MathF.Abs(d - Vector2.Distance(_bases[owner.Start], mid)) < 1)) { if (d < 75) _outposts.Add(mid); }
            else if (owner.Side != _t.Side) _enemyOutposts.Add(mid);
        }
        _outposts.Sort((a, b) => Vector2.Distance(a, _home).CompareTo(Vector2.Distance(b, _home)));
    }

    /// <summary>Loot goes to whoever of a side lives nearest.</summary>
    bool Mine(Vector2 at) => !Mates.Any(m => HasBase(m) && Vector2.Distance(_bases[m.Start], at) + (m.Index < _t.Index ? 0 : 0.5f) < Vector2.Distance(_home, at));
    float Rival(Vector2 at) => _w.Opponents(_t.Index).Where(HasBase).Select(t => Vector2.Distance(_bases[t.Start], at)).DefaultIfEmpty(1000).Min();

    /// <summary>Once a second: whether its target, its home or the share of the map has changed.</summary>
    void Look()
    {
        if (_w.Teams.Count(HasBase) != _living)
        {
            if (!HasBase(_t) && Mates.Where(HasBase).OrderBy(m => Vector2.Distance(_bases[m.Start], _home)).FirstOrDefault() is { } host) _home = _bases[host.Start]; // its army now guards the mate
            ShareOut();
            if (_target < 0 || !HasBase(_w.Teams[_target])) { if (_attacking && _spot == null) EndAttack(false); else Reconsider(); }
            _muster = _home + (_enemy - _home) * 0.13f;
        }
        if (!_attacking && _w.Tick >= _nextLook) { _nextLook = _w.Tick + 60 * Second; Reconsider(); }
        Listen();
    }

    /// <summary>Strength of what it sees of each opponent, and who has hit it.</summary>
    void Observe()
    {
        var now = new float[_force.Length];
        foreach (var e in Enemies) if (e.Kind is Kind.Unit or Kind.Hero or Kind.Turret) now[e.Team] += World.ValueOf(e);
        for (int i = 0; i < now.Length; i++) _force[i] = Math.Max(now[i], _force[i] * 0.995f);
        foreach (var e in _w.Entities) if (e.Team == _t.Index && e.HitByTeam is >= 0 and < World.Neutral && _w.Tick - e.LastHitTick < 2 * Second) _grudge[e.HitByTeam] = _w.Tick;
        foreach (int id in _owner.Keys.Where(id => !_known.ContainsKey(id)).ToList()) _owner.Remove(id);
    }

    /// <summary>
    /// Picks whom to attack. Near and weak opponents attract it, and those who hit it lately or whom a mate attacks. Failed
    /// attacks put it off. Whether an opponent is human makes no difference.
    /// </summary>
    void Reconsider()
    {
        float own = 300 + _w.Entities.Where(e => e.Team == _t.Index && e.Kind == Kind.Unit).Sum(World.ValueOf);
        float Dislike(Team t) => Vector2.Distance(_bases[t.Start], _home) / _w.Map.Size + _taste[t.Index]
            + Math.Min(1.5f, _force[t.Index] / own) * 0.4f + Math.Min(3, t.Index == _target ? _fails : _lessons[t.Index].Fails) * 0.2f
            - (_w.Tick - _grudge[t.Index] < 90 * Second ? 0.3f : 0) - (t.Index == _target ? 0.15f : 0)
            - (Mates.Any(m => m.Said.what == Signal.Attack && _w.Tick - m.Said.tick < 120 * Second && Vector2.Distance(m.Said.at, _bases[t.Start]) < 20) ? 0.6f : 0);
        if (_w.Opponents(_t.Index).Where(HasBase).OrderBy(Dislike).ThenBy(t => t.Index).FirstOrDefault() is { } next) TurnTo(next);
    }

    void TurnTo(Team next)
    {
        if (next.Index == _target) return;
        if (_target >= 0) _lessons[_target] = new() { Fails = _fails, FailCap = _failCap, BaseFailed = _baseFailed, Blind = _blind, Route = _failRoute };
        var l = _lessons[next.Index];
        (_target, _fails, _failCap, _baseFailed, _blind, _failRoute) = (next.Index, l.Fails, l.FailCap, l.BaseFailed, l.Blind, l.Route);
        _enemy = _bases[next.Start];
        _muster = _home + (_enemy - _home) * 0.13f;
    }

    /// <summary>
    /// Finds designs of its own whose number it guessed wrong. That happens when its orders take a while and somebody else saves
    /// a design in between.
    /// </summary>
    void Adopt()
    {
        foreach (var (id, d) in _t.Designs)
        {
            if (id == _main || id == _second || id == _turret || id == _mender) continue;
            if (d.Body == BodyType.Structure) { if (!_t.Designs.ContainsKey(_turret)) _turret = id; }
            else if (d.Stats.Mounts.Length == 0) { if (d.Stats.Support && !_t.Designs.ContainsKey(_mender)) _mender = id; }
            else if (!_t.Designs.ContainsKey(_main)) _main = id;
            else if (!_t.Designs.ContainsKey(_second)) _second = id;
        }
    }

    // ---------------------------------------------------------------- team mates

    void Listen()
    {
        foreach (var m in Mates)
        {
            if (m.Said.tick <= _heard[m.Index]) continue;
            _heard[m.Index] = m.Said.tick;
            switch (m.Said.what)
            {
                case Signal.Attack: _call = (m.Said.at, _w.Tick + (m.Human ? 60 : 30) * Second, m.Human); _holdUntil = -1; break;
                case Signal.Help:
                    _aid = m.Said.at; _aidUntil = _w.Tick + 45 * Second; Helped++;
                    // An attack that is still nearer to the mate than to its goal turns round.
                    if (_attacking && Vector2.Distance(_strikeAt, _aid) < Vector2.Distance(_strikeAt, _spot ?? _raid ?? _enemy)) EndAttack(false);
                    break;
                case Signal.FallBack:
                    _call = null; _aidUntil = -1; _holdUntil = _w.Tick + 45 * Second;
                    if (_attacking)
                    {
                        int[] back = [.. Own(Kind.Unit).Where(e => _strike.Contains(e.Id)).Select(e => e.Id)];
                        EndAttack(false);
                        if (back.Length > 0) Do(new() { Type = CommandType.Move, Units = back, X = _muster.X, Y = _muster.Y });
                    }
                    break;
            }
        }
    }

    /// <summary>Whether a mate has asked everybody to hold back. The army then stays at home.</summary>
    bool Waits(List<Entity> army)
    {
        if (_w.Tick >= _holdUntil) return false;
        Send(army, _muster);
        return true;
    }

    /// <summary>
    /// Sends help when buildings of a mate are being shot at, or when a mate asks for it, if it can be there in time. A quarter
    /// of the units stay at home. Its own base comes first; the caller sees to that.
    /// </summary>
    bool HelpMate(List<Entity> army)
    {
        if (army.Sum(e => e.Cap) < 8) return false;
        foreach (var m in Mates)
            foreach (var b in _w.Entities.Where(e => e.Team == m.Index && e.IsBuilding && _w.Tick - e.LastHitTick < 4 * Second))
            {
                if (Enemies.Where(e => e.Kind != Kind.Worker && Vector2.Distance(e.Pos, b.Pos) < 14).MinBy(e => Vector2.Distance(e.Pos, b.Pos)) is not { } foe) continue;
                if (_w.Tick >= _aidUntil)
                {
                    float speed = Math.Max(0.5f, army.Average(e => e.Speed));
                    if (_w.Paths.Distance(_muster, b.Pos, BodyType.Walking) / speed > 60) continue;
                    Helped++;
                }
                _aid = foe.Pos; _aidUntil = _w.Tick + 15 * Second;
                goto go;
            }
        if (_w.Tick >= _aidUntil) return false;
        go:
        int stay = army.Sum(e => e.Cap) / 4, kept = 0;
        var home = new List<Entity>(); var off = new List<Entity>();
        foreach (var e in army.OrderBy(e => e.Id)) if (kept < stay) { kept += e.Cap; home.Add(e); } else off.Add(e);
        Send(home, _muster); Send(off, _aid);
        return true;
    }

    /// <summary>Joins an attack that a mate called for, or that a human mate is plainly making.</summary>
    bool JoinMate(List<Entity> army, int cap)
    {
        if (_call is { } old && _w.Tick > old.until) _call = null;
        bool ready = cap >= Math.Max(12, _need / 2) && _w.Tick - _lastWaveTick > 45 * Second;
        var goal = _call is { } c && (c.human ? cap >= 10 : ready && _w.Seconds >= _firstAttack * 0.8f) ? c.at : ready ? MateAttacks() : null;
        if (goal is not { } at) return false;
        _call = null;
        var foe = _w.Opponents(_t.Index).Where(HasBase).MinBy(t => Vector2.Distance(_bases[t.Start], at));
        if (foe != null && Vector2.Distance(_bases[foe.Start], at) < 20) { TurnTo(foe); _spot = null; } else _spot = at;
        Joined++;
        Launch(army, cap, _spot ?? _enemy, null);
        return true;
    }

    /// <summary>The enemy building that most of a human mate's army is on its way to or fighting at.</summary>
    Vector2? MateAttacks()
    {
        foreach (var m in Mates.Where(m => m.Human))
        {
            var units = _w.Entities.Where(e => e.Team == m.Index && e.Kind == Kind.Unit).ToList();
            int all = units.Sum(e => e.Cap);
            if (all < 15) continue;
            var goals = _w.Opponents(_t.Index).Where(HasBase).Select(t => _bases[t.Start]).Concat(_known.Values).ToList();
            var hit = goals.Select(g => (g, cap: units.Where(e => Vector2.Distance(e.Order.Type is OrderType.Move or OrderType.AttackMove or OrderType.Sneak ? e.Order.Pos : e.Pos, g) < 16).Sum(e => e.Cap))).OrderByDescending(x => x.cap).FirstOrDefault();
            if (hit.cap >= all * 0.6f) return hit.g;
        }
        return null;
    }

    /// <summary>Tells mates about an attack on a main base, so that they can join.</summary>
    void Announce()
    {
        if (_many && Mates.Any()) Do(new() { Type = CommandType.Signal, Arg = (int)Signal.Attack, X = _enemy.X, Y = _enemy.Y });
    }
}
