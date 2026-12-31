using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using GunGrid.Sim;

namespace GunGrid.Net;

/// <summary>Connecting: the guest is not in yet. Closed: over, see Reason.</summary>
public enum Phase { Connecting, Lobby, Playing, Closed }

/// <summary>
/// One computer of a multiplayer game. All of them run the whole match; only orders travel, and all by way of the host. The host
/// puts everybody's orders into one turn per tick, and the guests run exactly those turns. The AIs live on the host and give
/// orders like people. Use it from one thread: Poll every frame, then BeginTick and EndTick around every World.Step.
/// </summary>
public sealed class Session : IDisposable
{
    public const int Protocol = 2, DefaultPort = 7780, Pauses = 3, MaxChat = 100;
    public const double WarnAfter = 3, LostAfter = 15;
    const int MaxLead = World.TicksPerSecond, SumEvery = World.TicksPerSecond, PingEvery = 5 * World.TicksPerSecond, MaxDelay = 6, Buffer = 2;

    public readonly bool IsHost;
    public readonly Player Me;
    public readonly int Port;
    /// <summary>The player this computer has in the match.</summary>
    public int Team { get; private set; }
    public Phase Phase { get; private set; }
    /// <summary>Why the session is closed, or for a host: the latest news about its guests.</summary>
    public string? Reason { get; private set; }
    /// <summary>Why the current match ended without a winner.</summary>
    public string? Stopped { get; private set; }
    /// <summary>Who is here and how the match is set up. A guest's copy follows the host's.</summary>
    public Lobby? Lobby { get; private set; }
    /// <summary>This person's id in the lobby.</summary>
    public int Id { get; private set; }
    public bool Ready => Lobby is { } l && l.SeatOf(Id) is >= 0 and var at && l.Seats[at].Ready;
    /// <summary>The player who paused, or -1.</summary>
    public int PausedBy { get; private set; } = -1;
    /// <summary>Seconds for a round trip: to the host, or to the slowest guest.</summary>
    public double Ping => IsHost ? _peers.Select(p => p.Link.Ping).DefaultIfEmpty(0).Max() : _link?.Ping ?? 0;
    /// <summary>Seconds without a sign of life from the host, or from the guest who has been quiet the longest.</summary>
    public double Silence => IsHost ? _peers.Select(p => p.Link.Silence).DefaultIfEmpty(0).Max() : _link?.Silence ?? 0;
    /// <summary>A turn is overdue: another computer is slow or the line is.</summary>
    public bool Waits => Phase == Phase.Playing && PausedBy < 0 && _waiting != 0 && Stopwatch.GetElapsedTime(_waiting).TotalSeconds > 0.4;
    /// <summary>The player it waits for, or -1 on a guest, who cannot know.</summary>
    public int WaitsFor => Slowest?.Team ?? -1;
    /// <summary>How fast the guest should run to keep a small stock of turns: 1 is normal.</summary>
    public double Pace => IsHost || Phase != Phase.Playing ? 1 : Math.Clamp(1 + (_turns.Count - Buffer) * 0.05, 0.9, 4);
    /// <summary>For the match log: the same notes on the same ticks everywhere.</summary>
    public event Action<MatchNote>? Noted;
    /// <summary>Somebody wrote something, this person included. Not part of the match and not in its log.</summary>
    public event Action<ChatLine>? Said;

    /// <summary>A guest, as the host knows it.</summary>
    sealed class Peer(Link link, int id, Player who) { public readonly Link Link = link; public readonly int Id = id; public readonly Player Who = who; public int Team, Acked, Orders; public readonly Throttle Chat = new(); }

    /// <summary>A few messages at once, then one every one and a half seconds.</summary>
    sealed class Throttle
    {
        const double Burst = 4, PerSecond = 1 / 1.5;
        double _left = Burst; long _last = Stopwatch.GetTimestamp();
        public bool Take()
        {
            _left = Math.Min(Burst, _left + Stopwatch.GetElapsedTime(_last).TotalSeconds * PerSecond); _last = Stopwatch.GetTimestamp();
            if (_left < 1) return false;
            _left--; return true;
        }
    }
    readonly Throttle _chat = new();

