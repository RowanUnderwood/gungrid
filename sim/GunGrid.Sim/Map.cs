using System.Numerics;

namespace GunGrid.Sim;

public enum Terrain : byte { Ground, Rough, Water, Ramp, Rock }

public sealed record MapSpot(string Kind, Vector2 Pos, int Tier);

/// <summary>Tile map. One tile is one world unit. The small map is symmetric under a 180 degree turn, larger ones under a quarter turn.</summary>
public sealed class Map
{
    public readonly int Size;
    public readonly Terrain[] Terrain;
    public readonly byte[] Height;
    /// <summary>Entity id of the building covering each tile, or 0.</summary>
    public readonly int[] Occupied;
    public readonly List<MapSpot> Spots = [];
    /// <summary>Changes whenever a building is added or removed, so cached paths can be dropped.</summary>
    public int Version { get; private set; }

    public Map(int size)
    {
        Size = size;
        Terrain = new Terrain[size * size];
        Height = new byte[size * size];
        Corner = new float[size * size * 4];
        Occupied = new int[size * size];
    }

    public bool Inside(int x, int y) => (uint)x < (uint)Size && (uint)y < (uint)Size;
    public int Index(int x, int y) => y * Size + x;
    public int IndexOf(Vector2 p) => Index(Math.Clamp((int)p.X, 0, Size - 1), Math.Clamp((int)p.Y, 0, Size - 1));
    public int HeightAt(Vector2 p) => Height[IndexOf(p)];
    public Terrain TerrainAt(Vector2 p) => Terrain[IndexOf(p)];

    public bool Passable(int x, int y, BodyType b)
    {
        if (!Inside(x, y)) return false;
        if (b == BodyType.Flying) return true;
        int i = Index(x, y);
        return Occupied[i] == 0 && Terrain[i] is not (Sim.Terrain.Water or Sim.Terrain.Rock);
    }

    /// <summary>Whether a ground unit can cross between two neighbouring tiles. Height changes need a ramp.</summary>
    public bool CanStep(int x0, int y0, int x1, int y1, BodyType b)
    {
        if (!Passable(x1, y1, b)) return false;
        if (b == BodyType.Flying) return true;
        if (x0 != x1 && y0 != y1) // no cutting corners
            return Passable(x1, y0, b) && Passable(x0, y1, b) && LevelOk(Index(x0, y0), Index(x1, y0)) && LevelOk(Index(x0, y0), Index(x0, y1))
                && LevelOk(Index(x1, y0), Index(x1, y1)) && LevelOk(Index(x0, y1), Index(x1, y1));
        return LevelOk(Index(x0, y0), Index(x1, y1));
    }

    /// <summary>Surface height at each tile's corners, in levels: NW, NE, SE, SW. Ramps slope between their two ends.</summary>
    public readonly float[] Corner;

    /// <summary>
    /// Neighbouring tiles connect when their surfaces meet along the shared edge to within half a level. So a ramp can be
    /// entered from the side near its foot, and from high ground beside its top, but not where it stands halfway up.
    /// </summary>
    bool LevelOk(int a, int b)
    {
        int d = b - a;
        (int a0, int a1, int b0, int b1) = d == 1 ? (1, 2, 0, 3) : d == -1 ? (0, 3, 1, 2) : d == Size ? (3, 2, 0, 1) : (0, 1, 3, 2);
        float gap = (Corner[a * 4 + a0] + Corner[a * 4 + a1] - Corner[b * 4 + b0] - Corner[b * 4 + b1]) / 2;
        return MathF.Abs(gap) < 0.499f;
    }

    void ShapeRamps()
    {
        for (int y = 0; y < Size; y++) for (int x = 0; x < Size; x++) SetCorners(x, y);
    }

