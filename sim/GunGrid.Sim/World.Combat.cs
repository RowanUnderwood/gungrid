using System.Numerics;

namespace GunGrid.Sim;

public sealed partial class World
{
    /// <summary>A unit turns to a different side only if it gains at least this much damage.</summary>
    public const float FacingThreshold = 1.25f;
    const float FacingHorizon = 3f; // seconds of fire a turn is weighed against

    static float Wrap(float a) { while (a > MathF.PI) a -= MathF.Tau; while (a < -MathF.PI) a += MathF.Tau; return a; }
    static float AngleTo(Vector2 a, Vector2 b) => SimMath.Atan2(b.Y - a.Y, b.X - a.X);
    static float Turn(float from, float to, float max) => Wrap(from + Math.Clamp(Wrap(to - from), -max, max));
    /// <summary>Cold and bubbles do not add up: the stronger one counts.</summary>
    float SlowFactor(Entity e) => Math.Min(Seconds < e.SlowUntil ? 1 - e.Slow : 1, e.Bubbled ? BubbleSlow : 1);

    /// <summary>Damage factor for shots at ground units standing higher than the shooter.</summary>
    public const float UphillDamage = 0.85f;
    /// <summary>Damage factor for a volley out of the cloak. The rest since the last shot keeps slow guns from earning it every time.</summary>
    public const float AmbushDamage = 1.5f;
    public const int AmbushTicks = 5 * TicksPerSecond;
    public const float LockSeconds = 1.5f, LockDamage = 1.5f, LockRange = 1.4f;

    /// <summary>Siege Anchor. Extra range does not add sight: targets beyond it must be seen by something else on the team.</summary>
    void StepLock(Entity e)
    {
        bool was = e.Locked;
        e.LockProgress = Math.Clamp(e.LockProgress + (e.LockWanted ? Dt : -Dt) / LockSeconds, 0, 1);
        if (e.Locked != was) e.Mounts = e.Locked ? e.LockedMounts : e.FreeMounts;
    }

    bool Hostile(int team, Entity e) => e.Alive && e.Targetable && !Allied(e.Team, team);

    void StepStatus(Entity e)
    {
        if (e.DotLeft > 0)
        {
            float d = Math.Min(e.DotLeft, e.DotRate * Dt);
            e.DotLeft -= d;
            e.Hp -= d;
            if (!e.Alive) { Events.Add(new(EventType.Death, e.Pos, default, e.Id, e.Team)); return; }
        }
        if (e.MaxShield > 0 && Tick - e.LastHitTick > 4 * TicksPerSecond) e.Shield = Math.Min(e.MaxShield, e.Shield + e.MaxShield * 0.15f * Dt);
        if (e.Kind == Kind.Hero && Tick - e.LastHitTick > 6 * TicksPerSecond) e.Hp = Math.Min(e.MaxHp, e.Hp + e.MaxHp * 0.02f * Dt);
        if (e.Team == Neutral && e.Kind == Kind.Unit && Tick - e.LastHitTick > 10 * TicksPerSecond) e.Hp = Math.Min(e.MaxHp, e.Hp + e.MaxHp * 0.05f * Dt);

        if (e.ReplicateSeconds > 0 && e.Done && e.Team < Neutral && e.Design != null)
        {
            e.ReplicateTimer -= Dt;
            if (e.ReplicateTimer <= 0)
            {
                e.ReplicateTimer = 1; // try again soon if it cannot be afforded
                var t = Teams[e.Team]; var s = e.Design.Stats;
                if (t.CapUsed + s.Cap <= t.CapMax && t.Carbon >= s.Carbon && t.Silicon >= s.Silicon && (e.Kind != Kind.Turret || TurretSpot(e) != null))
                {
                    t.Carbon -= s.Carbon; t.Silicon -= s.Silicon; t.CapUsed += s.Cap;
                    e.ReplicateTimer = e.ReplicateSeconds;
                    var c = e.Kind == Kind.Turret ? AddTurret(e.Team, e.Design, TurretSpot(e)!.Value, 0, copy: true) : SpawnUnit(e.Team, e.Design, FreeSpot(e.Pos, e.Radius, e.Body), e.Facing, copy: true);
                    c.Groups = e.Groups;
                    t.UnitsBuilt++;
                    Events.Add(new(EventType.Produced, c.Pos, default, c.Id, c.Team, Parent: e.Id));
                }
            }
        }
    }

