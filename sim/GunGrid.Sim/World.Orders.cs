using System.Numerics;

namespace GunGrid.Sim;

public sealed partial class World
{
    public const int CarbonLoad = 4, SiliconLoad = 3;
    public const int DepletedLoad = 1;
    public const int NodeSlots = 4;
    /// <summary>How far from a base or depot its workers look for nodes.</summary>
    public const float SiteRange = 10;
    /// <summary>Clear tiles kept between buildings and resource nodes.</summary>
    public const float NodeClearance = 2;
    public const int HeroCarry = 6;
    const float LeashDistance = 9;

    void SetOrder(Entity e, Order o, bool queue)
    {
        e.FleeUntil = 0; e.CalmUntil = Tick + CalmTicks; // an order wins over fear
        // Gathering never ends by itself, so a queued order replaces it.
        if (queue && e.Order.Type is not (OrderType.Idle or OrderType.Gather)) { e.Queue.Add(o); return; }
        e.Queue.Clear();
        Begin(e, o);
    }

    void Begin(Entity e, Order o)
    {
        e.Order = o;
        e.StuckTime = 0;
        e.Waypoint = e.Pos;
        if (o.Type is OrderType.Move or OrderType.Attack or OrderType.Sneak) e.TargetId = o.Target;
        if (o.Type is OrderType.Move or OrderType.AttackMove or OrderType.Sneak or OrderType.Pickup or OrderType.OpenChest) e.LockWanted = false;
        if (e.Kind == Kind.Worker && o.Type is OrderType.Move or OrderType.Build) e.SiteId = 0; // settle wherever this leads
    }

    void Finish(Entity e)
    {
        e.Home = e.Team == Neutral ? e.Home : e.Pos;
        if (e.Queue.Count > 0) { var o = e.Queue[0]; e.Queue.RemoveAt(0); Begin(e, o); }
        else Begin(e, new Order());
    }

