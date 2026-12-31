using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using GunGrid.Sim;

namespace GunGrid.Net;

public enum MsgKind { Hello, Welcome, Refuse, Ready, Start, Order, Note, Pause, Turn, Ack, Sum, Bye, Ping, Pong, Lobby, Colour, Chat }

/// <summary>Who is playing: a free name, the game's version and the system it runs on.</summary>
public sealed record Player(string Name, string Version, string Platform);

/// <summary>Everything that happens on one tick. End stops the match without a winner and says why.</summary>
public sealed record Turn(int Tick, Command[]? Orders = null, MatchNote[]? Notes = null, string? End = null);

/// <summary>Something a person wrote. From is a lobby id, Team the player in the current or last match.</summary>
public sealed record ChatLine(int From, string Name, int Team, string Text, bool All);

/// <summary>One message. Only the fields its kind needs are set.</summary>
public sealed record Msg(MsgKind Kind)
{
    public int Protocol { get; init; }
    public string? Rules { get; init; }
    public Player? Player { get; init; }
    public string? Text { get; init; }
    /// <summary>The state asked for. With Chat: to everybody rather than the own side.</summary>
    public bool On { get; init; }
    /// <summary>With Chat from the host: who wrote it, by lobby id and by player.</summary>
    public int From { get; init; }
    public int Team { get; init; }
    public MatchStart? Start { get; init; }
    public LobbyState? Lobby { get; init; }
    /// <summary>The id of whoever receives a lobby.</summary>
    public int You { get; init; }
    public Command? Order { get; init; }
    public MatchNote? Note { get; init; }
    public Turn? Turn { get; init; }
    public int Tick { get; init; }
    public ulong Hash { get; init; }
}

/// <summary>
/// One connection. Threads of its own read and write, so neither a slow network nor a busy game holds up the other, and answer
/// pings, so a game that stands still for a moment does not look like a lost connection.
/// </summary>
public sealed class Link : IDisposable
{
    const int MaxFrame = 1 << 20, MaxStrangerFrame = 4096, MaxWaiting = 20000;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, MaxDepth = 16 };

    readonly TcpClient _tcp;
    readonly BlockingCollection<(long due, byte[] frame)> _out = new(MaxWaiting);
    readonly Thread _writer, _reader;
    readonly Timer _pinger;
    readonly Func<int>? _lag;
    long _heard = Stopwatch.GetTimestamp(), _pingSent, _due;
    int _pingId, _closed;

    public readonly ConcurrentQueue<Msg> In = new();
    /// <summary>Set once the other side has introduced itself; until then only short messages are read.</summary>
    public volatile bool Trusted;
    public bool Closed => _closed != 0;
    /// <summary>Why it closed, if there is more to say than that.</summary>
    public string? Problem { get; private set; }
    /// <summary>Round trip in seconds, smoothed.</summary>
    public double Ping { get; private set; }
    /// <summary>Seconds since anything arrived.</summary>
    public double Silence => Stopwatch.GetElapsedTime(Volatile.Read(ref _heard)).TotalSeconds;
    public IPAddress Address { get; }

    /// <param name="lag">For tests: extra milliseconds before each message leaves.</param>
    public Link(TcpClient tcp, Func<int>? lag = null)
    {
        _tcp = tcp; _lag = lag;
        tcp.NoDelay = true; tcp.SendTimeout = 10000;
        var a = ((IPEndPoint)tcp.Client.RemoteEndPoint!).Address;
        Address = a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a;
        var s = tcp.GetStream();
        _writer = new Thread(() => Write(s)) { IsBackground = true, Name = "net out" };
        _writer.Start();
        _reader = new Thread(() => Read(s)) { IsBackground = true, Name = "net in" };
        _reader.Start();
        _pinger = new Timer(_ => { Volatile.Write(ref _pingSent, Stopwatch.GetTimestamp()); Send(new(MsgKind.Ping) { Tick = Interlocked.Increment(ref _pingId) }); }, null, 100, 1000);
    }

    public void Send(Msg m)
    {
        if (Closed) return;
        var body = JsonSerializer.SerializeToUtf8Bytes(m, Json);
        var frame = new byte[body.Length + 4];
        BitConverter.TryWriteBytes(frame, IPAddress.HostToNetworkOrder(body.Length));
        body.CopyTo(frame, 4);
        long due = 0;
        if (_lag != null) lock (_out) due = _due = Math.Max(_due, Stopwatch.GetTimestamp() + _lag() * Stopwatch.Frequency / 1000);
        try { if (!_out.TryAdd((due, frame))) Close("The other side stopped reading"); }
        catch (InvalidOperationException) { } // closing
    }

    void Write(NetworkStream s)
    {
        try
        {
            foreach (var (due, frame) in _out.GetConsumingEnumerable())
            {
                if (due != 0) while (Stopwatch.GetTimestamp() < due) Thread.Sleep(1);
                s.Write(frame);
            }
            _tcp.Client?.Shutdown(SocketShutdown.Send);
        }
        catch (Exception) { Close(null); } // whatever goes wrong on this thread must cost the connection, not the game
    }

    void Read(NetworkStream s)
    {
        var head = new byte[4];
        try
        {
            while (true)
            {
                s.ReadExactly(head);
                int n = IPAddress.NetworkToHostOrder(BitConverter.ToInt32(head));
                if (n <= 0 || n > (Trusted ? MaxFrame : MaxStrangerFrame)) { Close("Received something that is not GunGrid"); return; }
                var body = new byte[n];
                s.ReadExactly(body);
                Volatile.Write(ref _heard, Stopwatch.GetTimestamp());
                if (JsonSerializer.Deserialize<Msg>(body, Json) is not { } m) continue;
                if (m.Kind == MsgKind.Ping) Send(new(MsgKind.Pong) { Tick = m.Tick });
                else if (m.Kind == MsgKind.Pong)
                {
                    if (m.Tick != Volatile.Read(ref _pingId)) continue;
                    double t = Stopwatch.GetElapsedTime(Volatile.Read(ref _pingSent)).TotalSeconds;
                    Ping = Ping == 0 ? t : Ping * 0.7 + t * 0.3;
                }
                else if (In.Count < MaxWaiting) In.Enqueue(m);
                else { Close("Received too many messages"); return; }
            }
        }
        catch (JsonException) { Close("Received something that is not GunGrid"); }
        catch (Exception) { Close(null); } // whatever goes wrong on this thread must cost the connection, not the game
    }

    void Close(string? why)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        Problem = why;
        _pinger?.Dispose();
        _out.CompleteAdding();
        _tcp.Dispose();
    }

    /// <summary>Sends what is still waiting, for a moment at most, then closes.</summary>
    public void Dispose()
    {
        if (!Closed)
        {
            _out.CompleteAdding();
            // Closing with something unread would throw away the last message on its way, so wait for the other side to hang up.
            if (_writer.Join(500)) _reader.Join(300);
        }
        Close(null);
    }

    /// <summary>The same without holding up the game.</summary>
    public void Drop() => ThreadPool.QueueUserWorkItem(_ => Dispose());
}
