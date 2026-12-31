using System.Numerics;

namespace GunGrid.Sim.Tests;

public class SecondPassTests
{
    static World New(ulong seed = 1, bool arena = false) => new(new WorldOptions { Seed = seed, Arena = arena });
    static void Run(World w, float seconds, Action? each = null) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) { each?.Invoke(); w.Step(); } }
    static List<Entity> Workers(World w, int team = 0) => [.. w.Entities.Where(e => e.Kind == Kind.Worker && e.Team == team)];
    static void Do(World w, CommandType type, int[] units, float x = 0, float y = 0, string? text = null, int arg = 0, int target = 0, bool queue = false)
        => w.Submit(new Command { Type = type, Team = 0, Units = units, X = x, Y = y, Text = text, Arg = arg, Target = target, Queue = queue });
    static void Rich(World w) => w.Teams[0].Carbon = w.Teams[0].Silicon = 20000;
    /// <summary>Lets a team know the whole map, for tests that are not about fog.</summary>
    static void Explore(World w) => Array.Fill(w.Teams[0].Explored, true);
    static List<Entity> Nodes(World w, Vector2 near, float r) => [.. w.Entities.Where(e => e.Kind == Kind.Resource && Vector2.Distance(e.Pos, near) < r)];

    [Fact]
    public void OneWorkerBuildsAQueueOfDepots()
    {
        var w = New(); Rich(w);
        var one = Workers(w)[0];
        // Ordered to gather by hand first: queued building must not wait for that to end.
        Do(w, CommandType.Gather, [one.Id], target: w.Entities.First(e => e.Kind == Kind.Resource && Vector2.Distance(e.Pos, one.Pos) < 15).Id);
        Run(w, 1);
        foreach (var x in new[] { 16, 19, 22 }) Do(w, CommandType.Build, [one.Id], x - 2, 54, "depot", queue: true);
        w.Step();
        Assert.Equal(OrderType.Build, one.Order.Type);
        Assert.Equal(2, one.Queue.Count);
        Run(w, 50);
        Assert.Equal(3, w.Entities.Count(e => e.Kind == Kind.Depot && e.Done));
    }

    [Fact]
    public void QueuedBuildsAreSharedAndDoNotOverlap()
    {
        var w = New(); Rich(w);
        int[] three = [.. Workers(w).Take(3).Select(e => e.Id)];
        foreach (var x in new[] { 14, 17, 20 }) Do(w, CommandType.Build, three, x, 54, "depot", queue: true);
        Do(w, CommandType.Build, three, 17, 54, "depot", queue: true); // same place again
        w.Step();
        Assert.All(three, id => Assert.Equal(OrderType.Build, w.Find(id)!.Order.Type));
        Assert.Equal(0, three.Sum(id => w.Find(id)!.Queue.Count));
    }

    [Fact]
    public void ABuilderWaitsForMoney()
    {
        var w = New();
        w.Teams[0].Carbon = 0;
        foreach (var other in Workers(w).Skip(1)) Do(w, CommandType.Hold, [other.Id]);
        Do(w, CommandType.Build, [Workers(w)[0].Id], 14, 54, "depot");
        Run(w, 10);
        Assert.DoesNotContain(w.Entities, e => e.Kind == Kind.Depot);
        w.Teams[0].Carbon = 100;
        Run(w, 1);
        Assert.Contains(w.Entities, e => e.Kind == Kind.Depot);
    }

    [Fact]
    public void NothingIsBuiltAgainstAResourceNode()
    {
        var w = New();
        var node = Nodes(w, w.Find(w.Teams[0].BaseId)!.Pos, 9)[0];
        for (int dx = -3; dx <= 3; dx++) Assert.NotNull(w.BuildProblem(0, "depot", node.Pos + new Vector2(dx, 0)));
        Assert.Null(w.BuildProblem(0, "depot", new Vector2(15, 54)));
    }

    [Fact]
    public void FourWorkersPerNodeAndTheRestWaitAtHome()
    {
        var w = New(); Explore(w);
        var home = w.Find(w.Teams[0].BaseId)!;
        w.Teams[0].Carbon = 5000;
        for (int i = 0; i < 15; i++) { Do(w, CommandType.TrainWorker, []); Run(w, 11.5f); }
        Run(w, 10);
        var workers = Workers(w);
        Assert.Equal(20, workers.Count);
        foreach (var n in w.Entities.Where(e => e.Kind == Kind.Resource)) Assert.True(workers.Count(e => e.Order.Type == OrderType.Gather && e.Order.Target == n.Id) <= World.NodeSlots);
        var idle = workers.Where(e => e.Order.Type == OrderType.Idle).ToList();
        Assert.Equal(8, idle.Count); // three nodes take twelve
        Assert.All(idle, e => Assert.True(Vector2.Distance(e.Pos, home.Pos) < 6));
        // Ordering one more to a full site is refused.
        var texts = new List<string>();
        Do(w, CommandType.Gather, [idle[0].Id], target: Nodes(w, home.Pos, 9)[0].Id);
        w.Step();
        Assert.Contains(w.Events, e => e.Text?.Contains("full") == true);
    }

    [Fact]
    public void WorkersIgnoreNodesTheyHaveNotSeen()
    {
        var w = New();
        var t = w.Teams[0];
        var far = w.Entities.First(e => e.Kind == Kind.Resource && !t.Explored[w.Map.IndexOf(e.Pos)]);
        Do(w, CommandType.Gather, [Workers(w)[0].Id], target: far.Id);
        w.Step();
        Assert.NotEqual(far.Id, Workers(w)[0].Order.Target);
        foreach (var n in Nodes(w, w.Find(t.BaseId)!.Pos, 9)) n.Amount = 0;
        Explore(w);
        Run(w, 40);
        // Mined out, but nobody runs off to another site: they keep digging here for a trickle.
        Assert.All(Workers(w), e => Assert.True(Vector2.Distance(e.Pos, w.Find(t.BaseId)!.Pos) < 12));
        Assert.InRange(t.Gathered, 5, 60);
    }

    [Fact]
    public void ABuilderStaysAtTheOutpostAndBothResourcesAreMined()
    {
        var w = New(); Rich(w); Explore(w);
        foreach (var g in w.Entities) if (g.Team == World.Neutral && g.Kind == Kind.Unit) g.Hp = 0;
        w.Step();
        int[] ids = [.. Workers(w).Take(4).Select(e => e.Id)];
        Assert.Null(w.BuildProblem(0, "depot", new Vector2(9, 35)));
        Do(w, CommandType.Move, ids, 9, 37);
        Run(w, 14);
        Do(w, CommandType.Build, [ids[0]], 9, 35, "depot");
        Run(w, 25);
        Assert.Contains(w.Entities, e => e.Kind == Kind.Depot && e.Done);
        Do(w, CommandType.Move, ids, 9, 37);
        Run(w, 8);
        // Watched over time, because a worker is briefly idle between trips.
        var mined = ids.ToDictionary(id => id, _ => new HashSet<int>());
        Run(w, 20, () => { foreach (int id in ids) if (w.Find(id)!.Order is { Type: OrderType.Gather } o) mined[id].Add(o.Target); });
        Assert.All(mined.Values, m => Assert.NotEmpty(m));
        var targets = mined.Values.SelectMany(m => m).Distinct().Select(id => w.Find(id)!).ToList();
        Assert.All(targets, n => Assert.True(Vector2.Distance(n.Pos, new(4, 35)) < 6));
        Assert.Contains(targets, n => n.IsSilicon);
        Assert.Contains(targets, n => !n.IsSilicon);
    }

    [Fact]
    public void BothSidesGatherAlike()
    {
        // The map is mirrored, so rounding a position down favours one side. This once gave side 1 ten percent more income.
        var w = New();
        Run(w, 180);
        Assert.InRange(w.Teams[1].Gathered / (float)w.Teams[0].Gathered, 0.97f, 1.03f);
    }

    [Fact]
    public void RampsOpenSidewaysOnlyInTheirLowerHalf()
    {
        // The ramp at x 22-24, y 57-61 climbs from x 25 (low) to x 21 (high). Its south edge borders low ground.
        var m = Map.CeresCut();
        Assert.True(m.CanStep(24, 62, 24, 61, BodyType.Walking));
        Assert.False(m.CanStep(23, 62, 23, 61, BodyType.Walking));
        Assert.False(m.CanStep(22, 62, 22, 61, BodyType.Walking));
        Assert.False(m.CanStep(22, 61, 22, 62, BodyType.Driving)); // nor jump off
        Assert.True(m.LineClear(new(26.5f, 59.5f), new(20.5f, 59.5f), BodyType.Driving));
        Assert.True(m.CanStep(22, 62, 22, 61, BodyType.Flying));
    }

    [Fact]
    public void TheHeroQueuesBehindAWorker()
    {
        var w = New(); Rich(w);
        var t = w.Teams[0]; var hall = w.Find(t.BaseId)!;
        foreach (var e in Workers(w)) Do(w, CommandType.Hold, [e.Id]); // no income, so the sums are exact
        w.Find(t.HeroId)!.Hp = 0; w.Step();
        int before = t.Carbon;
        Do(w, CommandType.TrainWorker, []); Do(w, CommandType.Resurrect, []); Do(w, CommandType.Resurrect, []);
        w.Step();
        Assert.Equal([0, World.HeroJob], hall.Production);
        var (c, _) = w.ResurrectCost(t);
        Assert.Equal(before - World.WorkerCost - c, t.Carbon);
        Run(w, 12); Assert.Equal(0, t.HeroId); Assert.True(hall.Progress > 0);
        Do(w, CommandType.CancelQueue, [hall.Id], arg: 0); w.Step();
        Assert.Equal(before - World.WorkerCost, t.Carbon);
        Do(w, CommandType.Resurrect, []); Run(w, 16);
        Assert.NotEqual(0, t.HeroId);
    }

    [Fact]
    public void FactoriesUpgradeAndOnlyThatWay()
    {
        var w = New(); Rich(w);
        var one = Workers(w)[0].Id;
        Do(w, CommandType.Build, [one], 16, 60, "factory3"); w.Step();
        Assert.NotEqual(OrderType.Build, w.Find(one)!.Order.Type);
        Do(w, CommandType.Build, [one], 16, 60, "factory1"); Run(w, 25);
        var f = w.Entities.Single(e => e.Kind == Kind.Factory);
        int before = w.Teams[0].Carbon;
        Do(w, CommandType.Upgrade, [f.Id]); w.Step();
        Assert.Equal(before - 250, w.Teams[0].Carbon);
        Do(w, CommandType.CancelQueue, [f.Id], arg: -1); w.Step();
        Assert.Equal(before, w.Teams[0].Carbon);
        Do(w, CommandType.Upgrade, [f.Id]); Run(w, 41); Assert.Equal(2, f.Tier);
        Do(w, CommandType.Upgrade, [f.Id]); Run(w, 61); Assert.Equal(3, f.Tier);
        Do(w, CommandType.Upgrade, [f.Id]); w.Step(); Assert.Equal(0, f.UpgradeLeft);
    }

    [Fact]
    public void BuildTimeGrowsWithModules()
    {
        var small = Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1));
        var large = Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1), Make.At("con_i2", 1, 3), Make.At("pas_rate", 0, 3));
        Assert.Equal(10, small.Stats.BuildSeconds, 2);
        Assert.Equal(15, large.Stats.BuildSeconds, 2);
        Assert.Equal(ModuleKind.Body, large.BuildOrder[large.BuildStep(1)].Def.Kind);
        Assert.Equal(ModuleKind.Connector, large.BuildOrder[large.BuildStep(7)].Def.Kind);
        Assert.Equal(ModuleKind.Passive, large.BuildOrder[large.BuildStep(14.9f)].Def.Kind);
    }

    [Fact]
    public void CopiesNameTheirParent()
    {
        var w = New(1, arena: true);
        var p = w.SpawnUnit(0, Make.D(4, Make.At("body_walk", 1, 1), Make.At("pas_replicate", 1, 2)), new Vector2(18, 18));
        int parent = 0;
        Run(w, 41, () => { foreach (var e in w.Events) if (e.Type == EventType.Produced) parent = e.Parent; });
        Assert.Equal(p.Id, parent);
    }

    [Fact]
    public void ReturnBringsLootHome()
    {
        var w = New();
        var t = w.Teams[0]; var hero = w.Find(t.HeroId)!;
        hero.Pos = new(18, 58);
        hero.Carried.Add(Make.Mod("pas_rate"));
        int before = t.Modules.Count;
        Do(w, CommandType.Return, [hero.Id]);
        Run(w, 6);
        Assert.Empty(hero.Carried);
        Assert.Equal(before + 1, t.Modules.Count);
    }

    // ---------------------------------------------------------------- passives, measured in fights

    static Design Walker(string gun, params string[] passives)
    {
        var p = new List<Placement> { Make.At("body_walk", 2, 3), Make.At("con_i4", 1, 2), Make.At(gun, 2, 1) };
        var spots = new[] { (0, 2), (5, 2), (1, 3), (3, 3), (4, 3) };
        for (int i = 0; i < passives.Length; i++) p.Add(Make.At(passives[i], spots[i].Item1, spots[i].Item2));
        var d = Make.D(6, [.. p]);
        Assert.Null(d.Error);
        return d;
    }

    static Entity Dummy(World w, float x, float y, string body = "body_walk")
    {
        var e = w.SpawnUnit(1, Make.D(4, Make.At(body, 1, 2)), new Vector2(x, y));
        e.MaxHp = e.Hp = 1e6f; e.Speed = 0;
        return e;
    }

    /// <summary>Damage a design does to a row of still targets, the first of them at the given distance.</summary>
    static float Damage(Design d, float distance, float seconds = 20, int targets = 1, bool hold = true)
    {
        var w = New(3, arena: true);
        var u = w.SpawnUnit(0, d, new Vector2(12, 14));
        var foes = Enumerable.Range(0, targets).Select(i => Dummy(w, 12 + distance + i * 1.1f, 14)).ToList();
        if (hold) Do(w, CommandType.Hold, [u.Id]);
        Run(w, seconds);
        return foes.Sum(f => f.MaxHp - f.Hp);
    }

    [Theory]
    [InlineData("pas_multi", 1.3f)] [InlineData("pas_rate", 1.3f)] [InlineData("pas_velocity", 1.1f)] [InlineData("pas_crit", 1.15f)]
    public void DamagePassivesRaiseDamage(string passive, float atLeast)
    {
        float plain = Damage(Walker("wpn_cannon"), 3, 40), better = Damage(Walker("wpn_cannon", passive), 3, 40);
        Assert.True(better > plain * atLeast, $"{passive}: {plain} to {better}");
    }

    [Theory]
    [InlineData("wpn_cannon", 7f)] [InlineData("wpn_flame", 4.1f)] [InlineData("wpn_acid", 6f)] [InlineData("wpn_ice", 6.6f)] [InlineData("wpn_ap", 9f)] [InlineData("wpn_flak", 8.5f)] [InlineData("wpn_arty", 12.5f)]
    public void RangeExtenderReachesFurther(string gun, float distance)
    {
        Assert.Equal(0, Damage(Walker(gun), distance));
        Assert.True(Damage(Walker(gun, "pas_range"), distance) > 0);
    }

    static float StandOff(Design d, CommandType order, float from = 24)
    {
        var w = New(1, arena: true);
        var u = w.SpawnUnit(0, d, new Vector2(8, 14)); var foe = Dummy(w, from, 14);
        Do(w, order, [u.Id], from, 14, target: foe.Id);
        Run(w, 14);
        return Vector2.Distance(u.Pos, foe.Pos) - foe.Radius;
    }

    [Theory]
    [InlineData(CommandType.Attack)] [InlineData(CommandType.AttackMove)]
    public void UnitsCloseInUntilEveryGunOnTheFiringSideReaches(CommandType order)
    {
        // Two long guns and a flamer, all forward.
        var mixed = Make.D(6, Make.At("body_walk", 2, 3), Make.At("con_i4", 1, 2), Make.At("wpn_ap", 1, 1), Make.At("wpn_ap", 2, 1), Make.At("wpn_cannon", 3, 1), Make.At("wpn_flame", 4, 1));
        Assert.Null(mixed.Error);
        Assert.InRange(StandOff(mixed, order), 1.5f, mixed.Stats.Mounts.Min(m => m.Range));
        // A lone long gun keeps its distance, and so does one whose flamer points backwards.
        Assert.InRange(StandOff(Make.D(4, Make.At("body_walk", 1, 1), Make.At("wpn_ap", 1, 0)), order), 6, 7.5f);
        var rear = Make.D(4, Make.At("body_walk", 1, 1), Make.At("wpn_ap", 1, 0), Make.At("wpn_ap", 0, 1), Make.At("wpn_ap", 2, 1), Make.At("wpn_flame", 1, 2, 2));
        Assert.Null(rear.Error);
        Assert.InRange(StandOff(rear, order), 6, 7.5f);
    }

    [Fact]
    public void HoldingUnitsDoNotCloseIn()
    {
        var d = Make.D(6, Make.At("body_walk", 2, 3), Make.At("con_i4", 1, 2), Make.At("wpn_ap", 1, 1), Make.At("wpn_flame", 4, 1));
        Assert.InRange(StandOff(d, CommandType.Hold, 14), 5, 6.5f);
    }

    [Theory]
    [InlineData("wpn_cannon")] [InlineData("wpn_arty")]
    public void ChainArcsToNeighbours(string gun)
    {
        float plain = Damage(Walker(gun), 4.5f, 30, 4), chained = Damage(Walker(gun, "pas_chain"), 4.5f, 30, 4);
        Assert.True(chained > plain * 1.25f, $"{gun}: {plain} to {chained}");
    }

    [Theory]
    [InlineData("wpn_cannon")] [InlineData("wpn_arty")]
    public void HomingFindsMovingTargets(string gun)
    {
        float Moving(Design d)
        {
            var w = New(5, arena: true);
            w.SpawnUnit(0, d, new Vector2(12, 14)).Speed = 0;
            var foe = Dummy(w, 18, 11); foe.Speed = 4.5f;
            Run(w, 40, () => { if (w.Tick % 40 == 0) w.Submit(new Command { Type = CommandType.Move, Team = 1, Units = [foe.Id], X = 18, Y = w.Tick % 80 == 0 ? 11 : 17 }); });
            return foe.MaxHp - foe.Hp;
        }
        float plain = Moving(Walker(gun)), guided = Moving(Walker(gun, "pas_homing"));
        Assert.True(guided > plain * 1.1f, $"{gun}: {plain} to {guided}");
    }

    [Fact]
    public void PenetratorHitsTheWholeRowAndIgnoresShields()
    {
        Assert.True(Damage(Walker("wpn_cannon", "pas_pierce"), 3, 20, 3) > Damage(Walker("wpn_cannon"), 3, 20, 3) * 1.6f);
        float Hurt(Design d)
        {
            var w = New(1, arena: true);
            w.SpawnUnit(0, d, new Vector2(12, 14)).Speed = 0;
            var foe = w.SpawnUnit(1, Walker("wpn_cannon", "pas_shield"), new Vector2(15, 14)); foe.Speed = 0;
            Run(w, 3);
            return foe.MaxHp - foe.Hp;
        }
        Assert.Equal(0, Hurt(Walker("wpn_cannon")));
        Assert.True(Hurt(Walker("wpn_cannon", "pas_pierce")) > 0);
    }

    [Fact]
    public void CrossfireServoShieldSight()
    {
        Design Pair(bool link) => Make.D(4, [Make.At("body_walk", 1, 1), Make.At("wpn_cannon", 1, 0), Make.At("wpn_cannon", 1, 2, 2), .. link ? new[] { Make.At("pas_crossfire", 0, 1) } : []]);
        Assert.InRange(Damage(Pair(true), 3) / Damage(Pair(false), 3), 1.6f, 1.9f);
        var plain = Walker("wpn_cannon").Stats;
        Assert.True(Walker("wpn_cannon", "pas_servo").Stats.Speed > plain.Speed * 1.25f);
        Assert.Equal(70, Walker("wpn_cannon", "pas_shield").Stats.MaxShield);
        var w = New(1, arena: true);
        Assert.Equal(12, w.SpawnUnit(0, Walker("wpn_cannon", "pas_sight"), new Vector2(12, 14)).Sight);
    }

    [Fact]
    public void FramePassivesServeTheHeroesOwnGun()
    {
        var w = New();
        var t = w.Teams[0];
        int range = w.Give(t, "pas_range", 5).Uid;
        w.Submit(new Command { Type = CommandType.EquipHero, Team = 0, Layout = [new(range, 1, 0, 0)] });
        w.Step();
        Assert.Equal(6.5f, w.Find(t.HeroId)!.Mounts.Single().Range, 2);
    }

    [Fact]
    public void AnchorLocksForDamageAndNeedsAScoutForItsRange()
    {
        var d = Walker("wpn_ap", "pas_anchor", "pas_range"); // 7.5 x 1.3 x 1.4 = 13.6, sight 9
        var w = New(); // real map, with fog
        var u = w.SpawnUnit(0, d, new Vector2(36, 62));
        var foe = Dummy(w, 47.5f, 57);
        foreach (var g in w.Entities) if (g.Team == World.Neutral && g.Kind == Kind.Unit) g.Hp = 0;
        Do(w, CommandType.Lock, [u.Id], arg: 1);
        Run(w, 1); Assert.False(u.Locked);
        Run(w, 5); Assert.True(u.Locked);
        Assert.Equal(27 * 1.5f, u.Mounts[0].Damage, 1);
        Assert.Equal(foe.MaxHp, foe.Hp); // in range but unseen
        var scout = w.SpawnUnit(0, Make.D(4, Make.At("body_walk", 1, 2)), new Vector2(43, 60));
        var at = u.Pos;
        Run(w, 5);
        Assert.True(foe.Hp < foe.MaxHp);
        Assert.Equal(at, u.Pos);
        Do(w, CommandType.Move, [u.Id], 34, 64);
        Run(w, 5);
        Assert.False(u.Locked);
        Assert.True(Vector2.Distance(at, u.Pos) > 1);
        Assert.Equal(27, u.Mounts[0].Damage, 1);
        Assert.Contains("walker or rover", Make.D(4, Make.At("body_fly", 1, 2), Make.At("pas_anchor", 1, 1)).Error);
    }

    [Fact]
    public void AcidDisplayMatchesReality()
    {
        var d = Walker("wpn_acid");
        float real = Damage(d, 3, 40) / 40;
        Assert.InRange(d.Stats.DisplayDps(0) / real, 0.85f, 1.2f);
    }

    [Fact]
    public void PassivesThatDoNothingAreNamed()
    {
        Assert.Empty(Walker("wpn_cannon", "pas_range").Idle());
        Assert.Contains("opposite", Walker("wpn_cannon", "pas_crossfire").Idle().Single());
        // On the far side of the body the passive is on no connector that a gun is on.
        var apart = Make.D(6, Make.At("body_walk", 2, 3), Make.At("con_i2", 2, 2), Make.At("wpn_cannon", 1, 2, 3), Make.At("con_i2", 2, 4), Make.At("pas_range", 4, 4));
        Assert.True(apart.Error == null, apart.Error);
        Assert.Contains("reaches no gun", apart.Idle().Single());
    }

    // ---------------------------------------------------------------- high ground

    [Fact]
    public void BothBaseShopsOfferAFlyerByMinuteTwelve()
    {
        int early = 0;
        for (ulong seed = 1; seed <= 25; seed++)
        {
            var w = New(seed);
            string[] Offers(int team) => [.. w.Teams[team].Shop.Select(o => o!.Module.Def.Id)];
            int found = -1;
            for (int restock = 0; restock <= World.FlyerByRestock; restock++)
            {
                while (w.Tick < restock * World.RestockTicks) w.Step();
                Assert.Equal(Offers(0), Offers(1));
                Assert.Equal(w.Teams[0].Shop.Select(o => o!.Module.Ports), w.Teams[1].Shop.Select(o => o!.Module.Ports));
                if (found < 0 && Offers(0).Contains("body_fly")) found = restock;
            }
            Assert.True(found >= 0, $"seed {seed}: no flyer");
            if (found < World.FlyerByRestock) early++;
        }
        Assert.InRange(early, 13, 25); // the chance rises, it does not jump at the end
    }

    /// <summary>First damage a cannon at the foot of the base plateau does to a walker on it, or 0.</summary>
    static float FirstHitUphill(params string[] passives)
    {
        var w = New();
        foreach (var e in w.Entities) if (e.Kind is Kind.Unit or Kind.Hero) e.Hp = 0;
        var gun = w.SpawnUnit(1, Walker("wpn_cannon", passives), new Vector2(18, 46.5f), MathF.PI / 2);
        var foe = w.SpawnUnit(0, Make.D(4, Make.At("body_walk", 1, 2)), new Vector2(18, 51.5f));
        Assert.True(w.Map.HeightAt(foe.Pos) > w.Map.HeightAt(gun.Pos));
        w.Submit(new Command { Type = CommandType.Hold, Team = 1, Units = [gun.Id] });
        for (int i = 0; i < 150; i++) { w.Step(); if (foe.Hp < foe.MaxHp) return foe.MaxHp - foe.Hp; }
        return 0;
    }

    [Fact]
    public void OnlyASensorMastSeesUpACliffAndUphillShotsAreWeaker()
    {
        Assert.Equal(0, FirstHitUphill());
        Assert.Equal(10 * World.UphillDamage, FirstHitUphill("pas_sight"), 2);
        Assert.Equal(0.85f, World.UphillDamage);
    }

    // ---------------------------------------------------------------- match log

    [Fact]
    public void ARecordedMatchReplaysExactlyAndLoggingChangesNothing()
    {
        World Play(MatchLog? log, World w)
        {
            var bots = new[] { new Bot(w, 0, 9), new Bot(w, 1, 9) };
            while (w.Seconds < 420 && w.Winner < 0) { foreach (var b in bots) b.Step(); w.Step(); log?.Step(); }
            log?.Close();
            return w;
        }
        string folder = Directory.CreateTempSubdirectory("gungrid").FullName;
        try
        {
            var w = New(9);
            var log = new MatchLog(w, folder, "Player", "AI");
            Play(log, w);
            Assert.Null(log.Failure);
            Assert.Equal(Play(null, New(9)).Hash(), w.Hash());
            var r = MatchLog.Read(Directory.GetFiles(folder, "*.jsonl").Single());
            Assert.Equal(MatchLog.Rules, r.Rules);
            Assert.NotEqual("unknown", r.Rules);
            Assert.True(r.Marks.Count >= 14);
            var again = New(r.Seed);
            Assert.Equal(-1, MatchLog.Replay(r, again));
            Assert.Equal(w.Hash(), again.Hash());
            // A changed command must be noticed.
            r.Commands.RemoveAt(r.Commands.FindIndex(c => c.command.Type == CommandType.Build));
            Assert.NotEqual(-1, MatchLog.Replay(r, New(r.Seed)));
            string text = File.ReadAllText(Directory.GetFiles(folder, "*.md").Single());
            Assert.Contains("## Fights", text);
            Assert.InRange(text.Length, 1000, 10000); // stays cheap to read
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- AI

    [Fact]
    public void TheAiBuysOneFlyerChassis()
    {
        var w = New(2);
        var bot = new Bot(w, 1, 2);
        var t = w.Teams[1];
        int bought = 0;
        w.Executing += c => { if (c.Team == 1 && c.Type == CommandType.Buy && t.Shop[c.Arg]?.Module.Def.Id == "body_fly") bought++; };
        for (int i = 0; i < 90 * World.TicksPerSecond; i++)
        {
            // Always two on offer: one is enough for any number of units.
            if (i % 30 == 0) { t.Carbon = t.Silicon = 5000; t.Shop[0] = new Offer(Make.Mod("body_fly"), 110, 40); t.Shop[1] = new Offer(Make.Mod("body_fly"), 110, 40); }
            bot.Step(); w.Step();
        }
        Assert.True(bought == 1, $"bought {bought}, chests opened {t.ChestsOpened}");
        Assert.Contains(t.Modules.Values, o => o.Module.Def.Id == "body_fly");
    }

    [Fact]
    public void AfterAFailedAttackTheAiBuildsItsNewMainDesign()
    {
        // Several seeds together: a single match depends on the loot.
        var built = new (int main, int others)[6];
        Parallel.For(0, built.Length, k =>
        {
            ulong seed = (ulong)k + 1;
            var w = New(seed);
            var bot = new Bot(w, 1, seed);
            var fort = Make.D(4, Make.At("body_walk", 1, 1), Make.At("wpn_ap", 1, 0), Make.At("wpn_ap", 2, 1, 1), Make.At("wpn_ap", 1, 2, 2), Make.At("wpn_ap", 0, 1, 3));
            for (int i = 0; i < 6; i++) { var g = w.SpawnUnit(0, fort, new Vector2(15 + i % 2 * 2, 54 + i * 2)); g.Hp = g.MaxHp = 1e6f; g.DamageMul = 4; Do(w, CommandType.Hold, [g.Id]); }
            while (w.Seconds < 1800 && !bot.Ends.Any(e => e.failed)) { bot.Step(); w.Step(); }
            Assert.Contains(bot.Ends, e => e.failed);
            var t = w.Teams[1];
            const int main = 1; // the first design either side saves here is the AI's main one
            int Mains() => t.Tallies[main].Built; int Others() => t.Tallies.Where(k => k.Key > main).Sum(k => k.Value.Built);
            int mains = Mains(), others = Others();
            float until = w.Seconds + 600;
            while (w.Seconds < until) { bot.Step(); w.Step(); }
            built[k] = (Mains() - mains, Others() - others);
        });
        int m = built.Sum(b => b.main), o = built.Sum(b => b.others);
        Assert.True(built.All(b => b.main >= 6) && m >= o, $"main and others: {string.Join(" ", built)}");
    }

    [Fact]
    public void AfterAFailedAttackTheAiDoesSomethingElse()
    {
        // An unbeatable main base plus one outpost: the AI must go for the outpost, then come back stronger or another way.
        var w = New(4);
        var bot = new Bot(w, 1, 4);
        var t = w.Teams[0];
        Explore(w); Rich(w);
        foreach (var g in w.Entities) if (g.Team == World.Neutral && g.Kind == Kind.Unit && Vector2.Distance(g.Pos, new(4, 35)) < 16) g.Hp = 0;
        w.Step();
        Do(w, CommandType.Build, [Workers(w)[0].Id], 9, 35, "depot");
        var fort = Make.D(4, Make.At("body_walk", 1, 1), Make.At("wpn_ap", 1, 0), Make.At("wpn_ap", 2, 1, 1), Make.At("wpn_ap", 1, 2, 2), Make.At("wpn_ap", 0, 1, 3));
        for (int i = 0; i < 6; i++) { var g = w.SpawnUnit(0, fort, new Vector2(15 + i % 2 * 2, 54 + i * 2)); g.Hp = g.MaxHp = 1e6f; g.DamageMul = 4; Do(w, CommandType.Hold, [g.Id]); }
        // An unarmed scout shows the AI the outpost: it may only raid what it has seen.
        while (!w.Entities.Any(e => e.Kind == Kind.Depot && e.Done)) { bot.Step(); w.Step(); }
        w.SpawnUnit(1, Make.D(4, Make.At("body_walk", 1, 1)), new Vector2(13, 37));
        while (w.Seconds < 1500 && w.Winner < 0) { bot.Step(); w.Step(); }
        Assert.True(bot.Attacks.Count >= 3, $"{bot.Attacks.Count} attacks");
        Assert.False(bot.Attacks[0].raid);
        Assert.True(bot.Attacks[1].raid, "the attack after the first failure goes for the outpost");
        var mains = bot.Attacks.Where(a => !a.raid).ToList();
        for (int i = 1; i < mains.Count; i++)
            Assert.True(mains[i].cap >= mains[i - 1].cap * 1.1f || Vector2.Distance(mains[i].via ?? default, mains[i - 1].via ?? default) > 6, $"attack {i} repeated the last one: {string.Join(" ", mains)}");
    }
}
