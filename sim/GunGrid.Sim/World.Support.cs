using System.Numerics;

namespace GunGrid.Sim;

/// <summary>Abilities that work by themselves on a limited charge: Medic and Time Bubble.</summary>
public sealed partial class World
{
    /// <summary>Medic: reach, and the share of health at which it starts and stops.</summary>
    public const float HealRange = 4, HealBelow = 0.7f, HealUpTo = 0.95f;
    /// <summary>Bubble: speed of enemies and their shots inside, and damage of shots that hit there.</summary>
    public const float BubbleSlow = 0.5f, BubbleDamage = 0.6f;
    /// <summary>Share of the charge an empty ability waits for, so that it does not flicker on and off.</summary>
    public const float RestartCharge = 0.25f;
    const float HealSlack = 0.5f; // a patient may move this much further away before the beam breaks
    const int BubbleLinger = TicksPerSecond;

    readonly List<Entity> _bubbles = [];

    static void FillCharge(Entity e) { e.HealCharge = e.HealMax; e.BubbleCharge = e.BubbleMax; }

    void StepSupport()
    {
        _bubbles.Clear();
        foreach (var e in Entities)
        {
            e.Bubbled = false;
            if (!e.Support || !e.Alive || !e.Done) continue;
            if (e.HealMax > 0) StepMedic(e);
            if (e.BubbleMax > 0) StepBubble(e);
            if (e.PatientId != 0 || e.BubbleOn) e.LastShotTick = Tick; // shows a cloaked unit, as firing does
            if (e.BubbleOn) _bubbles.Add(e);
        }
        foreach (var b in _bubbles)
            foreach (var o in Near(b.Pos, b.BubbleRadius)) if (Hostile(b.Team, o)) o.Bubbled = true;
    }

    void StepMedic(Entity e)
    {
        var s = e.Design!.Stats;
        if (e.HealWait && e.HealCharge >= e.HealMax * RestartCharge) e.HealWait = false;
        var patient = Find(e.PatientId);
        if (e.HealWait || e.Order.Type == OrderType.Sneak) patient = null;
        else
        {
            if (patient != null && !(CanHeal(e, patient, HealRange + HealSlack) && patient.Hp < patient.MaxHp * HealUpTo)) patient = null;
            if (patient == null && (Tick + e.Id) % 6 == 0 && (patient = Patient(e, HealRange)) != null) Events.Add(new(EventType.Heal, e.Pos, patient.Pos, e.Id, e.Team));
        }
        e.PatientId = patient?.Id ?? 0;
        if (patient == null) { e.HealCharge = Math.Min(e.HealMax, e.HealCharge + s.HealRecharge * Dt); return; }
        patient.HealedBy = e.Id; patient.HealedTick = Tick;
        float give = Math.Min(Math.Min(s.HealRate * Dt, e.HealCharge), patient.MaxHp - patient.Hp);
        patient.Hp += give; e.HealCharge -= give;
        if (e.Team < Neutral && !Options.Arena) { TallyOf(e.Team, e.Kind == Kind.Hero ? -1 : e.Design.Id).Healed += give; if (PlanTally(e.Team, e.Design.Serial) is { } k) k.Healed += give; }
        if (e.HealCharge <= 0) { e.HealCharge = 0; e.HealWait = true; e.PatientId = 0; }
    }

    bool CanHeal(Entity e, Entity o, float range) => o != e && o.Alive && o.Mobile && Allied(o.Team, e.Team) && EdgeDistance(e, o) <= range;

    /// <summary>The worst hurt ally in reach. One that somebody else heals already only counts if there is no other.</summary>
    Entity? Patient(Entity e, float range)
    {
        Entity? best = null; float worst = float.MaxValue;
        foreach (var o in Near(e.Pos, range))
        {
            if (o.Hp >= o.MaxHp * HealBelow || !CanHeal(e, o, range)) continue;
            float need = o.Hp / o.MaxHp + (o.HealedTick >= Tick - 1 && o.HealedBy != e.Id ? 1 : 0);
            if (need < worst) { worst = need; best = o; }
        }
        return best;
    }