    readonly Func<int>? _lag;
    TcpListener? _listener; string _host = "The host";
    readonly List<(Link link, long since)> _strangers = [];
    readonly List<Peer> _peers = []; int _nextId = 1;       // host
    Link? _link;                                            // guest: to the host
    Task<TcpClient>? _dial;
    MatchStart? _start; int _players; int[] _sides = [];
    readonly Queue<Turn> _turns = new();                    // guest: turns to run
    readonly Queue<(int due, Command c)> _mine = new();     // host: own orders, held back as long as the guests' need to arrive
    readonly List<Command> _theirs = [], _ai = [];
    readonly List<MatchNote> _notes = [];
    readonly SortedDictionary<int, (ulong ours, Dictionary<int, ulong> theirs)> _sums = [];
    string? _end; int _tick; bool? _pauseWanted; int _pauseTeam; int[] _paused = [];
    long _waiting, _pausedAt; Crew? _crew; World? _w;
    Peer? Slowest => _peers.MinBy(p => p.Acked);

    Session(bool host, Player me, int port, Func<int>? lag)
    {
        IsHost = host; Port = port; _lag = lag;
        Me = Clean(me);
        Phase = host ? Phase.Lobby : Phase.Connecting;
        if (host) Lobby = new Lobby(Me);
    }

