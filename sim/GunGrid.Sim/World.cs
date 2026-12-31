using System.Numerics;

namespace GunGrid.Sim;

public sealed class WorldOptions
{
    public ulong Seed { get; init; } = 1;
    /// <summary>Small flat map with no bases or economy, for testing designs.</summary>
    public bool Arena { get; init; }
    /// <summary>Factor on all damage each side deals: the difficulty setting.</summary>
    public float[] DamageBoost { get; init; } = [1, 1];
}

/// <summary>The whole game state and its rules. Advance it with Step(); change it only through Submit().</summary>
public sealed partial class World
{
    public const int TicksPerSecond = 30;
    public const float Dt = 1f / TicksPerSecond;
    public const int Neutral = 2;
    public const int MaxCap = 200;

    public readonly WorldOptions Options;
    public readonly Map Map;
    public readonly Paths Paths;
    public readonly List<Entity> Entities = [];
    readonly Dictionary<int, Entity> _byId = [];
    public readonly Team[] Teams = [new() { Index = 0 }, new() { Index = 1 }];
    public readonly List<Projectile> Projectiles = [];
    public readonly List<SimEvent> Events = [];
    public readonly DropPool Loot;
    readonly DropPool _shopPool, _roguePool;
    readonly Rng _combat, _setup, _flyerLuck;
    bool _flyerOffered;
    readonly List<Command> _inbox = [];
    int _nextId = 1, _nextModule = 1, _nextDesign = 1, _rogueCursor, _restocks;
    public int Tick { get; private set; }
    /// <summary>-1 while playing, else the winning team; 2 is a draw.</summary>
    public int Winner { get; private set; } = -1;
    /// <summary>The team that gave up, or -1.</summary>
    public int Surrendered { get; private set; } = -1;
    public float Seconds => Tick * Dt;

    public World(WorldOptions options)
    {
        Options = options;
        Map = options.Arena ? Map.Arena() : Map.CeresCut();
        Paths = new Paths(Map);
        _combat = new Rng(options.Seed ^ 0xC0);
        _setup = new Rng(options.Seed ^ 0x5E);
        _flyerLuck = new Rng(options.Seed ^ 0xF1);
        Loot = new DropPool(options.Seed ^ 0x100);
        _shopPool = new DropPool(options.Seed ^ 0x5409);
        _roguePool = new DropPool(options.Seed ^ 0x9061);
        _buckets = new List<Entity>[(Map.Size / BucketSize + 1) * (Map.Size / BucketSize + 1)];
        for (int i = 0; i < _buckets.Length; i++) _buckets[i] = [];
        foreach (var t in Teams) { t.Visible = new bool[Map.Size * Map.Size]; t.Explored = new bool[Map.Size * Map.Size]; }
        Setup();
        RebuildBuckets();
        UpdateVision();
    }

    public Entity? Find(int id) => _byId.GetValueOrDefault(id);
    /// <summary>Id the next new design will get. Two teams saving on the same tick can shift it, so callers must check.</summary>
    public int PeekDesignId => _nextDesign;
    public void Submit(Command c) => _inbox.Add(c);
    /// <summary>For observers such as the match log. They must not change anything.</summary>
    public event Action<Command>? Executing;
    public event Action<Entity>? Died;

    public void Step()
    {
        Events.Clear();
        foreach (var c in _inbox) { Executing?.Invoke(c); Execute(c); }
        _inbox.Clear();
        Tick++;
        if (Winner >= 0) return;

        for (int i = 0; i < Entities.Count; i++) { var e = Entities[i]; e.PrevPos = e.Pos; e.PrevFacing = e.Facing; }
        RebuildBuckets();
        if (Tick % 6 == 0) UpdateVision();

        int count = Entities.Count; // entities created this tick start acting next tick
        for (int i = 0; i < count; i++)
        {
            var e = Entities[i];
            if (!e.Alive) continue;
            StepStatus(e);
            if (!e.Alive) continue;
            if (e.IsBuilding && e.Kind != Kind.Turret) StepBuilding(e);
            if (e.CanLock) StepLock(e);
            if (e.Mounts.Length > 0 && e.Done) StepCombat(e);
            if (e.Mobile) StepOrders(e);
        }
        StepProjectiles();
        StepTeams();
        RemoveDead();
    }

