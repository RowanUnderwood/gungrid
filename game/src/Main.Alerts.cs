using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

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

    void ResetAlerts() { LastAlert = null; _alertTick = -10000; _alertSeen = -1; _alertRank = Danger.Sighted; Alarms.Clear(); _sighted.Clear(); }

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
