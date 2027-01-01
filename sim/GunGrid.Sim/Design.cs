namespace GunGrid.Sim;

/// <summary>A module on the grid. Rot is clockwise quarter turns; X,Y is the top-left of the rotated shape.</summary>
public sealed record Placement(Module Module, int X, int Y, int Rot)
{
    public ModuleDef Def => Module.Def;

    (Cell cell, int dir) Transform(Cell c, int dir)
    {
        int w = Def.Shape[0].Length, h = Def.Shape.Length;
        int r = ((Rot % 4) + 4) % 4;
        Cell p = r switch
        {
            0 => c,
            1 => new(h - 1 - c.Y, c.X),
            2 => new(w - 1 - c.X, h - 1 - c.Y),
            _ => new(c.Y, w - 1 - c.X),
        };
        return (new(p.X + X, p.Y + Y), (dir + r) % 4);
    }

    // Worked out once, on demand. A copy made with "with" may be moved or turned, so it starts without them.
    Cell[]? _cells; Port[]? _ports;
    Placement(Placement o) { Module = o.Module; X = o.X; Y = o.Y; Rot = o.Rot; }
    public bool Equals(Placement? o) => o is not null && Module.Equals(o.Module) && X == o.X && Y == o.Y && Rot == o.Rot;
    public override int GetHashCode() => HashCode.Combine(Module, X, Y, Rot);

    public IReadOnlyList<Cell> Cells() => CellArray;
    public IReadOnlyList<Port> Ports() => PortArray;
    internal Cell[] CellArray => _cells ??= [.. Def.Cells.Select(c => Transform(c, 0).cell)];
    internal Port[] PortArray => _ports ??= [.. Module.Ports.Select(p => { var (c, d) = Transform(p.Cell, p.Dir); return new Port(c, d); })];
    /// <summary>Direction a weapon fires on the grid.</summary>
    public int Facing => ((Rot % 4) + 4) % 4;
}

/// <summary>A weapon after all passives in its connector group are applied.</summary>
public sealed class Mount
{
    public required ModuleDef Def { get; init; }
    public int Placement { get; init; }
    public int Dir { get; init; }
    /// <summary>Offset from the body in cells: X right, Y rear.</summary>
    public float OffX { get; init; }
    public float OffY { get; init; }
    public float Damage, Dot, Cooldown, Range, MinRange, ProjSpeed, Arc, Spread, Homing, CritChance;
    public int Shots = 1, Chain, Pierce;
    public bool IgnoreShield;
    /// <summary>Fires in any direction (hero sidearm).</summary>
    public bool Omni => Arc >= 180;

    /// <summary>Expected single-target damage per second before armour type.</summary>
    public float Dps => HitDps + BurnDps;
    public float HitDps => Damage * (1 + CritChance * (Design.CritMultiplier - 1)) * Shots / Cooldown;
    /// <summary>Burning lasts three seconds and does not stack, so hitting faster only renews it.</summary>
    public float BurnDps => Dot / Math.Max(3, Cooldown);

    public Mount Boosted(float damage, float range)
    {
        var m = (Mount)MemberwiseClone();
        m.Damage *= damage; m.Dot *= damage; m.Range *= range;
        return m;
    }

    /// <summary>Adds one weapon passive. Opposite: another weapon of the unit faces the other way.</summary>
    internal void Add(ModuleDef q, bool opposite)
    {
        switch (q.Effect)
        {
            case Effect.Multishot: Shots += (int)q.Value; _damage *= 0.8f; Spread += 5; break;
            case Effect.Rate: _rate += q.Value; break;
            case Effect.Velocity: _speed += q.Value; _damage *= 1.15f; break;
            case Effect.Range: _range += q.Value; break;
            case Effect.Chain: Chain += (int)q.Value; break;
            case Effect.Crit: CritChance = Math.Min(1, CritChance + q.Value); break;
            case Effect.Homing: Homing += q.Value; if (!Omni) Arc += 20; break;
            case Effect.Pierce: Pierce += (int)q.Value; IgnoreShield = true; break;
            case Effect.Crossfire: if (opposite) _damage *= 1 + q.Value; break;
        }
    }

    float _rate = 1, _damage = 1, _range = 1, _speed = 1;
    /// <summary>Applies the collected multipliers once every passive is added.</summary>
    internal void Finish() { Damage *= _damage; Dot *= _damage; Cooldown /= _rate; Range *= _range; ProjSpeed *= _speed; }
}

