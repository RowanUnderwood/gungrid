using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GunGrid.Sim;

/// <summary>State as JSON, limited to what one team can see. See docs/PROTOCOL.md.</summary>
public static class Observer
{
    static float R(float v) => MathF.Round(v, 2);

    public static object Module(Module m) => new
    {
        uid = m.Uid, id = m.Def.Id, kind = m.Def.Kind, shape = m.Def.Shape,
        ports = m.Def.Kind == ModuleKind.Connector ? m.Ports.Select(p => new[] { p.Cell.X, p.Cell.Y, p.Dir }) : null,
    };

    static object Stats(Design d) => new
    {
        id = d.Id, name = d.Name, grid = d.GridSize, body = d.Body, carbon = d.Stats.Carbon, silicon = d.Stats.Silicon, cap = d.Stats.Cap,
        hp = R(d.Stats.MaxHp), shield = R(d.Stats.MaxShield), speed = R(d.Stats.Speed), range = R(d.Stats.MaxRange), heal = R(d.Stats.HealMax), bubble = R(d.Stats.BubbleMax),
        dps = Enumerable.Range(0, 4).Select(i => R(d.Stats.DisplayDps(i))),
        layout = d.Placements.Select(p => new { uid = p.Module.Uid, id = p.Def.Id, x = p.X, y = p.Y, rot = p.Rot }),
    };

    public static object Snapshot(World w, int team)
    {
        var t = w.Teams[team];
        return new
        {
            tick = w.Tick, seconds = R(w.Seconds), winner = w.Winner, team, carbon = t.Carbon, silicon = t.Silicon, capUsed = t.CapUsed, capMax = t.CapMax,
            baseId = t.BaseId, heroId = t.HeroId, heroQueued = w.HeroQueued(t),
            modules = t.Modules.Values.Select(o => new { state = o.State, design = o.DesignId, module = Module(o.Module) }),
            designs = t.Designs.Values.Select(Stats), hero = Stats(t.HeroDesign),
            shop = t.Shop.Select(o => o == null ? null : new { carbon = o.Carbon, silicon = o.Silicon, module = Module(o.Module) }),
            entities = w.Entities.Where(e => w.CanSee(team, e)).Select(e => new
            {
                id = e.Id, team = e.Team, kind = e.Kind, x = R(e.Pos.X), y = R(e.Pos.Y), hp = R(e.Hp), maxHp = R(e.MaxHp), shield = R(e.Shield), heal = e.HealMax > 0 && e.Team == team ? R(e.HealCharge) : (float?)null, bubble = e.BubbleMax > 0 && e.Team == team ? R(e.BubbleCharge) : (float?)null,
                facing = R(e.Facing), body = e.Body, design = e.Design?.Name, tier = e.Tier, order = e.Team == team ? e.Order.Type : (OrderType?)null, target = e.TargetId,
                done = e.Done, upgrading = e.UpgradeLeft > 0 ? R(e.UpgradeLeft) : (float?)null, canLock = e.CanLock ? e.LockWanted : (bool?)null, queue = e.Team == team && e.IsBuilding ? e.Production : null, carried = e.Team == team ? e.Carried.Select(m => m.Def.Id) : null,
                item = e.Item == null ? null : Module(e.Item), silicon = e.Kind == Kind.Resource ? e.IsSilicon : (bool?)null, amount = e.Kind == Kind.Resource ? e.Amount : (int?)null,
                offers = e.Kind == Kind.Shop ? e.Offers.Select(o => o == null ? null : new { carbon = o.Carbon, silicon = o.Silicon, module = Module(o.Module) }) : null,
            }),
        };
    }
}

