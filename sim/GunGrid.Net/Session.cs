using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using GunGrid.Sim;

namespace GunGrid.Net;

/// <summary>Waiting: the host has no opponent yet. Connecting: the guest is not in yet. Closed: over, see Reason.</summary>
public enum Phase { Waiting, Connecting, Lobby, Playing, Closed }

/// <summary>
/// One side of a multiplayer game. Both run the whole match; only orders travel. The host puts the orders of both sides into one
/// turn per tick, and the guest runs exactly those turns. Use it from one thread: Poll every frame, then BeginTick and EndTick
/// around every World.Step.
/// </summary>
public sealed class Session : IDisposable
{
    public const int Protocol = 1, DefaultPort = 7780;
    public const double WarnAfter = 3, LostAfter = 15;
    const int MaxLead = World.TicksPerSecond, SumEvery = World.TicksPerSecond, PingEvery = 5 * World.TicksPerSecond, MaxDelay = 6, Buffer = 2;

    public readonly bool IsHost;
    public readonly Player Me;
    public readonly int Port;
    public int Team => IsHost ? 0 : 1;
    public Phase Phase { get; private set; }
    /// <summary>Why the session is closed.</summary>
    public string? Reason { get; private set; }
    /// <summary>Why the current match ended without a winner.</summary>
    public string? Stopped { get; private set; }
    public Player? Other { get; private set; }
    public bool Ready { get; private set; }
    public bool OtherReady { get; private set; }
    /// <summary>The team that paused, or -1.</summary>
    public int PausedBy { get; private set; } = -1;
    public double Ping => _link?.Ping ?? 0;
    /// <summary>Seconds without a sign of life from the other side.</summary>
    public double Silence => _link?.Silence ?? 0;
    /// <summary>A turn is overdue: the other side is slow or the line is.</summary>
    public bool Waits => Phase == Phase.Playing && PausedBy < 0 && _waiting != 0 && Stopwatch.GetElapsedTime(_waiting).TotalSeconds > 0.4;
    /// <summary>How fast the guest should run to keep a small stock of turns: 1 is normal.</summary>
    public double Pace => IsHost || Phase != Phase.Playing ? 1 : Math.Clamp(1 + (_turns.Count - Buffer) * 0.05, 0.9, 4);
    /// <summary>For the match log: the same notes on the same ticks on both sides.</summary>
    public event Action<MatchNote>? Noted;

    readonly Func<int>? _lag;
    TcpListener? _listener;
    readonly List<(Link link, long since)> _strangers = [];
    Link? _link;
    Task<TcpClient>? _dial;
    MatchStart? _start;
    readonly Queue<Turn> _turns = new();                    // guest: turns to run
    readonly Queue<(int due, Command c)> _mine = new();     // host: own orders, held back as long as the guest's need to arrive
    readonly List<Command> _theirs = [];
    readonly List<MatchNote> _notes = [];
    readonly Dictionary<int, ulong> _sums = [];
    string? _end; int _acked, _tick; bool? _pauseWanted; int _pauseTeam;
    long _waiting, _pausedAt;

    Session(bool host, Player me, int port, Func<int>? lag)
    {
        IsHost = host; Port = port; _lag = lag;
        Me = Clean(me);
        Phase = host ? Phase.Waiting : Phase.Connecting;
    }

    /// <summary>Waits for an opponent. Throws SocketException when the port is taken.</summary>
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
                string? no = m.Kind != MsgKind.Hello || m.Player == null ? "Not a GunGrid player" : _link != null ? "That game is full" : Mismatch(m);
                if (no != null) { l.Send(new(MsgKind.Refuse) { Text = no, Player = Me }); l.Drop(); continue; }
                Other = Clean(m.Player!);
                l.Trusted = true; _link = l; Phase = Phase.Lobby; Ready = OtherReady = false;
                l.Send(new(MsgKind.Welcome) { Player = Me });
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