    // ---------------------------------------------------------------- setup

    void Setup()
    {
        foreach (var s in Map.Spots.Where(s => s.Kind == "base").Select((s, i) => (s, i)))
        {
            var t = Teams[s.i];
            RollHero(t);
            if (Options.Arena) { t.Carbon = t.Silicon = 99999; t.CapMax = MaxCap; continue; }
            var b = AddBuilding(Kind.Base, t.Index, s.s.Pos, 4, 0, 0);
            t.BaseId = b.Id;
            t.Carbon = 300; t.Silicon = 120;
            var toCentre = Vector2.Normalize(new Vector2(Map.Size / 2f) - b.Pos);
            for (int i = 0; i < 5; i++) AddWorker(t.Index, b.Pos + new Vector2(toCentre.X * 3, (i - 2) * 0.9f * MathF.Sign(toCentre.X)));
            SpawnHero(t, b.Pos + toCentre * 4.5f);
            foreach (var id in new[] { "body_walk", "body_drive", "body_struct", "wpn_cannon", "wpn_cannon", "wpn_flame", "con_i2", "con_i3", "con_l", "pas_rate" }) Give(t, id, 77);
            t.CapMax = 20;
        }
        if (!Options.Arena)
            foreach (var s in Map.Spots)
                switch (s.Kind)
                {
                    case "carbon": case "silicon":
                        Add(new Entity { Kind = Kind.Resource, Team = Neutral, Pos = s.Pos, Hp = 1, MaxHp = 1, Radius = 0.7f, IsSilicon = s.Kind == "silicon", Amount = Map.Spots.Any(b => b.Kind == "base" && Vector2.Distance(b.Pos, s.Pos) < 12) ? 1500 : 2000 });
                        break;
                    case "chest":
                        Add(new Entity { Kind = Kind.Chest, Team = Neutral, Pos = s.Pos, Hp = 1, MaxHp = 1, Radius = 0.45f, Tier = s.Tier });
                        SpawnGuards(s.Pos, s.Tier);
                        break;
                    case "shop":
                        var shop = AddBuilding(Kind.Shop, Neutral, s.Pos, 2, 0, 0);
                        shop.Offers = new Offer?[4];
                        break;
                }
        Restock();
    }

    /// <summary>Both heroes get the same three multipliers in a random order, so they differ without one being better.</summary>
    void RollHero(Team t)
    {
        var m = new List<float> { 1.3f, 1.1f, 0.9f };
        _setup.Shuffle(m);
        (t.HeroHp, t.HeroDamage, t.HeroSpeed) = (m[0], m[1], 1 + (m[2] - 1) * 0.6f);
        t.HeroDesign = new Design(4, [new Placement(Module.Create(0, ModuleDb.Get("body_hero"), _setup), 1, 1, 0)], "Hero") { Id = -1, Serial = t.Plans.Count + 1 };
        AddPlan(t, t.HeroDesign);
    }

    /// <summary>Gives a team a module directly. Both teams get identical rolls for the same salt and id.</summary>
    public Module Give(Team t, string id, ulong salt)
    {
        ulong h = 1469598103934665603UL ^ salt ^ Options.Seed;
        foreach (char ch in id) h = (h ^ ch) * 1099511628211UL;
        h += (ulong)t.Modules.Values.Count(o => o.Module.Def.Id == id);
        var m = Module.Create(_nextModule++, ModuleDb.Get(id), new Rng(h));
        t.Modules[m.Uid] = new Owned(m);
        return m;
    }

    void SpawnGuards(Vector2 at, int tier)
    {
        int n = tier switch { 1 => 2, 2 => 3, _ => 4 };
        for (int i = 0; i < n; i++)
        {
            // Mirrored like the map, so both sides face the same camps.
            float a = i * MathF.Tau / n + 0.6f + (at.Y > at.X ? 0 : MathF.PI);
            var pos = at + new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * 1.7f;
            var e = SpawnUnit(Neutral, Guards.For(tier, i), pos, a);
            e.Home = pos;
            e.Sight = 6; // guards mind their chest, not the whole valley
            e.DamageMul = tier switch { 1 => 0.55f, 2 => 0.8f, _ => 1.1f };
            e.MaxHp = e.Hp = e.MaxHp * (tier switch { 1 => 0.6f, 2 => 1.1f, _ => 1.8f });
        }
    }

