using System.Numerics;

namespace GunGrid.Sim;

public sealed partial class World
{
    public const int WorkerCost = 50;
    public const int MaxWorkers = 20;
    public const int RestockTicks = 180 * TicksPerSecond;
    /// <summary>The base shops have offered a flyer by this restock at the latest: minute 12.</summary>
    public const int FlyerByRestock = 4;
    public const int HeroJob = -1;
    public const float WorkerSeconds = 11, HeroSeconds = 15;
    public const int MaxDesigns = 12;

    public static int GridForTier(int tier) => tier switch { 1 => 4, 2 => 6, 3 => 8, _ => 0 };
    public static int BuildSize(string what) => what.StartsWith("factory") ? 3 : 2;

    public static (int carbon, int silicon, float seconds) BuildCost(Team t, string what, int designId) => what switch
    {
        "depot" => (80, 0, 12),
        "factory1" => (120, 0, 18),
        "turret" when t.Designs.TryGetValue(designId, out var d) => (d.Stats.Carbon, d.Stats.Silicon, d.Stats.BuildSeconds),
        _ => (0, 0, 1),
    };

    /// <summary>Cost of raising a factory from this tier to the next.</summary>
    public static (int carbon, int silicon, float seconds) UpgradeCost(int tier) => tier == 1 ? (250, 150, 40) : (450, 350, 60);
    public static float FactorySpeed(int tier) => tier switch { 2 => 1.25f, 3 => 1.5f, _ => 1 };

    /// <summary>Seconds of work the first job of a building needs.</summary>
    public static float JobSeconds(Team t, int job) => job switch { 0 => WorkerSeconds, HeroJob => HeroSeconds, _ => t.Designs.TryGetValue(job, out var d) ? d.Stats.BuildSeconds : 1 };
    public bool HeroQueued(Team t) => Find(t.BaseId)?.Production.Contains(HeroJob) == true;

    public static (int carbon, int silicon) Price(ModuleDef d) => d.Kind switch
    {
        ModuleKind.Connector => (50, 10),
        ModuleKind.Weapon => (90, 40),
        ModuleKind.Passive => (70, 90),
        _ => (110, 40),
    };

    public (int carbon, int silicon) ResurrectCost(Team t) => (60 + 40 * t.HeroDeaths, 30 + 20 * t.HeroDeaths);

    // ---------------------------------------------------------------- per tick

    void StepBuilding(Entity e)
    {
        if (!e.Done || e.Team >= Neutral) return;
        var t = Teams[e.Team];
        if (e.UpgradeLeft > 0)
        {
            // Production waits while the factory is being upgraded.
            e.UpgradeLeft -= Dt;
            if (e.UpgradeLeft > 0) return;
            e.UpgradeLeft = 0; e.Tier++; e.MaxHp += 250; e.Hp += 250;
            if (e.Tier == 2 && t.Tier2Tick == 0) t.Tier2Tick = Tick;
            if (e.Tier == 3 && t.Tier3Tick == 0) t.Tier3Tick = Tick;
            Say(e.Team, $"Factory upgraded to tier {e.Tier}");
            Events.Add(new(EventType.Built, e.Pos, default, e.Id, e.Team));
        }
        if (e.Production.Count == 0) return;
        int id = e.Production[0];
        Design? d = null;
        if (id > 0 && !t.Designs.TryGetValue(id, out d)) { e.Production.RemoveAt(0); e.Progress = 0; return; }
        if (e.Progress == 0)
        {
            // The module cap is reserved when work starts.
            if (d != null && t.CapUsed + d.Stats.Cap > t.CapMax) { if (Tick % 300 == 0) Say(e.Team, CapProblem(t)); return; }
            if (d != null) t.CapUsed += d.Stats.Cap;
        }
        e.Progress += Dt * (d == null ? 1 : FactorySpeed(e.Tier));
        if (e.Progress < JobSeconds(t, id)) return;

        e.Progress = 0;
        e.Production.RemoveAt(0);
        var dir = e.Rally is { } r0 && r0 != e.Pos ? Vector2.Normalize(r0 - e.Pos) : Vector2.Normalize(new Vector2(Map.Size / 2f) - e.Pos);
        var exit = e.Pos + dir * (e.Radius + 0.8f);
        Entity u;
        if (id == HeroJob)
        {
            u = SpawnHero(t, FreeSpot(exit, 0.5f, BodyType.Walking));
            Say(t.Index, "Your hero is back");
        }
        else if (d == null) u = AddWorker(e.Team, FreeSpot(exit, 0.3f, BodyType.Walking));
        else
        {
            u = SpawnUnit(e.Team, d, FreeSpot(exit, d.Stats.Radius, d.Body), SimMath.Atan2(dir.Y, dir.X));
            u.BornGroup = e.AutoGroup; u.Groups = e.AutoGroup > 0 ? 1 << e.AutoGroup : 0;
            t.UnitsBuilt++;
        }
        if (e.Rally is { } r) Begin(u, u.Kind == Kind.Worker ? new Order { Type = OrderType.Move, Pos = r } : new Order { Type = OrderType.AttackMove, Pos = r });
        Events.Add(new(EventType.Produced, u.Pos, default, u.Id, u.Team));
    }