/// <summary>Newline-delimited JSON over TCP on this computer only. One client at a time; the game advances only when told to.</summary>
public sealed class Bridge(int port)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    sealed class Request
    {
        public string Op { get; init; } = "";
        public ulong Seed { get; init; } = 1;
        public bool Arena { get; init; }
        /// <summary>Teams played by the built-in AI.</summary>
        public int[] Bots { get; init; } = [1];
        public string Map { get; init; } = GunGrid.Sim.Map.Small;
        /// <summary>The side of each player; its length is the number of players.</summary>
        public int[] Sides { get; init; } = [0, 1];
        /// <summary>Damage factor for each player.</summary>
        public float[]? Boost { get; init; }
        public int Team { get; init; }
        public int N { get; init; } = 1;
        public Command[] Commands { get; init; } = [];
        public string? Body { get; init; }
    }

    World _world = new(new());
    Bot[] _bots = [];

    public void Run()
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Console.WriteLine($"bridge listening on 127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        while (true)
        {
            using var client = listener.AcceptTcpClient();
            client.NoDelay = true;
            using var reader = new StreamReader(client.GetStream());
            using var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
            try
            {
                while (reader.ReadLine() is { } line)
                {
                    object reply;
                    try
                    {
                        var r = JsonSerializer.Deserialize<Request>(line, Json)!;
                        if (r.Op == "quit") return;
                        reply = Handle(r);
                    }
                    catch (Exception e) when (e is JsonException or ArgumentException) { reply = new { ok = false, error = e.Message }; }
                    writer.WriteLine(JsonSerializer.Serialize(reply, Json));
                }
            }
            catch (IOException) { } // client went away
        }
    }

    object Handle(Request r)
    {
        switch (r.Op)
        {
            case "reset":
                if (r.Boost != null && (r.Boost.Length != r.Sides.Length || r.Boost.Any(b => !(b is > 0 and <= 100)))) throw new ArgumentException("boost must be a factor above 0 for each player");
                _world = new World(new() { Seed = r.Seed, Arena = r.Arena, Map = r.Map, Players = [.. r.Sides.Select((s, i) => new PlayerSetup(s, r.Boost?[i] ?? 1))] });
                _bots = [.. r.Bots.Where(b => b >= 0 && b < r.Sides.Length).Select(b => new Bot(_world, b, r.Seed))];
                return new { ok = true, size = _world.Map.Size, spots = _world.Map.Spots.Select(s => new { kind = s.Kind, x = s.Pos.X, y = s.Pos.Y, tier = s.Tier }) };
            case "observe":
                return new { ok = true, state = Observer.Snapshot(_world, CheckTeam(r.Team)) };
            case "command":
                foreach (var c in r.Commands) { c.Team = CheckTeam(r.Team); _world.Submit(c); }
                return new { ok = true };
            case "step":
                var messages = new List<string>();
                for (int i = 0; i < Math.Clamp(r.N, 1, 100000) && _world.Winner < 0; i++)
                {
                    foreach (var b in _bots) b.Step();
                    _world.Step();
                    foreach (var e in _world.Events) if (e.Text != null && e.Team == r.Team && messages.Count < 50) messages.Add(e.Text);
                }
                return new { ok = true, tick = _world.Tick, winner = _world.Winner, messages };
            case "result":
                return new { ok = true, winner = _world.Winner, seconds = _world.Seconds, hash = _world.Hash().ToString("x16"), teams = _world.Teams.Select(MatchReport.Of) };
            case "modules":
                return new { ok = true, modules = ModuleDb.All };
            default:
                throw new ArgumentException($"unknown op '{r.Op}'");
        }
    }

    int CheckTeam(int t) => t >= 0 && t < _world.Teams.Length ? t : throw new ArgumentException($"team must be 0 to {_world.Teams.Length - 1}");
}

public static class MatchReport
{
    public static object Of(Team t) => new
    {
        built = t.UnitsBuilt, lost = t.UnitsLost, modulesFound = t.ModulesFound, chests = t.ChestsOpened, gathered = t.Gathered, damage = (int)t.DamageDealt, heroDeaths = t.HeroDeaths, tier2 = t.Tier2Tick / World.TicksPerSecond, tier3 = t.Tier3Tick / World.TicksPerSecond,
        fielded = t.Fielded, designs = t.Designs.Values.Select(d => new { name = d.Name, body = d.Body, cost = d.Stats.Carbon + d.Stats.Silicon, parts = d.Placements.Select(p => p.Def.Id) }),
    };
}