    // ---------------------------------------------------------------- support units without guns

    const float TrailSight = 14, AidReach = 8;

    /// <summary>Where to go for the worst hurt ally this near to a place. Null if there is none, or it is in reach already.</summary>
    Vector2? Aid(Entity e, Vector2 around, float range, ref float stop)
    {
        if (e.HealMax <= 0 || e.HealWait || e.PatientId != 0 || Patient(e, HealRange) != null) return null;
        Entity? best = null; float worst = float.MaxValue;
        foreach (var o in Near(around, range))
        {
            if (o.Hp >= o.MaxHp * HealBelow || !CanHeal(e, o, float.MaxValue)) continue;
            float need = o.Hp / o.MaxHp + (o.HealedTick >= Tick - 1 ? 1 : 0);
            if (need < worst) { worst = need; best = o; }
        }
        if (best == null) return null;
        stop = HealRange * 0.75f;
        return best.Pos;
    }

    /// <summary>On an attack: behind the nearest armed unit that fights or is under way, and to hurt ones near by. Alone it goes on only as long as it sees no danger.</summary>
    Vector2? Trail(Entity e, ref float stop, ref bool trailing)
    {
        trailing = true;
        if (e.PatientId != 0) return null;
        if (Aid(e, e.Pos, AidReach, ref stop) is { } hurt) return hurt;
        if ((Tick + e.Id) % 6 == 0 || Find(e.LeaderId) == null)
        {
            e.LeaderId = 0; float near = float.MaxValue;
            foreach (var o in Near(e.Pos, TrailSight))
            {
                if (o.Team != e.Team || !o.Mobile || o.Mounts.Length == 0 || (o.TargetId == 0 && o.Order.Type is not (OrderType.AttackMove or OrderType.Attack))) continue;
                float d = Vector2.DistanceSquared(o.Pos, e.Pos);
                if (d < near) { near = d; e.LeaderId = o.Id; }
            }
        }
        if (Find(e.LeaderId) is { } leader) { stop = (e.BubbleMax > 0 ? 1 : 2) + leader.Radius; return leader.Pos; }
        if (Danger(e, e.Pos, e.Sight) != null) return null;
        trailing = false;
        return e.Order.Pos;
    }

    // ---------------------------------------------------------------- bubble

    void StepBubble(Entity e)
    {
        if (e.BubbleWait && e.BubbleCharge >= e.BubbleMax * RestartCharge) e.BubbleWait = false;
        if (e.BubbleWait || e.Order.Type == OrderType.Sneak) e.BubbleOn = false;
        else
        {
            if (Threatened(e)) { e.BubbleSeen = Tick; if (!e.BubbleOn) Events.Add(new(EventType.Bubble, e.Pos, default, e.Id, e.Team)); e.BubbleOn = true; }
            else if (Tick - e.BubbleSeen > BubbleLinger) e.BubbleOn = false;
        }
        if (!e.BubbleOn) { e.BubbleCharge = Math.Min(e.BubbleMax, e.BubbleCharge + e.Design!.Stats.BubbleRecharge * Dt); return; }
        e.BubbleCharge -= Dt;
        if (e.BubbleCharge <= 0) { e.BubbleCharge = 0; e.BubbleWait = true; e.BubbleOn = false; }
    }

    /// <summary>Whether an enemy shot or an armed enemy is where the bubble would be.</summary>
    bool Threatened(Entity e)
    {
        foreach (var o in Near(e.Pos, e.BubbleRadius)) if (o.Mounts.Length > 0 && o.Done && Hostile(e.Team, o) && CanSee(e.Team, o)) return true;
        float r = e.BubbleRadius * e.BubbleRadius;
        foreach (var p in Projectiles) if (Vector2.DistanceSquared(p.Pos, e.Pos) <= r && !Allied(p.Team, e.Team)) return true;
        return false;
    }

    bool InBubble(Projectile p)
    {
        foreach (var b in _bubbles) if (Vector2.DistanceSquared(p.Pos, b.Pos) <= b.BubbleRadius * b.BubbleRadius && !Allied(p.Team, b.Team)) return true;
        return false;
    }
}