    void SetCorners(int x, int y)
    {
        int i = Index(x, y) * 4;
        if (Terrain[i / 4] != Sim.Terrain.Ramp) { for (int k = 0; k < 4; k++) Corner[i + k] = Height[i / 4]; return; }
        // A ramp slopes along whichever axis has ground of different levels at its two ends.
        (int d, float h) End(int dx, int dy)
        {
            int d = 1;
            while (Inside(x + dx * d, y + dy * d) && Terrain[Index(x + dx * d, y + dy * d)] == Sim.Terrain.Ramp) d++;
            return Inside(x + dx * d, y + dy * d) ? (d, Height[Index(x + dx * d, y + dy * d)]) : (d, 0);
        }
        var (w, wh) = End(-1, 0); var (e, eh) = End(1, 0); var (n, nh) = End(0, -1); var (s, sh) = End(0, 1);
        if (wh != eh)
        {
            float len = w + e - 1, a = wh + (eh - wh) * (w - 1) / len, b = wh + (eh - wh) * w / len;
            (Corner[i], Corner[i + 1], Corner[i + 2], Corner[i + 3]) = (a, b, b, a);
        }
        else
        {
            float len = n + s - 1, a = nh + (sh - nh) * (n - 1) / len, b = nh + (sh - nh) * n / len;
            (Corner[i], Corner[i + 1], Corner[i + 2], Corner[i + 3]) = (a, a, b, b);
        }
    }

    public float SpeedFactor(Vector2 p, BodyType b) => TerrainAt(p) == Sim.Terrain.Rough ? b switch { BodyType.Driving => 0.5f, BodyType.Walking => 0.9f, _ => 1f } : 1f;

    public bool LineClear(Vector2 a, Vector2 b, BodyType body)
    {
        if (body == BodyType.Flying) return true;
        float len = Vector2.Distance(a, b);
        int steps = (int)(len * 3) + 1;
        int px = (int)a.X, py = (int)a.Y;
        for (int i = 1; i <= steps; i++)
        {
            var p = SimMath.Lerp(a, b, i / (float)steps);
            int x = (int)p.X, y = (int)p.Y;
            if (x == px && y == py) continue;
            if (!Inside(x, y) || !CanStep(px, py, x, y, body)) return false;
            px = x; py = y;
        }
        return true;
    }

    public void Occupy(int x, int y, int size, int id)
    {
        for (int j = y; j < y + size; j++) for (int i = x; i < x + size; i++) Occupied[Index(i, j)] = id;
        Version++;
        if (_ways != null) FindWays(x - 1, y - 1, x + size, y + size);
        Blocked?.Invoke(x, y, size);
    }

    public void Release(int id)
    {
        for (int i = 0; i < Occupied.Length; i++) if (Occupied[i] == id) Occupied[i] = 0;
        Version++;
        _ways = null;
    }

    /// <summary>A building has been put on these tiles. Paths uses it to keep what it knows.</summary>
    internal Action<int, int, int>? Blocked;
    byte[]? _ways;
    /// <summary>For each tile, one bit per entry of Paths.Steps: whether a ground unit can take that step. The same for all of them.</summary>
    internal byte[] Ways { get { if (_ways == null) { _ways = new byte[Size * Size]; FindWays(0, 0, Size - 1, Size - 1); } return _ways; } }

    void FindWays(int x0, int y0, int x1, int y1)
    {
        for (int y = Math.Max(0, y0); y <= Math.Min(Size - 1, y1); y++)
            for (int x = Math.Max(0, x0); x <= Math.Min(Size - 1, x1); x++)
            {
                int bits = 0;
                for (int k = 0; k < 8; k++) if (Inside(x + Paths.Steps[k].dx, y + Paths.Steps[k].dy) && CanStep(x, y, x + Paths.Steps[k].dx, y + Paths.Steps[k].dy, BodyType.Walking)) bits |= 1 << k;
                _ways![Index(x, y)] = (byte)bits;
            }
    }

    public bool CanPlace(int x, int y, int size)
    {
        if (!Inside(x, y) || !Inside(x + size - 1, y + size - 1)) return false;
        int h = Height[Index(x, y)];
        for (int j = y; j < y + size; j++)
            for (int i = x; i < x + size; i++)
            {
                int k = Index(i, j);
                if (Occupied[k] != 0 || Height[k] != h || Terrain[k] is not (Sim.Terrain.Ground or Sim.Terrain.Rough)) return false;
            }
        return true;
    }

    // ---------------------------------------------------------------- maps

    public const string Small = "Ceres Cut";
    public const string Large = "Vesta Cross";
    /// <summary>For measuring the load of eight players. Not offered in the game.</summary>
    public const string Load = "Load 8";
    public static readonly string[] Names = [Small, Large];
    public static Map Named(string name) => name switch { Small => CeresCut(), Large => VestaCross(), Load => LoadMap(), _ => throw new ArgumentException($"There is no map {name}") };

