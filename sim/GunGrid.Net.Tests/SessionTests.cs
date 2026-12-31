using System.Net;
using System.Net.Sockets;
using System.Text;
using GunGrid.Sim;

namespace GunGrid.Net.Tests;

/// <summary>Host and guest in one process, over a real connection on this computer.</summary>
public sealed class SessionTests : IDisposable
{
    /// <summary>One side as the game runs it, with the AI giving the orders.</summary>
    sealed class Side(Session s, string? folder = null)
    {
        public readonly Session S = s;
        public World? W; public MatchLog? Log; Bot? _bot;
        public readonly List<MatchNote> Notes = [];
        readonly List<Command> _made = [];
        public Action<World>? Sabotage;
        public bool Orders = true;
        public readonly SortedDictionary<int, ulong> Hashes = [];
        public int Matches; public MatchStart? Start;

        /// <summary>One frame. Returns true if the match moved on.</summary>
        public bool Frame()
        {
            S.Poll();
            if (S.TakeStart() is { } m)
            {
                Matches++;
                Start = m; W = new World(m.Options());
                Log = new MatchLog(W, folder, [.. m.Players.Select(p => p.Name)], m.When, new("t", [.. m.Players.Select(p => p.Platform)], m.Connection));
                S.Noted -= OnNote; S.Noted += OnNote;
                // The AI submits to a world directly. It gets its own orders back through the session instead.
                _bot = new Bot(W, S.Team, m.Seed) { Divert = c => _made.Add(c) };
                S.Note(NoteKind.Controls, text: S.IsHost ? "Mouse and keyboard" : "Steam Deck controls");
            }
            if (W == null || !S.BeginTick(W)) return false;
            W.Step(); Log!.Step(); S.EndTick(W); if (W.Tick % 50 == 0) Hashes[W.Tick] = W.Hash();
            Sabotage?.Invoke(W);
            if (Orders) { _bot!.Step(); foreach (var c in _made) S.Submit(c); }
            _made.Clear();
            return true;
        }
        void OnNote(MatchNote n) { Notes.Add(n); Log!.Note(n); }
    }

    readonly List<Session> _all = [];
    readonly string _a = Directory.CreateTempSubdirectory().FullName, _b = Directory.CreateTempSubdirectory().FullName;
    static readonly Player Ann = new("Ann", "1.0", "Linux x64"), Bob = new("Bob", "1.0", "Windows ARM64");
    Session Keep(Session s) { _all.Add(s); return s; }
    public void Dispose() { foreach (var s in _all) s.Dispose(); Directory.Delete(_a, true); Directory.Delete(_b, true); }