public sealed class DesignStats
{
    public BodyType Body;
    public float MaxHp, MaxShield, Speed, TurnRate, Weight, WeightLimit, Radius, DetectRange, ReplicateSeconds, SightBonus, BuildSeconds;
    public bool Stealth, Anchor, SeesUp;
    /// <summary>Medic: health per second, and how much until it is empty. Bubble: radius, and seconds until it is empty. Recharge is per second.</summary>
    public float HealRate, HealMax, HealRecharge, BubbleRadius, BubbleMax, BubbleRecharge;
    public bool Support => HealMax > 0 || BubbleMax > 0;
    public int Carbon, Silicon, Cap;
    public Mount[] Mounts = [];
    /// <summary>For each placement, the ids of the connector groups it belongs to. Group 0 is the body.</summary>
    public int[][] Groups = [];

    public float Dps(int dir, BodyType target, float distance)
    {
        float sum = 0;
        foreach (var m in Mounts)
            if ((m.Dir == dir || m.Omni) && distance <= m.Range && distance >= m.MinRange) sum += m.Dps * ModuleDb.Multiplier(m.Def.DamageType, target);
        return sum;
    }

    /// <summary>Damage per second in one direction, ignoring range and armour. Shown in the designer.</summary>
    public float DisplayDps(int dir)
    {
        var side = Mounts.Where(m => m.Dir == dir).ToList();
        return side.Count == 0 ? 0 : side.Sum(m => m.HitDps) + side.Max(m => m.BurnDps);
    }
    public float MaxRange => Mounts.Length == 0 ? 0 : Mounts.Max(m => m.Range);
}

public sealed class Design
{
    public const float CritMultiplier = 3f;
    public const float CellSize = 0.25f; // world tiles per grid cell

    public int Id;
    /// <summary>Which of the team's saved versions this is, counted from 1; 0 for designs that were never saved.</summary>
    public int Serial;
    public string Name = "";
    public int GridSize { get; }
    public IReadOnlyList<Placement> Placements { get; }
    public string? Error { get; }
    public bool Valid => Error == null;
    public DesignStats Stats { get; }

    public Design(int gridSize, IEnumerable<Placement> placements, string name = "")
    {
        GridSize = gridSize;
        Name = name;
        Placements = [.. placements];
        Stats = new DesignStats();
        Error = Resolve();
    }

    public BodyType Body => Stats.Body;

    IReadOnlyList<Placement>? _order;
    /// <summary>The order in which a factory fits the modules: body first, then connectors, weapons and passives.</summary>
    public IReadOnlyList<Placement> BuildOrder => _order ??= [.. Placements.OrderBy(p => p.Def.Kind)];
    /// <summary>Index in BuildOrder of the module being fitted after this many seconds of work.</summary>
    public int BuildStep(float seconds)
    {
        for (int i = 0; i < BuildOrder.Count; i++) { seconds -= BuildOrder[i].Def.BuildTime; if (seconds < 0) return i; }
        return BuildOrder.Count - 1;
    }

    /// <summary>Weapon passives mounted on the body itself. They also serve the hero's built-in gun.</summary>
    public IEnumerable<ModuleDef> BodyPassives => Placements.Where((p, i) => p.Def.Kind == ModuleKind.Passive && !p.Def.Global && Stats.Groups[i].Contains(0)).Select(p => p.Def);
    public bool HasWeaponFacing(int dir) => Placements.Any(p => p.Def.Kind == ModuleKind.Weapon && p.Facing == dir);

    /// <summary>
    /// Every joined connection point: port of module A that meets one of module B. Two modules join when both have a point on
    /// the shared edge and at least one of them is a body or connector. Also works on unfinished layouts, for the designer.
    /// </summary>
    public static IEnumerable<(int a, int b, Port port)> Joins(IReadOnlyList<Placement> parts)
    {
        var at = new Dictionary<Port, int>();
        for (int i = 0; i < parts.Count; i++) foreach (var p in parts[i].Ports()) at.TryAdd(p, i);
        for (int i = 0; i < parts.Count; i++)
            foreach (var p in parts[i].Ports())
                if (at.TryGetValue(new Port(p.Cell.Step(p.Dir), (p.Dir + 2) % 4), out int j) && j != i && (Carries(parts[i].Def) || Carries(parts[j].Def)))
                    yield return (i, j, p);
    }