    /// <summary>How far the part of the map around a spot is turned against the part that was drawn.</summary>
    public float TurnAt(Vector2 at)
    {
        if (!_quarters) return at.Y > at.X ? 0 : MathF.PI;
        float c = Size / 2f;
        return (at.X < c ? at.Y >= c ? 0 : 1 : at.Y < c ? 2 : 3) * MathF.PI / 2;
    }
    bool _quarters;

    public static Map Arena()
    {
        var m = new Map(36);
        m.Rect(0, 0, 35, 0, Sim.Terrain.Rock); m.Rect(0, 0, 0, 35, Sim.Terrain.Rock);
        m.Rect(6, 6, 9, 9, Sim.Terrain.Rough);
        m.Rect(12, 22, 14, 23, Sim.Terrain.Rock);
        m.Spot("base", 8, 28, 0);
        m.Mirror();
        return m;
    }

    /// <summary>"Ceres Cut": corner bases on plateaus, a diagonal coolant river with crossings, and a contested central hill.</summary>
    public static Map CeresCut()
    {
        var m = new Map(72);
        const int last = 71;
        // River along the diagonal, crossed by the central hill and two fords on each side
        for (int y = 0; y < 72; y++)
            for (int x = 0; x < 72; x++)
                if (Math.Abs(x - y) <= 1) m.Terrain[m.Index(x, y)] = Sim.Terrain.Water;
        // Both halves need their banks opened, because only the half below the diagonal is copied.
        foreach (int c in new[] { 14, 24, 47, 57 }) m.Rect(c - 2, c - 3, c + 2, c + 3, Sim.Terrain.Ground);
        // Central hill
        m.Rect(30, 30, 41, 41, Sim.Terrain.Ground, 1);
        m.Rect(27, 36, 29, 39, Sim.Terrain.Ramp);
        m.Rect(32, 42, 35, 44, Sim.Terrain.Ramp);
        // Main base plateau
        m.Rect(2, 50, 21, 69, Sim.Terrain.Ground, 1);
        m.Rect(22, 57, 24, 61, Sim.Terrain.Ramp);
        m.Rect(9, 47, 13, 49, Sim.Terrain.Ramp);
        // Chokes and cover
        m.Rect(30, 52, 31, 58, Sim.Terrain.Rock); m.Rect(30, 63, 31, 68, Sim.Terrain.Rock);
        m.Rect(3, 40, 7, 41, Sim.Terrain.Rock); m.Rect(14, 40, 19, 41, Sim.Terrain.Rock);
        m.Rect(22, 44, 23, 47, Sim.Terrain.Rock); m.Rect(46, 60, 47, 63, Sim.Terrain.Rock);
        // Rough ground
        m.Rect(33, 53, 41, 57, Sim.Terrain.Rough); m.Rect(9, 30, 15, 34, Sim.Terrain.Rough);
        m.Rect(17, 30, 22, 36, Sim.Terrain.Rough); m.Rect(50, 64, 56, 68, Sim.Terrain.Rough);
        // Side plateau with better loot
        m.Rect(2, 22, 9, 28, Sim.Terrain.Ground, 1);
        m.Rect(10, 24, 12, 26, Sim.Terrain.Ramp);
        m.Rect(0, 0, last, 0, Sim.Terrain.Rock); m.Rect(0, 0, 0, last, Sim.Terrain.Rock);

        m.Spot("base", 10, 60, 0);
        m.Spot("carbon", 4, 58, 0); m.Spot("carbon", 4, 62, 0);
        m.Spot("silicon", 10, 67, 0);
        // Expansions
        m.Spot("carbon", 35, 66, 0); m.Spot("carbon", 38, 67, 0); m.Spot("silicon", 41, 67, 0);
        m.Spot("carbon", 4, 36, 0); m.Spot("silicon", 4, 33, 0);
        // Loot
        m.Spot("chest", 18, 45, 1); m.Spot("chest", 27, 50, 1); m.Spot("chest", 10, 37, 1); m.Spot("chest", 27, 66, 1);
        m.Spot("chest", 37, 61, 2); m.Spot("chest", 20, 33, 2); m.Spot("chest", 5, 24, 2); m.Spot("chest", 54, 66, 2);
        m.Spot("chest", 33, 38, 3);
        m.Spot("shop", 46, 56, 0);
        m.Mirror();
        return m;
    }