    /// <summary>A free building site next to a replicating turret, or null.</summary>
    Vector2? TurretSpot(Entity e)
    {
        foreach (var (dx, dy) in new[] { (3, 0), (0, 3), (-3, 0), (0, -3), (3, 3), (-3, 3), (3, -3), (-3, -3) })
        {
            var p = e.Pos + new Vector2(dx, dy);
            if (Map.CanPlace((int)MathF.Round(p.X) - 1, (int)MathF.Round(p.Y) - 1, 2) && !Near(p, 1.2f).Any(n => n.Kind is Kind.Resource or Kind.Chest or Kind.Item)) return p;
        }
        return null;
    }

    static float EdgeDistance(Entity a, Entity b)
    {
        if (b.Footprint == 0) return Math.Max(0, Vector2.Distance(a.Pos, b.Pos) - b.Radius);
        var d = Vector2.Max(Vector2.Abs(a.Pos - b.Pos) - new Vector2(b.Footprint / 2f), Vector2.Zero);
        return d.Length();
    }

    static bool CanHurt(Entity e, Entity target)
    {
        foreach (var m in e.Mounts) if (ModuleDb.Multiplier(m.Def.DamageType, target.Body) > 0) return true;
        return false;
    }

    void StepCombat(Entity e)
    {
        for (int i = 0; i < e.Cooldowns.Length; i++) e.Cooldowns[i] -= Dt * SlowFactor(e);
        if (e.Order.Type == OrderType.Sneak) { e.TargetId = 0; return; }

        if (e.TargetId == 0) e.RousedBy = 0;
        if ((Tick + e.Id) % 6 == 0) Scan(e);
        var target = Find(e.TargetId);
        if (target != null && (!Hostile(e.Team, target) || !CanSee(e.Team, target))) { target = null; e.TargetId = 0; }

        if (target != null)
        {
            bool free = e.Kind == Kind.Turret || e.Body != BodyType.Driving || Tick - e.LastMoveTick > 1;
            if (free) AimAt(e, target);
        }

        if (e.PatientId != 0) return; // it heals
        bool hidden = e.Cloaked(Tick) && Tick - e.LastShotTick > AmbushTicks; // decided once, so every gun of the first volley counts
        // Each weapon picks its own target, so a surrounded unit fires in every direction it can.
        for (int i = 0; i < e.Mounts.Length; i++)
        {
            if (e.Cooldowns[i] > 0) continue;
            var m = e.Mounts[i];
            Entity? shoot = null;
            if (target != null && InArc(e, m, target)) shoot = target;
            else foreach (int id in e.Nearby)
                {
                    var o = Find(id);
                    if (o != null && Hostile(e.Team, o) && CanSee(e.Team, o) && InArc(e, m, o)) { shoot = o; break; }
                }
            if (shoot == null) continue;
            Fire(e, m, shoot, hidden && !Detected(e, shoot.Team));
            e.Cooldowns[i] = m.Cooldown;
        }
    }