    public static bool Carries(ModuleDef d) => d.Kind is ModuleKind.Body or ModuleKind.Connector;

    /// <summary>Passives that change nothing where they are, with the reason.</summary>
    public IEnumerable<string> Idle()
    {
        for (int i = 0; i < Placements.Count; i++)
        {
            var q = Placements[i].Def;
            if (q.Kind != ModuleKind.Passive || q.Global || Stats.Groups.Length <= i) continue;
            // The hero's own gun counts as mounted on the frame.
            bool frame = Placements.Any(p => p.Def.Id == "body_hero") && Stats.Groups[i].Contains(0);
            var guns = Stats.Mounts.Where(m => Stats.Groups[m.Placement].Intersect(Stats.Groups[i]).Any()).ToList();
            if (guns.Count == 0 && !frame) yield return $"{q.Name} reaches no gun";
            else if (q.Effect == Effect.Crossfire && !guns.Any(m => HasWeaponFacing((m.Dir + 2) % 4))) yield return $"{q.Name} needs guns facing opposite ways";
        }
    }

    string? Resolve()
    {
        int n = Placements.Count;
        int size = GridSize;
        var owner = new int[size * size]; // index + 1 of the module on each cell
        for (int i = 0; i < n; i++)
            foreach (var c in Placements[i].CellArray)
            {
                if (c.X < 0 || c.Y < 0 || c.X >= size || c.Y >= size) return $"{Placements[i].Def.Name} is off the grid";
                ref int at = ref owner[c.Y * size + c.X];
                if (at != 0) return $"{Placements[i].Def.Name} overlaps {Placements[at - 1].Def.Name}";
                at = i + 1;
            }

        int body = -1;
        for (int i = 0; i < n; i++)
            if (Placements[i].Def.Kind == ModuleKind.Body) { if (body >= 0) return "Only one body per design"; body = i; }
        if (body < 0) return "Needs a body";

        // The same rule as Joins. No module overlaps another here, so whoever has a point owns the cell.
        var links = new List<int>[n];
        for (int i = 0; i < n; i++) links[i] = [];
        for (int i = 0; i < n; i++)
            foreach (var p in Placements[i].PortArray)
            {
                var c = p.Cell.Step(p.Dir);
                if (c.X < 0 || c.Y < 0 || c.X >= size || c.Y >= size) continue;
                int j = owner[c.Y * size + c.X] - 1;
                if (j < 0 || j == i || !(Carries(i) || Carries(j)) || links[i].Contains(j)) continue;
                if (Array.IndexOf(Placements[j].PortArray, new Port(c, (p.Dir + 2) % 4)) >= 0) links[i].Add(j);
            }
        foreach (var l in links) l.Sort();

        // Connected connectors merge into one group; the body is group 0 and does not merge others.
        var conductorGroup = new int[n];
        Array.Fill(conductorGroup, -1);
        conductorGroup[body] = 0;
        int next = 1;
        for (int i = 0; i < n; i++)
        {
            if (Placements[i].Def.Kind != ModuleKind.Connector || conductorGroup[i] >= 0) continue;
            var stack = new Stack<int>([i]);
            conductorGroup[i] = next;
            while (stack.TryPop(out int a))
                foreach (int b in links[a])
                    if (Placements[b].Def.Kind == ModuleKind.Connector && conductorGroup[b] < 0) { conductorGroup[b] = next; stack.Push(b); }
            next++;
        }
        var groups = new int[n][];
        for (int i = 0; i < n; i++)
            groups[i] = Carries(i) ? [conductorGroup[i]] : [.. links[i].Where(Carries).Select(j => conductorGroup[j]).Distinct().Order()];
        Stats.Groups = groups;

        ComputeStats(body, groups);

        // Everything must reach the body through bodies and connectors.
        var seen = new bool[n];
        seen[body] = true;
        var queue = new Queue<int>([body]);
        while (queue.TryDequeue(out int a))
        {
            if (!Carries(a)) continue;
            foreach (int b in links[a]) if (!seen[b]) { seen[b] = true; queue.Enqueue(b); }
        }
        for (int i = 0; i < n; i++) if (!seen[i]) return $"{Placements[i].Def.Name} is not connected";

        foreach (var p in Placements)
            if (p.Def.Kind == ModuleKind.Weapon && Taken(p.CellArray[0].Step(p.Facing))) return $"{p.Def.Name} is blocked in front";

        bool Taken(Cell c) => c.X >= 0 && c.Y >= 0 && c.X < size && c.Y < size && owner[c.Y * size + c.X] != 0;

        if (Stats.Anchor && Stats.Body is (BodyType.Flying or BodyType.Structure)) return "Siege Anchor needs a walker or rover";
        if (Stats.WeightLimit > 0 && Stats.Weight > Stats.WeightLimit) return $"Too heavy: {Stats.Weight:0.#} of {Stats.WeightLimit:0.#}";
        return null;
    }