    /// <summary>
    /// "Vesta Cross", for up to four: a plateau base in each corner, a coolant river in the shape of a cross between them with two fords
    /// on each arm, and a hill over its middle. The lower left quarter is drawn, the others are the same, turned.
    /// </summary>
    static Map VestaCross()
    {
        var m = new Map(112);
        // River. A ford on the upper arm at x needs one on the right arm at 111 - x, because the two meet as neighbours once turned.
        m.Rect(0, 56, 55, 57, Sim.Terrain.Water); m.Rect(54, 56, 55, 111, Sim.Terrain.Water);
        foreach (int c in new[] { 10, 32 }) { m.Rect(c - 3, 56, c + 3, 57, Sim.Terrain.Ground); m.Rect(54, 111 - c - 3, 55, 111 - c + 3, Sim.Terrain.Ground); }
        // Central hill
        m.Rect(46, 56, 55, 65, Sim.Terrain.Ground, 1);
        m.Rect(43, 59, 45, 62, Sim.Terrain.Ramp);
        m.Rect(49, 66, 52, 68, Sim.Terrain.Ramp);
        // Main base plateau
        m.Rect(2, 90, 21, 109, Sim.Terrain.Ground, 1);
        m.Rect(22, 97, 24, 101, Sim.Terrain.Ramp);
        m.Rect(9, 87, 13, 89, Sim.Terrain.Ramp);
        // Chokes and cover
        m.Rect(30, 92, 31, 98, Sim.Terrain.Rock); m.Rect(30, 103, 31, 110, Sim.Terrain.Rock);
        m.Rect(1, 80, 7, 81, Sim.Terrain.Rock); m.Rect(14, 80, 19, 81, Sim.Terrain.Rock);
        m.Rect(23, 84, 24, 87, Sim.Terrain.Rock); m.Rect(36, 80, 37, 86, Sim.Terrain.Rock);
        m.Rect(45, 92, 46, 97, Sim.Terrain.Rock); m.Rect(15, 62, 20, 63, Sim.Terrain.Rock);
        m.Rect(42, 71, 43, 74, Sim.Terrain.Rock);
        // A pond before the inner fords
        m.Rect(27, 76, 31, 79, Sim.Terrain.Water); m.Rect(28, 75, 30, 80, Sim.Terrain.Water);
        // Rough ground
        m.Rect(34, 91, 42, 96, Sim.Terrain.Rough); m.Rect(9, 70, 15, 74, Sim.Terrain.Rough);
        m.Rect(18, 67, 23, 73, Sim.Terrain.Rough); m.Rect(43, 78, 50, 83, Sim.Terrain.Rough);
        m.Rect(36, 61, 40, 66, Sim.Terrain.Rough);
        // Side plateau with better loot
        m.Rect(26, 64, 33, 71, Sim.Terrain.Ground, 1);
        m.Rect(34, 67, 36, 69, Sim.Terrain.Ramp);
        m.Rect(0, 56, 0, 111, Sim.Terrain.Rock); m.Rect(0, 111, 55, 111, Sim.Terrain.Rock);

        m.Spot("base", 10, 100, 0);
        m.Spot("carbon", 4, 98, 0); m.Spot("carbon", 4, 102, 0); m.Spot("silicon", 10, 107, 0);
        // Expansions
        m.Spot("carbon", 37, 106, 0); m.Spot("carbon", 40, 107, 0); m.Spot("silicon", 43, 107, 0);
        m.Spot("carbon", 4, 76, 0); m.Spot("carbon", 4, 70, 0); m.Spot("silicon", 4, 73, 0);
        // Loot
        m.Spot("chest", 18, 85, 1); m.Spot("chest", 27, 90, 1); m.Spot("chest", 10, 77, 1); m.Spot("chest", 27, 106, 1);
        m.Spot("chest", 38, 100, 2); m.Spot("chest", 20, 75, 2); m.Spot("chest", 28, 67, 2); m.Spot("chest", 50, 92, 2);
        m.Spot("chest", 50, 60, 3);
        m.Spot("shop", 42, 88, 0);
        m.Turn();
        return m;
    }