    /// <summary>Opens a lobby others can join. Throws SocketException when the port is taken.</summary>
    public static Session Host(Player me, int port = DefaultPort, Func<int>? lag = null)
    {
        TcpListener l;
        try { l = new(IPAddress.IPv6Any, port); l.Server.DualMode = true; l.Start(8); }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.AddressFamilyNotSupported or SocketError.ProtocolNotSupported or SocketError.OperationNotSupported) { l = new(IPAddress.Any, port); l.Start(8); }
        return new(true, me, ((IPEndPoint)l.LocalEndpoint).Port, lag) { _listener = l };
    }

    public static Session Join(Player me, string address, Func<int>? lag = null)
    {
        if (ParseAddress(address) is not { } to) return new(false, me, 0, lag) { Phase = Phase.Closed, Reason = "That is not an address. Example: 192.168.0.12" };
        return new(false, me, to.port, lag) { _dial = Dial(to.host, to.port) };
    }

    static async Task<TcpClient> Dial(string host, int port)
    {
        var all = await Dns.GetHostAddressesAsync(host).WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false);
        Exception last = new SocketException((int)SocketError.HostNotFound);
        foreach (var a in all.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            var c = new TcpClient(a.AddressFamily);
            using var limit = new CancellationTokenSource(8000);
            try { await c.ConnectAsync(a, port, limit.Token).ConfigureAwait(false); return c; }
            catch (Exception e) when (e is SocketException or OperationCanceledException) { c.Dispose(); last = e; }
        }
        throw last;
    }

    /// <summary>"host", "host:port", "[ipv6]:port" or a bare IPv6 address.</summary>
    public static (string host, int port)? ParseAddress(string s)
    {
        s = s.Trim();
        int port = DefaultPort; string host = s;
        int at = s.LastIndexOf(':');
        bool bare6 = s.Count(c => c == ':') > 1 && !s.StartsWith('[');
        if (at >= 0 && !bare6 && !s.EndsWith(']'))
        {
            if (!int.TryParse(s[(at + 1)..], out port) || port is < 1 or > 65535) return null;
            host = s[..at];
        }
        host = host.Trim('[', ']');
        return Uri.CheckHostName(host) == UriHostNameType.Unknown ? null : (host, port);
    }

    /// <summary>Names come from strangers and are drawn with a small font.</summary>
    static string Clean(string? s, int max, string empty) { s = new string([.. (s ?? "").Where(c => c is >= ' ' and <= '~').Take(max)]).Trim(); return s.Length == 0 ? empty : s; }
    static string Clean(string? s, int max) => Clean(s, max, "");
    static Player Clean(Player p) => new(Clean(p.Name, 12, "Player"), Clean(p.Version, 20, "?"), Clean(p.Platform, 30, "?"));

    // ---------------------------------------------------------------- connection

    /// <summary>Call every frame.</summary>
    public void Poll()
    {
        if (Phase == Phase.Closed) return;
        if (IsHost) Accept();
        if (_dial is { IsCompleted: true } d)
        {
            _dial = null;
            if (!d.IsCompletedSuccessfully) { Shut("Could not reach that address. Is the host waiting, and is the port open?"); return; }
            _link = new Link(d.Result, _lag);
            _link.Send(new(MsgKind.Hello) { Protocol = Protocol, Rules = MatchLog.Rules, Player = Me });
        }
        foreach (var p in _peers.ToList())
        {
            while (_peers.Contains(p) && p.Link.In.TryDequeue(out var m)) Hear(p, m);
            if (!_peers.Contains(p)) continue;
            if (p.Link.Closed && p.Link.In.IsEmpty) Lost(p, p.Link.Problem ?? "Connection lost");
            else if (p.Link.Silence > LostAfter) Lost(p, "Connection lost");
        }
        if (_link == null) return;
        while (Phase != Phase.Closed && _link != null && _link.In.TryDequeue(out var m)) Handle(m);
        if (Phase == Phase.Closed || _link == null) return;
        if (_link.Closed && _link.In.IsEmpty) Gone(_link.Problem ?? (Phase == Phase.Connecting ? "The host closed the connection" : "Connection lost"));
        else if (_link.Silence > LostAfter) Gone("Connection lost");
    }

    void Accept()
    {
        while (_listener!.Pending())
        {
            Link l;
            try { l = new Link(_listener.AcceptTcpClient(), _lag); } catch (Exception e) when (e is SocketException or InvalidOperationException or IOException) { continue; }
            if (_strangers.Count >= 8) { l.Drop(); continue; }
            _strangers.Add((l, Stopwatch.GetTimestamp()));
        }
        for (int i = _strangers.Count - 1; i >= 0; i--)
        {
            var (l, since) = _strangers[i];
            if (l.In.TryDequeue(out var m))
            {
                _strangers.RemoveAt(i);
                string? no = m.Kind != MsgKind.Hello || m.Player == null ? "Not a GunGrid player" : Mismatch(m) ?? (Phase == Phase.Playing ? "That match has already begun" : null);
                if (no == null && !Lobby!.Add(Clean(m.Player!), _nextId)) no = "That game is full";
                if (no != null) { l.Send(new(MsgKind.Refuse) { Text = no, Player = Me }); l.Drop(); continue; }
                var p = new Peer(l, _nextId++, Clean(m.Player!));
                l.Trusted = true; _peers.Add(p); Reason = $"{p.Who.Name} joined";
                l.Send(new(MsgKind.Welcome) { Player = Me, Lobby = Lobby!.State, You = p.Id });
                Share();
            }
            else if (l.Closed || Stopwatch.GetElapsedTime(since).TotalSeconds > 5) { _strangers.RemoveAt(i); l.Drop(); } // for instance a port scanner
        }
    }

    string? Mismatch(Msg m)
    {
        string theirs = Clean(m.Player!).Version;
        if (theirs != Me.Version || m.Protocol != Protocol) return $"The host has version {Me.Version}, you have {theirs}. Both need the same one.";
        return m.Rules != MatchLog.Rules ? $"Both have version {theirs}, but from different builds. Install the same release." : null;
    }

    /// <summary>What a guest hears.</summary>
    void Handle(Msg m)
    {
        switch (m.Kind)
        {
            case MsgKind.Welcome when Phase == Phase.Connecting && m.Player != null:
                if (Net.Lobby.From(m.Lobby, Clean) is not { } first) { Shut("The host sent a broken lobby"); break; }
                (Lobby, Id) = (first, m.You); _host = Clean(m.Player).Name; _link!.Trusted = true; Phase = Phase.Lobby;
                break;
            case MsgKind.Lobby when Phase is Phase.Lobby or Phase.Playing:
                if (Net.Lobby.From(m.Lobby, Clean) is { } now) Lobby = now; else Gone("The host sent a broken lobby");
                break;
            case MsgKind.Chat when Phase is Phase.Lobby or Phase.Playing:
                if (Clean(m.Text, MaxChat) is { Length: > 0 } said && Lobby!.SeatOf(m.From) is >= 0 and var from) Said?.Invoke(new(m.From, Lobby.Seats[from].Name, Math.Clamp(m.Team, 0, Math.Max(0, _players - 1)), said, m.On));
                break;
            case MsgKind.Refuse when Phase == Phase.Connecting: Shut(Clean(m.Text, 120, "The host refused")); break;
            case MsgKind.Bye: Gone(m.Text == null ? $"{_host} left" : Clean(m.Text, 60, "The host ended the connection")); break;
            case MsgKind.Start when Phase == Phase.Lobby && m.Start != null:
                if (!Net.Lobby.Valid(m.Start)) { Gone("The host sent a broken match"); break; }
                Begin(m.Start with { Connection = Clean(m.Start.Connection, 12, "?"), Players = [.. m.Start.Players.Select(p => p with { Name = Clean(p.Name, 14, "Player"), Platform = Clean(p.Platform, 30) })] });
                break;
            case MsgKind.Turn when Phase == Phase.Playing && m.Turn != null:
                if (m.Turn.Orders?.Any(o => !Valid(o)) == true || m.Turn.Notes?.Any(n => n == null || n.Team < 0 || n.Team >= _players) == true) { Gone("The host sent a broken order"); break; }
                _turns.Enqueue(m.Turn);
                break;
        }
    }

    /// <summary>What the host hears from a guest. A bad order is dropped, the match goes on.</summary>
    void Hear(Peer p, Msg m)
    {
        bool playing = Phase == Phase.Playing;
        switch (m.Kind)
        {
            case MsgKind.Bye: Lost(p, $"{p.Who.Name} left"); break;
            case MsgKind.Ready when !playing: Lobby!.SetReady(p.Id, m.On); Share(); TryStart(); break;
            case MsgKind.Colour when !playing: if (Lobby!.SeatOf(p.Id) is >= 0 and var at) { Lobby.NextColour(at, false); Share(); } break;
            case MsgKind.Order when playing && Valid(m.Order) && m.Order!.Type != CommandType.Leave && p.Orders < 200 && _w?.Teams[p.Team].GaveUp != true: p.Orders++; m.Order.Team = p.Team; _theirs.Add(m.Order); break;
            case MsgKind.Note when playing && m.Note is { Kind: NoteKind.Controls or NoteKind.Designer or NoteKind.Stall } n && float.IsFinite(n.Value) && _notes.Count < 50 * _peers.Count:
                _notes.Add(new(n.Kind, p.Team, Math.Clamp(n.Value, 0, 100000), n.Text == null ? null : Clean(n.Text, 30, "?")));
                break;
            case MsgKind.Chat: if (p.Chat.Take()) Pass(p.Id, p.Team, Clean(m.Text, MaxChat), m.On); break;
            case MsgKind.Pause when playing: Ask(m.On, p.Team); break;
            case MsgKind.Ack: p.Acked = Math.Clamp(m.Tick, p.Acked, _tick); break;
            case MsgKind.Sum when playing && _sums.TryGetValue(m.Tick, out var sum): sum.theirs[p.Id] = m.Hash; Compare(m.Tick); break;
        }
    }

    /// <summary>
    /// Once everybody has reported: whoever has another result is out of sync and has to go. When two guests agree against the
    /// host, or only two play, nobody can tell who is right, so the match ends.
    /// </summary>
    void Compare(int tick)
    {
        if (!_sums.TryGetValue(tick, out var s) || _peers.Any(p => !s.theirs.ContainsKey(p.Id))) return;
        _sums.Remove(tick);
        var wrong = _peers.Where(p => s.theirs[p.Id] != s.ours).ToList();
        if (wrong.Count == 0) return;
        string why = $"out of sync at tick {tick}";
        if (_players == 2 || wrong.Count > 1 && wrong.Select(p => s.theirs[p.Id]).Distinct().Count() == 1) { _end ??= why; return; }
        foreach (var p in wrong) { p.Link.Send(new(MsgKind.Bye) { Text = why }); Lost(p, why); }
    }

    /// <summary>Nothing in an order may crash the simulation, whoever sent it.</summary>
    static bool Valid(Command? c) => c is { Units: { Length: <= 400 } } && Enum.IsDefined(c.Type) && float.IsFinite(c.X) && float.IsFinite(c.Y) && (c.Text?.Length ?? 0) <= 40
        && (c.Layout == null || c.Layout.Length <= 64 && c.Layout.All(l => l != null && l.X is >= 0 and < 8 && l.Y is >= 0 and < 8));

    /// <summary>
    /// The host has lost a guest. In a match the AI goes on in its place; only a match between two ends, since nobody would be
    /// left to play against.
    /// </summary>
    void Lost(Peer p, string why)
    {
        if (!_peers.Remove(p)) return;
        p.Link.Drop();
        Lobby!.Remove(p.Id);
        Reason = why == "Connection lost" || why.StartsWith("out of") ? $"{p.Who.Name}: {char.ToLowerInvariant(why[0])}{why[1..]}" : why;
        if (Phase == Phase.Playing)
        {
            _theirs.RemoveAll(c => c.Team == p.Team);
            if (_players == 2) { Noted?.Invoke(new(NoteKind.Stopped, p.Team, Text: why == "Connection lost" ? "connection lost" : why)); Stopped = why; Phase = Phase.Lobby; PausedBy = -1; _waiting = 0; }
            else
            {
                _ai.Add(new() { Type = CommandType.Leave, Team = p.Team, Text = why.EndsWith(" left") ? null : why.ToLowerInvariant() });
                if (PausedBy == p.Team) Ask(false, p.Team);
                foreach (int t in _sums.Keys.ToList()) Compare(t);
            }
        }
        Share();
    }

    /// <summary>A guest has lost the host.</summary>
    void Gone(string why)
    {
        if (Phase == Phase.Playing) { Noted?.Invoke(new(NoteKind.Stopped, Team, Text: why == "Connection lost" ? "connection lost" : why)); Stopped = why; }
        Shut(why);
    }

    void Shut(string why) { Phase = Phase.Closed; Reason = why; PausedBy = -1; Free(); }

    void Free()
    {
        foreach (var (l, _) in _strangers) l.Drop();
        _strangers.Clear();
        _listener?.Stop(); _listener = null;
        foreach (var p in _peers) p.Link.Dispose();
        _peers.Clear();
        _link?.Dispose(); _link = null;
        _dial?.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }); _dial = null;
    }

    /// <summary>Leaves and tells the others. When the host leaves, the match ends for everybody.</summary>
    public void Dispose()
    {
        if (Phase == Phase.Closed) return;
        if (Phase == Phase.Playing) Noted?.Invoke(new(NoteKind.Stopped, Team, Text: $"{Me.Name} left"));
        _link?.Send(new(MsgKind.Bye));
        foreach (var p in _peers) p.Link.Send(new(MsgKind.Bye));
        Shut("You left");
    }

    // ---------------------------------------------------------------- chat

    /// <summary>To the own side or to everybody. Outside a match there are no sides yet. False: too many messages in a short time.</summary>
    public bool Say(string text, bool all)
    {
        text = Clean(text, MaxChat);
        if (Phase is not (Phase.Lobby or Phase.Playing) || text.Length == 0) return true;
        if (!_chat.Take()) return false;
        if (IsHost) Pass(0, Team, text, all); else _link!.Send(new(MsgKind.Chat) { Text = text, On = all });
        return true;
    }

    /// <summary>The host hands a message on to those it is for, the writer included, so that everybody sees the same order.</summary>
    void Pass(int id, int team, string text, bool all)
    {
        if (text.Length == 0 || Lobby!.SeatOf(id) is not (>= 0 and var seat)) return;
        all |= Phase != Phase.Playing;
        bool For(int t) => all || _sides[t] == _sides[team];
        foreach (var p in _peers) if (For(p.Team)) p.Link.Send(new(MsgKind.Chat) { From = id, Team = team, Text = text, On = all });
        if (For(Team)) Said?.Invoke(new(id, Lobby.Seats[seat].Name, team, text, all));
    }

    // ---------------------------------------------------------------- lobby

    /// <summary>Tells every guest how the lobby looks now.</summary>
    void Share() { foreach (var p in _peers) p.Link.Send(new(MsgKind.Lobby) { Lobby = Lobby!.State, You = p.Id }); }

    /// <summary>The host changes the setup. Everybody has to say again that they are ready, unless only colours changed.</summary>
    public void Change(Action<Lobby> how) { if (!IsHost || Phase != Phase.Lobby) return; how(Lobby!); Share(); }

    public void NextColour()
    {
        if (Phase != Phase.Lobby) return;
        if (IsHost) Change(l => l.NextColour(l.SeatOf(0), true)); else _link!.Send(new(MsgKind.Colour));
    }

    /// <summary>The host sends a guest away.</summary>
    public void Kick(int seat)
    {
        if (!IsHost || Phase != Phase.Lobby || _peers.Find(p => p.Id == Lobby!.Seats[seat].Id) is not { } p) return;
        p.Link.Send(new(MsgKind.Bye) { Text = "The host removed you from the game" });
        Lost(p, $"{p.Who.Name} was removed");
    }

    public void SetReady(bool on)
    {
        if (Phase != Phase.Lobby) return;
        Lobby!.SetReady(Id, on); // a guest sees it at once; the host's answer follows
        if (!IsHost) { _link!.Send(new(MsgKind.Ready) { On = on }); return; }
        Share(); TryStart();
    }

    void TryStart()
    {
        if (!IsHost || Phase != Phase.Lobby || !Lobby!.AllReady) return;
        var ways = _peers.Select(p => Lan.Describe(p.Link.Address)).ToList();
        var s = Lobby.Make((ulong)Random.Shared.Next(1, 100000), DateTime.Now, ways.Contains("internet") ? "internet" : ways.Contains("VPN") ? "VPN" : "LAN");
        foreach (var p in _peers) { p.Team = Lobby.PlayerOf(p.Id); p.Link.Send(new(MsgKind.Start) { Start = s with { You = p.Team } }); }
        Begin(s with { You = Lobby.PlayerOf(0) });
    }

    void Begin(MatchStart s)
    {
        _start = s; Team = s.You; _players = s.Players.Length; _sides = [.. s.Players.Select(p => p.Side)]; Phase = Phase.Playing; Stopped = null; Reason = null; PausedBy = -1;
        Lobby!.NoneReady();
        _turns.Clear(); _mine.Clear(); _theirs.Clear(); _ai.Clear(); _notes.Clear(); _sums.Clear(); _paused = new int[_players];
        foreach (var p in _peers) p.Acked = p.Orders = 0;
        _end = null; _tick = 0; _pauseWanted = null; _waiting = 0; _crew = null; _w = null;
    }

    /// <summary>The match to set up, once per match.</summary>
    public MatchStart? TakeStart() { var s = _start; _start = null; return s; }

    // ---------------------------------------------------------------- match

    public void Submit(Command c)
    {
        if (Phase != Phase.Playing || !Valid(c) || c.Type == CommandType.Leave) return;
        c.Team = Team;
        if (!IsHost) { _link?.Send(new(MsgKind.Order) { Order = c }); return; }
        if (_w?.Teams[Team].GaveUp == true) return;
        // Without this the host's orders would act at once and the guests' a round trip later. The slowest guest sets the measure.
        int due = _tick + Math.Clamp((int)Math.Round(Ping * World.TicksPerSecond), 0, MaxDelay);
        _mine.Enqueue((due, c));
    }

    public void Note(NoteKind kind, float value = 0, string? text = null)
    {
        if (Phase != Phase.Playing) return;
        var n = new MatchNote(kind, Team, value, text);
        if (IsHost) _notes.Add(n); else _link?.Send(new(MsgKind.Note) { Note = n });
    }

    /// <summary>Anybody may pause, a few times per match, and anybody may resume. It takes effect everywhere at the same tick.</summary>
    public void Pause(bool on) { if (Phase != Phase.Playing) return; if (IsHost) Ask(on, Team); else _link?.Send(new(MsgKind.Pause) { On = on }); }
    void Ask(bool on, int team) { if (on && PausesLeft(team) <= 0) return; _pauseWanted = on; _pauseTeam = team; }
    public int PausesLeft(int team) => Pauses - _paused[team];

    /// <summary>Puts this tick's orders into the world. False: not yet, try again next frame.</summary>
    public bool BeginTick(World w)
    {
        if (Phase != Phase.Playing) return false;
        _tick = w.Tick; _w = w;
        Turn t;
        if (IsHost)
        {
            if (PausedBy >= 0)
            {
                if (_pauseWanted != false && _end == null) { _pauseWanted = null; return false; }
                _notes.Add(new(NoteKind.Resume, _pauseTeam, (float)Stopwatch.GetElapsedTime(_pausedAt).TotalSeconds)); _pauseWanted = null;
            }
            else if (_pauseWanted is { } on) { _pauseWanted = null; if (on) _notes.Add(new(NoteKind.Pause, _pauseTeam)); }
            if (Slowest is { } slow && w.Tick - slow.Acked > MaxLead) return Wait();
            if (w.Tick % PingEvery == PingEvery - 1) foreach (var p in _peers) _notes.Add(new(NoteKind.Ping, p.Team, MathF.Round((float)(p.Link.Ping * 1000), 1)));
            Waited();
            var orders = new List<Command>();
            while (_mine.TryPeek(out var o) && o.due <= w.Tick) orders.Add(_mine.Dequeue().c);
            orders.AddRange(_theirs); _theirs.Clear();
            orders.AddRange(_ai); _ai.Clear();
            foreach (var p in _peers) p.Orders = 0;
            t = new(w.Tick, orders.Count == 0 ? null : [.. orders], _notes.Count == 0 ? null : [.. _notes], _end);
            _notes.Clear();
            foreach (var p in _peers) p.Link.Send(new(MsgKind.Turn) { Turn = t });
        }
        else
        {
            if (!_turns.TryDequeue(out t!)) return PausedBy < 0 && Wait();
            if (t.Tick != w.Tick) { Gone("The host sent turns out of order"); return false; }
            Waited();
        }
        foreach (var n in t.Notes ?? [])
        {
            if (n.Kind == NoteKind.Pause) { PausedBy = n.Team; _paused[n.Team]++; _pausedAt = Stopwatch.GetTimestamp(); }
            if (n.Kind == NoteKind.Resume) PausedBy = -1;
            Noted?.Invoke(n);
        }
        if (t.End != null)
        {
            Noted?.Invoke(new(NoteKind.Stopped, 0, Text: t.End));
            Stopped = t.End; Phase = Phase.Lobby; PausedBy = -1;
            return false;
        }
        foreach (var c in t.Orders ?? []) w.Submit(c);
        return true;
    }

    bool Wait() { if (_waiting == 0) _waiting = Stopwatch.GetTimestamp(); return false; }

    void Waited()
    {
        if (_waiting == 0) return;
        double s = Stopwatch.GetElapsedTime(_waiting).TotalSeconds;
        _waiting = 0;
        if (s < 0.3) return;
        // The host knows whom it waited for. A guest can only report that it waited.
        if (IsHost) { if (Slowest is { } p) _notes.Add(new(NoteKind.Stall, p.Team, (float)s)); } else Note(NoteKind.Stall, (float)s);
    }

    /// <summary>Call after World.Step.</summary>
    public void EndTick(World w)
    {
        if (Phase != Phase.Playing) return;
        _tick = w.Tick;
        if (w.Tick % SumEvery == 0)
        {
            if (IsHost) { if (_peers.Count > 0) _sums[w.Tick] = (w.Hash(), []); } else _link!.Send(new(MsgKind.Sum) { Tick = w.Tick, Hash = w.Hash() });
        }
        if (!IsHost && w.Tick % 3 == 0) _link!.Send(new(MsgKind.Ack) { Tick = w.Tick });
        if (IsHost) (_crew ??= new Crew(w, _ai.Add)).Step();
        if (w.Winner >= 0) { Phase = Phase.Lobby; PausedBy = -1; }
    }
}
