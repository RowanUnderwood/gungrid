using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using GunGrid.Sim;

namespace GunGrid.Net;

/// <summary>A game found on the local network. Fits: same version and rules as this one.</summary>
public sealed record Found(string Name, string Version, string Rules, int Port, bool Open, int Taken = 0, int Seats = 0)
{
    public string Address { get; init; } = "";
    public bool Fits(string version) => Version == version && Rules == MatchLog.Rules;
}

/// <summary>Finding games on the local network: a guest asks everyone, hosts answer.</summary>
public static class Lan
{
    public const int Port = 7781;
    static readonly byte[] Question = Encoding.ASCII.GetBytes("GUNGRID?1");

    /// <summary>Private, link-local and loopback addresses, and the range VPNs such as Tailscale use.</summary>
    public static bool IsLocal(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a) || a.IsIPv6LinkLocal || a.IsIPv6UniqueLocal) return true;
        var b = a.GetAddressBytes();
        return b.Length == 4 && (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168 || b[0] == 169 && b[1] == 254 || IsVpn(a));
    }

    static bool IsVpn(IPAddress a) { var b = a.GetAddressBytes(); return b.Length == 4 && b[0] == 100 && b[1] is >= 64 and < 128; }
    public static string Describe(IPAddress a) => IsVpn(a) ? "VPN" : IsLocal(a) ? "LAN" : "internet";

    static IEnumerable<UnicastIPAddressInformation> Cards()
    {
        NetworkInterface[] all;
        try { all = NetworkInterface.GetAllNetworkInterfaces(); } catch (NetworkInformationException) { yield break; }
        foreach (var n in all.Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
            foreach (var u in n.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)) yield return u;
    }

    /// <summary>This computer's own addresses, to read out to the other player.</summary>
    public static List<string> Mine() => [.. Cards().Select(u => u.Address).Where(a => !a.ToString().StartsWith("169.254.")).OrderBy(a => IsVpn(a) ? 1 : 0).Select(a => a.ToString()).Distinct()];

    /// <summary>Answers questions from the local network while a game waits for an opponent.</summary>
    public sealed class Beacon : IDisposable
    {
        readonly UdpClient? _udp;
        /// <summary>False when the port could not be used: others then need the address.</summary>
        public bool Works => _udp != null;

        public Beacon(Func<Found> describe, int port = Port)
        {
            try
            {
                var u = new UdpClient(AddressFamily.InterNetwork) { ExclusiveAddressUse = false };
                u.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                u.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                _udp = u;
            }
            catch (SocketException) { return; }
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    try
                    {
                        var r = await _udp.ReceiveAsync().ConfigureAwait(false);
                        // Never answers the internet, so it cannot be used to flood anyone.
                        if (!IsLocal(r.RemoteEndPoint.Address) || !r.Buffer.AsSpan().SequenceEqual(Question)) continue;
                        await _udp.SendAsync(JsonSerializer.SerializeToUtf8Bytes(describe()), r.RemoteEndPoint).ConfigureAwait(false);
                    }
                    catch (ObjectDisposedException) { return; }
                    catch (SocketException) { if (_udp.Client == null) return; }
                }
            });
        }

        public void Dispose() => _udp?.Dispose();
    }

    /// <summary>Asks the local network for games and collects the answers for a moment.</summary>
    public static async Task<List<Found>> Scan(int milliseconds = 1200, int port = Port)
    {
        var found = new SortedDictionary<string, Found>(StringComparer.Ordinal);
        try
        {
            using var u = new UdpClient(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            var to = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
            foreach (var c in Cards())
            {
                byte[] a = c.Address.GetAddressBytes(), m = c.IPv4Mask.GetAddressBytes();
                to.Add(new IPAddress([.. a.Select((x, i) => (byte)(x | ~m[i]))]));
            }
            using var end = new CancellationTokenSource(milliseconds);
            var ask = Task.Run(async () =>
            {
                for (int i = 0; i < 3; i++) // packets get lost, on wireless above all
                {
                    foreach (var a in to) try { await u.SendAsync(Question, new IPEndPoint(a, port), end.Token).ConfigureAwait(false); } catch (SocketException) { }
                    await Task.Delay(250, end.Token).ConfigureAwait(false);
                }
            });
            try
            {
                while (true)
                {
                    try
                    {
                        var r = await u.ReceiveAsync(end.Token).ConfigureAwait(false);
                        if (r.Buffer.Length > 1000 || JsonSerializer.Deserialize<Found>(r.Buffer) is not { Name: not null, Version: not null, Rules: not null } f || f.Port is < 1 or > 65535) continue;
                        string at = r.RemoteEndPoint.Address.ToString();
                        found[$"{at}:{f.Port}"] = f with { Address = f.Port == Session.DefaultPort ? at : $"{at}:{f.Port}", Name = new string([.. f.Name.Where(ch => ch is >= ' ' and <= '~').Take(12)]) };
                    }
                    catch (Exception e) when (e is JsonException or SocketException) { }
                }
            }
            catch (OperationCanceledException) { }
            try { await ask.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
        catch (SocketException) { }
        // This computer answers on several of its addresses; one line is enough.
        return [.. found.Values.GroupBy(f => (f.Name, f.Port, f.Rules, Own: IsOwn(f.Address))).SelectMany(g => g.Key.Own ? g.Take(1) : g)];
    }

    static bool IsOwn(string address) { string host = address.Split(':')[0]; return host.StartsWith("127.") || Mine().Contains(host); }
}