    void Handle(Msg m)
    {
        switch (m.Kind)
        {
            case MsgKind.Welcome when !IsHost && Phase == Phase.Connecting && m.Player != null:
                Other = Clean(m.Player); _link!.Trusted = true; Phase = Phase.Lobby;
                break;
            case MsgKind.Refuse when !IsHost && Phase == Phase.Connecting: Shut(Clean(m.Text, 120, "The host refused")); break;
            case MsgKind.Bye: Gone($"{Other?.Name ?? "The other player"} left"); break;
            case MsgKind.Ready: OtherReady = m.On; TryStart(); break;
            case MsgKind.Start when !IsHost && Phase == Phase.Lobby && m.Start != null: Begin(m.Start with { Connection = Clean(m.Start.Connection, 12, "?") }); break;
            case MsgKind.Turn when !IsHost && Phase == Phase.Playing && m.Turn != null:
                if (m.Turn.Orders?.Any(o => !Valid(o)) == true || m.Turn.Notes?.Any(n => n == null) == true) { Gone("The host sent a broken order"); break; }
                _turns.Enqueue(m.Turn);
                break;
            // From here on: what the host hears during a match. A bad order is dropped, the match goes on.
            case MsgKind.Order when IsHost && Phase == Phase.Playing && Valid(m.Order) && _theirs.Count < 200: m.Order!.Team = 1; _theirs.Add(m.Order); break;
            case MsgKind.Note when IsHost && Phase == Phase.Playing && m.Note is { Kind: NoteKind.Controls or NoteKind.Designer or NoteKind.Stall } n && float.IsFinite(n.Value) && _notes.Count < 50:
                _notes.Add(new(n.Kind, 1, Math.Clamp(n.Value, 0, 100000), n.Text == null ? null : Clean(n.Text, 30, "?")));
                break;
            case MsgKind.Pause when IsHost && Phase == Phase.Playing: Ask(m.On, 1); break;
            case MsgKind.Ack when IsHost: _acked = Math.Clamp(m.Tick, _acked, _tick); break;
            case MsgKind.Sum when IsHost && Phase == Phase.Playing:
                if (_sums.Remove(m.Tick, out ulong ours) && ours != m.Hash) _end ??= $"out of sync at tick {m.Tick}";
                break;
        }
    }

    /// <summary>Nothing in an order may crash the simulation, whoever sent it.</summary>
    static bool Valid(Command? c) => c is { Units: { Length: <= 400 } } && Enum.IsDefined(c.Type) && float.IsFinite(c.X) && float.IsFinite(c.Y) && (c.Text?.Length ?? 0) <= 40
        && (c.Layout == null || c.Layout.Length <= 64 && c.Layout.All(l => l != null && l.X is >= 0 and < 8 && l.Y is >= 0 and < 8));

    /// <summary>The other side is gone. A host goes back to waiting; Stopped tells it that a match was cut off.</summary>
    void Gone(string why)
    {
        _link?.Drop(); _link = null;
        if (Phase == Phase.Playing) { Noted?.Invoke(new(NoteKind.Stopped, 1 - Team, Text: why == "Connection lost" ? "connection lost" : why)); Stopped = why; }
        if (IsHost) { Phase = Phase.Waiting; Reason = why; Other = null; Ready = OtherReady = false; PausedBy = -1; _waiting = 0; }
        else Shut(why);
    }

    void Shut(string why) { Phase = Phase.Closed; Reason = why; PausedBy = -1; Free(); }