    void StepOrders(Entity e)
    {
        if (e.Kind == Kind.Worker && Fear(e)) { Drive(e, e.FleeTo, 0.5f); return; }
        Vector2? goal = null;
        float stop = 0.25f;
        bool trailing = false; // near another unit, not at the place the order names
        var o = e.Order;
        var target = Find(e.TargetId);
        switch (o.Type)
        {
            case OrderType.Idle:
                if (e.Kind == Kind.Worker) { goal = AutoGather(e); stop = 0.6f; break; }
                if (e.Aide)
                {
                    goal = Aid(e, e.Home, PostDistance, ref stop) ?? (Vector2.Distance(e.Home, e.Pos) > 1.5f && e.PatientId == 0 ? e.Home : null);
                    break;
                }
                if (!IsRogue(e))
                {
                    bool roused = target != null && e.TargetId == e.RousedBy;
                    float leash = roused ? e.RousedLeash : PostDistance;
                    if (target != null && !(roused ? Roused(e, target) : InReach(e, target, leash))) { e.TargetId = 0; target = null; }
                    // At the end of the leash it stands and fires until the enemy leaves its reach.
                    if (target == null) { if (Vector2.Distance(e.Home, e.Pos) > 1.5f) goal = e.Home; }
                    else if (Chase(e, target, out stop) is { } to && (Vector2.Distance(e.Home, e.Pos) < leash || Vector2.Distance(e.Home, to) < Vector2.Distance(e.Home, e.Pos))) goal = to;
                    break;
                }
                if (target != null && Vector2.Distance(e.Home, e.Pos) < LeashDistance && Vector2.Distance(e.Home, target.Pos) < LeashDistance + 6) goal = Chase(e, target, out stop);
                else if (target == null && Vector2.Distance(e.Home, e.Pos) > 1.5f) goal = e.Home;
                else if (target != null) { e.TargetId = 0; goal = e.Home; }
                break;

            case OrderType.Hold: break;

            case OrderType.Move:
                goal = o.Pos;
                break;

            case OrderType.Sneak:
                if (!o.Arrived) goal = o.Pos;
                else if (e.Queue.Count > 0) Finish(e);
                break;

            case OrderType.AttackMove when e.Aide:
                goal = Trail(e, ref stop, ref trailing);
                break;

            case OrderType.AttackMove:
                goal = target == null ? o.Pos : target.Kind == Kind.Worker && !IsRogue(e) ? null : Chase(e, target, out stop);
                break;

            case OrderType.Attack:
                var t = Find(o.Target);
                if (t == null || !Hostile(e.Team, t) || !CanSee(e.Team, t)) { Finish(e); break; }
                e.TargetId = t.Id;
                goal = Chase(e, t, out stop);
                break;

            case OrderType.Gather: goal = StepGather(e, ref stop); break;
            case OrderType.Build: goal = StepBuild(e, ref stop); break;

            case OrderType.Pickup:
                var item = Find(o.Target);
                if (item?.Item == null || !HasRoom(e)) { Finish(e); break; }
                goal = item.Pos;
                if (Vector2.Distance(e.Pos, item.Pos) < e.Radius + 0.5f) { TakeItem(e, item); Finish(e); goal = null; }
                break;

            case OrderType.OpenChest:
                var chest = Find(o.Target);
                if (chest == null) { Finish(e); break; }
                goal = chest.Pos; stop = e.Radius + chest.Radius;
                if (Vector2.Distance(e.Pos, chest.Pos) < e.Radius + chest.Radius + 0.4f)
                {
                    if (!TryOpenChest(e, chest) && e.Kind == Kind.Hero) Say(e.Team, "Defeat the guards first");
                    Finish(e); goal = null;
                }
                break;
        }

        if (e.Kind == Kind.Hero) HeroPickups(e);
        if (e.Carried.Count > 0) TryDeposit(e);

        bool arrived = Drive(e, goal, stop);
        if (arrived && o == e.Order && o.Type == OrderType.Sneak) { if (e.Queue.Count > 0) Finish(e); else o.Arrived = true; }
        if (arrived && !trailing && o == e.Order && (o.Type == OrderType.Move || (o.Type == OrderType.AttackMove && target == null))) Finish(e);
    }

    Vector2? Chase(Entity e, Entity target, out float stop)
    {
        stop = 0.1f;
        if (e.Mounts.Length == 0 || !CanHurt(e, target)) { stop = target.Radius + e.Radius + 0.3f; return target.Pos; }
        float want = PreferredRange(e, target), d = EdgeDistance(e, target);
        // Once in range, allow some slack before moving again, but never so much that the shortest gun falls silent.
        bool wasStill = Tick - e.LastMoveTick > 2;
        return d <= want + (wasStill ? Math.Min(0.4f, want * 0.06f) : 0) ? null : target.Pos;
    }