    /// <summary>What to tell a player without room for another unit. Depots help only below the limit.</summary>
    static string CapProblem(Team t) => t.CapMax < MaxCap ? "Module cap reached: build depots" : $"Maximum module cap of {MaxCap} reached";

    void StepTeams()
    {
        foreach (var t in Teams)
        {
            t.CapUsed = 0;
            t.CapMax = Options.Arena ? MaxCap : 20;
        }
        foreach (var e in Entities)
        {
            if (e.Team >= Neutral || !e.Alive) continue;
            var t = Teams[e.Team];
            t.CapUsed += e.Cap;
            if (e.Kind == Kind.Depot && e.Done) t.CapMax = Math.Min(MaxCap, t.CapMax + 15);
            if (e.Progress > 0 && e.Production.Count > 0 && t.Designs.TryGetValue(e.Production[0], out var d)) t.CapUsed += d.Stats.Cap;
        }
        if (Tick % RestockTicks == 0) Restock();
    }

    void Restock()
    {
        if (Options.Arena) return;
        var stock = BaseStock();
        foreach (var t in Teams)
            for (int i = 0; i < t.Shop.Length; i++) t.Shop[i] = MakeOffer(stock[i]);
        foreach (var e in Entities)
            if (e.Kind == Kind.Shop) for (int i = 0; i < e.Offers.Length; i++) e.Offers[i] = MakeOffer(_roguePool.At(_rogueCursor++));
        _restocks++;
    }

    /// <summary>
    /// What all base shops offer next. Without a flyer a side may be unable to break a defence on high ground, so the chance
    /// of one rises with every restock until the first has been offered. After that the pool decides alone.
    /// </summary>
    DropPool.Entry[] BaseStock()
    {
        int n = Teams[0].Shop.Length;
        DropPool.Entry[] stock = [.. Enumerable.Range(0, n).Select(i => _shopPool.At(_restocks * n + i))];
        if (_flyerOffered) return stock;
        var flyer = ModuleDb.Get("body_fly");
        if (!stock.Any(e => e.Def == flyer) && _flyerLuck.NextFloat() < _restocks / (float)FlyerByRestock)
        {
            int slot = Array.FindIndex(stock, e => e.Def.Kind == ModuleKind.Body);
            if (slot < 0) slot = _flyerLuck.Next(n);
            stock[slot] = stock[slot] with { Def = flyer };
        }
        _flyerOffered = stock.Any(e => e.Def == flyer);
        return stock;
    }

    Offer MakeOffer(DropPool.Entry d)
    {
        var (c, s) = Price(d.Def);
        return new(Module.Create(_nextModule++, d.Def, new Rng(d.PortSeed)), c, s);
    }

    // ---------------------------------------------------------------- commands

    IEnumerable<Entity> Mine(Command c, Func<Entity, bool> ok)
    {
        foreach (int id in c.Units) if (Find(id) is { } e && e.Team == c.Team && e.Alive && ok(e)) yield return e;
    }

