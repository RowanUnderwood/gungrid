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
        public int Matches;

        /// <summary>One frame. Returns true if the match moved on.</summary>
        public bool Frame()
        {
            S.Poll();
            if (S.TakeStart() is { } m)
            {
                Matches++;
                W = new World(new() { Seed = m.Seed });
                Log = new MatchLog(W, folder, "A", "B", m.When, new("t", ["x", "y"], m.Connection));
                S.Noted -= OnNote; S.Noted += OnNote;
                // The AI submits to a world directly. It gets its own orders back through the session instead.
                _bot = new Bot(W, S.Team, m.Seed) { Divert = c => _made.Add(c) };
                S.Note(NoteKind.Controls, text: S.IsHost ? "Mouse and keyboard" : "Steam Deck controls");
            }
            if (W == null || !S.BeginTick(W)) return false;
            W.Step(); Log!.Step(); S.EndTick(W);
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

    (Side host, Side guest) Pair(Func<int>? lag = null, Player? guest = null, bool start = true)
    {
        var h = Keep(Session.Host(Ann, 0, lag)); var g = Keep(Session.Join(guest ?? Bob, $"127.0.0.1:{h.Port}", lag));
        var (a, b) = (new Side(h, _a), new Side(g, _b));
        Until(() => h.Phase == Phase.Lobby && g.Phase == Phase.Lobby, () => { a.Frame(); b.Frame(); });
        if (start) { h.SetReady(true); g.SetReady(true); Until(() => a.W != null && b.W != null, () => { a.Frame(); b.Frame(); }); }
        return (a, b);
    }

    [Fact]
    public void AMatchUnderBadConditionsEndsTheSameOnBothSides()
    {
        var rand = new Random(1);
        var (a, b) = Pair(() => rand.Next(8) == 0 ? 40 : rand.Next(5));
        Assert.Equal("Bob", a.S.Other!.Name); Assert.Equal("Ann", b.S.Other!.Name);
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
        Assert.Contains("Controls of B: Steam Deck controls", text); Assert.Contains("Ping", text); Assert.Contains("over LAN", text);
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
        Assert.Equal("Bob left", a.S.Stopped); Assert.Equal(Phase.Waiting, a.S.Phase);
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
        Until(() => h.Phase == Phase.Lobby && g.Phase == Phase.Lobby, Both);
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
        Assert.Equal(Phase.Lobby, h.Phase);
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
