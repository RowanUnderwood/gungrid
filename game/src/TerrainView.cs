using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

namespace GunGrid.Game;

/// <summary>Terrain mesh, surface heights and the fog texture.</summary>
public sealed partial class TerrainView : MeshInstance3D
{
    public const float Step = 0.9f; // world height of one level
    Map _map = null!;
    float[] _corner = []; // four corner heights per tile: NW, NE, SE, SW
    readonly List<Vector3> _v = [];
    readonly List<Color> _c = [];
    byte[] _fog = [];
    ImageTexture _fogTex = null!;
    public ShaderMaterial Material { get; private set; } = null!;

    public void Build(Map map, string biome = "ceres")
    {
        _map = map;
        int n = map.Size;
        _corner = new float[n * n * 4];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++)
                for (int k = 0, i = map.Index(x, y); k < 4; k++) _corner[i * 4 + k] = map.Terrain[i] == Terrain.Water ? -0.18f : map.Corner[i * 4 + k] * Step;
        _v.Clear(); _c.Clear();
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) Tile(x, y);
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Godot.Mesh.ArrayType.Max);
        arrays[(int)Godot.Mesh.ArrayType.Vertex] = _v.ToArray();
        arrays[(int)Godot.Mesh.ArrayType.Color] = _c.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays);
        Mesh = mesh;
        _fog = new byte[n * n];
        _fogTex = ImageTexture.CreateFromImage(Image.CreateFromData(n, n, false, Image.Format.R8, _fog));
        Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/terrain.gdshader") };
        Material.SetShaderParameter("fog", _fogTex);
        Material.SetShaderParameter("map_size", (float)n);
        Material.SetShaderParameter("tex_low", Textures.Get($"{biome}_low.png"));
        Material.SetShaderParameter("tex_high", Textures.Get($"{biome}_high.png"));
        Material.SetShaderParameter("tex_rough", Textures.Get($"{biome}_rough.png"));
        Material.SetShaderParameter("tex_cliff", Textures.Get($"{biome}_cliff.png"));
        MaterialOverride = Material;
    }

    public void UpdateFog(Team t, bool reveal)
    {
        bool changed = false;
        for (int i = 0; i < _fog.Length; i++)
        {
            byte f = reveal || t.Visible[i] ? (byte)255 : t.Explored[i] ? (byte)115 : (byte)0;
            if (_fog[i] != f) { _fog[i] = f; changed = true; }
        }
        if (!changed) return;
        using var img = Image.CreateFromData(_map.Size, _map.Size, false, Image.Format.R8, _fog);
        _fogTex.Update(img);
    }

    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, int type, float light)
    {
        foreach (var p in new[] { a, b, c, a, c, d }) { _v.Add(p); _c.Add(new Color(type / 8f, light, 0)); }
    }

    void Tile(int x, int y)
    {
        int i = _map.Index(x, y);
        var t = _map.Terrain[i];
        float a = _corner[i * 4], b = _corner[i * 4 + 1], c = _corner[i * 4 + 2], d = _corner[i * 4 + 3];
        int type = t switch { Terrain.Rough => 1, Terrain.Water => 2, Terrain.Ramp => 3, Terrain.Rock => 4, _ => _map.Height[i] > 0 ? 5 : 0 };
        float up = t == Terrain.Rock ? 0.5f + ((x * 7 + y * 13) % 5) * 0.12f : 0;
        Quad(new(x, a + up, y), new(x + 1, b + up, y), new(x + 1, c + up, y + 1), new(x, d + up, y + 1), type, 1);
        // Walls the camera can see: the ones facing south (+Z) and east (+X).
        Wall(new(x, d + up, y + 1), new(x + 1, c + up, y + 1), x, y + 1, 0, 1, t == Terrain.Rock ? 4 : 6, 0.62f);
        Wall(new(x + 1, c + up, y + 1), new(x + 1, b + up, y), x + 1, y, 3, 2, t == Terrain.Rock ? 4 : 6, 0.3f);
    }

    void Wall(Vector3 p, Vector3 q, int nx, int ny, int k0, int k1, int type, float light)
    {
        float h0 = -0.6f, h1 = -0.6f;
        if (_map.Inside(nx, ny))
        {
            int j = _map.Index(nx, ny) * 4;
            // Shared edge on the neighbour: for a south neighbour NW and NE; for an east neighbour SW and NW.
            (h0, h1) = k0 == 0 ? (_corner[j], _corner[j + 1]) : (_corner[j + 3], _corner[j]);
        }
        if (p.Y <= h0 + 0.01f && q.Y <= h1 + 0.01f) return;
        Quad(p, q, new(q.X, Math.Min(h1, q.Y), q.Z), new(p.X, Math.Min(h0, p.Y), p.Z), type, light);
    }

    /// <summary>How much the ground under a point rises per tile, along X and Y.</summary>
    public Vector2 SlopeAt(NVec p)
    {
        int i = _map.IndexOf(p) * 4;
        return new((_corner[i + 1] + _corner[i + 2] - _corner[i] - _corner[i + 3]) / 2, (_corner[i + 2] + _corner[i + 3] - _corner[i] - _corner[i + 1]) / 2);
    }

    public float HeightAt(NVec p)
    {
        int x = Math.Clamp((int)p.X, 0, _map.Size - 1), y = Math.Clamp((int)p.Y, 0, _map.Size - 1), i = _map.Index(x, y) * 4;
        float u = Math.Clamp(p.X - x, 0, 1), v = Math.Clamp(p.Y - y, 0, 1);
        return Mathf.Lerp(Mathf.Lerp(_corner[i], _corner[i + 1], u), Mathf.Lerp(_corner[i + 3], _corner[i + 2], u), v);
    }
}
