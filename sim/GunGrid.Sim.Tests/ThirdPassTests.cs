using System.Numerics;

namespace GunGrid.Sim.Tests;

public class ThirdPassTests
{
    static World New(ulong seed = 1, bool arena = false) => new(new WorldOptions { Seed = seed, Arena = arena });
    static void Run(World w, float seconds, Action? each = null) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) { w.Step(); each?.Invoke(); } }
    static void Do(World w, CommandType type, int[] units, float x = 0, float y = 0, int target = 0, bool queue = false, int team = 0)
        => w.Submit(new Command { Type = type, Team = team, Units = units, X = x, Y = y, Target = target, Queue = queue });
    static Design Cloaked(string body = "body_walk", string gun = "wpn_cannon") => Make.D(4, Make.At(body, 1, 2), Make.At(gun, 1, 1), Make.At("pas_stealth", 1, 3));
    static Design Plain(string body = "body_walk") => Make.D(4, Make.At(body, 1, 2), Make.At("wpn_cannon", 1, 1));
    static Design Bare => Make.D(4, Make.At("body_walk", 1, 1));
    static Entity Sturdy(Entity e, float hp = 1e5f) { e.Hp = e.MaxHp = hp; return e; }

    // ---------------------------------------------------------------- retreat

    [Fact]
    public void RetreatGoesToTheNearestDepotButLootGoesHome()
    {
        var w = New();
        w.Teams[0].Carbon = 5000;
        var builder = w.Entities.First(e => e.Kind == Kind.Worker && e.Team == 0);
        w.Submit(new Command { Type = CommandType.Build, Team = 0, Units = [builder.Id], Text = "depot", X = 20, Y = 54 });
        Run(w, 25);
        var depot = w.Entities.Single(e => e.Kind == Kind.Depot && e.Done);
        var home = w.Find(w.Teams[0].BaseId)!;
        var empty = w.SpawnUnit(0, Plain(), new Vector2(23, 57)); var loaded = w.SpawnUnit(0, Plain(), new Vector2(23, 58.5f));
        loaded.Carried.Add(Make.Mod("pas_rate"));
        Do(w, CommandType.Return, [empty.Id, loaded.Id]);
        w.Step();
        Assert.True(Vector2.Distance(empty.Order.Pos, depot.Pos) < 3, $"{empty.Order.Type} {empty.Order.Pos} {depot.Pos}");
        Assert.True(Vector2.Distance(loaded.Order.Pos, home.Pos) < 5);
        float near = 99; // it may go after a Rogue once it has arrived
        Run(w, 10, () => near = Math.Min(near, Vector2.Distance(empty.Pos, depot.Pos)));
        Assert.Empty(loaded.Carried);
        Assert.True(near < 3.2f, $"came to {near:0.0}");
    }

    // ---------------------------------------------------------------- sneaking

    [Fact]
    public void SneakingUnitsPassTheEnemySilentlyAndWait()
    {
        var w = New(arena: true);
        var spy = w.SpawnUnit(0, Cloaked(), new Vector2(8, 18));
        var foe = Sturdy(w.SpawnUnit(1, Plain(), new Vector2(18, 19.5f)));
        Do(w, CommandType.Sneak, [spy.Id], 27, 18);
        Run(w, 16, () => Assert.True(spy.LastShotTick < 0));
        Assert.True(spy.Order.Arrived);
        Assert.Equal(spy.MaxHp, spy.Hp);
        Assert.Equal(foe.MaxHp, foe.Hp);
        // Next to the enemy it still waits, until told to attack.
        Do(w, CommandType.Sneak, [spy.Id], 20, 18);
        Run(w, 10, () => Assert.True(spy.LastShotTick < 0));
        Do(w, CommandType.AttackMove, [spy.Id], 18, 18);
        Run(w, 3);
        Assert.True(foe.Hp < foe.MaxHp);
    }

    [Fact]
    public void SneakingUnitsHoldFireWhenHitAndWarnOnce()
    {
        var w = New(arena: true);
        var spy = Sturdy(w.SpawnUnit(0, Cloaked(), new Vector2(10, 18)));
        w.SpawnUnit(1, Plain(), new Vector2(18, 20));
        w.SpawnUnit(1, Make.D(4, Make.At("body_walk", 1, 1), Make.At("pas_detect", 1, 2)), new Vector2(18, 21));
        int warnings = 0;
        Do(w, CommandType.Sneak, [spy.Id], 18, 17);
        Run(w, 8, () => { warnings += w.Events.Count(e => e.Type == EventType.Message && e.Team == 0 && e.Text!.Contains("under fire")); });
        Assert.True(spy.Hp < spy.MaxHp);
        Assert.True(spy.LastShotTick < 0);
        Assert.Equal(OrderType.Sneak, spy.Order.Type);
        Assert.InRange(warnings, 1, 2);
    }

    [Fact]
    public void ASneakingGroupKeepsTogetherAndRunsQueuedOrders()
    {
        var w = New(arena: true);
        var slow = w.SpawnUnit(0, Cloaked(), new Vector2(8, 17)); var fast = w.SpawnUnit(0, Cloaked("body_drive"), new Vector2(8, 20));
        Assert.True(fast.Speed > slow.Speed * 1.1f);
        Do(w, CommandType.Sneak, [slow.Id, fast.Id], 26, 18);
        Do(w, CommandType.AttackMove, [slow.Id, fast.Id], 28, 18, queue: true);
        Run(w, 4);
        Assert.True(MathF.Abs(slow.Pos.X - fast.Pos.X) < 1.2f, $"{slow.Pos} {fast.Pos}");
        Run(w, 16);
        Assert.All(new[] { slow, fast }, e => Assert.NotEqual(OrderType.Sneak, e.Order.Type));
        Assert.True(slow.Pos.X > 26);
    }

    [Theory]
    [InlineData(false, 1.5f)]
    [InlineData(true, 1f)]
    public void OnlyTheFirstVolleyOutOfAnUndetectedCloakIsAnAmbush(bool detected, float factor)
    {
        var w = New(arena: true);
        // A slow gun could cloak again between shots; it must not earn the bonus every time.
        var gun = w.SpawnUnit(0, Cloaked(gun: "wpn_arty"), new Vector2(12, 18));
        Sturdy(w.SpawnUnit(1, Bare, new Vector2(18, 18)));
        if (detected) w.SpawnUnit(1, Make.D(4, Make.At("body_walk", 1, 1), Make.At("pas_detect", 1, 2)), new Vector2(12, 24));
        Do(w, CommandType.Sneak, [gun.Id], 12.2f, 18);
        Run(w, 2);
        Do(w, CommandType.Hold, [gun.Id]);
        var shots = new List<float>(); var seen = new HashSet<Projectile>();
        Run(w, 12, () => { foreach (var p in w.Projectiles) if (seen.Add(p)) shots.Add(p.Damage / (p.Crit ? Design.CritMultiplier : 1)); });
        Assert.True(shots.Count >= 3, $"{shots.Count} shots");
        Assert.Equal(factor, shots[0] / shots[1], 2);
        Assert.Equal(shots[1], shots[2], 2);
    }

    // ---------------------------------------------------------------- AI and cloaks

    [Fact]
    public void TheAiBuysADetectorAfterCloakedUnitsFiredAtIt()
    {
        World Play(bool attack)
        {
            var w = New(3); var bot = new Bot(w, 1, 3); var t = w.Teams[1];
            w.Executing += c => { if (c.Team == 1 && c.Type == CommandType.Buy && t.Shop[c.Arg]?.Module.Def.Id == "pas_detect") t.Tier3Tick = -1; };
            if (attack) { var spy = Sturdy(w.SpawnUnit(0, Cloaked(), new Vector2(55, 14))); Do(w, CommandType.Hold, [spy.Id]); }
            for (int i = 0; i < 60 * World.TicksPerSecond; i++)
            {
                if (i == 40 * World.TicksPerSecond) foreach (var e in w.Entities) if (e.Team == 0 && e.Kind == Kind.Unit) e.Hp = 0; // no fighting at home while shopping
                // Carbon stays below what ordinary shopping wants to keep.
                if (i % 30 == 0) { t.Carbon = 90; t.Silicon = 100; for (int k = 0; k < 4; k++) t.Shop[k] = new Offer(Make.Mod("pas_detect"), 70, 90); }
                bot.Step(); w.Step();
            }
            return w;
        }
        Assert.Equal(-1, Play(true).Teams[1].Tier3Tick);
        Assert.Equal(0, Play(false).Teams[1].Tier3Tick);
    }

    [Theory, InlineData(1), InlineData(2), InlineData(3)]
    public void AnAiWaveOfCloakedUnitsSneaks(int seed)
    {
        var w = New((ulong)seed); var bot = new Bot(w, 1, (ulong)seed);
        foreach (var e in w.Entities) if (e.Kind == Kind.Base && e.Team == 0) Sturdy(e);
        var wave = new List<Entity>();
        bool sneaked = false; float closest = 99;
        // Every unit it builds gets a cloak, as if its designs had one.
        for (int i = 0; i < 900 * World.TicksPerSecond && !(sneaked && closest < 12); i++)
        {
            foreach (var e in w.Entities) if (e.Team == 1 && e.Kind == Kind.Unit) e.Stealth = true;
            bot.Step(); w.Step();
            foreach (var e in w.Entities)
                if (e.Team == 1 && e.Kind == Kind.Unit)
                {
                    sneaked |= e.Order.Type == OrderType.Sneak;
                    if (bot.Sneaks > 0 && e.Order.Type == OrderType.AttackMove) closest = Math.Min(closest, Vector2.Distance(e.Pos, new(10, 60)));
                }
        }
        Assert.True(bot.Sneaks > 0);
        Assert.True(sneaked);
        Assert.True(closest < 12, $"came to {closest:0.0}");
    }

    // ---------------------------------------------------------------- plans, surrender, difficulty

    [Fact]
    public void ReplacedPlansStayInTheHistoryWithTheirOwnResults()
    {
        var w = New(); var t = w.Teams[0];
        int Uid(string id) => t.Modules.Values.First(o => o.Module.Def.Id == id).Module.Uid;
        void Save(int arg, string name, params LayoutItem[] l) { w.Submit(new Command { Type = CommandType.SaveDesign, Team = 0, Grid = 4, Arg = arg, Text = name, Layout = l }); w.Step(); }
        Save(0, "Old", new(Uid("body_walk"), 1, 2, 0), new(Uid("wpn_cannon"), 1, 1, 0));
        int id = t.Designs.Keys.Single();
        var old = w.SpawnUnit(0, t.Designs[id], new Vector2(20, 60));
        var foe = w.SpawnUnit(1, Bare, new Vector2(23, 60));
        Save(id, "New", new(Uid("body_drive"), 1, 2, 0), new(Uid("wpn_cannon"), 1, 1, 0));
        w.SpawnUnit(0, t.Designs[id], new Vector2(6, 66));
        w.Submit(new Command { Type = CommandType.Dismantle, Team = 0, Arg = id });
        Run(w, 25); // a Rogue may come first
        Assert.False(foe.Alive);
        old.Hp = 0; w.Step();
        Assert.Empty(t.Designs);
        var a = t.Plans.Single(p => p.Design.Name == "Old"); var b = t.Plans.Single(p => p.Design.Name == "New");
        Assert.Equal((1, 1), (a.Tally.Built, a.Tally.Lost));
        Assert.True(a.Tally.Kills >= 1); // a Rogue may wander into the fight as well
        Assert.Equal(t.Tallies[id].Kills, a.Tally.Kills);
        Assert.True(a.Tally.Damage > 0);
        Assert.Equal((1, 0, 0), (b.Tally.Built, b.Tally.Lost, b.Tally.Kills));
        Assert.Equal(BodyType.Walking, a.Design.Body);
        Assert.Contains(t.Plans, p => p.Design.Id == -1 && p.Tally.Built == 1); // the hero counts as well
    }

    [Fact]
    public void TheDamageBoostAppliesToOneSideOnly()
    {
        float Dealt(int shooter)
        {
            var w = new World(new() { Arena = true, Players = [new(0, 1.5f), new(1)] });
            w.SpawnUnit(shooter, Plain(), new Vector2(15, 18), 0);
            var foe = Sturdy(w.SpawnUnit(1 - shooter, Bare, new Vector2(18, 18)));
            while (foe.Hp == foe.MaxHp) w.Step();
            return foe.MaxHp - foe.Hp;
        }
        Assert.Equal(1.5f, Dealt(0) / Dealt(1), 2);
    }

    [Fact]
    public void ASurrenderedMatchWithABoostReplaysExactly()
    {
        string folder = Directory.CreateTempSubdirectory("gungrid").FullName;
        try
        {
            var w = new World(new() { Seed = 5, Players = [new(0, 1.25f), new(1)] });
            var bots = new[] { new Bot(w, 0, 5), new Bot(w, 1, 5) };
            var log = new MatchLog(w, folder, "Player", "AI");
            while (w.Winner < 0)
            {
                foreach (var b in bots) b.Step();
                if (w.Seconds > 250) Do(w, CommandType.Surrender, []);
                w.Step(); log.Step();
            }
            Assert.Equal((1, 0), (w.Winner, w.Surrendered));
            var r = MatchLog.Read(Directory.GetFiles(folder, "*.jsonl").Single());
            var again = new World(r.Options);
            Assert.Equal(-1, MatchLog.Replay(r, again));
            Assert.Equal((1, 0, w.Hash()), (again.Winner, again.Surrendered, again.Hash()));
            Assert.NotEqual(-1, MatchLog.Replay(r, New(5))); // without the boost it is another match
            string text = File.ReadAllText(Directory.GetFiles(folder, "*.md").Single());
            Assert.Contains("AI won, Player surrendered", text);
            Assert.Contains("Player deals x1.25", text);
        }
        finally { Directory.Delete(folder, true); }
    }

    // ---------------------------------------------------------------- drawing aids

    [Theory]
    [InlineData("body_walk", "body_fly", false, true)]
    [InlineData("body_fly", "body_walk", true, false)]
    [InlineData("body_walk", "body_walk", false, false)]
    public void ShotsRecordWhetherTheyLeaveOrReachAFlyer(string shooter, string target, bool fromAir, bool toAir)
    {
        var w = New(arena: true);
        w.SpawnUnit(0, Plain(shooter), new Vector2(14, 18)); Sturdy(w.SpawnUnit(1, Make.D(4, Make.At(target, 1, 1)), new Vector2(18, 18)));
        var shots = new HashSet<Projectile>();
        Run(w, 3, () => shots.UnionWith(w.Projectiles.Where(p => p.Team == 0)));
        Assert.NotEmpty(shots);
        Assert.All(shots, p => { Assert.Equal(fromAir, p.FromAir); Assert.Equal(toAir, p.ToAir); Assert.InRange(p.AimDistance, 1, 9); });
    }
}