    void Execute(Command c)
    {
        if (c.Team < 0 || c.Team >= Teams.Length || Teams[c.Team].Out || !float.IsFinite(c.X) || !float.IsFinite(c.Y)) return;
        var t = Teams[c.Team];
        var pos = Vector2.Clamp(c.Pos, new(0.6f), new(Map.Size - 0.6f));
        switch (c.Type)
        {
            case CommandType.Move or CommandType.AttackMove or CommandType.Sneak:
                var group = Mine(c, e => e.Mobile).ToList();
                float gap = group.Count == 0 ? 1 : group.Max(e => e.Radius) * 2.1f;
                float pace = c.Type == CommandType.Sneak && group.Count > 0 ? group.Min(e => e.Speed) : 0;
                for (int i = 0; i < group.Count; i++)
                {
                    // Spread the group around the point in a spiral.
                    float a = i * 2.39996f, r = gap * 0.55f * MathF.Sqrt(i);
                    var p = Vector2.Clamp(pos + new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * r, new(0.6f), new(Map.Size - 0.6f));
                    if (!Map.LineClear(pos, p, group[i].Body)) p = pos;
                    bool attack = c.Type == CommandType.AttackMove && (group[i].Mounts.Length > 0 || group[i].Aide);
                    // Workers have nothing to silence; as with a move, they look for work on arrival.
                    bool sneak = c.Type == CommandType.Sneak && group[i].Kind != Kind.Worker;
                    SetOrder(group[i], new Order { Type = attack ? OrderType.AttackMove : sneak ? OrderType.Sneak : OrderType.Move, Pos = p, Pace = pace }, c.Queue);
                }
                break;

            case CommandType.Signal:
                if (!Enum.IsDefined((Signal)c.Arg) || Tick - t.Said.tick < 20) break;
                t.Said = ((Signal)c.Arg, pos, Tick);
                Events.Add(new(EventType.Signal, pos, default, c.Arg, c.Team));
                break;

            case CommandType.Attack:
                if (Find(c.Target) is { } target && Hostile(c.Team, target) && CanSee(c.Team, target))
                    foreach (var e in Mine(c, e => e.Mounts.Length > 0 || e.Aide)) SetOrder(e, e.Aide ? new Order { Type = OrderType.AttackMove, Pos = target.Pos } : new Order { Type = OrderType.Attack, Target = target.Id }, c.Queue);
                break;

            case CommandType.Stop:
                foreach (var e in Mine(c, e => e.Mobile)) { e.Queue.Clear(); e.TargetId = 0; Begin(e, new Order { Type = e.Kind == Kind.Worker ? OrderType.Hold : OrderType.Idle }); e.Home = e.Pos; }
                break;

            case CommandType.Hold:
                foreach (var e in Mine(c, e => e.Mobile)) SetOrder(e, new Order { Type = OrderType.Hold }, false);
                break;

            case CommandType.Group:
                if (c.Arg is < 1 or > 10) break;
                int bit = 1 << c.Arg, army = 1 << 1;
                if (c.Target == 0) foreach (var e in Entities) if (e.Team == c.Team) e.Groups &= ~bit;
                // Group 1 is the main army: units leave it for another group, and leave the others when they come back.
                foreach (var e in Mine(c, _ => true)) e.Groups = bit == army ? army : (e.Groups & ~army) | bit;
                break;

            case CommandType.Gather:
                if (Find(c.Target) is not { Kind: Kind.Resource } res || !t.Explored[Map.IndexOf(res.Pos)]) break;
                bool full = false;
                foreach (var e in Mine(c, e => e.Kind == Kind.Worker))
                {
                    // Extra workers take a free neighbouring node.
                    var node = Workers(e, res) < NodeSlots ? res : Entities.Where(r => r.Kind == Kind.Resource && t.Explored[Map.IndexOf(r.Pos)] && Vector2.Distance(r.Pos, res.Pos) < SiteRange && Workers(e, r) < NodeSlots)
                        .OrderBy(r => r.IsSilicon == res.IsSilicon ? 0 : 1).ThenBy(r => Vector2.Distance(r.Pos, res.Pos)).ThenBy(r => r.Id).FirstOrDefault();
                    if (node == null) { full = true; continue; }
                    SetOrder(e, new Order { Type = OrderType.Gather, Target = node.Id }, c.Queue);
                    if (!c.Queue) e.ResourceId = node.Id;
                    e.SiteId = DropOffs(c.Team).OrderBy(d => EdgeDistance(node, d)).FirstOrDefault()?.Id ?? 0;
                }
                if (full) Say(c.Team, $"Nodes are full: {NodeSlots} workers each");
                break;

            case CommandType.Build:
                if (c.Text is not ("depot" or "factory1" or "turret")) break;
                if (c.Text == "turret" && !(t.Designs.TryGetValue(c.Arg, out var sd) && sd.Body == BodyType.Structure)) { Say(c.Team, "Turrets need a Bunker Core design"); break; }
                // The least busy worker takes the job; with Shift the others in the group keep theirs.
                if (Mine(c, e => e.Kind == Kind.Worker).OrderBy(e => (e.Order.Type == OrderType.Build ? 1 : 0) + e.Queue.Count(q => q.Type == OrderType.Build)).ThenBy(e => Vector2.Distance(e.Pos, pos)).FirstOrDefault() is { } builder)
                {
                    if (c.Target == 0 && BuildProblem(c.Team, c.Text, pos, c.Queue ? 0 : builder.Id) is { } why) { Say(c.Team, why); break; }
                    SetOrder(builder, c.Target != 0 && Find(c.Target) is { Done: false } site && site.Team == c.Team
                        ? new Order { Type = OrderType.Build, Target = site.Id, Pos = site.Pos, Build = c.Text }
                        : new Order { Type = OrderType.Build, Pos = pos, Build = c.Text, DesignId = c.Arg }, c.Queue);
                }
                break;

            case CommandType.TrainWorker:
                if (Find(t.BaseId) is not { } home || home.Production.Count >= 6) break;
                if (Entities.Count(e => e.Kind == Kind.Worker && e.Team == c.Team) + home.Production.Count(j => j == 0) >= MaxWorkers) { Say(c.Team, "Worker limit reached"); break; }
                // With no workers left and no money, one is free: a side can always recover.
                if (t.Carbon < WorkerCost && !home.Production.Contains(0) && !Entities.Any(e => e.Kind == Kind.Worker && e.Team == c.Team)) t.Carbon = WorkerCost;
                if (t.Carbon < WorkerCost) { Say(c.Team, "Not enough carbon"); break; }
                t.Carbon -= WorkerCost;
                home.Production.Add(0);
                break;

            case CommandType.Produce: Produce(c, t); break;

            case CommandType.CancelQueue:
                foreach (var e in Mine(c, e => e.IsBuilding)) 
                {
                    if (c.Arg >= 0 && c.Arg < e.Production.Count) CancelAt(t, e, c.Arg);
                    else if (c.Arg == -1 && e.UpgradeLeft > 0) { var (uc, us, _) = UpgradeCost(e.Tier); t.Carbon += uc; t.Silicon += us; e.UpgradeLeft = 0; }
                }
                break;

            case CommandType.SaveDesign: SaveDesign(c, t); break;
            case CommandType.EquipHero: EquipHero(c, t); break;

            case CommandType.Dismantle:
                if (!t.Designs.ContainsKey(c.Arg)) break;
                ClearQueued(t, c.Arg);
                ReleaseModules(t, c.Arg, []);
                t.Designs.Remove(c.Arg);
                break;

            case CommandType.Resurrect:
                var (rc, rs) = ResurrectCost(t);
                if (t.HeroId != 0 || HeroQueued(t) || Find(t.BaseId) is not { } hall) break;
                if (t.Carbon < rc || t.Silicon < rs) { Say(c.Team, "Not enough resources"); break; }
                t.Carbon -= rc; t.Silicon -= rs;
                hall.Production.Add(HeroJob);
                break;

            case CommandType.Upgrade:
                if (Mine(c, e => e.Kind == Kind.Factory && e.Done && e.Tier < 3 && e.UpgradeLeft <= 0).OrderBy(e => e.Production.Count).ThenBy(e => -e.Tier).FirstOrDefault() is not { } plant) break;
                var (upC, upS, upT) = UpgradeCost(plant.Tier);
                if (t.Carbon < upC || t.Silicon < upS) { Say(c.Team, "Not enough resources"); break; }
                t.Carbon -= upC; t.Silicon -= upS;
                plant.UpgradeLeft = plant.UpgradeTotal = upT;
                break;

            case CommandType.Lock:
                foreach (var e in Mine(c, e => e.CanLock))
                {
                    if (c.Arg != 0) { e.Queue.Clear(); Begin(e, new Order()); e.Home = e.Pos; }
                    e.LockWanted = c.Arg != 0;
                }
                break;

            case CommandType.Return:
                // Loot can only be banked at the main base. Everyone else falls back to the nearest base or depot.
                foreach (var e in Mine(c, e => e.Mobile))
                {
                    if ((e.Carried.Count > 0 ? Find(t.BaseId) : DropOffs(c.Team).MinBy(d => EdgeDistance(e, d))) is not { } depot) continue;
                    var to = Vector2.Clamp(e.Pos, depot.Pos - new Vector2(depot.Footprint / 2f + 1), depot.Pos + new Vector2(depot.Footprint / 2f + 1));
                    SetOrder(e, new Order { Type = OrderType.Move, Pos = to }, c.Queue);
                }
                break;

            case CommandType.Surrender:
                if (Winner >= 0 || Options.Arena) break;
                t.GaveUp = true; Surrendered = c.Team;
                CheckSides();
                break;

            case CommandType.Leave:
                if (Winner >= 0 || !t.Human) break;
                t.Human = false;
                Events.Add(new(EventType.PlayerLeft, default, default, 0, c.Team, Text: c.Text));
                CheckSides(); // nobody may be left who has not given up
                break;

            case CommandType.Rally:
                foreach (var e in Mine(c, e => e.IsBuilding)) e.Rally = pos;
                break;

            case CommandType.AutoGroup:
                foreach (var e in Mine(c, e => e.Kind == Kind.Factory)) e.AutoGroup = Math.Clamp(c.Arg, 0, 10);
                break;

            case CommandType.Pickup:
                foreach (var e in Mine(c, HasRoom)) SetOrder(e, new Order { Type = OrderType.Pickup, Target = c.Target }, c.Queue);
                break;

            case CommandType.OpenChest:
                if (Find(c.Target) is { Kind: Kind.Chest })
                    foreach (var e in Mine(c, e => e.Kind is Kind.Hero or Kind.Unit)) SetOrder(e, new Order { Type = OrderType.OpenChest, Target = c.Target }, c.Queue);
                break;

            case CommandType.Buy: Buy(c, t); break;

            case CommandType.Sell:
                if (t.Modules.TryGetValue(c.Arg, out var sold) && sold.State == ModuleState.Pool)
                {
                    var (pc, ps) = Price(sold.Module.Def);
                    t.Carbon += pc / 2; t.Silicon += ps / 2;
                    t.Modules.Remove(c.Arg);
                }
                break;
        }
    }

