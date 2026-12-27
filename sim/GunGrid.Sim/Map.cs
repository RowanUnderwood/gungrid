using System.Numerics;

namespace GunGrid.Sim;

public enum Terrain : byte { Ground, Rough, Water, Ramp, Rock }

public sealed record MapSpot(string Kind, Vector2 Pos, int Tier);

/// <summary>Tile map. One tile is one world unit. Maps are symmetric under a 180 degree turn.</summary>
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
            var p = Vector2.Lerp(a, b, i / (float)steps);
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
    }

    public void Release(int id)
    {
        for (int i = 0; i < Occupied.Length; i++) if (Occupied[i] == id) Occupied[i] = 0;
        Version++;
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

    void Rect(int x0, int y0, int x1, int y1, Terrain t, byte h = 0)
    {
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++) { Terrain[Index(x, y)] = t; Height[Index(x, y)] = h; }
    }

    void Spot(string kind, int x, int y, int tier) => Spots.Add(new(kind, new(x, y), tier));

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
public sealed class Paths(Map map)
{
    const int MaxCached = 96;
    readonly Dictionary<(int goal, BodyType body), (float[] dist, long used)> _cache = [];
    int _version = -1;
    long _clock;
    static readonly (int dx, int dy, float c)[] Steps = [(1, 0, 1), (0, 1, 1), (-1, 0, 1), (0, -1, 1), (1, 1, 1.414f), (-1, 1, 1.414f), (-1, -1, 1.414f), (1, -1, 1.414f)];

    public float[] Field(Vector2 goal, BodyType body)
    {
        if (_version != map.Version) { _cache.Clear(); _version = map.Version; }
        var key = (HalfTile(goal.X) + HalfTile(goal.Y) * (2 * map.Size + 1), body);
        _clock++;
        if (_cache.TryGetValue(key, out var hit)) { _cache[key] = (hit.dist, _clock); return hit.dist; }
        if (_cache.Count >= MaxCached) _cache.Remove(_cache.MinBy(kv => kv.Value.used).Key);
        var d = Compute(key.Item1, body);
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

    float[] Compute(int goal, BodyType body)
    {
        int n = map.Size;
        var dist = new float[n * n];
        Array.Fill(dist, float.MaxValue);
        var pq = new PriorityQueue<int, (float, int)>();
        int gx = goal % (2 * n + 1), gy = goal / (2 * n + 1);
        // A blocked goal (a building, say) is replaced by the nearest ring that has passable tiles.
        for (int r = 0; r <= 2 * n && pq.Count == 0; r++)
            for (int y = Math.Max(0, (gy - r - 1) / 2); y < n && 2 * y + 1 - gy <= r; y++)
                for (int x = Math.Max(0, (gx - r - 1) / 2); x < n && 2 * x + 1 - gx <= r; x++)
                    if (Math.Max(Math.Abs(2 * x + 1 - gx), Math.Abs(2 * y + 1 - gy)) == r && map.Passable(x, y, body)) { int i = map.Index(x, y); dist[i] = 0; pq.Enqueue(i, (0, i)); }
        while (pq.TryDequeue(out int cur, out var pri))
        {
            if (pri.Item1 > dist[cur]) continue;
            int cx = cur % n, cy = cur / n;
            foreach (var (dx, dy, c) in Steps)
            {
                int x = cx + dx, y = cy + dy;
                if (!map.Inside(x, y) || !map.CanStep(cx, cy, x, y, body)) continue;
                int i = map.Index(x, y);
                float cost = c / map.SpeedFactor(new(x + .5f, y + .5f), body);
                float nd = dist[cur] + cost;
                if (nd < dist[i]) { dist[i] = nd; pq.Enqueue(i, (nd, i)); }
            }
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