    /// <summary>Eight bases on a very large, plain map: two in each quarter.</summary>
    static Map LoadMap()
    {
        var m = new Map(160);
        m.Rect(0, 80, 79, 81, Sim.Terrain.Water); m.Rect(78, 80, 79, 159, Sim.Terrain.Water);
        foreach (int c in new[] { 14, 40, 66 }) { m.Rect(c - 4, 80, c + 4, 81, Sim.Terrain.Ground); m.Rect(78, 159 - c - 4, 79, 159 - c + 4, Sim.Terrain.Ground); }
        foreach (int x in new[] { 0, 44 })
        {
            m.Rect(x + 2, 138, x + 21, 157, Sim.Terrain.Ground, 1);
            m.Rect(x + 22, 145, x + 24, 149, Sim.Terrain.Ramp); m.Rect(x + 9, 135, x + 13, 137, Sim.Terrain.Ramp);
            m.Spot("base", x + 10, 148, 0);
            m.Spot("carbon", x + 4, 146, 0); m.Spot("carbon", x + 4, 150, 0); m.Spot("silicon", x + 10, 155, 0);
            m.Spot("carbon", x + 4, 116, 0); m.Spot("carbon", x + 4, 110, 0); m.Spot("silicon", x + 4, 113, 0);
            m.Rect(x + 1, 121, x + 7, 122, Sim.Terrain.Rock); m.Rect(x + 14, 121, x + 19, 122, Sim.Terrain.Rock);
            m.Spot("chest", x + 18, 128, 1); m.Spot("chest", x + 28, 132, 1); m.Spot("chest", x + 10, 126, 1); m.Spot("chest", x + 24, 104, 2); m.Spot("chest", x + 12, 92, 2);
            m.Spot("shop", x + 28, 116, 0);
        }
        m.Rect(0, 80, 0, 159, Sim.Terrain.Rock); m.Rect(0, 159, 79, 159, Sim.Terrain.Rock);
        m.Turn();
        return m;
    }

    void Rect(int x0, int y0, int x1, int y1, Terrain t, byte h = 0)
    {
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) { Terrain[Index(x, y)] = t; Height[Index(x, y)] = h; }
    }

    void Spot(string kind, int x, int y, int tier) => Spots.Add(new(kind, new(x, y), tier));

    /// <summary>Copies the lower left quarter onto the others, turned by 90 degrees each time. Bases then follow each other around the centre.</summary>
    void Turn()
    {
        _quarters = true;
        int n = Size;
        for (int y = n / 2; y < n; y++)
            for (int x = 0; x < n / 2; x++)
                for ((int px, int py, int k) = (x, y, 0); k < 3; k++)
                {
                    int src = Index(px, py); (px, py) = (n - 1 - py, px);
                    Terrain[Index(px, py)] = Terrain[src]; Height[Index(px, py)] = Height[src];
                }
        ShapeRamps();
        var drawn = Spots.ToList(); Spots.Clear();
        foreach (var kind in drawn.GroupBy(s => s.Kind == "base")) // a whole quarter's worth of one kind at a time
            for (int k = 0; k < 4; k++)
                foreach (var s in kind)
                {
                    var p = s.Pos;
                    for (int i = 0; i < k; i++) p = new(n - p.Y, p.X);
                    Spots.Add(s with { Pos = p });
                }
    }

    /// <summary>Copies the lower-left half (below the diagonal) onto the other half, turned 180 degrees.</summary>
    void Mirror()
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (y > x || (y == x && y < Size / 2))
                {
                    int src = Index(x, y), dst = Index(Size - 1 - x, Size - 1 - y);
                    Terrain[dst] = Terrain[src]; Height[dst] = Height[src];
                }
        ShapeRamps();
        foreach (var s in Spots.ToList()) Spots.Add(s with { Pos = new(Size - s.Pos.X, Size - s.Pos.Y) });
    }
}

/// <summary>Cached flow fields: for a goal tile and body type, the walking distance from every tile.</summary>
public sealed class Paths
{
    const int MaxCached = 256;
    internal Profile? Profile;
    readonly Map map;
    readonly Dictionary<(int goal, BodyType body), (float[] dist, long used)> _cache = [];
    readonly Stack<float[]> _spare = new();
    int _version;
    long _clock;