    // ---------------------------------------------------------------- creation

    Entity Add(Entity e)
    {
        e.Id = _nextId++;
        e.PrevPos = e.Pos; e.PrevFacing = e.Facing; e.Waypoint = e.Pos;
        Entities.Add(e);
        _byId[e.Id] = e;
        return e;
    }

    public Tally TallyOf(int team, int design)
    {
        var t = Teams[team];
        if (!t.Tallies.TryGetValue(design, out var k)) t.Tallies[design] = k = new() { Name = design == -1 ? "Hero" : design == 0 ? "other" : t.Designs.TryGetValue(design, out var d) ? d.Name : $"#{design}" };
        if (t.Designs.TryGetValue(design, out var now)) { k.Name = now.Name; k.Cost = now.Stats.Carbon + now.Stats.Silicon; }
        return k;
    }

    void AddPlan(Team t, Design d) => t.Plans.Add(new(d, Tick, new() { Name = d.Name, Cost = d.Stats.Carbon + d.Stats.Silicon }));

    /// <summary>Results of one saved version. Null for designs that were never saved, and in the arena, where either side may field any design.</summary>
    Tally? PlanTally(int team, int serial) => !Options.Arena && serial > 0 && serial <= Teams[team].Plans.Count ? Teams[team].Plans[serial - 1].Tally : null;

    /// <summary>Resources spent on an entity.</summary>
    public static int ValueOf(Entity e) => e.Kind switch { Kind.Worker => WorkerCost, Kind.Depot => 80, Kind.Factory => 120 + (e.Tier > 1 ? 400 : 0) + (e.Tier > 2 ? 700 : 0), Kind.Hero => 150, Kind.Unit or Kind.Turret => e.Design!.Stats.Carbon + e.Design.Stats.Silicon, _ => 0 };

    public Entity SpawnUnit(int team, Design d, Vector2 pos, float facing = 0, bool copy = false)
    {
        var e = Add(new Entity { Kind = Kind.Unit, Team = team, Pos = pos, Home = pos, Facing = facing, IsCopy = copy });
        ApplyDesign(e, d);
        e.Hp = e.MaxHp; e.Shield = e.MaxShield;
        if (team < Neutral) foreach (var id in d.Placements.Select(p => p.Def.Id).Distinct()) Teams[team].Fielded[id] = Teams[team].Fielded.GetValueOrDefault(id) + 1;
        if (team < Neutral && !Options.Arena) { TallyOf(team, d.Id).Built++; if (PlanTally(team, d.Serial) is { } k) k.Built++; }
        return e;
    }

    void ApplyDesign(Entity e, Design d)
    {
        var s = d.Stats;
        e.Design = d; e.Body = s.Body; e.MaxHp = s.MaxHp; e.MaxShield = s.MaxShield; e.Speed = s.Speed; e.TurnRate = s.TurnRate;
        e.Radius = s.Radius; e.Cap = s.Cap; e.Stealth = s.Stealth; e.DetectRange = s.DetectRange;
        e.ReplicateSeconds = e.IsCopy ? 0 : s.ReplicateSeconds; e.ReplicateTimer = e.ReplicateSeconds;
        SetMounts(e, s.Mounts); e.AimDir = -1;
        e.CanLock = s.Anchor; e.LockWanted = false; e.LockProgress = 0;
        e.Sight = (s.Body == BodyType.Flying ? 10 : 9) + s.SightBonus; e.SeesUp = s.SeesUp;
    }

    Entity SpawnHero(Team t, Vector2 pos)
    {
        var e = Add(new Entity { Kind = Kind.Hero, Team = t.Index, Pos = pos, Home = pos });
        t.HeroId = e.Id; e.Groups = t.HeroGroups;
        EquipHeroStats(t, e);
        e.Hp = e.MaxHp; e.Shield = e.MaxShield;
        return e;
    }

