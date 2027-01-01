using System.Numerics;

namespace GunGrid.Sim.Tests;

/// <summary>Medic and Time Bubble.</summary>
public class SupportTests
{
    static World New(params int[] sides) => new(new WorldOptions { Seed = 1, Arena = true, Players = sides.Length == 0 ? [new(0), new(1)] : [.. sides.Select(s => new PlayerSetup(s))] });
    static void Run(World w, float seconds, Action? each = null) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) { w.Step(); each?.Invoke(); } }
    static void Do(World w, CommandType type, Entity[] units, Vector2 at = default, int target = 0, int team = 0)
        => w.Submit(new Command { Type = type, Team = team, Units = [.. units.Select(e => e.Id)], X = at.X, Y = at.Y, Target = target });
    static Design Gun(string gun = "wpn_cannon") => Make.D(4, Make.At("body_walk", 1, 2), Make.At(gun, 1, 1));
    static Design Bare(string body = "body_walk") => Make.D(4, Make.At(body, 1, 1));
    static Design Aide(params string[] passives) => Make.D(4, [Make.At("body_walk", 1, 1), .. passives.Select((p, i) => Make.At(p, i == 0 ? 1 : i == 1 ? 0 : 2, i == 0 ? 0 : 1))]);
    static Design Medic => Aide("pas_medic");
    static Design Bubble => Aide("pas_bubble");
    static Design ArmedMedic => Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1), Make.At("pas_medic", 0, 2));
    static Entity Sturdy(Entity e, float hp = 1e5f) { e.Hp = e.MaxHp = hp; return e; }
    static Entity Hurt(Entity e, float share = 0.3f) { e.Hp = e.MaxHp * share; return e; }

    [Fact]
    public void DesignsWithTheseModulesAreValidWithoutGuns()
    {
        Assert.True(Medic.Valid); Assert.True(Bubble.Valid); Assert.True(ArmedMedic.Valid);
        var two = Aide("pas_medic", "pas_medic").Stats;
        Assert.Equal(Medic.Stats.HealRate * 2, two.HealRate);
        Assert.Equal(Medic.Stats.HealMax * 2, two.HealMax);
        var wide = Aide("pas_bubble", "pas_bubble").Stats;
        Assert.Equal(Bubble.Stats.BubbleRadius + 0.5f, wide.BubbleRadius);
        Assert.Equal(Bubble.Stats.BubbleMax * 2, wide.BubbleMax);
    }

    [Fact]
    public void AMedicHealsAlliesButNotItselfEnemiesOrBuildings()
    {
        var w = New();
        var self = Hurt(w.SpawnUnit(0, Medic, new(10, 10)), 0.5f);
        var friend = Hurt(w.SpawnUnit(0, Bare(), new(12, 10)));
        var foe = Hurt(w.SpawnUnit(1, Bare(), new(10, 12)));
        float mine = self.Hp, theirs = foe.Hp;
        Run(w, 8);
        Assert.InRange(friend.Hp / friend.MaxHp, World.HealUpTo, 1);
        Assert.Equal(mine, self.Hp);
        Assert.Equal(theirs, foe.Hp);

        var team = new World(new WorldOptions { Seed = 1, Map = Map.Large, Players = [new(0), new(0), new(1)] });
        foreach (var e in team.Entities) if (e.Team == World.Neutral && e.Kind == Kind.Unit) e.Hp = 0;
        var at = team.Find(team.Teams[0].BaseId)!.Pos; at += Vector2.Normalize(new Vector2(56) - at) * 7;
        team.SpawnUnit(0, Medic, at);
        var mate = Hurt(team.SpawnUnit(1, Bare(), at + new Vector2(1.5f, 0)));
        Run(team, 8);
        Assert.InRange(mate.Hp / mate.MaxHp, World.HealUpTo, 1);

        var home = new World(new WorldOptions { Seed = 1 });
        var hall = home.Find(home.Teams[0].BaseId)!;
        var medic = home.SpawnUnit(0, Medic, hall.Pos + new Vector2(3.5f, 0));
        hall.Hp = 500;
        Run(home, 3);
        Assert.Equal(500, hall.Hp); Assert.Equal(medic.HealMax, medic.HealCharge);
    }

    [Fact]
    public void GunsAreSilentWhileHealing()
    {
        var w = New();
        var medic = w.SpawnUnit(0, ArmedMedic, new(10, 10));
        var mate = Sturdy(w.SpawnUnit(0, Bare(), new(10, 12)));
        Sturdy(w.SpawnUnit(1, Bare(), new(14, 10)));
        Run(w, 2);
        Assert.True(w.Tick - medic.LastShotTick < 40, "fires while nobody is hurt");
        int shots = 0;
        mate.Hp = mate.MaxHp * 0.5f;
        Run(w, 0.3f);
        Run(w, 4, () => shots += w.Events.Count(e => e.Type == EventType.Shot && e.Id == medic.Id));
        Assert.Equal(mate.Id, medic.PatientId);
        Assert.Equal(0, shots);
        mate.Hp = mate.MaxHp;
        Run(w, 2, () => shots += w.Events.Count(e => e.Type == EventType.Shot && e.Id == medic.Id));
        Assert.True(shots > 0, "fires again");
    }

    [Fact]
    public void TheChargeRunsOutAndHealingWaitsForAQuarterOfIt()
    {
        var w = New();
        var medic = w.SpawnUnit(0, Medic, new(10, 10));
        var mate = Sturdy(w.SpawnUnit(0, Bare(), new(12, 10)));
        mate.Hp = 1000;
        float full = medic.HealMax, rate = Medic.Stats.HealRate;
        Run(w, full / rate + 1);
        Assert.Equal(0, medic.PatientId);
        Assert.InRange(mate.Hp, 1000 + full - 1, 1000 + full + 1);
        float wait = full * World.RestartCharge / Medic.Stats.HealRecharge;
        Run(w, wait - 3); Assert.InRange(mate.Hp, 1000 + full - 1, 1000 + full + 1);
        Run(w, 5); Assert.True(mate.Hp > 1000 + full + 10);
    }

    [Fact]
    public void TwoMedicsPickTwoPatients()
    {
        var w = New();
        var a = w.SpawnUnit(0, Medic, new(10, 10)); var b = w.SpawnUnit(0, Medic, new(10, 11));
        Hurt(w.SpawnUnit(0, Bare(), new(12, 10)), 0.2f); Hurt(w.SpawnUnit(0, Bare(), new(12, 11)), 0.4f);
        Run(w, 0.5f);
        Assert.NotEqual(0, a.PatientId); Assert.NotEqual(0, b.PatientId); Assert.NotEqual(a.PatientId, b.PatientId);
    }

    [Fact]
    public void CopiesAndNewHeroGearComeEmpty()
    {
        var w = new World(new WorldOptions { Seed = 1 });
        var copy = w.SpawnUnit(0, Medic, new(30, 30), copy: true);
        Assert.Equal(0, copy.HealCharge);
        Assert.Equal(copy.HealMax, w.SpawnUnit(0, Medic, new(32, 30)).HealCharge);
        var t = w.Teams[0]; var hero = w.Find(t.HeroId)!;
        int uid = w.Give(t, "pas_medic", 3).Uid;
        void Equip(params LayoutItem[] l) { w.Submit(new() { Type = CommandType.EquipHero, Layout = l }); w.Step(); }
        Equip(new LayoutItem(uid, 1, 0, 0));
        Assert.True(hero.HealMax > 0); Assert.True(hero.HealCharge < 1);
        Run(w, 20); float had = hero.HealCharge; Assert.True(had > 20);
        Equip(new LayoutItem(uid, 0, 1, 0));
        Assert.InRange(hero.HealCharge, had - 0.1f, had + 1);
    }

    /// <summary>Damage and time of arrival of the first shot at a target, with or without bubbles around it.</summary>
    static (float damage, float seconds) FirstHit(int bubbles, string gun = "wpn_cannon", float from = 5.5f)
    {
        var w = New();
        var target = Sturdy(w.SpawnUnit(1, Bare(), new(20, 18)));
        for (int i = 0; i < bubbles; i++) Sturdy(w.SpawnUnit(1, Bubble, new(20.5f, 17.5f + i)));
        Do(w, CommandType.Hold, [.. w.Entities], team: 1);
        var shooter = Sturdy(w.SpawnUnit(0, Gun(gun), new(20 - from, 18)));
        Do(w, CommandType.Attack, [shooter], target: target.Id);
        int fired = -1;
        while (target.Hp == target.MaxHp && w.Seconds < 20) { w.Step(); if (fired < 0 && w.Events.Any(e => e.Type == EventType.Shot)) fired = w.Tick; }
        return (target.MaxHp - target.Hp, (w.Tick - fired) * World.Dt);
    }

    [Theory, InlineData("wpn_cannon", 5.5f), InlineData("wpn_arty", 9f)]
    public void ShotsInABubbleAreSlowAndWeakAndTwoBubblesAreNotStronger(string gun, float from)
    {
        var (plain, quick) = FirstHit(0, gun, from); var (weak, slow) = FirstHit(1, gun, from); var (two, slow2) = FirstHit(2, gun, from);
        Assert.InRange(weak / plain, World.BubbleDamage * 0.9f, World.BubbleDamage * 1.1f);
        Assert.True(slow > quick * 1.2f, $"{quick} {slow}");
        Assert.InRange(two / weak, 0.9f, 1.1f);
        Assert.InRange(slow2 / slow, 0.8f, 1.2f);
    }

    [Fact]
    public void EnemiesInABubbleAreSlowAndFriendsAreNot()
    {
        float Way(int team, bool bubble)
        {
            var w = New();
            if (bubble) { Sturdy(w.SpawnUnit(1, Bubble, new(18, 18))); Sturdy(w.SpawnUnit(0, Gun(), new(17, 17))); } // the gun starts the bubble
            var e = Sturdy(w.SpawnUnit(team, Bare(), new(16, 19)));
            Do(w, CommandType.Move, [e], new(30, 19), team: team);
            Run(w, 1.5f);
            return e.Pos.X - 16;
        }
        float free = Way(0, false);
        Assert.InRange(Way(0, true) / free, 0.4f, 0.7f);
        Assert.InRange(Way(1, true) / free, 0.9f, 1.1f);
    }

    [Fact]
    public void ABubbleRunsOutAndStopsWhenNothingIsThere()
    {
        var w = New();
        var b = Sturdy(w.SpawnUnit(1, Bubble, new(18, 18)));
        Run(w, 2); Assert.False(b.BubbleOn);
        var foe = Sturdy(w.SpawnUnit(0, Gun(), new(16, 18)));
        Run(w, 1); Assert.True(b.BubbleOn);
        foe.Hp = 0;
        Run(w, 2); Assert.False(b.BubbleOn); Assert.InRange(b.BubbleCharge, b.BubbleMax * 0.4f, b.BubbleMax * 0.8f);
        Sturdy(w.SpawnUnit(0, Gun(), new(16, 18)));
        Run(w, b.BubbleMax + 1); Assert.False(b.BubbleOn);
    }

    [Fact]
    public void NothingHappensWhileSneaking()
    {
        var w = New();
        var medic = w.SpawnUnit(0, Aide("pas_medic", "pas_bubble"), new(10, 10));
        Do(w, CommandType.Sneak, [medic], new(10.5f, 10));
        var mate = Hurt(w.SpawnUnit(0, Bare(), new(12, 10)));
        Sturdy(w.SpawnUnit(1, Gun(), new(10, 12)));
        float hp = mate.Hp; Sturdy(medic);
        bool any = false;
        Run(w, 3, () => any |= medic.PatientId != 0 || medic.BubbleOn);
        Assert.False(any);
    }

    [Fact]
    public void AnUnarmedMedicStaysBehindTheArmyOnAnAttack()
    {
        var w = New();
        var guns = Enumerable.Range(0, 4).Select(i => Sturdy(w.SpawnUnit(0, Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1), Make.At("con_i2", 2, 1)) is { Valid: true } d ? d : Gun(), new(6, 15 + i * 1.5f)), 2000)).ToArray();
        var medic = Sturdy(w.SpawnUnit(0, Medic, new(7, 18)), 500);
        var foe = Sturdy(w.SpawnUnit(1, Gun(), new(28, 18)));
        Do(w, CommandType.Hold, [foe], team: 1);
        Do(w, CommandType.AttackMove, [.. guns, medic], new(30, 18));
        float lead = -99;
        Run(w, 15, () => lead = Math.Max(lead, medic.Pos.X - guns.Max(g => g.Pos.X)));
        Assert.InRange(lead, -99, 1.1f);
        Assert.True(medic.Pos.X > 14, $"came along to {medic.Pos.X}");
        var hurt = Hurt(guns[0], 0.5f); float was = hurt.Hp;
        Run(w, 3);
        Assert.True(hurt.Hp > was, "heals in the fight");
        foreach (var g in guns) g.Hp = 0;
        float at = medic.Pos.X; Run(w, 3);
        Assert.InRange(medic.Pos.X, at - 1, at + 1);
    }

    [Fact]
    public void AnIdleMedicHelpsNearItsPostAndReturns()
    {
        var w = New();
        var medic = w.SpawnUnit(0, Medic, new(10, 10));
        var near = Hurt(w.SpawnUnit(0, Bare(), new(15, 10)));
        var far = Hurt(w.SpawnUnit(0, Bare(), new(26, 10)));
        float away = 0, was = far.Hp;
        Run(w, 15, () => away = Math.Max(away, Vector2.Distance(medic.Pos, medic.Home)));
        Assert.True(near.Hp > near.MaxHp * 0.9f); Assert.Equal(was, far.Hp);
        Assert.InRange(away, 0.5f, World.PostDistance);
        Assert.InRange(Vector2.Distance(medic.Pos, medic.Home), 0, 1.7f);
    }

    [Fact]
    public void TheSupportScoreWantsNoGuns()
    {
        Assert.Equal(0, DesignSearch.SupportScore(ArmedMedic)); Assert.Equal(0, DesignSearch.SupportScore(Gun()));
        Assert.True(DesignSearch.SupportScore(Medic) > 0);
        Assert.True(DesignSearch.Score(ArmedMedic) < DesignSearch.Score(Gun()));
    }
}
