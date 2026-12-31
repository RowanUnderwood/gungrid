using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;
using Signal = GunGrid.Sim.Signal;

namespace GunGrid.Game;

/// <summary>Warnings about what happens outside the view. They only watch the match and never change it.</summary>
public sealed partial class Main
{
    enum Danger { Sighted, Units, Workers, Expansion, Base }

    const int AlertPause = 10 * World.TicksPerSecond, SightedPause = 20 * World.TicksPerSecond;
    const float SightedRange = 12, PlaceSize = 14;

    /// <summary>Where the last warning came from.</summary>
    public NVec? LastAlert;
    /// <summary>Warnings to blink on the minimap.</summary>
    public readonly List<(NVec at, ulong until, Color c)> Alarms = [];
    int _alertTick, _alertSeen; Danger _alertRank;
    readonly List<(NVec at, int tick)> _sighted = [];

    void ResetAlerts() { LastAlert = null; _alertTick = -10000; _alertSeen = -1; _alertRank = Danger.Sighted; Alarms.Clear(); _sighted.Clear(); _basesGone.Clear(); Array.Fill(_mateAlert, -10000); }

    bool OnScreen(Entity e) => new Rect2(0, 13, Ui.Size.X, Ui.Size.Y - 13 - Hud.BarH).HasPoint(View!.ScreenOf(e));
    bool Outlying(Entity e) => W.Find(My.BaseId) is { } home && NVec.Distance(home.Pos, e.Pos) > World.ExpansionDistance;

    /// <summary>Something of ours was hit.</summary>
    void Alert(Entity e)
    {
        var rank = e.IsBuilding ? Outlying(e) ? Danger.Expansion : Danger.Base : e.Kind == Kind.Worker ? Danger.Workers : Danger.Units;
        // One look per tick is enough in a large battle, unless this is worse.
        if (_alertSeen == W.Tick && rank <= _alertRank) return;
        _alertSeen = W.Tick;
        if (OnScreen(e)) return;
        if (W.Tick - _alertTick < AlertPause && rank <= _alertRank) { if (rank == _alertRank) LastAlert = e.Pos; return; }
        Warn(rank, rank + " under attack", e.Pos, Pal.LRed);
        Pad.Shake(0.3f, 0.2f, 0.25f);
    }

    readonly int[] _mateAlert = new int[World.MaxPlayers]; readonly HashSet<int> _basesGone = [];

    /// <summary>A building of a team mate was hit.</summary>
    void AlertMate(Entity e)
    {
        if (W.Tick - _mateAlert[e.Team] < SightedPause || OnScreen(e)) return;
        _mateAlert[e.Team] = W.Tick;
        // Our own trouble comes first; then only the line of text says it.
        if (W.Tick - _alertTick < AlertPause) Hud.Say($"{Names[e.Team]} is under attack", Pal.Yellow); else Warn(Danger.Sighted, $"{Names[e.Team]} is under attack", e.Pos, Pal.Yellow);
    }

    /// <summary>News about other players.</summary>
    void News(SimEvent e)
    {
        if (e.Type == EventType.PlayerOut)
        {
            Hud.Say(e.Team == Me ? "You are out. You can watch, or leave in the menu." : $"{Names[e.Team]} is out", Pal.Team(e.Team));
            if (e.Team == Me && W.Winner < 0) { View!.Reveal = true; Designer.Close(); ShopOpen = false; Cursor = Mode.None; Sfx.Play("lose"); }
        }
        else if (e.Type == EventType.PlayerLeft) { if (e.Team != Me) Hud.Say($"{Names[e.Team]} left{(e.Text == null ? "" : $" ({e.Text})")}. The AI plays on.", Pal.Team(e.Team)); }
        else if (W.Allied(e.Team, Me) && !Chat.MutedPlayer(e.Team))
        {
            Hud.Say($"{(e.Team == Me ? "You" : Names[e.Team])}: {Said((Signal)e.Id)}", Pal.Team(e.Team));
            if ((Signal)e.Id is Signal.Attack or Signal.Help or Signal.FallBack or Signal.EnemyHere) 
            {
                Alarms.Add((e.A, Time.GetTicksMsec() + 6000, Pal.Team(e.Team)));
                if (e.Team != Me) { LastAlert = e.A; Sfx.Play("sighted"); }
            }
        }
    }

    public static string Said(Signal s) => s switch { Signal.Attack => "ATTACK HERE", Signal.Help => "HELP ME", Signal.FallBack => "FALL BACK", Signal.OnMyWay => "ON MY WAY", Signal.EnemyHere => "ENEMY HERE", _ => s.ToString().ToUpperInvariant() };

    /// <summary>A lost main base is news to the whole side, because the match goes on without it.</summary>
    void WatchBases()
    {
        if (W.Winner >= 0) return;
        foreach (var t in W.Teams)
        {
            if (t.Out || W.Find(t.BaseId) != null || !W.Allied(t.Index, Me) || !_basesGone.Add(t.Index)) continue;
            Hud.Say(t.Index == Me ? "Your base is gone. Fight on: your side loses only with its last base." : $"{Names[t.Index]} has lost the main base", Pal.LRed);
            Sfx.Play("alarm");
        }
    }

    /// <summary>Armed enemies near our buildings or workers, before the first shot.</summary>
    void WatchForEnemies()
    {
        if (W.Tick % 15 != 0 || W.Options.Arena || Over) return;
        var own = W.Entities.Where(e => e.Team == Me && (e.IsBuilding || e.Kind == Kind.Worker)).ToList();
        foreach (var foe in W.Entities)
        {
            if (foe.Team >= World.Neutral || W.Allied(foe.Team, Me) || foe.Mounts.Length == 0 || !foe.Mobile || !W.CanSee(Me, foe)) continue;
            if (own.Where(o => NVec.Distance(o.Pos, foe.Pos) < SightedRange).MinBy(o => NVec.Distance(o.Pos, foe.Pos) + (o.IsBuilding ? 0 : 4)) is not { } near) continue;
            // While enemies stay around a place, or are in view there, it is not news.
            int known = _sighted.FindIndex(s => NVec.Distance(s.at, foe.Pos) < PlaceSize);
            bool news = known < 0 || W.Tick - _sighted[known].tick > SightedPause;
            if (known >= 0) _sighted.RemoveAt(known);
            _sighted.Add((foe.Pos, W.Tick));
            if (!news || OnScreen(foe) || W.Tick - _alertTick < AlertPause && _alertRank > Danger.Sighted) continue;
            Warn(Danger.Sighted, "Enemy sighted near your " + (!near.IsBuilding ? "workers" : Outlying(near) ? "expansion" : "base"), foe.Pos, Pal.Yellow);
        }
    }

    void Warn(Danger rank, string text, NVec at, Color c)
    {
        (_alertRank, _alertTick, LastAlert) = (rank, W.Tick, at);
        Hud.Say($"{text} ({(Pad.Active ? Pad.Name(Btn.Pad) + " right" : "Tab")}: go there)", c);
        Alarms.RemoveAll(a => a.until <= Time.GetTicksMsec());
        Alarms.Add((at, Time.GetTicksMsec() + 6000, c));
        Sfx.Play(rank == Danger.Sighted ? "sighted" : "alarm");
    }

    public void GoToAlert() { if (LastAlert is { } spot) View!.Focus = spot; else Hud.Say("Nothing reported so far"); }
}