    /// <summary>Moves toward the goal with momentum. Returns true on arrival, or when giving up in a crowd.</summary>
    bool Drive(Entity e, Vector2? goal, float stop)
    {
        if (e.LockProgress > 0) { e.Vel = Vector2.Zero; return false; }
        float slow = SlowFactor(e), top = e.Order.Pace > 0 ? Math.Min(e.Speed, e.Order.Pace) : e.Speed;
        var desired = Vector2.Zero;
        bool arrived = false;
        if (goal is { } g)
        {
            float left = Vector2.Distance(e.Pos, g);
            if (left <= stop) arrived = true;
            else
            {
                if ((Tick + e.Id) % 5 == 0 || Vector2.DistanceSquared(e.Waypoint, e.Pos) < 0.1f) e.Waypoint = Paths.Waypoint(e.Pos, g, e.Body);
                var to = e.Waypoint - e.Pos;
                if (to.LengthSquared() > 1e-4f)
                {
                    var dir = Vector2.Normalize(to);
                    float speed = top * slow * Map.SpeedFactor(e.Pos, e.Body);
                    if (Vector2.Distance(e.Waypoint, g) < 0.01f) speed = Math.Min(speed, Math.Max(0.6f, left * 4)); // ease in
                    float heading = SimMath.Atan2(dir.Y, dir.X);
                    bool fighting = e.TargetId != 0 && e.Body != BodyType.Driving;
                    if (!fighting) e.Facing = Turn(e.Facing, heading, e.TurnRate * slow * Dt);
                    if (e.Body == BodyType.Driving)
                    {
                        // Rovers only roll the way they point.
                        float align = SimMath.Cos(Wrap(heading - e.Facing));
                        desired = new Vector2(SimMath.Cos(e.Facing), SimMath.Sin(e.Facing)) * speed * Math.Max(0, align * align * MathF.Sign(align));
                    }
                    else desired = dir * speed;
                }
                e.LastMoveTick = Tick;
            }
        }
        float grip = e.Body switch { BodyType.Flying => 3f, BodyType.Driving => 7f, _ => 14f };
        e.Vel += (desired - e.Vel) * Math.Min(1, grip * Dt);
        if (goal == null && e.Vel.LengthSquared() < 0.0004f) e.Vel = Vector2.Zero;

        var push = Vector2.Zero;
        if (e.Kind != Kind.Worker)
            foreach (var o in Near(e.Pos, e.Radius))
            {
                if (o == e || !o.Mobile || o.Kind == Kind.Worker || (o.Body == BodyType.Flying) != (e.Body == BodyType.Flying)) continue;
                var d = e.Pos - o.Pos;
                float len = d.Length(), overlap = e.Radius + o.Radius - len;
                if (overlap <= 0) continue;
                if (len < 0.001f) { d = new Vector2(e.Id < o.Id ? 1 : -1, 0.3f); len = d.Length(); }
                push += d / len * overlap * (o.Order.Type == OrderType.Hold || o.LockProgress > 0 ? 0.5f : 0.25f);
                // Friends already standing at the goal count as arrival.
                if (goal is { } g2 && o.Team == e.Team && (o.Order.Type == OrderType.Idle || o.Order.Arrived) && Vector2.Distance(o.Pos, g2) < 1.5f + o.Radius && Vector2.Distance(e.Pos, g2) < 3) arrived = true;
            }

        var before = e.Pos;
        TryMove(e, e.Vel * Dt + push);
        if (goal != null && !arrived)
        {
            e.StuckTime = Vector2.Distance(before, e.Pos) < top * Dt * 0.15f ? e.StuckTime + Dt : 0;
            if (e.StuckTime > 2.5f) { e.StuckTime = 0; arrived = true; }
        }
        return arrived;
    }

    void TryMove(Entity e, Vector2 delta)
    {
        float max = 0.45f;
        if (delta.LengthSquared() > max * max) delta = Vector2.Normalize(delta) * max;
        if (delta == Vector2.Zero) return;
        if (CanMove(e, e.Pos + delta)) e.Pos += delta;
        else if (CanMove(e, e.Pos + new Vector2(delta.X, 0))) { e.Pos.X += delta.X; e.Vel.Y *= 0.5f; }
        else if (CanMove(e, e.Pos + new Vector2(0, delta.Y))) { e.Pos.Y += delta.Y; e.Vel.X *= 0.5f; }
        else e.Vel = Vector2.Zero;
    }

    bool CanMove(Entity e, Vector2 to)
    {
        if (to.X < 0.5f || to.Y < 0.5f || to.X > Map.Size - 0.5f || to.Y > Map.Size - 0.5f) return false;
        int x0 = (int)e.Pos.X, y0 = (int)e.Pos.Y, x1 = (int)to.X, y1 = (int)to.Y;
        return (x0 == x1 && y0 == y1) || Map.CanStep(x0, y0, x1, y1, e.Body);
    }

    Vector2 FreeSpot(Vector2 near, float radius, BodyType body)
    {
        for (int i = 0; i < 60; i++)
        {
            float a = i * 2.39996f, r = 0.6f + 0.28f * MathF.Sqrt(i) + radius;
            var p = near + new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * r;
            if (Map.Passable((int)p.X, (int)p.Y, body) && !Near(p, radius).Any(o => o.Mobile)) return p;
        }
        return near;
    }

