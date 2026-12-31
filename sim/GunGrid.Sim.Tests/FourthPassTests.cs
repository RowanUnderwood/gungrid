using System.Numerics;

namespace GunGrid.Sim.Tests;

/// <summary>Idle units, group help and workers in danger, after the playtest of 30 December 2026.</summary>
public class FourthPassTests
{
    static World New(ulong seed = 1, bool arena = false) => new(new WorldOptions { Seed = seed, Arena = arena });
    static void Run(World w, float seconds, Action? each = null) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) { w.Step(); each?.Invoke(); } }
    static void Do(World w, CommandType type, Entity[] units, Vector2 at = default, int target = 0, int team = 0, int arg = 0)
        => w.Submit(new Command { Type = type, Team = team, Units = [.. units.Select(e => e.Id)], X = at.X, Y = at.Y, Target = target, Arg = arg });
    static Design Gun(string gun = "wpn_cannon", string body = "body_walk") => Make.D(4, Make.At(body, 1, 2), Make.At(gun, 1, 1));
    static Design Bare(string body = "body_walk") => Make.D(4, Make.At(body, 1, 1));
    static Entity Sturdy(Entity e, float hp = 1e5f) { e.Hp = e.MaxHp = hp; return e; }

    // ---------------------------------------------------------------- idle units

    [Fact]
    public void IdleUnitsIgnoreWhatTheirGunsCannotSoonReach()
    {
        var w = New(arena: true);
        var guard = w.SpawnUnit(0, Gun(), new Vector2(10, 18));
        Sturdy(w.SpawnUnit(1, Bare(), new Vector2(18.5f, 18))); // in sight at 9, a cannon notices at 7.5
        Run(w, 4);
        Assert.Equal(0, guard.TargetId);
        var close = Sturdy(w.SpawnUnit(1, Bare(), new Vector2(17, 18)));
        Run(w, 4);
        Assert.Equal(close.Id, guard.TargetId);
        Assert.True(close.Hp < close.MaxHp);
    }

    [Fact]
    public void ARetreatingBaitDoesNotPullAUnitFarFromItsPost()
    {
        var w = New(arena: true);
        var guard = w.SpawnUnit(0, Gun("wpn_flame"), new Vector2(8, 18));
        var bait = Sturdy(w.SpawnUnit(1, Bare(), new Vector2(12, 18)));
        Run(w, 1);
        Assert.Equal(bait.Id, guard.TargetId);
        Do(w, CommandType.Move, [bait], new(30, 18), team: 1);
        float far = 0;
        Run(w, 12, () => far = Math.Max(far, Vector2.Distance(guard.Pos, guard.Home)));
        Assert.InRange(far, 0.5f, World.PostDistance + 0.8f);
        Assert.True(Vector2.Distance(guard.Pos, guard.Home) < 1.7f, "went back to its post");
    }

    [Fact]
    public void AttackMoveStillGoesForEverythingInSight()
    {
        var w = New(arena: true);
        var unit = w.SpawnUnit(0, Gun(), new Vector2(8, 18));
        var foe = Sturdy(w.SpawnUnit(1, Bare(), new Vector2(16.5f, 18)));
        Do(w, CommandType.AttackMove, [unit], new(8, 30));
        Run(w, 0.5f);
        Assert.Equal(foe.Id, unit.TargetId);
    }

    [Fact]
    public void AUnitAnswersAHowitzerThatOutrangesIt()
    {
        var w = New(arena: true);
        var guard = Sturdy(w.SpawnUnit(0, Gun("wpn_flame"), new Vector2(8, 18)));
        var gun = Sturdy(w.SpawnUnit(1, Gun("wpn_arty"), new Vector2(17.5f, 18)));
        w.SpawnUnit(0, Bare(), new Vector2(13, 22)); // sees it
        Do(w, CommandType.Hold, [gun], team: 1);
        float near = 99;
        Run(w, 15, () => near = Math.Min(near, Vector2.Distance(guard.Pos, gun.Pos)));
        Assert.True(near < 4.5f, $"came to {near:0.0}");
    }

    // ---------------------------------------------------------------- groups

    [Fact]
    public void OnlyIdleMembersOfTheGroupNearbyJoin()
    {
        var w = New(arena: true);
        var first = w.SpawnUnit(0, Gun(), new Vector2(14, 18));
        var near = w.SpawnUnit(0, Gun(), new Vector2(8, 18));
        var other = w.SpawnUnit(0, Gun(), new Vector2(8, 20));
        var holding = w.SpawnUnit(0, Gun(), new Vector2(8, 16));
        var distant = w.SpawnUnit(0, Gun(), new Vector2(14, 30));
        Do(w, CommandType.Group, [first, near, holding, distant], arg: 2);
        Do(w, CommandType.Group, [other], arg: 3);
        Do(w, CommandType.Hold, [holding]);
        w.Step();
        Assert.Equal([1 << 2, 1 << 2, 1 << 3], new[] { first.Groups, near.Groups, other.Groups });
        var foe = Sturdy(w.SpawnUnit(1, Bare(), new Vector2(20, 18)));
        Run(w, 4);
        Assert.Equal(foe.Id, first.TargetId);
        Assert.Equal(foe.Id, near.TargetId);
        Assert.True(near.Pos.X > 11, $"{near.Pos}");
        Assert.True(Vector2.Distance(other.Pos, other.Home) < 1);
        Assert.True(Vector2.Distance(holding.Pos, new(8, 16)) < 1);
        Assert.True(Vector2.Distance(distant.Pos, distant.Home) < 1);
    }

    [Fact]
    public void GroupsWorkLikeOnTheScreen()
    {
        var w = New(arena: true);
        var a = w.SpawnUnit(0, Gun(), new Vector2(8, 18)); var b = w.SpawnUnit(0, Gun(), new Vector2(8, 20)); var foe = w.SpawnUnit(1, Gun(), new Vector2(30, 30));
        Do(w, CommandType.Group, [a, b, foe], arg: 1); w.Step();
        Assert.Equal((2, 2, 0), (a.Groups, b.Groups, foe.Groups));
        Do(w, CommandType.Group, [a], arg: 2); Do(w, CommandType.Group, [a], target: 1, arg: 3); w.Step();
        Assert.Equal((4 | 8, 2), (a.Groups, b.Groups));
        Do(w, CommandType.Group, [b], arg: 2); w.Step(); // replaces the group
        Assert.Equal((8, 4), (a.Groups, b.Groups));
        Do(w, CommandType.Group, [a], target: 1, arg: 1); Do(w, CommandType.Group, [a], arg: 99); w.Step();
        Assert.Equal(2, a.Groups);
        var home = New();
        Assert.All(home.Teams, t => Assert.Equal(2, home.Find(t.HeroId)!.Groups));
    }

    // ---------------------------------------------------------------- workers

    /// <summary>A finished depot at the first outpost of the left side, with four workers digging there.</summary>
    static (World w, Entity depot, Entity[] crew) Expansion()
    {
        var w = New();
        w.Teams[0].Carbon = 5000;
        var home = w.Find(w.Teams[0].BaseId)!;
        foreach (var g in w.Entities) if (g.Team == World.Neutral && g.Kind == Kind.Unit) g.Hp = 0;
        w.Step();
        var spot = new Vector2(9, 35);
        var crew = w.Entities.Where(e => e.Kind == Kind.Worker && e.Team == 0).Take(4).ToArray();
        Do(w, CommandType.Move, crew, new(9, 37));
        Run(w, 14);
        w.Submit(new Command { Type = CommandType.Build, Units = [crew[0].Id], Text = "depot", X = spot.X, Y = spot.Y });
        Run(w, 25);
        var depot = w.Entities.Single(e => e.Kind == Kind.Depot && e.Done);
        Do(w, CommandType.Move, crew, new(9, 37));
        Run(w, 14);
        Assert.All(crew, c => Assert.Equal(depot.Id, c.SiteId));
        return (w, depot, crew);
    }

    static Entity Raider(World w, Vector2 near, Design? d = null)
    {
        var e = Sturdy(w.SpawnUnit(1, d ?? Gun(), near));
        Do(w, CommandType.Hold, [e], team: 1);
        return e;
    }

    [Fact]
    public void ExpansionWorkersRunHomeAndComeBack()
    {
        var (w, depot, crew) = Expansion();
        var home = w.Find(w.Teams[0].BaseId)!;
        var orders = crew.Select(c => c.Order.Type).ToArray();
        var raider = Raider(w, depot.Pos + Vector2.Normalize(depot.Pos - home.Pos) * 3);
        Run(w, 1);
        Assert.All(crew, c => Assert.True(c.Flees(w.Tick)));
        Run(w, 9);
        Assert.All(crew, c => Assert.True(c.Alive && Vector2.Distance(c.Pos, home.Pos) < Vector2.Distance(depot.Pos, home.Pos) - 8, $"{c.Pos}"));
        Assert.Equal(orders, crew.Select(c => c.Order.Type));
        raider.Hp = 0;
        Run(w, 20);
        Assert.All(crew, c => Assert.True(!c.Flees(w.Tick) && Vector2.Distance(c.Pos, depot.Pos) < 11, $"{c.Pos}"));
        int before = w.Teams[0].Gathered; Run(w, 15);
        Assert.True(w.Teams[0].Gathered > before);
    }

    [Fact]
    public void WorkersIgnoreHarmlessEnemiesAndObeyOrdersInDanger()
    {
        var (w, depot, crew) = Expansion();
        var spy = Raider(w, depot.Pos + new Vector2(0, 3), Bare());
        Run(w, 2);
        Assert.All(crew, c => Assert.False(c.Flees(w.Tick)));
        spy.Hp = 0;
        foreach (var c in crew) Sturdy(c);
        var raider = Raider(w, depot.Pos + new Vector2(0, 3));
        Run(w, 1);
        Assert.All(crew, c => Assert.True(c.Flees(w.Tick)));
        Do(w, CommandType.Move, [crew[0]], raider.Pos);
        Do(w, CommandType.Stop, [crew[1]]);
        Do(w, CommandType.Gather, [crew[2]], target: w.Entities.First(e => e.Kind == Kind.Resource && Vector2.Distance(e.Pos, depot.Pos) < 8).Id);
        Run(w, 4);
        Assert.All(crew.Take(3), c => Assert.False(c.Flees(w.Tick)));
        Run(w, 4);
        Assert.False(crew[1].Flees(w.Tick)); // stays put for good
        Assert.True(crew[2].Flees(w.Tick));  // its nerve lasts five seconds
    }

    [Fact]
    public void AtTheMainBaseOnlyWorkersThatAreHitRun()
    {
        var w = New();
        var home = w.Find(w.Teams[0].BaseId)!;
        Run(w, 6);
        var crew = w.Entities.Where(e => e.Kind == Kind.Worker && e.Team == 0).ToArray();
        foreach (var c in crew) Sturdy(c);
        w.Find(w.Teams[0].HeroId)!.Hp = 0;
        var raider = Raider(w, crew[0].Pos + Vector2.Normalize(crew[0].Pos - home.Pos) * 1.5f);
        bool hit = false, wrong = false;
        Run(w, 4, () =>
        {
            foreach (var c in crew) { hit |= c.Flees(w.Tick); wrong |= c.Flees(w.Tick) && c.LastHitTick < 0; }
        });
        Assert.True(hit, $"{raider.Pos} {crew[0].Pos} target {w.Find(raider.TargetId)?.Kind} shot {raider.LastShotTick} order {crew[0].Order.Type} alive {raider.Alive} hits {string.Join(" ", crew.Select(c => c.LastHitTick))}"); Assert.False(wrong);
        raider.Hp = 0;
        Run(w, 8);
        Assert.All(crew, c => Assert.False(c.Flees(w.Tick)));
    }

    [Fact]
    public void ABuilderFinishesTheDepotAfterTheRaid()
    {
        var (w, depot, crew) = Expansion();
        w.Submit(new Command { Type = CommandType.Build, Units = [crew[0].Id], Text = "depot", X = depot.Pos.X, Y = depot.Pos.Y + 3 });
        w.Submit(new Command { Type = CommandType.Build, Units = [crew[0].Id], Text = "depot", X = depot.Pos.X, Y = depot.Pos.Y - 3 });
        w.Submit(new Command { Type = CommandType.Build, Units = [crew[0].Id], Text = "depot", X = depot.Pos.X - 3, Y = depot.Pos.Y });
        w.Submit(new Command { Type = CommandType.Build, Units = [crew[0].Id], Text = "depot", X = depot.Pos.X + 3, Y = depot.Pos.Y });
        for (int i = 0; i < 600 && !w.Entities.Any(e => e.Kind == Kind.Depot && !e.Done); i++) w.Step();
        var site = w.Entities.Single(e => e.Kind == Kind.Depot && !e.Done);
        Run(w, 6); // past the order
        Assert.False(site.Done);
        var raider = Raider(w, depot.Pos + new Vector2(5, 5), Gun("wpn_flak"));
        site.Hp = site.MaxHp = 1e5f; Sturdy(depot); Sturdy(crew[0]);
        Run(w, 3);
        Assert.True(crew[0].Flees(w.Tick));
        Assert.Equal(OrderType.Build, crew[0].Order.Type);
        raider.Hp = 0;
        Run(w, 35);
        Assert.True(site.Done);
    }

    [Fact]
    public void AnArmyOnItsWayDoesNotChaseWorkers()
    {
        var w = New(arena: true);
        var unit = w.SpawnUnit(0, Gun(), new Vector2(8, 18));
        var worker = Sturdy(w.SpawnUnit(1, Bare(), new Vector2(15.5f, 24)));
        worker.Kind = Kind.Worker;
        Do(w, CommandType.Hold, [worker], team: 1);
        Do(w, CommandType.AttackMove, [unit], new(28, 12));
        Run(w, 14);
        Assert.True(Vector2.Distance(unit.Pos, new(28, 12)) < 3, $"{unit.Pos}");
        // In range it is shot.
        var second = Sturdy(w.SpawnUnit(1, Bare(), new Vector2(24, 14))); second.Kind = Kind.Worker;
        Do(w, CommandType.AttackMove, [unit], new(20, 10));
        Run(w, 3);
        Assert.True(second.Hp < second.MaxHp);
    }

    [Fact]
    public void DepotsAreTougher() { var (_, depot, _) = Expansion(); Assert.Equal(800, depot.MaxHp); }
}