    void EquipHeroStats(Team t, Entity e)
    {
        float frac = e.MaxHp > 0 ? e.Hp / e.MaxHp : 1;
        ApplyDesign(e, t.HeroDesign);
        if (PlanTally(t.Index, t.HeroDesign.Serial) is { } k) k.Built++;
        e.MaxHp *= t.HeroHp; e.Speed *= t.HeroSpeed; e.DamageMul = t.HeroDamage;
        e.Hp = e.MaxHp * frac; e.Shield = Math.Min(e.Shield, e.MaxShield);
        e.Cap = 0; e.Sight = 10 + t.HeroDesign.Stats.SightBonus;
        var side = new Mount { Def = ModuleDb.Get("wpn_cannon"), Placement = -1, Dir = 0, Damage = 9, Cooldown = 0.6f, Range = 5, ProjSpeed = 13, Arc = 180 };
        // Passives on the frame itself serve the built-in gun too.
        foreach (var q in t.HeroDesign.BodyPassives) side.Add(q, t.HeroDesign.HasWeaponFacing(2));
        side.Finish();
        SetMounts(e, [.. e.Mounts, side]);
    }

    static void SetMounts(Entity e, Mount[] mounts)
    {
        e.Mounts = e.FreeMounts = mounts;
        e.LockedMounts = [.. mounts.Select(m => m.Boosted(LockDamage, LockRange))];
        e.Cooldowns = new float[mounts.Length];
    }

    Entity AddWorker(int team, Vector2 pos) => Add(new Entity
    {
        Kind = Kind.Worker, Team = team, Pos = pos, Home = pos, Hp = 45, MaxHp = 45, Speed = 3.2f, TurnRate = 8, Radius = 0.3f, Sight = 6, Body = BodyType.Walking,
    });

    Entity AddBuilding(Kind kind, int team, Vector2 centre, int size, int tier, float buildTime)
    {
        int x = (int)MathF.Round(centre.X - size / 2f), y = (int)MathF.Round(centre.Y - size / 2f);
        float hp = kind switch { Kind.Base => 1800, Kind.Depot => 800, Kind.Factory => 700 + 250 * tier, _ => 1 };
        var e = Add(new Entity
        {
            Kind = kind, Team = team, Pos = new(x + size / 2f, y + size / 2f), Hp = hp, MaxHp = hp, Radius = size * 0.5f, Footprint = size, Tier = tier,
            Body = BodyType.Structure, Sight = 9, BuildLeft = buildTime, BuildTotal = buildTime,
        });
        if (buildTime > 0) e.Hp = hp * 0.2f;
        Map.Occupy(x, y, size, e.Id);
        // Move anyone standing on the site out of the way.
        foreach (var n in Entities)
            if (n.Mobile && n.Body != BodyType.Flying && Map.Occupied[Map.IndexOf(n.Pos)] == e.Id)
                n.Pos = FreeSpot(e.Pos + Vector2.Normalize(n.Pos - e.Pos + new Vector2(0.01f, 0.02f)) * (size * 0.7f), n.Radius, n.Body);
        return e;
    }

    Entity AddTurret(int team, Design d, Vector2 pos, float buildTime, bool copy = false)
    {
        var b = AddBuilding(Kind.Turret, team, pos, 2, 0, buildTime);
        b.IsCopy = copy;
        ApplyDesign(b, d);
        TallyOf(team, d.Id).Built++; if (PlanTally(team, d.Serial) is { } k) k.Built++;
        b.Hp = b.MaxHp * (buildTime > 0 ? 0.2f : 1); b.Radius = 1; b.Facing = AngleTo(b.Pos, new(Map.Size / 2f));
        return b;
    }