    /// <summary>Queues a design at whichever of the given factories is large enough and will finish soonest.</summary>
    void Produce(Command c, Team t)
    {
        if (!t.Designs.TryGetValue(c.Arg, out var d) || d.Body == BodyType.Structure) return;
        var s = d.Stats;
        Entity? best = null; float wait = float.MaxValue;
        foreach (var f in Mine(c, e => e.Kind == Kind.Factory && e.Done && GridForTier(e.Tier) >= d.GridSize && e.Production.Count < 8))
        {
            float w = f.UpgradeLeft + (f.Production.Sum(id => JobSeconds(t, id)) + s.BuildSeconds - f.Progress) / FactorySpeed(f.Tier) + f.Tier * 0.01f; // smallest suitable factory on ties
            if (w < wait) { wait = w; best = f; }
        }
        if (best == null) { Say(c.Team, "No free factory large enough"); return; }
        if (t.Carbon < s.Carbon || t.Silicon < s.Silicon) { Say(c.Team, "Not enough resources"); return; }
        t.Carbon -= s.Carbon; t.Silicon -= s.Silicon;
        best.Production.Add(d.Id);
    }

    void CancelAt(Team t, Entity e, int i)
    {
        int id = e.Production[i];
        if (id == 0) t.Carbon += WorkerCost;
        else if (id == HeroJob) { var (hc, hs) = ResurrectCost(t); t.Carbon += hc; t.Silicon += hs; }
        else if (t.Designs.TryGetValue(id, out var d)) { t.Carbon += d.Stats.Carbon; t.Silicon += d.Stats.Silicon; }
        e.Production.RemoveAt(i);
        if (i == 0) e.Progress = 0;
    }