    void Scan(Entity e)
    {
        float reach = Math.Max(e.Sight, e.Mounts.Max(m => m.Range));
        e.Nearby.Clear();
        float bestScore = float.MaxValue;
        int best = 0;
        var list = new List<(float d, Entity o)>();
        foreach (var o in Near(e.Pos, reach))
        {
            if (!Hostile(e.Team, o) || !CanSee(e.Team, o) || !CanHurt(e, o)) continue;
            float d = EdgeDistance(e, o);
            list.Add((d, o));
            if (!Wants(e, o, d)) continue;
            // Prefer close threats, then things that cannot shoot back.
            float score = d + (o.Mounts.Length == 0 && !o.Support ? 6 : 0) + (o.Id == e.TargetId ? -1.5f : 0);
            if (score < bestScore) { bestScore = score; best = o.Id; }
        }
        foreach (var (_, o) in list.OrderBy(t => t.d).ThenBy(t => t.o.Id).Take(10)) e.Nearby.Add(o.Id);

        if (e.Order.Type == OrderType.Attack) { e.TargetId = e.Order.Target; return; }
        // An idle unit that was shot from out of sight, or called by its group, keeps at that enemy for a while.
        if (best == 0 && e.Order.Type == OrderType.Idle && Find(e.TargetId) is { } prev && Hostile(e.Team, prev) && CanSee(e.Team, prev)
            && (IsRogue(e) ? Vector2.Distance(e.Pos, prev.Pos) < 14 : e.RousedBy == prev.Id && Roused(e, prev))) return;
        if (e.Order.Type is OrderType.Idle or OrderType.AttackMove or OrderType.Hold || e.Kind == Kind.Turret) 
        {
            e.TargetId = best;
            if (best != 0 && e.Order.Type == OrderType.Idle && e.Kind != Kind.Turret) CallGroup(e, Find(best)!);
        }
        else e.TargetId = best != 0 && Find(best) is { } b && EdgeDistance(e, b) <= e.Mounts.Max(m => m.Range) ? best : 0;
    }

    // ---------------------------------------------------------------- idle units
    // They mind their post, so that a single enemy cannot lure them off one by one, and they fight together.

    /// <summary>How far beyond its longest gun an idle unit starts a fight, and how far from its post it goes for it.</summary>
    public const float NoticeMargin = 1.5f, PostDistance = 5;
    /// <summary>How near members of a control group must be to join in.</summary>
    public const float GroupHelp = 8;

    /// <summary>Rogues beside their chest follow rules of their own.</summary>
    static bool IsRogue(Entity e) => e.Team >= Neutral;
    static float LongestGun(Entity e) { float r = 0; foreach (var m in e.Mounts) r = Math.Max(r, m.Range); return r; }
    /// <summary>Whether a unit could fire at the enemy from no further than this from its post.</summary>
    static bool InReach(Entity e, Entity enemy, float fromPost) => Vector2.Distance(e.Home, enemy.Pos) - enemy.Radius <= LongestGun(e) + fromPost;

    /// <summary>Whether a unit goes for this enemy by itself. Its guns fire at anything in range regardless.</summary>
    bool Wants(Entity e, Entity enemy, float distance)
    {
        if (IsRogue(e) || e.Kind == Kind.Turret) return true;
        if (e.Order.Type == OrderType.Idle) return distance <= Math.Max(LongestGun(e), Math.Min(e.Sight, LongestGun(e) + NoticeMargin)) && InReach(e, enemy, PostDistance);
        // An attack-moving army shoots workers it comes across, but chasing them is for the player to order.
        if (e.Order.Type == OrderType.AttackMove && enemy.Kind == Kind.Worker) return distance <= LongestGun(e);
        return true;
    }

    /// <summary>Calls idle members of the same control group nearby.</summary>
    void CallGroup(Entity e, Entity enemy)
    {
        // The enemy must stay where the caller can fight it: a group that ran after it would be what a bait is for.
        float reach = LongestGun(e) + PostDistance;
        if (e.Groups == 0 || e.Team >= Neutral) return;
        foreach (var ally in Near(e.Pos, GroupHelp))
            if (ally != e && ally.Team == e.Team && (ally.Groups & e.Groups) != 0) Rouse(ally, enemy, e.Home, reach, LeashDistance);
    }

    static bool Roused(Entity e, Entity enemy) => Vector2.Distance(e.RousedAt, enemy.Pos) - enemy.Radius <= e.RousedReach;