    void RemoveDead()
    {
        bool any = false;
        for (int i = 0; i < Entities.Count; i++)
        {
            var e = Entities[i];
            if (e.Alive) continue;
            any = true;
            Died?.Invoke(e);
            if (e.IsBuilding) Map.Release(e.Id);
            _byId.Remove(e.Id);
            foreach (var m in e.Carried) DropItem(m, e.Pos);
            if (e.HitByTeam is 0 or 1 && e.Targetable && e.HitByTeam != e.Team) { var k = TallyOf(e.HitByTeam, e.HitByDesign); k.Kills++; k.KillValue += ValueOf(e); if (PlanTally(e.HitByTeam, e.HitByPlan) is { } v) { v.Kills++; v.KillValue += ValueOf(e); } }
            if (e.Team >= Neutral || !e.Targetable) continue;
            var t = Teams[e.Team];
            if (e.Kind is Kind.Unit or Kind.Hero or Kind.Turret) { TallyOf(e.Team, e.Design?.Id ?? 0).Lost++; if (PlanTally(e.Team, e.Design?.Serial ?? 0) is { } v) v.Lost++; }
            if (e.Kind == Kind.Unit) t.UnitsLost++;
            if (e.Kind == Kind.Hero) { t.HeroId = 0; t.HeroGroups = e.Groups & -e.Groups; t.HeroDeaths++; Say(t.Index, "Your hero has fallen"); }
            if (e.Kind == Kind.Base && !Options.Arena) Winner = Winner < 0 ? 1 - e.Team : Neutral;
        }
        if (any) Entities.RemoveAll(e => !e.Alive);
    }

    void DropItem(Module m, Vector2 near)
    {
        for (int i = 0; i < 12; i++)
        {
            float a = i * 2.4f, r = 0.5f + i * 0.1f;
            var p = near + new Vector2(SimMath.Cos(a), SimMath.Sin(a)) * r;
            if (!Map.Passable((int)p.X, (int)p.Y, BodyType.Walking) || !Map.LineClear(near, p, BodyType.Walking)) continue;
            if (Entities.Any(e => e.Kind == Kind.Item && Vector2.DistanceSquared(e.Pos, p) < 0.16f)) continue;
            near = p;
            break;
        }
        Add(new Entity { Kind = Kind.Item, Team = Neutral, Pos = near, Hp = 1, MaxHp = 1, Radius = 0.25f, Item = m });
    }

    void Say(int team, string text) => Events.Add(new(EventType.Message, default, default, 0, team, 0, text));

    // ---------------------------------------------------------------- space and vision

    const int BucketSize = 2;
    readonly List<Entity>[] _buckets;
    int BucketsAcross => Map.Size / BucketSize + 1;

    void RebuildBuckets()
    {
        foreach (var b in _buckets) b.Clear();
        foreach (var e in Entities)
            if (e.Alive) _buckets[Math.Clamp((int)e.Pos.Y / BucketSize, 0, BucketsAcross - 1) * BucketsAcross + Math.Clamp((int)e.Pos.X / BucketSize, 0, BucketsAcross - 1)].Add(e);
    }

    readonly List<Entity> _query = [];
    /// <summary>Entities whose centre lies within r plus their own radius. The list is reused by the next call.</summary>
    List<Entity> Near(Vector2 p, float r)
    {
        _query.Clear();
        float pad = r + 2;
        int x0 = Math.Max(0, (int)(p.X - pad) / BucketSize), x1 = Math.Min(BucketsAcross - 1, (int)(p.X + pad) / BucketSize);
        int y0 = Math.Max(0, (int)(p.Y - pad) / BucketSize), y1 = Math.Min(BucketsAcross - 1, (int)(p.Y + pad) / BucketSize);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
                foreach (var e in _buckets[y * BucketsAcross + x])
                {
                    float d = r + e.Radius;
                    if (e.Alive && Vector2.DistanceSquared(e.Pos, p) <= d * d) _query.Add(e);
                }
        return _query;
    }