    public Paths(Map map) { this.map = map; _version = map.Version; map.Blocked = Keep; }

    internal static readonly (int dx, int dy, float c)[] Steps = [(1, 0, 1), (0, 1, 1), (-1, 0, 1), (0, -1, 1), (1, 1, 1.414f), (-1, 1, 1.414f), (-1, -1, 1.414f), (1, -1, 1.414f)];

    public float[] Field(Vector2 goal, BodyType body)
    {
        if (_version != map.Version) { foreach (var (old, _) in _cache.Values) _spare.Push(old); _cache.Clear(); _version = map.Version; }
        var key = (HalfTile(goal.X) + HalfTile(goal.Y) * (2 * map.Size + 1), body);
        _clock++;
        if (_cache.TryGetValue(key, out var hit)) { _cache[key] = (hit.dist, _clock); return hit.dist; }
        if (_cache.Count >= MaxCached) { var oldest = _cache.MinBy(kv => kv.Value.used); _spare.Push(oldest.Value.dist); _cache.Remove(oldest.Key); }
        long began = Profile == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        var d = Compute(key.Item1, body);
        if (Profile != null) { Profile.Paths += System.Diagnostics.Stopwatch.GetTimestamp() - began; Profile.Fields++; }
        _cache[key] = (d, _clock);
        return d;
    }

    /// <summary>
    /// Goals are kept to half a tile: odd inside a tile, even on the line between two. Buildings and nodes often sit on such a
    /// line, and rounding those down would send the two sides of the mirrored map to different places.
    /// </summary>
    int HalfTile(float v)
    {
        v = Math.Clamp(v, 0, map.Size);
        float line = MathF.Round(v);
        return MathF.Abs(v - line) < 0.01f ? (int)line * 2 : (int)v * 2 + 1;
    }

    /// <summary>
    /// After a building went up: a field stays right if every tile beside the building still has a neighbour that explains its distance.
    /// Then no way led through the building, and nothing further out can have changed either.
    /// </summary>
    void Keep(int x, int y, int size)
    {
        if (_version != map.Version - 1) return; // already out of date
        _version = map.Version;
        List<(int, BodyType)>? gone = null;
        foreach (var (key, (dist, _)) in _cache) if (!Holds(dist, key.body, x, y, size)) (gone ??= []).Add(key);
        foreach (var key in gone ?? []) { _spare.Push(_cache[key].dist); _cache.Remove(key); }
        foreach (var (dist, _) in _cache.Values)
            for (int j = y; j < y + size; j++) for (int i = x; i < x + size; i++) dist[map.Index(i, j)] = float.MaxValue;
    }

    bool Holds(float[] dist, BodyType body, int x, int y, int size)
    {
        int n = map.Size; var ways = map.Ways;
        for (int j = y; j < y + size; j++) for (int i = x; i < x + size; i++) if (dist[map.Index(i, j)] == 0) return false; // the goal itself
        for (int j = Math.Max(0, y - 1); j <= Math.Min(n - 1, y + size); j++)
            for (int i = Math.Max(0, x - 1); i <= Math.Min(n - 1, x + size); i++)
            {
                if (i >= x && i < x + size && j >= y && j < y + size) continue;
                int at = map.Index(i, j); float d = dist[at];
                if (d == 0 || d == float.MaxValue) continue;
                bool found = false;
                for (int k = 0; k < 8 && !found; k++)
                {
                    int fx = i - Steps[k].dx, fy = j - Steps[k].dy;
                    if (!map.Inside(fx, fy) || (fx >= x && fx < x + size && fy >= y && fy < y + size)) continue;
                    int from = map.Index(fx, fy);
                    found = (ways[from] & (1 << k)) != 0 && dist[from] != float.MaxValue && dist[from] + Cost(k, at, body) == d;
                }
                if (!found) return false;
            }
        return true;
    }

    float Cost(int step, int to, BodyType body) => Steps[step].c / (map.Terrain[to] == Terrain.Rough ? body == BodyType.Driving ? 0.5f : body == BodyType.Walking ? 0.9f : 1 : 1);

    readonly int[][] _buckets = [new int[256], new int[256], new int[256], new int[256], new int[256]];
    readonly int[] _filled = new int[5];