    /// <summary>A unit was shot. Against guns that outrange it by far it goes further from its post than usual.</summary>
    void Answer(Entity e, Entity enemy)
    {
        float leash = LongestGun(enemy) > LongestGun(e) + PostDistance ? LeashDistance : PostDistance;
        Rouse(e, enemy, e.Home, LongestGun(e) + leash, leash);
    }

    void Rouse(Entity e, Entity enemy, Vector2 at, float reach, float leash)
    {
        if (e.Kind is not (Kind.Unit or Kind.Hero) || e.TargetId != 0 || e.Order.Type != OrderType.Idle || e.Mounts.Length == 0) return;
        if (!IsRogue(e) && (e.LockWanted || e.LockProgress > 0 || !CanHurt(e, enemy) || Vector2.Distance(at, enemy.Pos) - enemy.Radius > reach)) return;
        e.TargetId = e.RousedBy = enemy.Id;
        (e.RousedAt, e.RousedReach, e.RousedLeash) = (at, reach, leash);
    }

    bool InArc(Entity e, Mount m, Entity target)
    {
        float d = EdgeDistance(e, target);
        if (d > m.Range || Vector2.Distance(e.Pos, target.Pos) < m.MinRange) return false;
        if (ModuleDb.Multiplier(m.Def.DamageType, target.Body) <= 0) return false;
        if (m.Omni) return true;
        // Large or close targets fill more of the arc.
        float dist = Math.Max(0.2f, Vector2.Distance(e.Pos, target.Pos));
        float half = m.Arc * MathF.PI / 180 + SimMath.Atan(target.Radius * 0.6f / dist);
        return MathF.Abs(Wrap(AngleTo(e.Pos, target.Pos) - e.Facing - m.Dir * MathF.PI / 2)) <= half;
    }

    /// <summary>
    /// Picks which side to point at the target. Turn time is charged against each candidate, and the unit keeps
    /// its current side unless another is at least 25% better, so near-equal sides never cause spinning.
    /// </summary>
    public static int ChooseFacing(DesignStats stats, int current, float facing, float angleToTarget, float turnRate, BodyType target, float distance)
    {
        Span<float> value = stackalloc float[4];
        bool any = false;
        for (int pass = 0; pass < 2 && !any; pass++)
            for (int d = 0; d < 4; d++)
            {
                float dps = 0;
                foreach (var m in stats.Mounts)
                    if (m.Dir == d && (pass == 1 || (distance <= m.Range && distance >= m.MinRange))) dps += m.Dps * ModuleDb.Multiplier(m.Def.DamageType, target);
                float turn = MathF.Abs(Wrap(angleToTarget - d * MathF.PI / 2 - facing)) / Math.Max(0.1f, turnRate);
                value[d] = dps * (1 - Math.Min(turn / FacingHorizon, 0.9f));
                any |= dps > 0;
            }
        int best = 0;
        for (int d = 1; d < 4; d++) if (value[d] > value[best]) best = d;
        if (current >= 0 && value[current] > 0 && value[best] < value[current] * FacingThreshold) return current;
        return best;
    }

    void AimAt(Entity e, Entity target)
    {
        float angle = AngleTo(e.Pos, target.Pos);
        float rate = e.TurnRate * SlowFactor(e);
        if (e.Design != null) e.AimDir = ChooseFacing(e.Design.Stats, e.AimDir, e.Facing, angle, rate, target.Body, EdgeDistance(e, target));
        e.Facing = Turn(e.Facing, angle - Math.Max(0, e.AimDir) * MathF.PI / 2, rate * Dt);
    }