    void ClearQueued(Team t, int design)
    {
        foreach (var e in Entities)
            if (e.Team == t.Index) for (int i = e.Production.Count - 1; i >= 0; i--) if (e.Production[i] == design) CancelAt(t, e, i);
    }

    /// <summary>Frees modules held by a design, except those kept. They can be used again at once.</summary>
    void ReleaseModules(Team t, int design, HashSet<int> keep)
    {
        foreach (var (uid, o) in t.Modules)
            if (o.State == ModuleState.Used && o.DesignId == design && !keep.Contains(uid)) { o.State = ModuleState.Pool; o.DesignId = 0; }
    }

    /// <summary>Turns a submitted layout into placements, checking that the team may use each module.</summary>
    List<Placement>? Resolve(Command c, Team t, int design)
    {
        var list = new List<Placement>();
        var used = new HashSet<int>();
        foreach (var l in c.Layout ?? [])
        {
            if (!used.Add(l.Uid) || !t.Modules.TryGetValue(l.Uid, out var o) || !(o.State == ModuleState.Pool || (o.State == ModuleState.Used && o.DesignId == design))) { Say(c.Team, "A module in that design is not available"); return null; }
            list.Add(new(o.Module, l.X, l.Y, ((l.Rot % 4) + 4) % 4));
        }
        return list;
    }