public class MatchNoteTests
{
    [Fact]
    public void LogNamesControlsPingAndPauses()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var w = new World(new() { Seed = 3 });
            var log = new MatchLog(w, folder, "Ann", "Bob", new DateTime(2026, 1, 2, 3, 4, 5), new("0.1.0", ["Windows ARM64", "Steam Deck"], "LAN"));
            log.Note(new(NoteKind.Controls, 0, Text: "Mouse and keyboard")); log.Note(new(NoteKind.Controls, 1, Text: "Steam Deck controls"));
            for (int i = 0; i < 300; i++)
            {
                if (i == 225) log.Note(new(NoteKind.Controls, 1, Text: "Mouse and keyboard"));
                if (i == 100) { log.Note(new(NoteKind.Ping, 0, 40)); log.Note(new(NoteKind.Ping, 0, 60)); log.Note(new(NoteKind.Pause, 1)); log.Note(new(NoteKind.Resume, 0, 12)); log.Note(new(NoteKind.Designer, 0, 7)); }
                w.Step(); log.Step();
            }
            log.Note(new(NoteKind.Stopped, 0, Text: "connection lost")); log.Close();
            string s = log.Summary();
            foreach (var part in new[] { "stopped (connection lost)", "multiplayer over LAN", "Bob on Steam Deck", "Controls of Ann: Mouse and keyboard.", "Steam Deck controls 75%, Mouse and keyboard 25%", "0:07 Bob switched to Mouse and keyboard", "Ping 50 ms on average, 60 at worst", "1 times by Bob, 12 s", "Ann opened the designer 1 times for 7 s" })
                Assert.Contains(part, s);
            Assert.Equal(s, log.Summary()); // reading it changes nothing
            var r = MatchLog.Read(Path.Combine(folder, "2026-01-02-030405-3.jsonl"));
            Assert.Equal(9, r.Notes.Count); Assert.Equal("LAN", r.Info!.Connection);
        }
        finally { Directory.Delete(folder, true); }
    }
}