    /// <summary>
    /// How close to get: until every weapon on the firing side reaches. Weapons on other sides do not count. Where a minimum
    /// range makes that impossible, the distance with the most damage wins.
    /// </summary>
    float PreferredRange(Entity e, Entity target)
    {
        const float margin = 0.92f; // a little inside, so a small step back does not break off the fire
        (float dps, float range) Side(int dir)
        {
            float best = 0, range = 1.5f;
            foreach (var own in e.Mounts)
            {
                if (own.Dir != dir && !own.Omni) continue;
                float r = own.Range * margin, dps = 0;
                foreach (var m in e.Mounts) if ((m.Dir == dir || m.Omni) && m.Range >= r && m.MinRange <= r) dps += m.Dps * ModuleDb.Multiplier(m.Def.DamageType, target.Body);
                if (dps > best * 1.001f || (dps > best * 0.999f && r > range)) { best = dps; range = r; }
            }
            return (best, range);
        }
        var pick = Side(0);
        for (int d = 1; d < 4; d++) if (Side(d) is var s && s.dps > pick.dps) pick = s;
        // Stay with the side in use unless another is clearly better, by the same 25% as when turning.
        if (e.AimDir >= 0 && Side(e.AimDir) is var now && now.dps * 1.25f >= pick.dps) pick = now;
        return pick.range;
    }

    void Fire(Entity e, Mount m, Entity target, bool ambush)
    {
        float power = e.DamageMul * (ambush ? AmbushDamage : 1);
        float cos = SimMath.Cos(e.Facing), sin = SimMath.Sin(e.Facing);
        // Grid right is (-sin, cos) and grid front is (cos, sin) in world space.
        var muzzle = e.Pos + (new Vector2(-sin, cos) * m.OffX - new Vector2(cos, sin) * m.OffY) * Design.CellSize;
        float dist = Vector2.Distance(muzzle, target.Pos);
        var lead = target.Pos + target.Vel * Math.Min(1, dist / m.ProjSpeed) * 0.8f;
        float baseAngle = AngleTo(muzzle, lead);
        e.LastShotTick = Tick;
        for (int s = 0; s < m.Shots; s++)
        {
            float fan = m.Shots > 1 ? (s - (m.Shots - 1) / 2f) * 7f : 0;
            float a = baseAngle + (fan + _combat.Range(-m.Spread, m.Spread) * 0.5f) * MathF.PI / 180;
            var dir = new Vector2(SimMath.Cos(a), SimMath.Sin(a));
            bool crit = m.CritChance > 0 && _combat.NextFloat() < m.CritChance;
            var p = new Projectile
            {
                Pos = muzzle, Prev = muzzle, Vel = dir * m.ProjSpeed, Team = e.Team, Source = e.Id, DesignId = e.Kind == Kind.Hero ? -1 : e.Design?.Id ?? 0, Plan = e.Design?.Serial ?? 0, Type = m.Def.DamageType,
                Damage = m.Damage * power * (crit ? Design.CritMultiplier : 1), Crit = crit, Splash = m.Def.Splash, Homing = m.Homing, Slow = m.Def.Slow, Dot = m.Dot * power,
                Chain = m.Chain, Pierce = m.Pierce, IgnoreShield = m.IgnoreShield, Lob = m.Def.Lob,
                FromHeight = e.Body == BodyType.Flying ? 9 : Map.HeightAt(e.Pos),
                Life = (m.Range + 1.2f) / m.ProjSpeed,
                From = muzzle, AimDistance = Vector2.Distance(muzzle, lead), ToAir = target.Body == BodyType.Flying && target.Mobile,
            };
            if (p.Lob) { p.Goal = muzzle + dir * Vector2.Distance(muzzle, lead); p.Life = p.LobTotal = Math.Max(0.3f, Vector2.Distance(muzzle, p.Goal) / m.ProjSpeed); }
            Projectiles.Add(p);
        }
        Events.Add(new(EventType.Shot, muzzle, target.Pos, e.Id, e.Team, m.Def.DamageType));
    }

    void StepProjectiles()
    {
        int keep = 0;
        for (int i = 0; i < Projectiles.Count; i++)
        {
            var p = Projectiles[i];
            if (MoveProjectile(p)) Projectiles[keep++] = p;
        }
        Projectiles.RemoveRange(keep, Projectiles.Count - keep);
    }