    void UpdateVision()
    {
        foreach (var t in Teams) Array.Clear(t.Visible);
        foreach (var e in Entities) e.DetectedBy = 0;
        int n = Map.Size;
        foreach (var e in Entities)
        {
            if (e.Team >= Neutral || !e.Alive) continue;
            var t = Teams[e.Team];
            float s = e.Done ? e.Sight : 3;
            int h = e.Body == BodyType.Flying ? 9 : Map.HeightAt(e.Pos);
            int x0 = Math.Max(0, (int)(e.Pos.X - s)), x1 = Math.Min(n - 1, (int)(e.Pos.X + s));
            int y0 = Math.Max(0, (int)(e.Pos.Y - s)), y1 = Math.Min(n - 1, (int)(e.Pos.Y + s));
            bool seesUp = e.SeesUp || Map.TerrainAt(e.Pos) == Terrain.Ramp;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    float dx = x + .5f - e.Pos.X, dy = y + .5f - e.Pos.Y;
                    int i = y * n + x;
                    if (dx * dx + dy * dy > s * s || (Map.Height[i] > h && !seesUp)) continue;
                    t.Visible[i] = t.Explored[i] = true;
                }
            if (e.DetectRange > 0)
                foreach (var o in Near(e.Pos, e.DetectRange)) if (o.Stealth) o.DetectedBy |= 1 << e.Team;
        }
    }

    public bool CanSee(int team, Entity e)
    {
        if (e.Team == team) return true;
        if (e.Cloaked(Tick) && (team >= Neutral || (e.DetectedBy & (1 << team)) == 0)) return false;
        return team >= Neutral || Options.Arena || Teams[team].Visible[Map.IndexOf(e.Pos)];
    }

    // ---------------------------------------------------------------- hash

    /// <summary>Fingerprint of the state, for checking that identical inputs give identical games.</summary>
    public ulong Hash()
    {
        ulong h = 14695981039346656037UL;
        void Mix(int v) => h = (h ^ (uint)v) * 1099511628211UL;
        Mix(Tick);
        foreach (var e in Entities)
        {
            Mix(e.Id); Mix(BitConverter.SingleToInt32Bits(e.Pos.X)); Mix(BitConverter.SingleToInt32Bits(e.Pos.Y));
            Mix(BitConverter.SingleToInt32Bits(e.Hp)); Mix(BitConverter.SingleToInt32Bits(e.Facing));
        }
        foreach (var p in Projectiles) { Mix(BitConverter.SingleToInt32Bits(p.Pos.X)); Mix(BitConverter.SingleToInt32Bits(p.Pos.Y)); }
        foreach (var t in Teams) { Mix(t.Carbon); Mix(t.Silicon); Mix(t.LootCursor); Mix(t.Modules.Count); }
        return h ^ _combat.State;
    }
}

/// <summary>Fixed designs for the Rogues guarding chests.</summary>
public static class Guards
{
    static Placement P(string id, int x, int y, int rot = 0)
    {
        var d = ModuleDb.Get(id);
        return new(d.Kind == ModuleKind.Connector ? new Module(0, d, d.Edges) : Module.Create(0, d, new Rng(1)), x, y, rot);
    }

    static readonly Design[][] Sets =
    [
        [
            new(4, [P("body_walk", 1, 2), P("wpn_cannon", 1, 1)], "Stray"),
            new(4, [P("body_walk", 1, 2), P("wpn_flame", 1, 1)], "Scorcher"),
        ],
        [
            new(4, [P("body_drive", 1, 2), P("wpn_cannon", 1, 1), P("wpn_acid", 2, 2, 1), P("wpn_acid", 0, 2, 3)], "Spitter"),
            new(4, [P("body_walk", 1, 2), P("con_i2", 1, 1), P("wpn_ice", 1, 0), P("wpn_cannon", 2, 0), P("pas_rate", 3, 1)], "Froster"),
            new(4, [P("body_fly", 1, 2), P("con_i2", 1, 1), P("wpn_flak", 1, 0), P("wpn_cannon", 2, 0)], "Harrier"),
        ],
        [
            new(6, [P("body_drive", 2, 3), P("con_i4", 1, 2), P("wpn_ap", 1, 1), P("wpn_cannon", 2, 1), P("wpn_cannon", 3, 1), P("wpn_ap", 4, 1), P("pas_shield", 4, 3), P("pas_chain", 0, 2)], "Overlord"),
            new(6, [P("body_walk", 2, 3), P("con_i3", 2, 2), P("wpn_flame", 2, 1), P("wpn_flame", 3, 1), P("wpn_flame", 4, 1), P("pas_shield", 3, 3), P("pas_range", 5, 2)], "Purifier"),
        ],
    ];

    public static Design For(int tier, int i) { var s = Sets[tier - 1]; return s[i % s.Length]; }
    public static IEnumerable<Design> All => Sets.SelectMany(s => s);
}