    void Free()
    {
        foreach (var (l, _) in _strangers) l.Drop();
        _strangers.Clear();
        _listener?.Stop(); _listener = null;
        _link?.Dispose(); _link = null;
        _dial?.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }); _dial = null;
    }

    /// <summary>Leaves and tells the other side.</summary>
    public void Dispose()
    {
        if (Phase == Phase.Closed) return;
        if (Phase == Phase.Playing) Noted?.Invoke(new(NoteKind.Stopped, Team, Text: $"{Me.Name} left"));
        _link?.Send(new(MsgKind.Bye));
        Shut("You left");
    }

    // ---------------------------------------------------------------- lobby

    public void SetReady(bool on) { if (Phase != Phase.Lobby) return; Ready = on; _link!.Send(new(MsgKind.Ready) { On = on }); TryStart(); }

    void TryStart()
    {
        if (!IsHost || Phase != Phase.Lobby || !Ready || !OtherReady) return;
        var s = new MatchStart((ulong)Random.Shared.Next(1, 100000), DateTime.Now, Lan.Describe(_link!.Address));
        _link.Send(new(MsgKind.Start) { Start = s });
        Begin(s);
    }

    void Begin(MatchStart s)
    {
        _start = s; Phase = Phase.Playing; Ready = OtherReady = false; Stopped = null; Reason = null; PausedBy = -1;
        _turns.Clear(); _mine.Clear(); _theirs.Clear(); _notes.Clear(); _sums.Clear();
        _end = null; _acked = _tick = 0; _pauseWanted = null; _waiting = 0;
    }

    /// <summary>The match to set up, once per match.</summary>
    public MatchStart? TakeStart() { var s = _start; _start = null; return s; }

    // ---------------------------------------------------------------- match

    public void Submit(Command c)
    {
        if (Phase != Phase.Playing || !Valid(c)) return;
        c.Team = Team;
        if (!IsHost) { _link?.Send(new(MsgKind.Order) { Order = c }); return; }
        // Without this the host's orders would act at once and the guest's a round trip later.
        int due = _tick + Math.Clamp((int)Math.Round(Ping * World.TicksPerSecond), 0, MaxDelay);
        _mine.Enqueue((due, c));
    }

    public void Note(NoteKind kind, float value = 0, string? text = null)
    {
        if (Phase != Phase.Playing) return;
        var n = new MatchNote(kind, Team, value, text);
        if (IsHost) _notes.Add(n); else _link?.Send(new(MsgKind.Note) { Note = n });
    }

    /// <summary>Either side may pause and either may resume. It takes effect on both at the same tick.</summary>
    public void Pause(bool on) { if (Phase != Phase.Playing) return; if (IsHost) Ask(on, 0); else _link?.Send(new(MsgKind.Pause) { On = on }); }
    void Ask(bool on, int team) { _pauseWanted = on; _pauseTeam = team; }

    /// <summary>Puts this tick's orders into the world. False: not yet, try again next frame.</summary>
    public bool BeginTick(World w)
    {
        if (Phase != Phase.Playing) return false;
        _tick = w.Tick;
        Turn t;
        if (IsHost)
        {
            if (PausedBy >= 0)
            {
                if (_pauseWanted != false && _end == null) { _pauseWanted = null; return false; }
                _notes.Add(new(NoteKind.Resume, _pauseTeam, (float)Stopwatch.GetElapsedTime(_pausedAt).TotalSeconds)); _pauseWanted = null;
            }
            else if (_pauseWanted is { } p) { _pauseWanted = null; if (p) _notes.Add(new(NoteKind.Pause, _pauseTeam)); }
            if (w.Tick - _acked > MaxLead) return Wait();
            if (w.Tick % PingEvery == PingEvery - 1) _notes.Add(new(NoteKind.Ping, 0, MathF.Round((float)(Ping * 1000), 1)));
            Waited();
            var orders = new List<Command>();
            while (_mine.TryPeek(out var o) && o.due <= w.Tick) orders.Add(_mine.Dequeue().c);
            orders.AddRange(_theirs); _theirs.Clear();
            t = new(w.Tick, orders.Count == 0 ? null : [.. orders], _notes.Count == 0 ? null : [.. _notes], _end);
            _notes.Clear();
            _link!.Send(new(MsgKind.Turn) { Turn = t });
        }
        else
        {
            if (!_turns.TryDequeue(out t!)) return PausedBy < 0 && Wait();
            if (t.Tick != w.Tick) { Gone("The host sent turns out of order"); return false; }
            Waited();
        }
        foreach (var n in t.Notes ?? [])
        {
            if (n.Kind == NoteKind.Pause) { PausedBy = n.Team; _pausedAt = Stopwatch.GetTimestamp(); }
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
        // It counts for the side that was waited for. The guest can only report its own, so both report on the other.
        if (IsHost) _notes.Add(new(NoteKind.Stall, 1, (float)s)); else Note(NoteKind.Stall, (float)s);
    }

    /// <summary>Call after World.Step.</summary>
    public void EndTick(World w)
    {
        if (Phase != Phase.Playing) return;
        _tick = w.Tick;
        if (w.Tick % SumEvery == 0)
        {
            if (IsHost) _sums[w.Tick] = w.Hash(); else _link!.Send(new(MsgKind.Sum) { Tick = w.Tick, Hash = w.Hash() });
        }
        if (!IsHost && w.Tick % 3 == 0) _link!.Send(new(MsgKind.Ack) { Tick = w.Tick });
        if (w.Winner >= 0) { Phase = Phase.Lobby; PausedBy = -1; }
    }
}