    bool MoveProjectile(Projectile p)
    {
        p.Prev = p.Pos;
        // Flight and life slow down alike, so a shot keeps its range and a shell its landing point.
        p.Bubbled = InBubble(p);
        float dt = p.Bubbled ? Dt * BubbleSlow : Dt;
        p.Life -= dt;
        if (p.Lob)
        {
            if (p.Homing > 0 && p.Life > 0.05f && Closest(p, p.Goal, 3) is { } prey)
            {
                // A guided shell bends its landing point toward the nearest target.
                var off = prey.Pos - p.Goal; float step = p.Homing * 1.2f * dt;
                p.Goal += off.Length() <= step ? off : Vector2.Normalize(off) * step;
                p.Vel = (p.Goal - p.Pos) / p.Life;
            }
            p.Pos += p.Vel * dt;
            if (p.Life > 0) return true;
            p.Bubbled |= InBubble(p);
            var struck = p.Chain > 0 ? Closest(p, p.Goal, p.Splash) : null;
            Explode(p, p.Goal, null);
            if (struck != null) ChainFrom(p, struck);
            return false;
        }
        if (p.Homing > 0)
        {
            Entity? best = null; float bd = 36;
            foreach (var o in Near(p.Pos, 5))
            {
                if (!Hostile(p.Team, o) || AlreadyHit(p, o.Id)) continue;
                float d = Vector2.DistanceSquared(o.Pos, p.Pos);
                if (d < bd) { bd = d; best = o; }
            }
            if (best != null)
            {
                float speed = p.Vel.Length(), a = Turn(SimMath.Atan2(p.Vel.Y, p.Vel.X), AngleTo(p.Pos, best.Pos), p.Homing * dt);
                p.Vel = new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * speed;
            }
        }
        p.Pos += p.Vel * dt;
        p.Bubbled |= InBubble(p);

        // Swept test, so fast shots cannot pass through a target between ticks. Nearest hit first.
        while (true)
        {
            Entity? hit = null; float first = float.MaxValue;
            foreach (var o in Near((p.Pos + p.Prev) * 0.5f, Vector2.Distance(p.Pos, p.Prev) * 0.5f))
            {
                if (!Hostile(p.Team, o) || AlreadyHit(p, o.Id)) continue;
                var seg = p.Pos - p.Prev;
                float t = Math.Clamp(Vector2.Dot(o.Pos - p.Prev, seg) / Math.Max(1e-6f, seg.LengthSquared()), 0, 1);
                if (Vector2.Distance(p.Prev + seg * t, o.Pos) <= o.Radius && t < first) { first = t; hit = o; }
            }
            if (hit == null) return p.Life > 0;
            p.Hits[p.HitCount++ % p.Hits.Length] = hit.Id;
            var at = SimMath.Lerp(p.Prev, p.Pos, first);
            if (p.Splash > 0) Explode(p, at, hit);
            else Strike(p, hit, p.Damage, at);
            if (p.Chain > 0) ChainFrom(p, hit);
            if (p.Pierce-- <= 0) return false;
        }
    }

    Entity? Closest(Projectile p, Vector2 at, float r)
    {
        Entity? best = null; float bd = float.MaxValue;
        foreach (var o in Near(at, r))
        {
            if (!Hostile(p.Team, o) || ModuleDb.Multiplier(p.Type, o.Body) <= 0) continue;
            float d = Vector2.DistanceSquared(o.Pos, at);
            if (d < bd) { bd = d; best = o; }
        }
        return best;
    }

    static bool AlreadyHit(Projectile p, int id)
    {
        for (int i = 0; i < Math.Min(p.HitCount, p.Hits.Length); i++) if (p.Hits[i] == id) return true;
        return false;
    }