    // ---------------------------------------------------------------- workers

    IEnumerable<Entity> DropOffs(int team) => Entities.Where(d => d.Team == team && d.Kind is Kind.Base or Kind.Depot && d.Team == team && d.Done && d.Alive);

    /// <summary>How many of the team's workers, other than this one, are assigned to a node.</summary>
    int Workers(Entity self, Entity node)
    {
        int n = 0;
        foreach (var w in Entities) if (w.Kind == Kind.Worker && w.Team == self.Team && w != self && w.Alive && w.Order.Type == OrderType.Gather && w.Order.Target == node.Id) n++;
        return n;
    }

    /// <summary>Workers this far from the main base are at an expansion, and run from armed enemies this near.</summary>
    public const float ExpansionDistance = 14, FearDistance = 7;
    const float SafeDistance = 9;
    const int CalmTicks = 5 * TicksPerSecond;

    /// <summary>Where a worker's job is, whether or not it is there now.</summary>
    Vector2 Job(Entity e) => e.Order.Type == OrderType.Build ? e.Order.Pos
        : Find(e.SiteId) is { } site ? site.Pos : e.Order.Type == OrderType.Gather && Find(e.Order.Target) is { } node ? node.Pos : e.Pos;

    static bool Fearless(Entity e) => e.Order.Type is OrderType.Hold or OrderType.Move;

    Entity? Danger(Entity e, Vector2 at, float r)
    {
        Entity? near = null; float best = float.MaxValue;
        foreach (var o in Near(at, r))
        {
            if (o.Team >= Neutral || Allied(o.Team, e.Team) || o.Mounts.Length == 0 || !o.Done || !CanSee(e.Team, o) || !CanHurt(o, e)) continue;
            float d = Vector2.DistanceSquared(o.Pos, at);
            if (d < best) { best = d; near = o; }
        }
        return near;
    }

    /// <summary>Whether the worker is running. At an expansion it runs from what its side sees, at the main base only when hit.</summary>
    bool Fear(Entity e)
    {
        if (e.Team >= Neutral || Find(Teams[e.Team].BaseId) is not { } home) return false;
        bool running = e.Flees(Tick);
        if (Fearless(e) || Tick < e.CalmUntil) { e.FleeUntil = 0; return false; }
        if ((Tick + e.Id) % 6 == 0)
        {
            var job = Job(e);
            if (Vector2.Distance(job, home.Pos) > ExpansionDistance)
            {
                var danger = Danger(e, e.Pos, running ? SafeDistance : FearDistance);
                if (danger != null) FleeFrom(e, home, danger.Pos);
                if (danger != null || (running && Danger(e, job, SafeDistance) != null)) e.FleeUntil = Tick + CalmTicks;
            }
        }
        // Its depot fell meanwhile: settle at another one.
        if (running && Find(e.SiteId) == null && e.Order.Type == OrderType.Gather) { e.SiteId = 0; Finish(e); }
        return e.Flees(Tick);
    }

    void FleeFrom(Entity e, Entity home, Vector2 danger)
    {
        var off = e.Pos - danger; var to = home.Pos - e.Pos;
        e.FleeTo = home.Pos + (to == Vector2.Zero ? default : -Vector2.Normalize(to) * (home.Footprint * 0.7f + 1));
        // The enemy stands in the way home: first get away from it.
        if (off != Vector2.Zero && to != Vector2.Zero && Vector2.Dot(Vector2.Normalize(-off), Vector2.Normalize(to)) > 0.5f)
        {
            var side = Vector2.Clamp(e.Pos + Vector2.Normalize(off) * 5, new(0.6f), new(Map.Size - 0.6f));
            if (Map.LineClear(e.Pos, side, e.Body)) e.FleeTo = side;
        }
    }