    bool Carries(int i) => Carries(Placements[i].Def);

    void ComputeStats(int bodyIndex, int[][] groups)
    {
        var s = Stats;
        var body = Placements[bodyIndex].Def;
        s.Body = body.Body;
        s.WeightLimit = body.WeightLimit;
        float servo = 1;
        foreach (var p in Placements)
        {
            var d = p.Def;
            s.MaxHp += d.Hp;
            s.Weight += d.Weight;
            s.Carbon += d.Carbon;
            s.Silicon += d.Silicon;
            s.Cap += d.CapCost;
            s.BuildSeconds += d.BuildTime;
            switch (d.Effect)
            {
                case Effect.Shield: s.MaxShield += d.Value; break;
                case Effect.Servo: servo += d.Value; break;
                case Effect.Stealth: s.Stealth = true; break;
                case Effect.Sight: s.SightBonus += d.Value; s.SeesUp = true; break;
                case Effect.Anchor: s.Anchor = true; break;
                case Effect.Detect: s.DetectRange = Math.Max(s.DetectRange, d.Value); break;
                case Effect.Medic: s.HealRate += d.Value; s.HealMax += d.Charge; s.HealRecharge += d.Charge / d.Recharge; break;
                case Effect.Bubble: s.BubbleRadius = s.BubbleMax == 0 ? d.Value : s.BubbleRadius + 0.5f; s.BubbleMax += d.Charge; s.BubbleRecharge += d.Charge / d.Recharge; break;
                case Effect.Replicate: s.ReplicateSeconds = s.ReplicateSeconds == 0 ? d.Value : s.ReplicateSeconds * 0.6f; break;
            }
        }
        float drag = 1 / (1 + s.Weight * 0.02f);
        s.Speed = body.Speed * drag * servo;
        s.TurnRate = body.Turn * drag * servo;

        var bc = Placements[bodyIndex].CellArray;
        float cx = (float)bc.Average(c => c.X), cy = (float)bc.Average(c => c.Y);
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        foreach (var p in Placements) foreach (var c in p.CellArray) { x0 = Math.Min(x0, c.X); x1 = Math.Max(x1, c.X); y0 = Math.Min(y0, c.Y); y1 = Math.Max(y1, c.Y); }
        int extent = Math.Max(x1 - x0, y1 - y0) + 1;
        s.Radius = Math.Clamp(extent * CellSize * 0.5f, 0.3f, 1f);

        int dirs = 0; // one bit for each direction with a weapon
        foreach (var p in Placements) if (p.Def.Kind == ModuleKind.Weapon) dirs |= 1 << p.Facing;
        var mounts = new List<Mount>();
        for (int i = 0; i < Placements.Count; i++)
        {
            var p = Placements[i];
            if (p.Def.Kind != ModuleKind.Weapon) continue;
            var d = p.Def;
            var cell = p.CellArray[0];
            var m = new Mount
            {
                Def = d, Placement = i, Dir = p.Facing, OffX = cell.X - cx, OffY = cell.Y - cy,
                Damage = d.Damage, Dot = d.Dot, Cooldown = d.Cooldown, Range = d.Range, MinRange = d.MinRange, ProjSpeed = d.ProjSpeed, Arc = d.Arc, Spread = d.Spread, Pierce = d.Pierce,
            };
            for (int j = 0; j < Placements.Count; j++)
            {
                var q = Placements[j].Def;
                if (q.Kind == ModuleKind.Passive && !q.Global && Shares(groups[i], groups[j])) m.Add(q, (dirs & (1 << ((m.Dir + 2) % 4))) != 0);
            }
            m.Finish();
            mounts.Add(m);
        }
        s.Mounts = [.. mounts];
    }

    static bool Shares(int[] a, int[] b) { foreach (int x in a) if (Array.IndexOf(b, x) >= 0) return true; return false; }
}