    void Explode(Projectile p, Vector2 at, Entity? direct)
    {
        Events.Add(new(EventType.Explosion, at, new(p.Splash, 0), direct?.Id ?? 0, p.Team, p.Type));
        foreach (var o in Near(at, p.Splash).ToList())
        {
            if (!Hostile(p.Team, o)) continue;
            float fall = o == direct ? 1 : 1 - 0.5f * Math.Clamp((Vector2.Distance(o.Pos, at) - o.Radius) / p.Splash, 0, 1);
            Strike(p, o, p.Damage * fall, o.Pos);
        }
    }

    void ChainFrom(Projectile p, Entity from)
    {
        var done = new List<int> { from.Id };
        var at = from.Pos; int last = from.Id;
        for (int n = 0; n < p.Chain; n++)
        {
            Entity? next = null; float bd = float.MaxValue;
            foreach (var o in Near(at, 3f))
            {
                if (!Hostile(p.Team, o) || done.Contains(o.Id)) continue;
                float d = Vector2.DistanceSquared(o.Pos, at);
                if (d < bd) { bd = d; next = o; }
            }
            if (next == null) return;
            Events.Add(new(EventType.Chain, at, next.Pos, last, p.Team, p.Type, Parent: next.Id));
            Strike(p, next, p.Damage * 0.5f, next.Pos);
            done.Add(next.Id);
            at = next.Pos; last = next.Id;
        }
    }

    void Strike(Projectile p, Entity o, float damage, Vector2 at)
    {
        if (!o.Alive) return;
        float mul = ModuleDb.Multiplier(p.Type, o.Body);
        if (mul <= 0) return;
        if (o.Body != BodyType.Flying && Map.HeightAt(o.Pos) > p.FromHeight) mul *= UphillDamage;
        if (!o.Done) mul *= 1.25f;
        if (p.Bubbled) mul *= BubbleDamage;
        if (p.Team < Neutral) mul *= Options.Players[p.Team].Damage;
        float d = damage * mul;
        if (p.Team < Neutral) { Teams[p.Team].DamageDealt += d; if (!Options.Arena) TallyOf(p.Team, p.DesignId).Damage += d; if (PlanTally(p.Team, p.Plan) is { } k) k.Damage += d; }
        o.HitByTeam = p.Team; o.HitByDesign = p.DesignId; o.HitByPlan = p.Plan;
        if (o.Shield > 0 && !p.IgnoreShield) { float s = Math.Min(o.Shield, d); o.Shield -= s; d -= s; }
        o.Hp -= d;
        o.LastHitTick = Tick;
        if (p.Slow > 0) { o.Slow = p.Slow; o.SlowUntil = Seconds + 1.5f; }
        if (p.Dot > 0) { o.DotLeft = Math.Max(o.DotLeft, p.Dot * mul); o.DotRate = o.DotLeft / 3; }
        Events.Add(new(p.Crit ? EventType.Crit : EventType.Hit, at, default, o.Id, p.Team, p.Type));
        if (!o.Alive) { Events.Add(new(EventType.Death, o.Pos, default, o.Id, o.Team)); return; }
        if (o.Order.Type == OrderType.Sneak && o.Team < Neutral && Tick - Teams[o.Team].SneakWarnTick > 5 * TicksPerSecond)
        {
            Teams[o.Team].SneakWarnTick = Tick;
            Say(o.Team, "Sneaking units under fire");
        }
        // Guards and idle units answer fire from beyond their sight.
        if (o.TargetId == 0 && o.Mounts.Length > 0 && o.Order.Type is OrderType.Idle && Find(p.Source) is { } src && Hostile(o.Team, src) && CanHurt(o, src))
        {
            foreach (var ally in Near(o.Pos, 5)) if (Allied(ally.Team, o.Team)) Answer(ally, src);
            CallGroup(o, src);
        }
        if (o.Kind == Kind.Worker && Find(p.Source) is { } from) Scare(o, from.Pos);
    }
}