    /// <summary>A worker was hit. Near the main base it runs behind the building.</summary>
    void Scare(Entity e, Vector2 from)
    {
        if (e.Team >= Neutral || Fearless(e) || Tick < e.CalmUntil || Find(Teams[e.Team].BaseId) is not { } home) return;
        e.FleeUntil = Tick + CalmTicks;
        if (Vector2.Distance(Job(e), home.Pos) > ExpansionDistance) { FleeFrom(e, home, from); return; }
        var away = home.Pos - from;
        e.FleeTo = home.Pos + (away == Vector2.Zero ? new(1, 0) : Vector2.Normalize(away)) * (home.Footprint * 0.7f + 1.2f);
    }

    /// <summary>
    /// Picks a node near the worker's own base or depot. Only explored nodes count, each takes four workers, and a worker
    /// never leaves for another site by itself. Returns where to wait when every node is full.
    /// </summary>
    Vector2? AutoGather(Entity e)
    {
        var t = Teams[e.Team];
        var site = Find(e.SiteId);
        if (Tick % 10 == e.Id % 10)
        {
            var drops = DropOffs(e.Team).ToList();
            var nodes = Entities.Where(r => r.Kind == Kind.Resource && t.Explored[Map.IndexOf(r.Pos)]).ToList();
            bool Serves(Entity d, Entity r) => EdgeDistance(r, d) < SiteRange;
            if (site == null || !drops.Contains(site))
                site = drops.Where(d => nodes.Any(r => Serves(d, r))).OrderBy(d => EdgeDistance(e, d)).ThenBy(d => d.Id).FirstOrDefault() ?? drops.OrderBy(d => EdgeDistance(e, d)).FirstOrDefault();
            if (site == null) return null;
            e.SiteId = site.Id;
            // Neighbouring depots of the same settlement share their nodes.
            var linked = drops.Where(d => Vector2.Distance(d.Pos, site.Pos) < SiteRange).ToList();
            nodes.RemoveAll(r => !linked.Any(d => Serves(d, r)));
            var load = nodes.ToDictionary(r => r.Id, r => Workers(e, r));
            int silicon = nodes.Where(r => r.IsSilicon).Sum(r => load[r.Id]), total = load.Values.Sum();
            // Aim for about a third on silicon, less when it is piling up and more when it is short.
            float share = t.Silicon > t.Carbon + 150 ? 0.15f : t.Carbon > t.Silicon * 2 + 200 ? 0.5f : 0.33f;
            bool wantSilicon = silicon + 0.5f < (total + 1) * share;
            var best = nodes.Where(r => load[r.Id] < NodeSlots)
                .OrderBy(r => EdgeDistance(r, site) + (r.IsSilicon == wantSilicon ? 0 : 8) + (r.Amount > 0 ? 0 : 60) + load[r.Id] * 3).ThenBy(r => r.Id).FirstOrDefault();
            if (best != null)
            {
                Begin(e, new Order { Type = OrderType.Gather, Target = best.Id, Auto = true });
                e.ResourceId = best.Id;
                return null;
            }
        }
        if (site == null || EdgeDistance(e, site) < 1.6f) return null;
        float a = e.Id * 2.4f;
        return site.Pos + new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * (site.Footprint * 0.7f + 0.7f);
    }