    void SaveDesign(Command c, Team t)
    {
        bool edit = t.Designs.ContainsKey(c.Arg);
        if (c.Grid is not (4 or 6 or 8)) return;
        if (!edit && t.Designs.Count >= MaxDesigns) { Say(c.Team, "Design slots are full"); return; }
        int id = edit ? c.Arg : _nextDesign;
        if (Resolve(c, t, id) is not { } parts) return;
        var d = new Design(c.Grid, parts, string.IsNullOrWhiteSpace(c.Text) ? $"Design {id}" : c.Text.Trim()[..Math.Min(20, c.Text.Trim().Length)]) { Id = id, Serial = t.Plans.Count + 1 };
        if (!d.Valid) { Say(c.Team, d.Error!); return; }
        if (edit) { ClearQueued(t, id); ReleaseModules(t, id, [.. parts.Select(p => p.Module.Uid)]); } else _nextDesign++;
        foreach (var p in parts) { var o = t.Modules[p.Module.Uid]; o.State = ModuleState.Used; o.DesignId = id; }
        t.Designs[id] = d;
        AddPlan(t, d);
    }

    void EquipHero(Command c, Team t)
    {
        if (Resolve(c, t, -1) is not { } parts) return;
        var frame = t.HeroDesign.Placements.First(p => p.Def.Id == "body_hero");
        var d = new Design(4, [frame, .. parts], "Hero") { Id = -1, Serial = t.Plans.Count + 1 };
        if (!d.Valid) { Say(c.Team, d.Error!); return; }
        ReleaseModules(t, -1, [.. parts.Select(p => p.Module.Uid)]);
        foreach (var p in parts) { var o = t.Modules[p.Module.Uid]; o.State = ModuleState.Used; o.DesignId = -1; }
        t.HeroDesign = d;
        AddPlan(t, d);
        if (Find(t.HeroId) is { } h) EquipHeroStats(t, h);
    }

    void Buy(Command c, Team t)
    {
        var shop = c.Target == 0 || c.Target == t.BaseId ? null : Find(c.Target);
        if (c.Target != 0 && c.Target != t.BaseId && shop?.Kind != Kind.Shop) return;
        if (shop == null && Find(t.BaseId) == null) return;
        var offers = shop?.Offers ?? t.Shop;
        if (c.Arg < 0 || c.Arg >= offers.Length || offers[c.Arg] is not { } offer) return;
        Entity? buyer = null;
        if (shop != null)
        {
            buyer = Near(shop.Pos, 3.5f).Where(e => e.Team == c.Team && e.Kind is Kind.Hero or Kind.Unit).OrderBy(e => e.Kind == Kind.Hero ? 0 : 1).ThenBy(e => e.Id).FirstOrDefault(e => e.Team == c.Team);
            if (buyer == null) { Say(c.Team, "Move a unit to the shop first"); return; }
        }
        if (t.Carbon < offer.Carbon || t.Silicon < offer.Silicon) { Say(c.Team, "Not enough resources"); return; }
        t.Carbon -= offer.Carbon; t.Silicon -= offer.Silicon;
        offers[c.Arg] = null;
        if (buyer == null) t.Modules[offer.Module.Uid] = new Owned(offer.Module);
        else if (HasRoom(buyer)) buyer.Carried.Add(offer.Module);
        else DropItem(offer.Module, buyer.Pos);
    }
}