    void Put(int bucket, int tile)
    {
        ref int[] b = ref _buckets[bucket % 5];
        ref int n = ref _filled[bucket % 5];
        if (n == b.Length) Array.Resize(ref b, n * 2);
        b[n++] = tile;
    }

    /// <summary>
    /// Shortest ways by whole steps of distance: every step costs at least 1, so all tiles between two whole numbers are final at once and
    /// no sorting is needed. The distances are exactly those of an ordinary search.
    /// </summary>
    float[] Compute(int goal, BodyType body)
    {
        int n = map.Size;
        if (!_spare.TryPop(out var dist)) dist = new float[n * n];
        Array.Fill(dist, float.MaxValue);
        int gx = goal % (2 * n + 1), gy = goal / (2 * n + 1), open = 0;
        // A blocked goal (a building, say) is replaced by the nearest ring that has passable tiles.
        for (int r = 0; r <= 2 * n && open == 0; r++)
            for (int y = Math.Max(0, (gy - r - 1) / 2); y < n && 2 * y + 1 - gy <= r; y++)
                for (int x = Math.Max(0, (gx - r - 1) / 2); x < n && 2 * x + 1 - gx <= r; x++)
                    if (Math.Max(Math.Abs(2 * x + 1 - gx), Math.Abs(2 * y + 1 - gy)) == r && map.Passable(x, y, body)) { int i = map.Index(x, y); dist[i] = 0; Put(0, i); open++; }
        var ways = map.Ways; var terrain = map.Terrain;
        Span<int> off = stackalloc int[8]; Span<float> plain = stackalloc float[8], rough = stackalloc float[8];
        float slow = body switch { BodyType.Driving => 0.5f, BodyType.Walking => 0.9f, _ => 1 };
        for (int k = 0; k < 8; k++) { off[k] = Steps[k].dy * n + Steps[k].dx; plain[k] = Steps[k].c; rough[k] = Steps[k].c / slow; }
        for (int at = 0; open > 0; at++)
        {
            for (int i = 0; i < _filled[at % 5]; i++, open--)
            {
                int cur = _buckets[at % 5][i]; float here = dist[cur];
                if ((int)here != at) continue; // a shorter way was found meanwhile
                int can = ways[cur];
                for (int k = 0; can != 0; k++, can >>= 1)
                {
                    if ((can & 1) == 0) continue;
                    int to = cur + off[k];
                    float d = here + (terrain[to] == Terrain.Rough ? rough[k] : plain[k]);
                    if (d < dist[to]) { dist[to] = d; Put((int)d, to); open++; }
                }
            }
            _filled[at % 5] = 0;
        }
        return dist;
    }

    /// <summary>A point to walk toward now in order to reach the goal.</summary>
    public Vector2 Waypoint(Vector2 from, Vector2 goal, BodyType body)
    {
        if (map.LineClear(from, goal, body)) return goal;
        var f = Field(goal, body);
        int n = map.Size, cur = map.IndexOf(from);
        if (f[cur] == 0) return goal; // beside a blocked goal: press up against it
        Vector2 best = from;
        for (int step = 0; step < 6; step++)
        {
            int cx = cur % n, cy = cur / n, next = -1;
            float bd = f[cur], bl = 0;
            foreach (var (dx, dy, _) in Steps)
            {
                int x = cx + dx, y = cy + dy;
                if (!map.Inside(x, y) || f[map.Index(x, y)] >= f[cur]) continue;
                float fd = f[map.Index(x, y)], left = Vector2.DistanceSquared(new(x + .5f, y + .5f), goal);
                if (fd > bd + 0.001f || (next >= 0 && fd > bd - 0.001f && left >= bl)) continue; // equal ways: the one nearer the goal
                if (map.Passable(cx, cy, body) && !map.CanStep(cx, cy, x, y, body)) continue;
                bd = fd; bl = left; next = map.Index(x, y);
            }
            if (next < 0) break;
            var p = new Vector2(next % n + .5f, next / n + .5f);
            if (step > 0 && !map.LineClear(from, p, body)) break;
            best = p; cur = next;
        }
        return best;
    }

    public float Distance(Vector2 from, Vector2 goal, BodyType body) => body == BodyType.Flying ? Vector2.Distance(from, goal) : Field(goal, body)[map.IndexOf(from)];
}