    Vector2? StepGather(Entity e, ref float stop)
    {
        // A player whose base has fallen, but not the team mate's, still has the depots.
        var home = Find(Teams[e.Team].BaseId) ?? DropOffs(e.Team).MinBy(d => EdgeDistance(e, d));
        if (home == null) { Finish(e); return null; }
        if (e.Cargo > 0)
        {
            // Depots accept deliveries too, which makes distant deposits worth holding.
            foreach (var d in Entities)
                if (d.Kind == Kind.Depot && d.Team == e.Team && d.Done && EdgeDistance(e, d) < EdgeDistance(e, home)) home = d;
            if (EdgeDistance(e, home) < 0.9f)
            {
                var t = Teams[e.Team];
                if (e.CargoSilicon) t.Silicon += e.Cargo; else t.Carbon += e.Cargo;
                t.Gathered += e.Cargo;
                e.Cargo = 0;
                if (e.Order.Auto) Finish(e); // reconsider which resource the team needs
                return null;
            }
            stop = 0.5f;
            return home.Pos;
        }
        var r = Find(e.Order.Target);
        if (r == null || r.Kind != Kind.Resource) { Finish(e); return null; }
        // Ordered to a node that has since run dry: look for a better one at the same site, else keep digging here.
        if (r.Amount == 0 && !e.Order.Auto && Tick % 30 == e.Id % 30
            && Entities.Any(o => o.Kind == Kind.Resource && o.Amount > 0 && Teams[e.Team].Explored[Map.IndexOf(o.Pos)] && Vector2.Distance(o.Pos, r.Pos) < SiteRange && Workers(e, o) < NodeSlots)
            && Find(e.SiteId) is { } own && EdgeDistance(r, own) < SiteRange) { Finish(e); return null; }
        e.ResourceId = r.Id;
        if (Vector2.Distance(e.Pos, r.Pos) > r.Radius + 0.5f) { e.WorkTimer = 1.6f; return r.Pos; }
        e.WorkTimer -= Dt;
        e.Facing = AngleTo(e.Pos, r.Pos);
        if (e.WorkTimer > 0) return null;
        // A mined-out deposit still gives a trickle, so a long match can always be finished.
        e.Cargo = r.Amount > 0 ? Math.Min(r.IsSilicon ? SiliconLoad : CarbonLoad, r.Amount) : DepletedLoad;
        e.CargoSilicon = r.IsSilicon;
        r.Amount = Math.Max(0, r.Amount - e.Cargo);
        return null;
    }

    Vector2? StepBuild(Entity e, ref float stop)
    {
        var o = e.Order;
        if (o.Target != 0)
        {
            var site = Find(o.Target);
            if (site == null || site.Done) { Finish(e); return null; }
            stop = site.Radius + 0.9f;
            if (Vector2.Distance(e.Pos, site.Pos) > site.Radius + 1.2f) return site.Pos;
            site.BuildLeft -= Dt;
            site.Hp = Math.Min(site.MaxHp, site.Hp + site.MaxHp * 0.8f * Dt / site.BuildTotal);
            e.Facing = AngleTo(e.Pos, site.Pos);
            if (site.Done) { Events.Add(new(EventType.Built, site.Pos, default, site.Id, site.Team)); Finish(e); }
            return null;
        }
        int size = BuildSize(o.Build);
        stop = size * 0.5f + 0.7f;
        if (Vector2.Distance(e.Pos, o.Pos) > size * 0.5f + 1.1f) return o.Pos;

        var t = Teams[e.Team];
        var (c, s, time) = BuildCost(t, o.Build, o.DesignId);
        int x = (int)MathF.Round(o.Pos.X - size / 2f), y = (int)MathF.Round(o.Pos.Y - size / 2f);
        Design? design = o.Build == "turret" ? t.Designs.GetValueOrDefault(o.DesignId) : null;
        string? problem = o.Build == "turret" && design == null ? "That design no longer exists" : BuildProblem(e.Team, o.Build, o.Pos, e.Id);
        if (problem != null) { Say(e.Team, problem); Finish(e); return null; }
        // Short of money or cap: wait at the site, so a queue of buildings survives a tight moment.
        string? wait = t.Carbon < c || t.Silicon < s ? "Builder is waiting for resources" : design != null && t.CapUsed + design.Stats.Cap > t.CapMax ? "Module cap reached: build depots" : null;
        if (wait != null) { if (Tick % 300 == e.Id % 300) Say(e.Team, wait); return null; }
        t.Carbon -= c; t.Silicon -= s;
        Entity b;
        if (design != null) { b = AddTurret(e.Team, design, o.Pos, time); t.UnitsBuilt++; }
        else b = AddBuilding(o.Build == "depot" ? Kind.Depot : Kind.Factory, e.Team, o.Pos, size, o.Build == "depot" ? 0 : o.Build[^1] - '0', time);
        o.Target = b.Id;
        return null;
    }