    static void Until(Func<bool> done, Action frame, double seconds = 10, string what = "")
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (!done()) { Assert.True(DateTime.UtcNow < end, "Timed out " + what); frame(); Thread.Sleep(1); }
    }

    static int People(Session s) => s.Lobby?.Humans ?? 0;

    /// <summary>A host and guests in a lobby that the host has set up, or in a match that has begun.</summary>
    List<Side> Table(int guests, Action<Lobby> setup, bool start = true, Func<int, Func<int>?>? lag = null)
    {
        var h = Keep(Session.Host(Ann, 0)); h.Change(setup);
        var all = new List<Side> { new(h, _a) };
        for (int i = 0; i < guests; i++)
        {
            int n = i + 2; all.Add(new(Keep(Session.Join(Bob with { Name = i == 0 ? "Bob" : "Guest" }, $"127.0.0.1:{h.Port}", lag?.Invoke(i))), i == 0 ? _b : null));
            Until(() => all.All(s => People(s.S) == n), () => Step(all));
        }
        if (!start) return all;
        foreach (var s in all) s.S.SetReady(true);
        Until(() => all.All(s => s.W != null), () => Step(all));
        return all;
    }
    /// <summary>The same state everywhere, on the latest tick that all have reached.</summary>
    static void InStep(List<Side> all) { int at = all.Min(s => s.Hashes.Keys.Max()); Assert.True(at >= 150); Assert.All(all, s => Assert.Equal(all[0].Hashes[at], s.Hashes[at])); }
    static bool Step(List<Side> all) { bool moved = false; foreach (var s in all) moved |= s.Frame(); return moved; }
    static void Play(List<Side> all, Func<bool> done, double seconds = 60) { var end = DateTime.UtcNow.AddSeconds(seconds); while (!done()) { Assert.True(DateTime.UtcNow < end, "Timed out at tick " + all[0].W!.Tick); if (!Step(all)) Thread.Sleep(1); } }

    (Side host, Side guest) Pair(Func<int>? lag = null, Player? guest = null, bool start = true)
    {
        var h = Keep(Session.Host(Ann, 0, lag)); var g = Keep(Session.Join(guest ?? Bob, $"127.0.0.1:{h.Port}", lag));
        var (a, b) = (new Side(h, _a), new Side(g, _b));
        Until(() => People(h) == 2 && People(g) == 2, () => { a.Frame(); b.Frame(); });
        if (start) { h.SetReady(true); g.SetReady(true); Until(() => a.W != null && b.W != null, () => { a.Frame(); b.Frame(); }); }
        return (a, b);
    }

    [Fact]
    public void AMatchUnderBadConditionsEndsTheSameOnBothSides()
    {
        var rand = new Random(1);
        var (a, b) = Pair(() => rand.Next(8) == 0 ? 40 : rand.Next(5));
        Assert.Equal(["Ann", "Bob"], a.Start!.Players.Select(p => p.Name)); Assert.Equal(a.Start.Players, b.Start!.Players); Assert.Equal((0, 1), (a.S.Team, b.S.Team));
        var end = DateTime.UtcNow.AddSeconds(200);
        // Without frame pacing: as fast as the turns arrive.
        while ((a.S.Phase == Phase.Playing || b.S.Phase == Phase.Playing) && a.W!.Tick < 7 * 1800 && DateTime.UtcNow < end)
        {
            bool moved = a.Frame(); moved |= b.Frame();
            if (!moved) Thread.Sleep(1);
        }
        if (a.W!.Winner < 0) // long match: give up through the network, which must end it for both
        {
            b.S.Submit(new() { Type = CommandType.Surrender });
            Until(() => a.W.Winner >= 0 && b.W!.Winner >= 0, () => { a.Frame(); b.Frame(); });
        }
        Assert.True(a.W.Tick > 3000);
        Assert.Equal(a.W.Tick, b.W!.Tick); Assert.Equal(a.W.Hash(), b.W.Hash()); Assert.Equal(a.W.Winner, b.W.Winner);
        Assert.Null(a.S.Stopped); Assert.Null(b.S.Stopped);
        Assert.True(a.W.Teams[0].UnitsBuilt > 0 && a.W.Teams[1].UnitsBuilt > 0);
        // Both computers have the same files, to the last byte.
        var fa = Directory.GetFiles(_a).Order().ToArray(); var fb = Directory.GetFiles(_b).Order().ToArray();
        Assert.Equal(2, fa.Length); Assert.Equal(fa.Select(Path.GetFileName), fb.Select(Path.GetFileName));
        for (int i = 0; i < 2; i++) Assert.Equal(File.ReadAllText(fa[i]), File.ReadAllText(fb[i]));
        string text = File.ReadAllText(fa.Single(f => f.EndsWith(".md")));
        Assert.Contains("Controls of Bob: Steam Deck controls", text); Assert.Contains("Ping", text); Assert.Contains("over LAN", text);
        var again = new World(new() { Seed = a.W.Options.Seed });
        Assert.Equal(-1, MatchLog.Replay(MatchLog.Read(fa.Single(f => f.EndsWith(".jsonl"))), again));
        // And another one over the same connection.
        a.S.SetReady(true); b.S.SetReady(true);
        Until(() => a.Matches == 2 && b.Matches == 2 && b.W.Tick > 30, () => { a.Frame(); b.Frame(); });
        Assert.Equal(a.W.Options.Seed, b.W.Options.Seed);
    }

    [Fact]
    public void EitherSidePausesAndEitherResumes()
    {
        var (a, b) = Pair();
        void Both() { a.Frame(); b.Frame(); }
        foreach (var (who, other) in new[] { (a, b), (b, a) })
        {
            Until(() => a.W!.Tick > 20 && a.S.PausedBy < 0 && b.S.PausedBy < 0, Both);
            who.S.Pause(true);
            Until(() => a.S.PausedBy == who.S.Team && b.S.PausedBy == who.S.Team, Both);
            for (int i = 0; i < 30; i++) { Both(); Thread.Sleep(1); }
            int at = a.W!.Tick;
            for (int i = 0; i < 100; i++) { Both(); Thread.Sleep(1); }
            Assert.Equal(at, a.W.Tick); Assert.Equal(at, b.W!.Tick);
            Assert.False(b.S.Waits);
            other.S.Pause(false);
            Until(() => a.W.Tick > at + 20 && b.W.Tick > at + 20 && a.S.PausedBy < 0 && b.S.PausedBy < 0, Both);
        }
        Assert.Equal(2, b.Notes.Count(n => n.Kind == NoteKind.Pause)); Assert.Equal(2, b.Notes.Count(n => n.Kind == NoteKind.Resume && n.Value > 0.05f));
    }

    [Fact]
    public void DriftIsNoticedAndEndsTheMatchForBoth()
    {
        var (a, b) = Pair();
        b.Sabotage = w => { if (w.Tick == 100) w.Entities[0].Hp -= 1; };
        Until(() => a.S.Stopped != null && b.S.Stopped != null, () => { a.Frame(); b.Frame(); });
        Assert.Equal("out of sync at tick 120", a.S.Stopped); Assert.Equal(a.S.Stopped, b.S.Stopped);
        Assert.Equal(Phase.Lobby, a.S.Phase); Assert.Equal(Phase.Lobby, b.S.Phase);
        Assert.Contains("out of sync", a.Log!.Summary()); Assert.Contains("out of sync", b.Log!.Summary());
    }

    [Fact]
    public void LeavingTellsTheOtherSide()
    {
        var (a, b) = Pair();
        Until(() => b.W!.Tick > 30, () => { a.Frame(); b.Frame(); });
        b.S.Dispose();
        Until(() => a.S.Stopped != null, () => a.Frame());
        Assert.Equal("Bob left", a.S.Stopped); Assert.Equal(Phase.Lobby, a.S.Phase); Assert.Equal(1, People(a.S));
        // The host can take the next one.
        var c = Keep(Session.Join(Bob, $"localhost:{a.S.Port}"));
        Until(() => c.Phase == Phase.Lobby, () => { a.S.Poll(); c.Poll(); });
        a.S.Dispose();
        Until(() => c.Phase == Phase.Closed, c.Poll);
        Assert.Equal("Ann left", c.Reason);
    }

    [Fact]
    public void ASilentLineEndsTheMatchAfterAWarning()
    {
        bool dead = false;
        var h = Keep(Session.Host(Ann, 0)); var g = Keep(Session.Join(Bob, $"127.0.0.1:{h.Port}", () => dead ? 60000 : 0));
        var (a, b) = (new Side(h, _a), new Side(g, _b));
        void Both() { a.Frame(); b.Frame(); }
        Until(() => People(h) == 2 && People(g) == 2, Both);
        h.SetReady(true); g.SetReady(true);
        Until(() => b.W?.Tick > 10, Both);
        dead = true;
        Until(() => h.Silence > Session.WarnAfter, Both, 8);
        Assert.True(h.Waits); Assert.Null(h.Stopped);
        Until(() => h.Stopped != null, Both, 20);
        Assert.Equal("Connection lost", h.Stopped); Assert.Contains("stopped (connection lost)", a.Log!.Summary());
    }

    [Fact]
    public void WrongVersionFullGameAndNobodyThereAreExplained()
    {
        var h = Keep(Session.Host(Ann, 0));
        string Try(Player p) { var s = Keep(Session.Join(p, $"127.0.0.1:{h.Port}")); Until(() => s.Phase is Phase.Closed or Phase.Lobby, () => { h.Poll(); s.Poll(); }); return s.Reason ?? "in"; }
        Assert.Equal("The host has version 1.0, you have 0.9. Both need the same one.", Try(Bob with { Version = "0.9" }));
        Assert.Equal("in", Try(Bob));
        Assert.Equal("That game is full", Try(Bob));
        int free; using (var l = new TcpListener(IPAddress.Loopback, 0)) { l.Start(); free = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        var none = Keep(Session.Join(Bob, $"127.0.0.1:{free}"));
        Until(() => none.Phase == Phase.Closed, none.Poll);
        Assert.StartsWith("Could not reach", none.Reason);
        Assert.StartsWith("That is not", Keep(Session.Join(Bob, "???")).Reason);
        Assert.Throws<SocketException>(() => Session.Host(Ann, h.Port));
    }

    [Fact]
    public void StrangersCannotBlockOrBreakTheHost()
    {
        var h = Keep(Session.Host(Ann, 0));
        var open = new List<TcpClient>();
        foreach (var junk in new[] { "", "GET / HTTP/1.1\r\n\r\n", "\0\0\0\u0003{]}", "\0\0\0\u0004null", "\0\0\0\u0002{}", "\u007f\u007f\u007f\u007f" })
        {
            var c = new TcpClient("127.0.0.1", h.Port); open.Add(c);
            c.GetStream().Write(Encoding.Latin1.GetBytes(junk));
        }
        var g = Keep(Session.Join(Bob, $"127.0.0.1:{h.Port}"));
        Until(() => g.Phase == Phase.Lobby, () => { h.Poll(); g.Poll(); });
        Assert.Equal(2, People(h));
        foreach (var c in open) c.Dispose();
    }

    [Fact]
    public void NoOrderCrashesTheMatch()
    {
        var (a, b) = Pair(start: true);
        a.Orders = b.Orders = false;
        var r = new Random(5);
        var types = Enum.GetValues<CommandType>().Where(t => t != CommandType.Surrender).ToArray();
        float F() => r.Next(12) switch { 0 => float.MaxValue, 1 => float.MinValue, 2 => float.NaN, 3 => -0f, _ => r.NextSingle() * 100 - 14 };
        int I() => r.Next(8) switch { 0 => int.MaxValue, 1 => int.MinValue, 2 => -1, _ => r.Next(120) };
        Until(() => b.W!.Tick > 900, () =>
        {
            a.Frame(); b.Frame();
            for (int k = 0; k < 3; k++)
                (r.Next(3) == 0 ? a : b).S.Submit(new()
                {
                    Type = r.Next(30) == 0 ? (CommandType)99 : types[r.Next(types.Length)], Team = r.Next(-1, 4), Units = r.Next(9) == 0 ? null! : [.. Enumerable.Range(0, r.Next(9)).Select(_ => I())],
                    Target = I(), X = F(), Y = F(), Arg = I(), Grid = r.Next(5) * 2, Queue = r.Next(2) == 0, Text = r.Next(5) switch { 0 => "depot", 1 => "factory1", 2 => "turret", 3 => new string('x', r.Next(60)), _ => null },
                    Layout = r.Next(2) == 0 ? null : [.. Enumerable.Range(0, r.Next(6)).Select(_ => new LayoutItem(I(), r.Next(-1, 9), r.Next(-1, 9), I()))],
                });
        }, 60);
        Assert.Null(a.S.Stopped); Assert.Null(b.S.Stopped);
    }

    [Fact]
    public void TheGuestCannotGiveOrdersForTheHost()
    {
        var (a, b) = Pair();
        a.Orders = b.Orders = false;
        Until(() => b.W!.Tick > 5, () => { a.Frame(); b.Frame(); });
        b.S.Submit(new() { Type = CommandType.Surrender, Team = 0 });
        Until(() => a.W!.Winner >= 0, () => { a.Frame(); b.Frame(); });
        Assert.Equal(0, a.W!.Winner); Assert.Equal(1, a.W.Surrendered);
    }

    // ---------------------------------------------------------------- more than two

    [Fact]
    public void FourPeopleOnUnequalLinesStayInStep()
    {
        var rand = new Random(2);
        var all = Table(3, l => l.Use(Lobby.Preset.Teams), lag: i => i switch { 0 => () => rand.Next(8) == 0 ? 60 : 5, 1 => () => 25, _ => null });
        Assert.Equal([0, 1, 2, 3], all.Select(s => s.S.Team)); Assert.Equal(["Ann", "Bob", "Guest 1", "Guest 2"], all[3].Start!.Players.Select(p => p.Name));
        Assert.All(all, s => Assert.Equal([0, 0, 1, 1], s.W!.Teams.Select(t => t.Side)));
        Play(all, () => all.All(s => s.W!.Tick >= 5000 || s.W.Winner >= 0), 200);
        all[2].S.Submit(new() { Type = CommandType.Surrender }); // one of a pair: the match goes on, with the AI in that place
        int at = all[0].W!.Tick; Play(all, () => all.All(s => s.W!.Tick >= at + 300 || s.W.Winner >= 0));
        Assert.True(all[1].W!.Teams[2].GaveUp); Assert.Equal(-1, all[1].W!.Winner);
        all[3].S.Submit(new() { Type = CommandType.Surrender });
        Play(all, () => all.All(s => s.W!.Winner >= 0));
        Assert.All(all, s => { Assert.Equal(0, s.W!.Winner); Assert.Equal(all[0].W!.Hash(), s.W.Hash()); Assert.Null(s.S.Stopped); Assert.Equal(Phase.Lobby, s.S.Phase); });
        Assert.True(all[0].W!.Teams.All(t => t.UnitsBuilt > 0));
        // The host's and a guest's files are the same.
        var fa = Directory.GetFiles(_a).Order().ToArray(); var fb = Directory.GetFiles(_b).Order().ToArray();
        for (int i = 0; i < 2; i++) Assert.Equal(File.ReadAllText(fa[i]), File.ReadAllText(fb[i]));
        // And again, from the same lobby.
        foreach (var s in all) s.S.SetReady(true);
        Play(all, () => all.All(s => s.Matches == 2 && s.W!.Tick > 30));
    }

    [Fact]
    public void AisRunOnTheHostAndTheirOrdersReachEverybody()
    {
        var all = Table(1, l => { l.Use(Lobby.Preset.AgainstAi); l.NextDamage(2); });
        Assert.Equal(["Ann", "Bob", "Yellow AI", "Green AI"], all[1].Start!.Players.Select(p => p.Name));
        Assert.Equal(1.25f, all[1].W!.Options.Players[2].Damage);
        Play(all, () => all.All(s => s.W!.Tick > 6000 || s.W.Winner >= 0), 200);
        InStep(all);
        Assert.True(all[1].W!.Teams[2].UnitsBuilt > 0 && all[1].W!.Teams[3].UnitsBuilt > 0);
    }

    [Fact]
    public void WhenAGuestLeavesTheAiGoesOn()
    {
        var all = Table(2, l => { l.Use(Lobby.Preset.Teams); l.NextKind(3); });
        Play(all, () => all.All(s => s.W!.Tick > 1500), 100);
        all[1].S.Dispose(); all.RemoveAt(1);
        int built = all[0].W!.Teams[1].UnitsBuilt;
        Play(all, () => all.All(s => s.W!.Tick > 6000 || s.W.Winner >= 0), 200);
        Assert.All(all, s => { Assert.False(s.W!.Teams[1].Human); Assert.Null(s.S.Stopped); });
        Assert.True(all[0].W!.Teams[1].UnitsBuilt > built); Assert.Contains("Bob left, the AI plays on", all[0].Log!.Summary());
        InStep(all);
        // Its seat is free again, but only once the match is over.
        var late = Keep(Session.Join(Bob, $"127.0.0.1:{all[0].S.Port}"));
        Until(() => late.Phase == Phase.Closed, () => { Step(all); late.Poll(); });
        Assert.Equal("That match has already begun", late.Reason);
    }

    [Fact]
    public void OnlyTheComputerThatDriftsIsDropped()
    {
        var all = Table(2, l => { l.Use(Lobby.Preset.FreeForAll); l.NextKind(3); l.NextKind(3); });
        all[2].Sabotage = w => { if (w.Tick == 100) w.Entities[0].Hp -= 1; };
        Play(all, () => all[2].S.Phase == Phase.Closed);
        Assert.Equal("out of sync at tick 120", all[2].S.Stopped);
        all.RemoveAt(2); Play(all, () => all.All(s => s.W!.Tick > 400));
        Assert.False(all[1].W!.Teams[2].Human); Assert.All(all, s => Assert.Null(s.S.Stopped)); InStep(all);
    }

    [Fact]
    public void WhenTheHostDriftsTheMatchEnds()
    {
        var all = Table(2, l => { l.Use(Lobby.Preset.FreeForAll); l.NextKind(3); l.NextKind(3); });
        all[0].Sabotage = w => { if (w.Tick == 100) w.Entities[0].Hp -= 1; };
        Until(() => all.All(s => s.S.Stopped != null), () => Step(all));
        Assert.All(all, s => { Assert.Equal("out of sync at tick 120", s.S.Stopped); Assert.Equal(Phase.Lobby, s.S.Phase); });
    }

    [Fact]
    public void WhenTheHostLeavesTheMatchEndsForAll()
    {
        var all = Table(2, l => { l.Use(Lobby.Preset.FreeForAll); l.NextKind(3); });
        Play(all, () => all.All(s => s.W!.Tick > 30));
        all[0].S.Dispose(); all.RemoveAt(0);
        Until(() => all.All(s => s.S.Phase == Phase.Closed), () => Step(all));
        Assert.All(all, s => Assert.Equal("Ann left", s.S.Stopped));
    }

    [Fact]
    public void PausesAreLimitedButAnybodyMayGoOn()
    {
        var all = Table(1, l => l.Use(Lobby.Preset.AgainstAi));
        var (a, b) = (all[0], all[1]);
        for (int i = 0; i < Session.Pauses; i++)
        {
            b.S.Pause(true); Until(() => a.S.PausedBy == 1 && b.S.PausedBy == 1, () => Step(all));
            a.S.Pause(false); Until(() => a.S.PausedBy < 0 && b.S.PausedBy < 0, () => Step(all));
        }
        Assert.Equal(0, b.S.PausesLeft(1)); Assert.Equal(3, b.S.PausesLeft(0));
        b.S.Pause(true); int at = a.W!.Tick; Play(all, () => all.All(s => s.W!.Tick > at + 30));
        Assert.Equal(-1, a.S.PausedBy);
    }

    [Fact]
    public void TheHostSetsUpTheLobbyAndGuestsPickOnlyColours()
    {
        var all = Table(2, l => l.Use(Lobby.Preset.Teams), start: false); var (h, g) = (all[0].S, all[1].S);
        void Same(Func<Lobby, bool> what) => Until(() => all.All(s => what(s.S.Lobby!)), () => Step(all));
        // An open seat holds the start up; the AI can have it.
        foreach (var s in all) s.S.SetReady(true);
        Same(l => l.Seats.Count(s => s.Ready) == 3); Assert.Equal(Phase.Lobby, h.Phase); Assert.NotNull(h.Lobby!.Missing);
        h.Change(l => l.NextKind(3)); Same(l => l.Seats[3].Kind == SeatKind.Ai && l.Seats.All(s => !s.Ready)); // a new setup needs a new yes
        // A guest skips colours of other people. The AI's can be had.
        g.NextColour(); Same(l => l.Seats[1].Colour == 3 && l.Seats[3].Colour == 1);
        g.Change(l => l.NextSide(0)); Step(all); Assert.Equal(0, h.Lobby!.Seats[0].Side);
        h.Change(l => { l.NextSide(1); l.NextSide(1); }); Same(l => l.Seats[1].Side == 2);
        h.Kick(2); Until(() => all[2].S.Phase == Phase.Closed, () => Step(all));
        Assert.StartsWith("The host removed you", all[2].S.Reason); all.RemoveAt(2); Same(l => l.Seats[2].Kind == SeatKind.Open);
        // The small map has no room for the last seat's settings, but both people stay.
        h.Change(l => l.SetMap(Map.Small)); Same(l => l.Seats.Length == 2 && l.Humans == 2);
        h.Change(l => { l.NextSide(1); }); Assert.Equal("Everybody is on the same side", h.Lobby!.Missing);
    }

    [Fact]
    public void AGuestCannotSendOthersAwayOrOrderForThem()
    {
        var all = Table(2, l => { l.Use(Lobby.Preset.FreeForAll); l.NextKind(3); });
        foreach (var s in all) s.Orders = false;
        all[1].S.Submit(new() { Type = CommandType.Leave, Team = 2 }); all[1].S.Submit(new() { Type = CommandType.Surrender, Team = 2 });
        Play(all, () => all.All(s => s.W!.Tick > 60));
        Assert.All(all, s => { Assert.True(s.W!.Teams[2].Human && !s.W.Teams[2].Out && s.W.Teams[1].Out); });
    }

    [Fact]
    public void PresetsKeepPeopleAndCoverTheUsualMatches()
    {
        var l = new Lobby(Ann); Assert.True(l.Add(Bob, 1)); Assert.False(l.Add(Bob, 2));
        l.Use(Lobby.Preset.AgainstAi); Assert.Equal([0, 0, 1, 1], l.Seats.Select(s => s.Side)); Assert.Equal([SeatKind.Human, SeatKind.Human, SeatKind.Ai, SeatKind.Ai], l.Seats.Select(s => s.Kind));
        l.Use(Lobby.Preset.Teams); l.Add(Bob, 2); Assert.False(l.Can(Lobby.Preset.Duel)); l.Use(Lobby.Preset.Duel); Assert.Equal(3, l.Humans);
        var solo = new Lobby(Ann, true); solo.Use(Lobby.Preset.Teams); Assert.Null(solo.Missing); solo.SetReady(0, true); Assert.True(solo.AllReady);
        solo.NextKind(2); Assert.Equal(SeatKind.Closed, solo.Seats[2].Kind);
        var m = solo.Make(1, DateTime.Now, ""); Assert.Equal(3, m.Players.Length); Assert.True(Lobby.Valid(m)); Assert.False(Lobby.Valid(m with { You = 3 })); Assert.False(Lobby.Valid(m with { Map = "nowhere" }));
    }

    [Fact]
    public void TeamMessagesStayWithTheTeam()
    {
        var all = Table(3, l => l.Use(Lobby.Preset.Teams), start: false); // sides 0 0 1 1
        var heard = all.Select(_ => new List<ChatLine>()).ToList();
        for (int i = 0; i < 4; i++) { var to = heard[i]; all[i].S.Said += to.Add; }
        all[2].S.Say("in the lobby", false); // no sides yet
        Until(() => heard.All(h => h.Count == 1), () => Step(all));
        Assert.All(heard, h => Assert.True(h[0] is { Name: "Guest", Text: "in the lobby", All: true }));
        foreach (var s in all) s.S.SetReady(true);
        Until(() => all.All(s => s.W != null), () => Step(all));
        all[1].S.Say("only us", false); all[0].S.Say("host to us", false); all[3].S.Say("only them", false);
        Until(() => heard[2].Count == 2 && heard[0].Count == 3, () => Step(all));
        all[1].S.Say("everybody", true); all[3].S.Say("everybody", true);
        Until(() => heard.All(h => h.Count(c => c.Text == "everybody") == 2), () => Step(all));
        for (int i = 0; i < 4; i++) Assert.Equal(i < 2 ? ["host to us", "only us"] : ["only them"], heard[i].Where(c => !c.All).Select(c => c.Text).Order());
        Assert.All(heard[0].Where(c => c.Text == "only us"), c => Assert.Equal(1, c.Team));
        Play(all, () => all.All(s => s.W!.Tick > 160));
        InStep(all);
    }

    [Fact]
    public void FloodsAndOddTextAreCutDown()
    {
        var all = Table(1, l => { }, start: false); var heard = new List<ChatLine>(); all[0].S.Said += heard.Add;
        Assert.True(all[1].S.Say(new string('x', 5000), true)); Assert.True(all[1].S.Say("a\nb\u202e\u0007é", true)); Assert.True(all[1].S.Say(" \n ", true));
        Until(() => heard.Count == 2, () => Step(all));
        Assert.Equal(Session.MaxChat, heard[0].Text.Length); Assert.Equal("ab", heard[1].Text);
        Assert.Contains(false, Enumerable.Range(0, 20).Select(_ => all[1].S.Say("again", true)).ToList());

        // A program that ignores the limit: the host drops what is too much.
        var h = Keep(Session.Host(Ann, 0)); var got = new List<ChatLine>(); h.Said += got.Add;
        using var wild = new Link(new TcpClient("127.0.0.1", h.Port));
        wild.Send(new(MsgKind.Hello) { Protocol = Session.Protocol, Rules = MatchLog.Rules, Player = Bob });
        Until(() => People(h) == 2, h.Poll);
        for (int i = 0; i < 300; i++) wild.Send(new(MsgKind.Chat) { Text = "spam", On = true, From = 0 });
        wild.Send(new(MsgKind.Ready) { On = true });
        Until(() => h.Lobby!.Seats[1].Ready, h.Poll);
        Assert.InRange(got.Count, 1, 8); Assert.All(got, c => Assert.Equal("Bob", c.Name)); // not in the host's name
    }

    [Theory]
    [InlineData("192.168.0.5", "192.168.0.5", 7780)] [InlineData(" my-pc:99 ", "my-pc", 99)] [InlineData("fe80::1", "fe80::1", 7780)] [InlineData("[fe80::1]:88", "fe80::1", 88)] [InlineData("[::1]", "::1", 7780)]
    public void AddressesAreUnderstood(string s, string host, int port) => Assert.Equal((host, port), Session.ParseAddress(s));

    [Theory]
    [InlineData("")] [InlineData("a:b")] [InlineData("a:0")] [InlineData("1.2.3.4:70000")] [InlineData("two words")]
    public void NonsenseIsNoAddress(string s) => Assert.Null(Session.ParseAddress(s));

    [Fact]
    public async Task TheScanFindsAGame()
    {
        using var beacon = new Lan.Beacon(() => new("Ann", "1.0", MatchLog.Rules, 7780, true), 47781);
        Assert.True(beacon.Works);
        var f = Assert.Single(await Lan.Scan(800, 47781));
        Assert.Equal("Ann", f.Name); Assert.True(f.Fits("1.0")); Assert.False(f.Fits("1.1"));
        Assert.NotNull(Session.ParseAddress(f.Address));
    }

    [Theory]
    [InlineData("192.168.1.1", "LAN")] [InlineData("172.20.0.1", "LAN")] [InlineData("::ffff:10.0.0.1", "LAN")] [InlineData("100.101.1.1", "VPN")] [InlineData("8.8.8.8", "internet")] [InlineData("172.32.0.1", "internet")]
    public void ConnectionsAreNamed(string a, string what) => Assert.Equal(what, Lan.Describe(IPAddress.Parse(a)));
}
