using System.Numerics;

namespace GunGrid.Sim.Tests;

/// <summary>More than two players: the large map, teams, and who is out when.</summary>
public class FourPlayerTests
{
    static World New(int[] sides, ulong seed = 1, float[]? damage = null, bool[]? human = null) =>
        new(new WorldOptions { Seed = seed, Map = Map.Large, Players = [.. sides.Select((s, i) => new PlayerSetup(s, damage?[i] ?? 1, human?[i] ?? true))] });
    static void Run(World w, float seconds) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) w.Step(); }
    static Design Gun(string body = "body_walk", string gun = "wpn_cannon") => Make.D(4, Make.At(body, 1, 2), Make.At(gun, 1, 1));
    static Entity Base(World w, int team) => w.Find(w.Teams[team].BaseId)!;
    static void Fell(World w, int team) { Base(w, team).Hp = 0; Run(w, 0.1f); }
    /// <summary>Open ground of the lower left quarter, away from every guard.</summary>
    static readonly Vector2 Field = new(38, 104);
    static void NoRogues(World w) { foreach (var e in w.Entities) if (e.Team == World.Neutral && e.Kind == Kind.Unit) e.Hp = 0; w.Step(); }

    static Vector2 Turned(Vector2 p, int size) => new(size - p.Y, p.X);

    [Theory]
    [InlineData(Map.Large, 4)]
    [InlineData(Map.Load, 8)]
    public void EveryQuarterIsTheSameAndEverythingIsReachable(string name, int bases)
    {
        var m = Map.Named(name); int n = m.Size;
        var paths = new Paths(m);
        Assert.Equal(bases, m.Spots.Count(s => s.Kind == "base"));
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int a = m.Index(x, y), b = m.Index(n - 1 - y, x);
                Assert.Equal((m.Terrain[a], m.Height[a]), (m.Terrain[b], m.Height[b]));
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if ((dx, dy) != (0, 0) && m.Inside(x + dx, y + dy))
                            Assert.True(m.CanStep(x, y, x + dx, y + dy, BodyType.Walking) == m.CanStep(n - 1 - y, x, n - 1 - y - dy, x + dx, BodyType.Walking), $"{x},{y} > {dx},{dy}");
            }
        foreach (var s in m.Spots) Assert.Contains(m.Spots, o => o.Kind == s.Kind && o.Tier == s.Tier && Vector2.Distance(o.Pos, Turned(s.Pos, n)) < 0.01f);
        foreach (var body in new[] { BodyType.Walking, BodyType.Driving })
            foreach (var home in m.Spots.Where(s => s.Kind == "base"))
                foreach (var s in m.Spots)
                {
                    float d = paths.Distance(s.Pos, home.Pos, body), turned = paths.Distance(Turned(s.Pos, n), Turned(home.Pos, n), body);
                    Assert.True(d < 1000, $"{s.Kind} at {s.Pos} cannot reach {home.Pos}");
                    Assert.True(MathF.Abs(d - turned) < 1.5f, $"{s.Kind} {s.Pos} to {home.Pos}: {d}, turned {turned}"); // spots on a line between tiles round one way
                }
    }

    /// <summary>The textbook way: distances from a goal by a sorted queue, worked out from nothing.</summary>
    static float[] Plain(Map m, Vector2 goal, BodyType body)
    {
        int n = m.Size; var dist = new float[n * n]; Array.Fill(dist, float.MaxValue);
        int Half(float v) { float line = MathF.Round(v); return MathF.Abs(v - line) < 0.01f ? (int)line * 2 : (int)v * 2 + 1; }
        int gx = Half(goal.X), gy = Half(goal.Y);
        var open = new PriorityQueue<int, float>();
        for (int r = 0; open.Count == 0; r++)
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                    if (Math.Max(Math.Abs(2 * x + 1 - gx), Math.Abs(2 * y + 1 - gy)) == r && m.Passable(x, y, body)) { dist[m.Index(x, y)] = 0; open.Enqueue(m.Index(x, y), 0); }
        while (open.TryDequeue(out int cur, out float d))
        {
            if (d > dist[cur]) continue;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    int x = cur % n + dx, y = cur / n + dy;
                    if ((dx, dy) == (0, 0) || !m.Inside(x, y) || !m.CanStep(cur % n, cur / n, x, y, body)) continue;
                    float to = d + (dx != 0 && dy != 0 ? 1.414f : 1) / m.SpeedFactor(new(x + .5f, y + .5f), body);
                    if (to < dist[m.Index(x, y)]) { dist[m.Index(x, y)] = to; open.Enqueue(m.Index(x, y), to); }
                }
        }
        return dist;
    }

    [Theory]
    [InlineData(Map.Small)]
    [InlineData(Map.Large)]
    public void KeptAndNewPathsAreExactlyThoseOfAPlainSearch(string name)
    {
        var m = Map.Named(name); var paths = new Paths(m); var rng = new Rng(5);
        var goals = m.Spots.Where((_, i) => i % 5 == 0).Select(s => s.Pos).Concat(Enumerable.Range(0, 6).Select(_ => new Vector2(rng.Range(2f, m.Size - 2f), rng.Range(2f, m.Size - 2f)))).ToList();
        var standing = new List<int>(); int id = 1;
        for (int round = 0; round < 60; round++)
        {
            if (round % 10 == 9 && standing.Count > 0) { m.Release(standing[0]); standing.RemoveAt(0); }
            else
            {
                int size = rng.Range(2, 4), x, y;
                // Close to a goal now and then, where it matters most.
                do { var near = goals[rng.Next(goals.Count)]; bool close = round % 3 == 0; x = close ? (int)near.X + rng.Range(-4, 4) : rng.Next(m.Size); y = close ? (int)near.Y + rng.Range(-4, 4) : rng.Next(m.Size); } while (!m.CanPlace(x, y, size));
                m.Occupy(x, y, size, id); standing.Add(id++);
            }
            foreach (var g in goals) foreach (var body in new[] { BodyType.Walking, BodyType.Driving }) if ((round + (int)g.X) % 3 == 0 || round > 56) Assert.Equal(Plain(m, g, body), paths.Field(g, body));
        }
    }

    [Fact]
    public void TeamMatesStartSideBySideAndCornersAreDrawnByLot()
    {
        var corners = new HashSet<int>(); var pairs = new HashSet<(int, int)>();
        for (ulong seed = 1; seed <= 40; seed++)
        {
            var w = New([0, 1, 0, 1], seed);
            var at = w.Teams.Select(t => t.Start).ToArray();
            Assert.Equal(4, at.Distinct().Count());
            foreach (var (a, b) in new[] { (0, 2), (1, 3) }) Assert.True((at[a] - at[b] + 4) % 4 is 1 or 3, $"seed {seed}: {string.Join(",", at)}");
            corners.Add(at[0]); pairs.Add((at[0], at[2]));
            var duel = New([0, 1], seed);
            Assert.Equal(2, Math.Abs(duel.Teams[0].Start - duel.Teams[1].Start)); // opposite corners
        }
        Assert.Equal(4, corners.Count); Assert.True(pairs.Count >= 6);
        for (ulong seed = 1; seed < 5; seed++) Assert.Equal([3, 1, 0], new World(new() { Seed = seed, Map = Map.Large, Players = [new(0, Start: 3), new(1, Start: 1), new(2, Start: 0)] }).Teams.Select(t => t.Start));
    }

    [Fact]
    public void EveryPlayerStartsWithTheSame()
    {
        var w = New([0, 1, 2, 3]);
        foreach (var t in w.Teams)
        {
            Assert.Equal(5, w.Entities.Count(e => e.Team == t.Index && e.Kind == Kind.Worker));
            Assert.Equal(w.Teams[0].Modules.Values.Select(o => o.Module.Def.Id), t.Modules.Values.Select(o => o.Module.Def.Id));
            Assert.Equal(w.Teams[0].Shop.Select(o => o!.Module.Def.Id), t.Shop.Select(o => o!.Module.Def.Id));
        }
        Run(w, 60);
        var got = w.Teams.Select(t => t.Gathered).ToArray();
        Assert.True(got.Min() > got.Max() * 0.85f, string.Join(" ", got));
    }

    [Fact]
    public void ASideSharesItsSightAndItsDetectors()
    {
        var w = New([0, 0, 1, 2]); NoRogues(w);
        var spy = w.SpawnUnit(1, Gun(), Field); var foe = w.SpawnUnit(2, Gun("body_drive"), Field + new Vector2(6, 0));
        foreach (var e in new[] { spy, foe }) { e.Hp = e.MaxHp = 1e6f; e.Mounts = []; }
        Run(w, 0.5f);
        Assert.True(w.CanSee(0, foe)); Assert.True(w.CanSee(0, spy)); Assert.False(w.CanSee(3, foe));
        Assert.True(w.Teams[0].Explored[w.Map.IndexOf(Field)]); Assert.False(w.Teams[3].Explored[w.Map.IndexOf(Field)]);
        foe.Stealth = true; Run(w, 0.5f);
        Assert.False(w.CanSee(0, foe));
        spy.DetectRange = 9; Run(w, 0.5f);
        Assert.True(w.CanSee(0, foe)); Assert.False(w.CanSee(3, foe));
    }

    [Fact]
    public void TeamMatesDoNotHurtEachOther()
    {
        var w = New([0, 0, 1, 1]); NoRogues(w);
        var gun = w.SpawnUnit(0, Gun("body_walk", "wpn_arty"), Field); var mate = w.SpawnUnit(1, Gun(), Field + new Vector2(6, 0));
        w.Submit(new() { Type = CommandType.Attack, Team = 0, Units = [gun.Id], Target = mate.Id });
        Run(w, 6);
        Assert.Equal(mate.MaxHp, mate.Hp); Assert.NotEqual(OrderType.Attack, gun.Order.Type);
        // Shells at an enemy right beside the mate spare the mate.
        var foe = w.SpawnUnit(2, Gun(), mate.Pos + new Vector2(0.8f, 0)); foe.Hp = foe.MaxHp = 1e6f; foe.Mounts = [];
        mate.Mounts = [];
        Run(w, 10);
        Assert.True(foe.Hp < foe.MaxHp); Assert.Equal(mate.MaxHp, mate.Hp);
    }

    [Fact]
    public void ATeamFightsOnUntilItsLastBaseFalls()
    {
        var w = New([0, 0, 1, 1]);
        var left = w.SpawnUnit(0, Gun(), Field);
        Fell(w, 0);
        Assert.Equal(-1, w.Winner); Assert.False(w.Teams[0].Out); Assert.True(left.Alive);
        Vector2 to = Field + new Vector2(4, 0);
        w.Submit(new() { Type = CommandType.Move, Team = 0, Units = [left.Id], X = to.X, Y = to.Y }); Run(w, 5);
        Assert.True(Vector2.Distance(left.Pos, to) < 1);
        // No base, no workers and no hero.
        w.Teams[0].Carbon = 1000; w.Submit(new() { Type = CommandType.TrainWorker, Team = 0 }); w.Submit(new() { Type = CommandType.Resurrect, Team = 0 }); w.Submit(new() { Type = CommandType.Return, Team = 0, Units = [left.Id] });
        Run(w, 20);
        Assert.Equal(1000, w.Teams[0].Carbon);
        Fell(w, 1);
        Assert.Equal(1, w.Winner); Assert.True(w.Teams[0].Out && w.Teams[1].Out);
    }

    [Fact]
    public void APlayerWithoutABaseStillMinesAtADepot()
    {
        var w = New([0, 0, 1, 1]); NoRogues(w);
        w.Teams[0].Carbon = 5000; Array.Fill(w.Teams[0].Explored, true);
        var crew = w.Entities.Where(e => e.Team == 0 && e.Kind == Kind.Worker).ToList();
        var node = w.Entities.Where(e => e.Kind == Kind.Resource && Vector2.Distance(e.Pos, Base(w, 0).Pos) > 15).MinBy(e => Vector2.Distance(e.Pos, Base(w, 0).Pos))!;
        var spot = Enumerable.Range(-7, 15).SelectMany(y => Enumerable.Range(-7, 15).Select(x => new Vector2(MathF.Round(node.Pos.X) + x, MathF.Round(node.Pos.Y) + y))).Where(p => w.BuildProblem(0, "depot", p) == null).MinBy(p => Vector2.Distance(p, node.Pos));
        w.Submit(new() { Type = CommandType.Build, Team = 0, Units = [crew[0].Id], Text = "depot", X = spot.X, Y = spot.Y });
        Run(w, 60);
        Assert.Contains(w.Entities, e => e.Kind == Kind.Depot && e.Done);
        Fell(w, 0);
        int before = w.Teams[0].Gathered; Run(w, 60);
        Assert.True(w.Teams[0].Gathered > before);
    }

    [Fact]
    public void InAFreeForAllTheLoserDisappearsAndTheOthersPlayOn()
    {
        var w = New([0, 1, 2, 3]);
        var left = w.SpawnUnit(2, Gun(), Field);
        Fell(w, 2);
        Assert.Equal(-1, w.Winner); Assert.True(w.Teams[2].Out);
        Assert.DoesNotContain(w.Entities, e => e.Team == 2); Assert.False(left.Alive);
        w.Submit(new() { Type = CommandType.TrainWorker, Team = 2 }); Run(w, 1); // ignored
        Fell(w, 0); Assert.Equal(-1, w.Winner);
        w.Submit(new() { Type = CommandType.Surrender, Team = 1 }); w.Step();
        Assert.Equal((3, 1), (w.Winner, w.Surrendered));
    }

    [Fact]
    public void BasesThatFallTogetherMakeADraw()
    {
        var w = New([0, 1, 1]);
        foreach (int t in new[] { 0, 1, 2 }) Base(w, t).Hp = 0;
        w.Step();
        Assert.Equal(World.Draw, w.Winner);
    }

    [Fact]
    public void ATeamGivesUpOnlyWhenEveryHumanOnItHas()
    {
        var w = New([0, 0, 1, 1]);
        w.Submit(new() { Type = CommandType.Surrender, Team = 0 }); w.Step();
        Assert.Equal(-1, w.Winner); Assert.True(w.Teams[0].GaveUp);
        w.Submit(new() { Type = CommandType.Surrender, Team = 1 }); w.Step();
        Assert.Equal(1, w.Winner);

        w = New([0, 0, 1, 1], human: [true, false, true, true]); // the mate is the AI
        w.Submit(new() { Type = CommandType.Surrender, Team = 0 }); w.Step();
        Assert.Equal(1, w.Winner);

        w = New([0, 0, 1, 1]); // the mate left earlier: that alone ends nothing
        w.Submit(new() { Type = CommandType.Leave, Team = 0 }); w.Step();
        Assert.Equal(-1, w.Winner);
        w.Submit(new() { Type = CommandType.Surrender, Team = 1 }); w.Step();
        Assert.Equal(1, w.Winner);
    }

    [Fact]
    public void EachPlayerHasADamageFactorOfTheirOwn()
    {
        float Dealt(int shooter)
        {
            var w = New([0, 0, 1, 1], damage: [1, 2, 1, 1.25f]); NoRogues(w);
            w.SpawnUnit(shooter, Gun(), Field, 0);
            var foe = w.SpawnUnit(shooter < 2 ? 2 : 0, Gun(), Field + new Vector2(3, 0)); foe.Hp = foe.MaxHp = 1e4f; foe.Mounts = [];
            while (foe.Hp == foe.MaxHp) w.Step();
            return foe.MaxHp - foe.Hp;
        }
        float plain = Dealt(0);
        Assert.Equal(2, Dealt(1) / plain, 2); Assert.Equal(1.25f, Dealt(3) / plain, 2);
    }

    [Theory]
    [InlineData(new[] { 0, 0, 1, 1 })]
    [InlineData(new[] { 0, 1, 2, 3 })]
    [InlineData(new[] { 0, 1, 1, 1 })]
    [InlineData(new[] { 0, 1, 1 })]
    public void AMatchOfAisReplaysExactly(int[] sides)
    {
        string folder = Directory.CreateTempSubdirectory("gungrid").FullName;
        try
        {
            var w = New(sides, 7, [.. sides.Select((_, i) => 1 + i * 0.25f)], [.. sides.Select((_, i) => i == 0)]);
            var bots = sides.Select((_, i) => new Bot(w, i, 7)).ToArray();
            var log = new MatchLog(w, folder, [.. sides.Select((_, i) => "P" + i)]);
            while (w.Winner < 0 && w.Seconds < 500) { foreach (var b in bots) b.Step(); w.Step(); log.Step(); }
            log.Close();
            Assert.All(w.Teams, t => Assert.True(t.UnitsBuilt > 3));
            var r = MatchLog.Read(Directory.GetFiles(folder, "*.jsonl").Single());
            Assert.Equal(w.Teams.Select(t => (t.Side, t.Start, w.Options.Players[t.Index].Damage, w.Options.Players[t.Index].Human)), r.Options.Players.Select(p => (p.Side, p.Start, p.Damage, p.Human)));
            var again = new World(r.Options);
            Assert.Equal(-1, MatchLog.Replay(r, again)); Assert.Equal(w.Hash(), again.Hash());
            string text = File.ReadAllText(Directory.GetFiles(folder, "*.md").Single());
            Assert.Contains("Vesta Cross 112x112", text); Assert.Contains("P2", text);
        }
        finally { Directory.Delete(folder, true); }
    }
}
