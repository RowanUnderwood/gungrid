using System.Text.Json;
using System.Text.Json.Serialization;

namespace GunGrid.Sim;

public enum ModuleKind { Body, Connector, Weapon, Passive }
public enum BodyType { Walking, Driving, Flying, Structure }
public enum DamageType { Cannon, Flame, Acid, Ice, Artillery, Piercing, Flak }
public enum Effect { None, Multishot, Rate, Velocity, Range, Chain, Crit, Homing, Pierce, Crossfire, Shield, Servo, Stealth, Detect, Replicate, Sight, Anchor, Medic, Bubble }

/// <summary>A grid cell. +X is right, +Y is toward the rear, so the unit's front is -Y.</summary>
public readonly record struct Cell(int X, int Y)
{
    public Cell Step(int dir) => dir switch
    {
        0 => new(X, Y - 1),
        1 => new(X + 1, Y),
        2 => new(X, Y + 1),
        _ => new(X - 1, Y),
    };
}

/// <summary>A connection point: one edge of one cell. Dir: 0 front, 1 right, 2 rear, 3 left.</summary>
public readonly record struct Port(Cell Cell, int Dir);

public sealed class ModuleDef
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Desc { get; init; } = "";
    public ModuleKind Kind { get; init; }
    public string[] Shape { get; init; } = ["#"];
    public float Hp { get; init; }
    public float Weight { get; init; }
    public int Carbon { get; init; }
    public int Silicon { get; init; }
    public bool Drop { get; init; } = true;

    // Bodies
    public BodyType Body { get; init; }
    public int Ports { get; init; }
    public float Speed { get; init; }
    public float Turn { get; init; }
    public float WeightLimit { get; init; }

    // Connectors
    public int PortsMin { get; init; }
    public int PortsMax { get; init; }

    // Weapons
    public DamageType DamageType { get; init; }
    public float Damage { get; init; }
    public float Cooldown { get; init; }
    public float Range { get; init; }
    public float MinRange { get; init; }
    public float ProjSpeed { get; init; }
    /// <summary>Half-angle in degrees within which the weapon can fire.</summary>
    public float Arc { get; init; }
    public float Spread { get; init; }
    public float Splash { get; init; }
    public float Slow { get; init; }
    /// <summary>Total extra damage dealt over three seconds.</summary>
    public float Dot { get; init; }
    public int Pierce { get; init; }
    public bool Lob { get; init; }

    // Passives
    public Effect Effect { get; init; }
    public float Value { get; init; }
    public bool Global { get; init; }
    /// <summary>Medic: health it can restore. Bubble: seconds it lasts. Recharge: seconds from empty to full.</summary>
    public float Charge { get; init; }
    public float Recharge { get; init; }
    public string Tag { get; init; } = "";

    [JsonIgnore] public Cell[] Cells { get; private set; } = [];
    [JsonIgnore] public Port[] Edges { get; private set; } = [];
    [JsonIgnore] public int CapCost => Kind switch { ModuleKind.Weapon => 2, ModuleKind.Connector => 0, _ => 1 };

    /// <summary>Seconds a tier 1 factory needs to fit this module.</summary>
    [JsonIgnore] public float BuildTime => Kind switch { ModuleKind.Body => 6, ModuleKind.Weapon => 4, ModuleKind.Passive => 3, _ => 2 };

    internal void Prepare()
    {
        var cells = new List<Cell>();
        for (int y = 0; y < Shape.Length; y++)
            for (int x = 0; x < Shape[y].Length; x++)
                if (Shape[y][x] == '#') cells.Add(new(x, y));
        Cells = [.. cells];
        Edges = [.. from c in cells from d in Enumerable.Range(0, 4) where !cells.Contains(c.Step(d)) select new Port(c, d)];
    }
}

public static class ModuleDb
{
    sealed class FileData
    {
        public Dictionary<DamageType, Dictionary<BodyType, float>> DamageTable { get; init; } = [];
        public List<ModuleDef> Modules { get; init; } = [];
    }

    public static readonly IReadOnlyList<ModuleDef> All;
    static readonly Dictionary<string, ModuleDef> ById;
    static readonly float[,] Damage = new float[7, 4];

    static ModuleDb()
    {
        var opts = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
        using var s = typeof(ModuleDb).Assembly.GetManifestResourceStream("modules.json")!;
        var data = JsonSerializer.Deserialize<FileData>(s, opts)!;
        foreach (var m in data.Modules) m.Prepare();
        All = data.Modules;
        ById = data.Modules.ToDictionary(m => m.Id);
        foreach (var (d, row) in data.DamageTable)
            foreach (var (b, v) in row) Damage[(int)d, (int)b] = v;
    }

    public static ModuleDef Get(string id) => ById[id];
    public static bool Exists(string id) => ById.ContainsKey(id);
    public static float Multiplier(DamageType d, BodyType b) => Damage[(int)d, (int)b];
}

/// <summary>One owned module. Connectors roll which of their edges are connection points.</summary>
public sealed class Module(int uid, ModuleDef def, Port[] ports)
{
    public int Uid { get; } = uid;
    public ModuleDef Def { get; } = def;
    /// <summary>Connection points in the unrotated shape.</summary>
    public Port[] Ports { get; } = ports;

    public static Module Create(int uid, ModuleDef def, Rng rng)
    {
        Port[] ports;
        switch (def.Kind)
        {
            case ModuleKind.Connector:
                ports = RollPorts(def, rng.Range(def.PortsMin, Math.Min(def.PortsMax, def.Edges.Length)), rng);
                break;
            case ModuleKind.Body:
                // A single-mount body connects on one side; rotate it to choose which.
                ports = def.Ports >= def.Edges.Length ? def.Edges : [.. def.Edges.Where(e => e.Dir == 0).Take(def.Ports)];
                break;
            case ModuleKind.Weapon: // anywhere except the muzzle
                ports = [.. def.Edges.Where(e => e.Dir != 0)];
                break;
            default:
                ports = def.Edges;
                break;
        }
        return new Module(uid, def, ports);
    }

    static Port[] RollPorts(ModuleDef def, int count, Rng rng)
    {
        var edges = def.Edges.ToList();
        rng.Shuffle(edges);
        return [.. edges.Take(count).OrderBy(p => p.Cell.Y).ThenBy(p => p.Cell.X).ThenBy(p => p.Dir)];
    }
}
