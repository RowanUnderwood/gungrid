using System.Numerics;

namespace GunGrid.Sim.Tests;

public class WorldTests
{
    static World New(ulong seed = 1, bool arena = false) => new(new WorldOptions { Seed = seed, Arena = arena });
    static void Run(World w, float seconds, Action? each = null) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) { each?.Invoke(); w.Step(); } }
    static Design Gun(string body = "body_walk", string gun = "wpn_cannon") => Make.D(4, Make.At(body, 1, 2), Make.At(gun, 1, 1));
    static int Uid(Team t, string id) => t.Modules.Values.First(o => o.State == ModuleState.Pool && o.Module.Def.Id == id).Module.Uid;

    static int SaveGun(World w, string name = "gun", string body = "body_walk", int arg = 0)
    {
        var t = w.Teams[0];
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Arg = arg, Text = name, Layout = [new(Uid(t, body), 1, 2, 0), new(Uid(t, "wpn_cannon"), 1, 1, 0)] });
        w.Step();
        return t.Designs.Keys.Last();
    }

    [Fact]
    public void MapIsSymmetricAndEverythingIsReachable()
    {
        var w = New();
        var m = w.Map;
        for (int y = 0; y < m.Size; y++)
            for (int x = 0; x < m.Size; x++)
            {
                int o = m.Index(m.Size - 1 - x, m.Size - 1 - y);
                Assert.Equal(m.Terrain[m.Index(x, y)], m.Terrain[o]);
                Assert.Equal(m.Height[m.Index(x, y)], m.Height[o]);
                for (int k = 0; k < 4; k++) Assert.Equal(m.Corner[m.Index(x, y) * 4 + k], m.Corner[o * 4 + (k + 2) % 4], 3);
            }
        Vector2 Flip(Vector2 p) => new Vector2(m.Size) - p;
        var home = m.Spots.First(s => s.Kind == "base").Pos;
        var bad = new List<string>();
        for (int y = 0; y < m.Size; y++)
            for (int x = 0; x < m.Size; x++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (m.Inside(x + dx, y + dy) && (dx, dy) != (0, 0) && m.CanStep(x, y, x + dx, y + dy, BodyType.Walking) != m.CanStep(m.Size - 1 - x, m.Size - 1 - y, m.Size - 1 - x - dx, m.Size - 1 - y - dy, BodyType.Walking)) bad.Add($"{x},{y}>{dx},{dy}");
        Assert.True(bad.Count == 0, string.Join(" ", bad.Take(20)));
        foreach (var body in new[] { BodyType.Walking, BodyType.Driving })
            foreach (var s in m.Spots)
            {
                var mid = new Vector2((int)s.Pos.X + .5f, (int)s.Pos.Y + .5f); var gate = home + new Vector2(4.5f, -.5f);
                float a = w.Paths.Distance(mid, gate, body), b = w.Paths.Distance(Flip(mid), Flip(gate), body);
                Assert.True(MathF.Abs(a - b) < 0.1f, $"{s.Kind} {s.Pos} {body}: {a} against {b}");
            }
        foreach (var hero in w.Entities.Where(e => e.Kind == Kind.Hero))
            foreach (var e in w.Entities.Where(e => e.Kind is Kind.Chest or Kind.Shop or Kind.Resource or Kind.Base))
                Assert.True(w.Paths.Distance(hero.Pos, e.Pos, BodyType.Driving) < 1000, $"{e.Kind} at {e.Pos} unreachable for team {hero.Team}");
    }

    [Theory]
    [InlineData(14)] [InlineData(24)] [InlineData(47)] [InlineData(57)]
    public void EveryFordCrossesTheRiver(int c)
    {
        var m = Map.CeresCut();
        Assert.True(m.LineClear(new(c - 1.5f, c + 2.5f), new(c + 2.5f, c - 1.5f), BodyType.Driving));
    }

    [Fact]
    public void SameSeedAndCommandsGiveSameGame()
    {
        ulong Play()
        {
            var w = New(42);
            SaveGun(w);
            for (int i = 0; i < 1800; i++)
            {
                if (i % 200 == 0) w.Submit(new Command { Type = CommandType.TrainWorker, Team = i % 400 == 0 ? 0 : 1 });
                if (i == 100) foreach (var t in w.Teams) w.Submit(new Command { Type = CommandType.AttackMove, Team = t.Index, Units = [t.HeroId], X = 18, Y = 45 });
                w.Step();
            }
            return w.Hash();
        }
        Assert.Equal(Play(), Play());
        Assert.NotEqual(New(1).Teams[0].Shop.Select(o => o!.Module.Def.Id), New(2).Teams[0].Shop.Select(o => o!.Module.Def.Id));
    }

    [Fact]
    public void WorkersGatherBothResources()
    {
        var w = New();
        Run(w, 60);
        Assert.True(w.Teams[0].Carbon > 420, $"carbon {w.Teams[0].Carbon}");
        Assert.True(w.Teams[0].Silicon > 160, $"silicon {w.Teams[0].Silicon}");
        Assert.InRange(w.Teams[0].Gathered / (float)w.Teams[1].Gathered, 0.8f, 1.25f);
    }

    [Fact]
    public void BuildFactoryThenProduceUnitIntoControlGroup()
    {
        var w = New();
        var t = w.Teams[0];
        int design = SaveGun(w);
        int worker = w.Entities.First(e => e.Kind == Kind.Worker && e.Team == 0).Id;
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [worker], Text = "factory1", X = 16, Y = 60 });
        Run(w, 40);
        var f = w.Entities.Single(e => e.Kind == Kind.Factory);
        Assert.True(f.Done);
        Assert.Equal(1, f.AutoGroup);
        w.Submit(new Command { Type = CommandType.AutoGroup, Team = 0, Units = [f.Id], Arg = 3 });
        w.Submit(new Command { Type = CommandType.Produce, Team = 0, Units = [f.Id], Arg = design });
        Run(w, 20);
        var u = w.Entities.Single(e => e.Kind == Kind.Unit && e.Team == 0);
        Assert.Equal(3, u.BornGroup);
        Assert.Equal(3, t.CapUsed);
    }

    [Fact]
    public void QueueSpreadsAcrossFactories()
    {
        var w = New();
        w.Teams[0].Carbon = 5000; w.Teams[0].Silicon = 5000;
        int design = SaveGun(w);
        var workers = w.Entities.Where(e => e.Kind == Kind.Worker && e.Team == 0).Take(2).ToList();
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [workers[0].Id], Text = "factory1", X = 16, Y = 55 });
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [workers[1].Id], Text = "factory1", X = 16, Y = 65 });
        Run(w, 40);
        var fs = w.Entities.Where(e => e.Kind == Kind.Factory).ToList();
        for (int i = 0; i < 4; i++) w.Submit(new Command { Type = CommandType.Produce, Team = 0, Units = [.. fs.Select(f => f.Id)], Arg = design });
        w.Step();
        Assert.Equal([2, 2], fs.Select(f => f.Production.Count));
    }

    [Fact]
    public void ModuleCapStopsProduction()
    {
        var w = New();
        var t = w.Teams[0];
        t.Carbon = t.Silicon = 9000;
        int design = SaveGun(w);
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [w.Entities.First(e => e.Kind == Kind.Worker && e.Team == 0).Id], Text = "factory1", X = 16, Y = 60 });
        Run(w, 40);
        int f = w.Entities.Single(e => e.Kind == Kind.Factory).Id;
        for (int i = 0; i < 8; i++) w.Submit(new Command { Type = CommandType.Produce, Team = 0, Units = [f], Arg = design });
        Run(w, 120, () => Assert.True(t.CapUsed <= t.CapMax));
        Assert.Equal(6, w.Entities.Count(e => e.Kind == Kind.Unit && e.Team == 0)); // 6 x 3 = 18 of 20
    }

    [Fact]
    public void RemovedModulesReturnAtOnceAndUnitsStay()
    {
        var w = New();
        var t = w.Teams[0];
        int design = SaveGun(w);
        var u = w.SpawnUnit(0, t.Designs[design], new Vector2(14, 60));
        int gun = t.Designs[design].Placements[1].Module.Uid, body = t.Designs[design].Placements[0].Module.Uid;
        // Editing: the gun is left out of the new version.
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Arg = design, Layout = [new(body, 1, 2, 0)] });
        w.Step();
        Assert.Equal(ModuleState.Pool, t.Modules[gun].State);
        // Scrapping frees the rest, and both can be used again in the same tick.
        w.Submit(new Command { Type = CommandType.Dismantle, Team = 0, Arg = design });
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Layout = [new(body, 1, 2, 0), new(gun, 1, 1, 0)] });
        w.Step();
        Assert.Single(t.Designs);
        Assert.All(new[] { gun, body }, id => Assert.Equal(ModuleState.Used, t.Modules[id].State));
        Assert.True(u.Alive);
    }

    [Fact]
    public void AModuleCannotBeInTwoDesigns()
    {
        var w = New();
        var t = w.Teams[0];
        int d = SaveGun(w);
        int used = t.Designs[d].Placements[1].Module.Uid;
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Layout = [new(Uid(t, "body_drive"), 1, 2, 0), new(used, 1, 1, 0)] });
        w.Step();
        Assert.Single(t.Designs);
        // The other team cannot use it either.
        w.Submit(new Command { Type = CommandType.EquipHero, Team = 1, Layout = [new(used, 1, 0, 0)] });
        w.Step();
        Assert.Single(w.Teams[1].HeroDesign.Placements);
    }

    [Fact]
    public void EquippedHeroModulesAreRecoverableAfterDeath()
    {
        var w = New();
        var t = w.Teams[0];
        int gun = Uid(t, "wpn_cannon");
        w.Submit(new Command { Type = CommandType.EquipHero, Team = 0, Layout = [new(gun, 1, 0, 0)] });
        w.Step();
        var hero = w.Find(t.HeroId)!;
        Assert.Equal(2, hero.Mounts.Length);
        hero.Hp = 0;
        Run(w, 1);
        Assert.Equal(0, t.HeroId);
        w.Submit(new Command { Type = CommandType.EquipHero, Team = 0, Layout = [] });
        Run(w, 11);
        Assert.Equal(ModuleState.Pool, t.Modules[gun].State);
        w.Submit(new Command { Type = CommandType.Resurrect, Team = 0 });
        Run(w, 16);
        Assert.NotEqual(0, t.HeroId);
    }

    [Fact]
    public void ChestNeedsGuardsDeadThenLootComesHome()
    {
        var w = New();
        var t = w.Teams[0];
        var chest = w.Entities.Where(e => e.Kind == Kind.Chest && e.Tier == 1).MinBy(e => Vector2.Distance(e.Pos, w.Find(t.BaseId)!.Pos))!;
        var hero = w.Find(t.HeroId)!;
        hero.MaxHp = hero.Hp = 5000;
        w.Submit(new Command { Type = CommandType.OpenChest, Team = 0, Units = [hero.Id], Target = chest.Id });
        Run(w, 2);
        Assert.True(chest.Alive);
        w.Submit(new Command { Type = CommandType.AttackMove, Team = 0, Units = [hero.Id], X = chest.Pos.X, Y = chest.Pos.Y });
        Run(w, 50);
        Assert.False(w.ChestGuarded(chest));
        w.Submit(new Command { Type = CommandType.OpenChest, Team = 0, Units = [hero.Id], Target = chest.Id });
        Run(w, 5);
        Assert.False(chest.Alive);
        int before = t.Modules.Count;
        if (w.Entities.FirstOrDefault(e => e.Kind == Kind.Item) is { } item) w.Submit(new Command { Type = CommandType.Pickup, Team = 0, Units = [hero.Id], Target = item.Id });
        w.Submit(new Command { Type = CommandType.Move, Team = 0, Units = [hero.Id], X = 12, Y = 57, Queue = hero.Carried.Count == 0 });
        Run(w, 25);
        Assert.Equal(before + 1, t.Modules.Count);
    }

    [Fact]
    public void DropPoolIsFairAndGivesEveryPassiveOnce()
    {
        var a = new DropPool(9); var b = new DropPool(9);
        var first = Enumerable.Range(0, 60).Select(i => a.At(i)).ToList();
        Assert.Equal(first, Enumerable.Range(0, 60).Reverse().Select(i => b.At(i)).Reverse());
        int kinds = ModuleDb.All.Count(m => m.Kind == ModuleKind.Passive);
        Assert.Equal(kinds, first.Where(e => e.Def.Kind == ModuleKind.Passive).Take(kinds).Select(e => e.Def.Id).Distinct().Count());
    }

    [Fact]
    public void NearEqualSidesDoNotCauseSpinning()
    {
        // Front cannon and right cryo lance are close in damage. Whatever the start angle, the unit settles once.
        var d = Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1), Make.At("wpn_ice", 2, 2, 1));
        Assert.Null(d.Error);
        for (int start = 0; start < 12; start++)
        {
            var w = New(1, arena: true);
            var u = w.SpawnUnit(0, d, new Vector2(18, 18), start * MathF.Tau / 12);
            var t = w.SpawnUnit(1, Make.D(4, Make.At("body_walk", 1, 2)), new Vector2(21, 18));
            t.Hp = t.MaxHp = 1e6f;
            int changes = 0, last = -1;
            Run(w, 10, () => { if (u.AimDir != last) { if (last >= 0) changes++; last = u.AimDir; } });
            Assert.True(changes <= 1, $"start {start}: {changes} changes");
        }
    }

    [Fact]
    public void TurnsWhenAnotherSideIsClearlyBetter()
    {
        var d = Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1), Make.At("con_i2", 1, 3), Make.At("wpn_cannon", 3, 3, 1), Make.At("wpn_flame", 2, 2, 1));
        Assert.Null(d.Error);
        Assert.Equal(1, World.ChooseFacing(d.Stats, 0, 0, 0, 4, BodyType.Walking, 2));
        Assert.Equal(0, World.ChooseFacing(d.Stats, 0, 0, 0, 4, BodyType.Walking, 5));
    }

    [Fact]
    public void SurroundedUnitFiresEveryWay()
    {
        var d = Make.D(4, Make.At("body_walk", 1, 1), Make.At("wpn_cannon", 1, 0, 0), Make.At("wpn_cannon", 2, 1, 1), Make.At("wpn_cannon", 1, 2, 2), Make.At("wpn_cannon", 0, 1, 3));
        Assert.Null(d.Error);
        var w = New(1, arena: true);
        w.SpawnUnit(0, d, new Vector2(18, 18));
        var foes = new[] { (4, 0), (0, 4), (-4, 0), (0, -4) }.Select(o => { var f = w.SpawnUnit(1, Make.D(4, Make.At("body_walk", 1, 2)), new Vector2(18 + o.Item1, 18 + o.Item2)); f.Speed = 0; return f; }).ToList();
        Run(w, 3);
        Assert.All(foes, f => Assert.True(f.Hp < f.MaxHp));
    }

    [Theory]
    [InlineData("wpn_flame", BodyType.Walking)] [InlineData("wpn_ap", BodyType.Driving)] [InlineData("wpn_flak", BodyType.Flying)] [InlineData("wpn_acid", BodyType.Structure)]
    public void EveryBodyHasASoftCounter(string gun, BodyType body)
    {
        float m = ModuleDb.Multiplier(ModuleDb.Get(gun).DamageType, body);
        Assert.Equal(1.3f, m, 2);
    }

    [Fact]
    public void CloakedUnitsNeedADetector()
    {
        var w = New(1, arena: true);
        var sneaky = w.SpawnUnit(1, Make.D(4, Make.At("body_walk", 1, 1), Make.At("pas_stealth", 1, 2)), new Vector2(20, 18));
        w.SpawnUnit(0, Gun(), new Vector2(17, 18));
        Run(w, 5);
        Assert.Equal(sneaky.MaxHp, sneaky.Hp);
        w.SpawnUnit(0, Make.D(4, Make.At("body_walk", 1, 1), Make.At("pas_detect", 1, 2)), new Vector2(16, 18));
        Run(w, 5);
        Assert.True(sneaky.Hp < sneaky.MaxHp);
    }

    [Fact]
    public void ReplicatorCopiesCannotReplicate()
    {
        var w = New(1, arena: true);
        w.SpawnUnit(0, Make.D(4, Make.At("body_walk", 1, 1), Make.At("pas_replicate", 1, 2)), new Vector2(18, 18));
        Run(w, 125);
        Assert.Equal(4, w.Entities.Count(e => e.Team == 0));
    }

    [Fact]
    public void ReplicatingTurretsMakeTurrets()
    {
        var w = New();
        var t = w.Teams[0];
        t.Carbon = t.Silicon = 5000;
        int rep = w.Give(t, "pas_replicate", 1).Uid;
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Layout = [new(Uid(t, "body_struct"), 1, 2, 0), new(rep, 1, 1, 0)] });
        w.Step();
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [w.Entities.First(e => e.Kind == Kind.Worker && e.Team == 0).Id], Text = "turret", Arg = t.Designs.Keys.Last(), X = 16, Y = 60 });
        Run(w, 75);
        Assert.Equal(2, w.Entities.Count(e => e.Kind == Kind.Turret));
        Assert.DoesNotContain(w.Entities, e => e.Kind == Kind.Unit && e.Body == BodyType.Structure);
    }

    [Fact]
    public void AnUnfinishedTurretDoesNotReplicate()
    {
        var w = New();
        var t = w.Teams[0];
        t.Carbon = t.Silicon = 5000;
        int rep = w.Give(t, "pas_replicate", 1).Uid;
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Layout = [new(Uid(t, "body_struct"), 1, 2, 0), new(rep, 1, 1, 0)] });
        w.Step();
        int worker = w.Entities.First(e => e.Kind == Kind.Worker && e.Team == 0).Id;
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [worker], Text = "turret", Arg = t.Designs.Keys.Last(), X = 16, Y = 60 });
        Entity? site = null;
        for (int i = 0; i < 60 * World.TicksPerSecond && site == null; i++) { w.Step(); site = w.Entities.FirstOrDefault(e => e.Kind == Kind.Turret); }
        Assert.NotNull(site);
        Assert.False(site.Done);
        // The builder leaves, and the site stays unfinished for longer than a copy takes.
        w.Submit(new Command { Type = CommandType.Stop, Team = 0, Units = [worker] });
        Run(w, site.ReplicateSeconds + 20);
        Assert.False(site.Done);
        Assert.Equal(1, w.Entities.Count(e => e.Kind == Kind.Turret));
        // Once it stands, the full time runs from there.
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [worker], Text = "depot", Target = site.Id });
        for (int i = 0; i < 60 * World.TicksPerSecond && !site.Done; i++) w.Step();
        Assert.True(site.Done);
        Run(w, site.ReplicateSeconds - 2);
        Assert.Equal(1, w.Entities.Count(e => e.Kind == Kind.Turret));
        Run(w, 4);
        Assert.Equal(2, w.Entities.Count(e => e.Kind == Kind.Turret));
    }

    [Theory]
    [InlineData(0, "build depots")]
    [InlineData(12, "Maximum module cap of 200")]
    public void TheCapMessageAsksForDepotsOnlyWhenTheyHelp(int depots, string expected)
    {
        var w = New();
        var t = w.Teams[0];
        t.Carbon = t.Silicon = 5000;
        var home = w.Find(t.BaseId)!;
        for (int i = 0; i < depots; i++) w.Entities.Add(new Entity { Id = 90000 + i, Kind = Kind.Depot, Team = 0, Pos = home.Pos, Hp = 800, MaxHp = 800 });
        w.Step();
        Assert.Equal(depots == 0 ? 20 : World.MaxCap, t.CapMax);
        home.Cap = World.MaxCap; // the cap is full
        var said = new List<string>();
        w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Layout = [new(Uid(t, "body_walk"), 1, 2, 0)] });
        w.Step();
        int design = t.Designs.Keys.Last();
        var factory = w.Entities.FirstOrDefault(e => e.Kind == Kind.Factory && e.Team == 0);
        if (factory == null) { factory = new Entity { Id = 91000, Kind = Kind.Factory, Team = 0, Tier = 1, Footprint = 3, Body = BodyType.Structure, Pos = home.Pos, Hp = 900, MaxHp = 900 }; w.Entities.Add(factory); }
        factory.Production.Add(design);
        for (int i = 0; i < 301; i++) { w.Step(); said.AddRange(w.Events.Where(e => e.Team == 0 && e.Text != null).Select(e => e.Text!)); }
        Assert.Contains(said, s => s.Contains(expected));
        if (depots > 0) Assert.DoesNotContain(said, s => s.Contains("build depots"));
    }

    [Fact]
    public void ASideWithNothingLeftCanRecover()
    {
        var w = New();
        foreach (var e in w.Entities) if (e.Kind == Kind.Worker && e.Team == 0) e.Hp = 0;
        w.Teams[0].Carbon = 0;
        w.Step();
        w.Submit(new Command { Type = CommandType.TrainWorker, Team = 0 });
        Run(w, 40);
        Assert.True(w.Teams[0].Carbon > 0);
    }

    [Fact]
    public void LosingTheBaseEndsTheGame()
    {
        var w = New();
        w.Find(w.Teams[1].BaseId)!.Hp = 0;
        Run(w, 1);
        Assert.Equal(0, w.Winner);
    }

    [Fact]
    public void BadCommandsAreIgnored()
    {
        var w = New();
        int enemyHero = w.Teams[1].HeroId;
        var before = w.Find(enemyHero)!.Pos;
        foreach (var type in Enum.GetValues<CommandType>())
            foreach (int arg in new[] { -5, 0, 999 })
                w.Submit(new Command { Type = type, Team = 0, Units = [enemyHero, 12345], Arg = arg, Target = arg, X = float.NaN, Y = -50, Text = "nonsense" });
        w.Submit(new Command { Type = CommandType.Move, Team = 0, Units = [enemyHero], X = 5, Y = 5 });
        w.Submit(new Command { Type = CommandType.Buy, Team = 7 });
        Run(w, 2);
        Assert.True(Vector2.Distance(before, w.Find(enemyHero)!.Pos) < 0.5f);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AiDefeatsAnIdlePlayer(int seed)
    {
        // These seeds once had the AI wasting every wave on guarded camps, or never finding room to build.
        var w = new World(new() { Seed = (ulong)seed });
        var bot = new Bot(w, 1, (ulong)seed);
        while (w.Winner < 0 && w.Seconds < 20 * 60) { bot.Step(); w.Step(); }
        Assert.Equal(1, w.Winner);
    }
}
