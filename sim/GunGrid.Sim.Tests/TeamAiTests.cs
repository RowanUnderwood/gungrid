using System.Numerics;

namespace GunGrid.Sim.Tests;

/// <summary>The AI with team mates and with several opponents.</summary>
public class TeamAiTests
{
    static World New(int[] sides, ulong seed = 1, int human = -1) =>
        new(new WorldOptions { Seed = seed, Map = Map.Large, Players = [.. sides.Select((s, i) => new PlayerSetup(s, 1, i == human, i))] });
    static Design Gun() => Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1));
    static Vector2 Home(World w, int team) => w.Map.Spots.Where(s => s.Kind == "base").ElementAt(w.Teams[team].Start).Pos;
    static List<Entity> Army(World w, int team, int count, Vector2 at)
    {
        var list = new List<Entity>();
        for (int i = 0; i < count; i++) list.Add(w.SpawnUnit(team, Gun(), at + new Vector2(i % 5 - 2, i / 5 - 1)));
        return list;
    }
    static void Run(World w, float seconds, params Bot[] bots) { for (int i = 0; i < seconds * World.TicksPerSecond && w.Winner < 0; i++) { foreach (var b in bots) b.Step(); w.Step(); } }
    static void Say(World w, int team, Signal what, Vector2 at) => w.Submit(new() { Type = CommandType.Signal, Team = team, Arg = (int)what, X = at.X, Y = at.Y });
    /// <summary>A spot before the base of this team, toward the middle of the map.</summary>
    static Vector2 Front(World w, int team, float far) => Home(w, team) + Vector2.Normalize(new Vector2(56) - Home(w, team)) * far;
    static int Near(IEnumerable<Entity> who, Vector2 at, float r) => who.Count(e => e.Alive && Vector2.Distance(e.Pos, at) < r);

    [Fact]
    public void SendsHelpWhenAMatesBaseIsAttackedAndKeepsAGuard()
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        var army = Army(w, 1, 16, Front(w, 1, 10)); Run(w, 3, bot);
        var foes = Army(w, 2, 4, Front(w, 0, 7)); foreach (var f in foes) f.Hp = f.MaxHp = 3000;
        var hall = w.Find(w.Teams[0].BaseId)!; hall.Hp = hall.MaxHp = 1e5f; // it is a long walk
        int came = 0; for (int i = 0; i < 65; i++) { Run(w, 1, bot); came = Math.Max(came, Near(army, Home(w, 0), 20)); }
        Assert.True(came >= 8, $"{came} came");
        Assert.True(Near(army, Home(w, 1), 25) >= 3, $"{Near(army, Home(w, 1), 25)} stayed");
    }

    [Fact]
    public void ItsOwnBaseComesFirst()
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        var army = Army(w, 1, 16, Front(w, 1, 10)); Run(w, 3, bot);
        foreach (var f in Army(w, 2, 3, Front(w, 0, 7)).Concat(Army(w, 3, 3, Front(w, 1, 8)))) f.Hp = f.MaxHp = 5000;
        Run(w, 30, bot);
        Assert.Equal(0, bot.Helped); Assert.Equal(0, Near(army, Home(w, 0), 25));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void AttacksWhereAHumanMateAsks(int foe)
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        Army(w, 1, 12, Front(w, 1, 10)); Run(w, 2, bot);
        Assert.Empty(bot.Attacks); // too early for an attack of its own
        Say(w, 0, Signal.Attack, Home(w, foe)); Run(w, 3, bot);
        Assert.Equal(foe, bot.Target); Assert.Equal(Home(w, foe), Assert.Single(bot.Attacks).goal);
    }

    [Fact]
    public void AttacksAPlaceAwayFromAnyBaseAndComesBack()
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        foreach (var e in w.Entities) if (e.Team == World.Neutral && e.Kind == Kind.Unit) e.Hp = 0;
        var army = Army(w, 1, 12, Front(w, 1, 10)); Run(w, 2, bot);
        var at = new Vector2(38, 104) is var p && Vector2.Distance(p, Home(w, 1)) < 60 ? p : new Vector2(8, 38);
        Say(w, 0, Signal.Attack, at);
        int close = 0; for (int i = 0; i < 60; i++) { Run(w, 1, bot); close = Math.Max(close, Near(army, at, 9)); }
        Assert.True(close >= 8, $"{close} arrived"); Assert.Equal(0, bot.Fails);
        Assert.False(Assert.Single(bot.Ends).failed);
    }

    [Fact]
    public void JoinsWhenMostOfAHumanMatesArmyMarchesOnABase()
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        Army(w, 1, 16, Front(w, 1, 10)); var mates = Army(w, 0, 16, Front(w, 0, 10));
        Run(w, 46, bot); Assert.Equal(0, bot.Joined);
        void March(int n) => w.Submit(new() { Type = CommandType.AttackMove, Team = 0, Units = [.. mates.Take(n).Select(e => e.Id)], X = Home(w, 3).X, Y = Home(w, 3).Y });
        March(3); Run(w, 4, bot); Assert.Equal(0, bot.Joined); // a few units are no attack
        March(16); Run(w, 4, bot);
        Assert.Equal(1, bot.Joined); Assert.Equal(3, bot.Target);
    }

    [Fact]
    public void FallsBackWhenAsked()
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        var army = Army(w, 1, 12, Front(w, 1, 10)); Run(w, 2, bot);
        Say(w, 0, Signal.Attack, Home(w, 2)); Run(w, 12, bot);
        Say(w, 0, Signal.FallBack, Home(w, 0)); Run(w, 40, bot);
        Assert.True(Near(army, Home(w, 1), 25) >= 10); Assert.Single(bot.Attacks); Assert.Equal(0, bot.Fails);
    }

    [Fact]
    public void AMessageFromTheOtherSideMeansNothing()
    {
        var w = New([0, 0, 1, 1], human: 2); var bot = new Bot(w, 1, 1);
        Army(w, 1, 12, Front(w, 1, 10)); Run(w, 2, bot);
        Say(w, 2, Signal.Attack, Home(w, 3)); Run(w, 5, bot);
        Assert.Empty(bot.Attacks);
    }

    [Fact]
    public void WithoutABaseItsArmyGuardsTheMate()
    {
        var w = New([0, 0, 1, 1], human: 0); var bot = new Bot(w, 1, 1);
        var army = Army(w, 1, 8, Front(w, 1, 10)); Run(w, 2, bot);
        w.Find(w.Teams[1].BaseId)!.Hp = 0;
        Run(w, 60, bot);
        Assert.True(Near(army, Home(w, 0), 25) >= 6);
    }

    [Fact]
    public void OpponentsAreNotAllAfterTheSamePlayer()
    {
        // Free for all: over many matches the human gets no more than a fair share of the first targets.
        int human = 0, all = 0; const int matches = 60;
        for (ulong seed = 1; seed <= matches; seed++)
        {
            var w = new World(new() { Seed = seed, Map = Map.Large, Players = [new(0), new(1, Human: false), new(2, Human: false), new(3, Human: false)] });
            var targets = Enumerable.Range(1, 3).Select(i => new Bot(w, i, seed).Target).ToList();
            human += targets.Count(t => t == 0); if (targets.All(t => t == 0)) all++;
        }
        Assert.InRange(human / (matches * 3f), 0.2f, 0.45f); Assert.True(all < matches / 6, $"{all} of {matches} matches start three against one");
    }

    [Fact]
    public void GoesForTheNextOpponentWhenOneIsBeaten()
    {
        var w = New([0, 1, 2]); var bot = new Bot(w, 0, 1);
        int first = bot.Target;
        w.Find(w.Teams[first].BaseId)!.Hp = 0; Run(w, 3, bot);
        Assert.Equal(3 - first, bot.Target);
    }

    [Fact]
    public void MatesShareOutTheLoot()
    {
        // Two AI heroes never open what the other is on its way to, and between them they clear their part of the map.
        var w = New([0, 0, 1, 1], 3); var bots = new[] { new Bot(w, 0, 3), new Bot(w, 1, 3) };
        Run(w, 400, bots);
        Assert.All(bots, b => Assert.True(w.Teams[b.Side].ChestsOpened >= 2, $"{w.Teams[b.Side].ChestsOpened} chests"));
    }

    [Fact]
    public void QuickMessagesAreCheckedAndLimited()
    {
        var w = New([0, 0, 1, 1]);
        var heard = 0; void Step(Signal s, float x = 5) { Say(w, 0, s, new(x, 5)); w.Step(); heard += w.Events.Count(e => e.Type == EventType.Signal); }
        Step((Signal)99); Step(Signal.Help, float.NaN); Assert.Equal(0, heard);
        for (int i = 0; i < 60; i++) Step(Signal.Help);
        Assert.Equal(3, heard);
    }
}

public class MenderTests
{
    [Fact]
    public void TheAiKeepsItsMedicsApartFromItsFighters()
    {
        int menders = 0;
        foreach (ulong seed in new ulong[] { 1, 2, 3 })
        {
            var w = new World(new WorldOptions { Seed = seed }); var bots = new[] { new Bot(w, 0, seed), new Bot(w, 1, seed) };
            foreach (var t in w.Teams) { w.Give(t, "pas_medic", 9); w.Give(t, "body_walk", 9); }
            int most = 0;
            while (w.Winner < 0 && w.Seconds < 720)
            {
                foreach (var b in bots) b.Step();
                w.Step();
                if (w.Tick % 30 != 0) continue;
                foreach (var t in w.Teams)
                {
                    var army = w.Entities.Where(e => e.Team == t.Index && e.Kind == Kind.Unit).ToList();
                    most = Math.Max(most, army.Count(e => e.Aide));
                    Assert.True(army.Count(e => e.Aide) <= 4, $"{army.Count(e => e.Aide)} of {army.Count} at {w.Seconds:0}");
                }
            }
            if (most > 0) menders++;
        }
        Assert.True(menders >= 2);
    }
}