    /// <summary>Why a building cannot stand here, or null. Used by the placement ghost, the builders and the AI alike.</summary>
    /// <param name="ignore">A worker whose own pending order does not count as an obstacle.</param>
    public string? BuildProblem(int team, string what, Vector2 pos, int ignore = 0)
    {
        int size = BuildSize(what);
        int x = (int)MathF.Round(pos.X - size / 2f), y = (int)MathF.Round(pos.Y - size / 2f);
        if (!Map.CanPlace(x, y, size)) return "Cannot build there";
        var centre = new Vector2(x + size / 2f, y + size / 2f);
        float Gap(Vector2 p) => Vector2.Max(Vector2.Abs(p - centre) - new Vector2(size / 2f), Vector2.Zero).Length();
        foreach (var e in Entities)
        {
            if (e.Kind == Kind.Resource && Gap(e.Pos) < NodeClearance + 0.5f && Teams[team].Explored[Map.IndexOf(e.Pos)]) return "Too close to a resource node";
            if (e.Kind is Kind.Chest or Kind.Item && Gap(e.Pos) < e.Radius && CanSee(team, e)) return "Cannot build there";
            if (e.Kind != Kind.Worker || e.Team != team || e.Id == ignore) continue;
            if (Blocks(e.Order)) return "Another building is planned there";
            foreach (var q in e.Queue) if (Blocks(q)) return "Another building is planned there";
        }
        return null;
        bool Blocks(Order o)
        {
            if (o.Type != OrderType.Build || o.Target != 0) return false;
            float room = (size + BuildSize(o.Build)) / 2f - 0.01f;
            return MathF.Abs(o.Pos.X - centre.X) < room && MathF.Abs(o.Pos.Y - centre.Y) < room;
        }
    }

    // ---------------------------------------------------------------- loot

    static bool HasRoom(Entity e) => e.Kind == Kind.Hero ? e.Carried.Count < HeroCarry : e.Kind == Kind.Unit && e.Carried.Count < 1;

    void HeroPickups(Entity e)
    {
        if (!HasRoom(e)) return;
        foreach (var i in Near(e.Pos, 0.7f)) if (i.Kind == Kind.Item) { TakeItem(e, i); return; }
    }

    void TakeItem(Entity e, Entity item)
    {
        e.Carried.Add(item.Item!);
        item.Hp = 0;
        Events.Add(new(EventType.Pickup, item.Pos, default, e.Id, e.Team, 0, item.Item!.Def.Name));
    }

    void TryDeposit(Entity e)
    {
        var t = Teams[e.Team];
        if (Find(t.BaseId) is not { } home || EdgeDistance(e, home) > 3) return;
        foreach (var m in e.Carried) { t.Modules[m.Uid] = new Owned(m); t.ModulesFound++; }
        Events.Add(new(EventType.Deposit, home.Pos, default, e.Id, e.Team, 0, string.Join(", ", e.Carried.Select(m => m.Def.Name))));
        e.Carried.Clear();
    }

    public bool ChestGuarded(Entity chest) => Entities.Any(g => g.Team == Neutral && g.Kind == Kind.Unit && g.Alive && Vector2.Distance(g.Home, chest.Pos) < 3.5f);

    bool TryOpenChest(Entity e, Entity chest)
    {
        if (ChestGuarded(chest)) return false;
        var t = Teams[e.Team];
        int modules = chest.Tier switch { 1 => 1, 2 => 2, _ => 4 };
        chest.Hp = 0;
        for (int i = 0; i < modules; i++)
        {
            var d = Loot.At(t.LootCursor++);
            DropItem(Module.Create(_nextModule++, d.Def, new Rng(d.PortSeed)), chest.Pos);
        }
        t.Carbon += 40 * chest.Tier; t.Silicon += 25 * chest.Tier;
        t.ChestsOpened++;
        Events.Add(new(EventType.Chest, chest.Pos, default, chest.Id, e.Team));
        return true;
    }
}
