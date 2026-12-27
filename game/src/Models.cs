using Godot;
using GunGrid.Sim;

namespace GunGrid.Game;

/// <summary>Builds every model from coloured boxes, so each module of a design is visible on the unit.</summary>
public sealed class Models
{
    sealed class Builder
    {
        readonly List<Vector3> _v = [], _n = [];
        readonly List<Color> _c = [];
        static readonly (Vector3 n, Vector3 a, Vector3 b)[] Faces =
        [
            (Vector3.Up, Vector3.Right, Vector3.Forward), (Vector3.Right, Vector3.Forward, Vector3.Up), (Vector3.Left, Vector3.Back, Vector3.Up),
            (Vector3.Back, Vector3.Right, Vector3.Up), (Vector3.Forward, Vector3.Left, Vector3.Up), (Vector3.Down, Vector3.Right, Vector3.Back),
        ];

        /// <summary>Centre and full size.</summary>
        public Builder Box(float x, float y, float z, float w, float h, float d, Color c)
        {
            var s = new Vector3(w, h, d) / 2; var m = new Vector3(x, y, z);
            foreach (var (n, a, b) in Faces)
            {
                Vector3 P(float i, float j) => m + (n + a * i + b * j) * s;
                foreach (var p in new[] { P(-1, -1), P(1, 1), P(1, -1), P(-1, -1), P(-1, 1), P(1, 1) }) { _v.Add(p); _n.Add(n); _c.Add(c); }
            }
            return this;
        }

        public ArrayMesh Done()
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _v.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = _n.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = _c.ToArray();
            var m = new ArrayMesh();
            m.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return m;
        }
    }

    readonly Dictionary<(Design, int), ArrayMesh> _designs = [];
    readonly Dictionary<string, ArrayMesh> _fixed = [];

    public ArrayMesh For(Entity e, bool spent = false) => e.Kind switch
    {
        Kind.Unit or Kind.Hero or Kind.Turret when e.Design != null => ForDesign(e.Design, e.Team),
        Kind.Resource => Fixed((e.IsSilicon ? "silicon" : "carbon") + (spent ? "0" : ""), 2),
        Kind.Item => Fixed("item" + (int)e.Item!.Def.Kind, 2),
        Kind.Factory => Fixed("factory" + e.Tier, e.Team),
        Kind.Chest => Fixed("chest" + e.Tier, 2),
        _ => Fixed(e.Kind.ToString().ToLowerInvariant(), e.Team),
    };

    ArrayMesh ForDesign(Design d, int team)
    {
        if (_designs.TryGetValue((d, team), out var m)) return m;
        const float s = Design.CellSize;
        var b = new Builder();
        Color main = Pal.Team(team);
        var body = d.Placements.First(p => p.Def.Kind == ModuleKind.Body);
        var bc = body.Cells().ToList();
        float ox = (float)bc.Average(c => c.X), oy = (float)bc.Average(c => c.Y);
        var all = d.Placements.SelectMany(p => p.Cells()).ToList();
        float x0 = (all.Min(c => c.X) - ox - .5f) * s, x1 = (all.Max(c => c.X) - ox + .5f) * s, z0 = (all.Min(c => c.Y) - oy - .5f) * s, z1 = (all.Max(c => c.Y) - oy + .5f) * s;
        float mx = (x0 + x1) / 2, mz = (z0 + z1) / 2, w = x1 - x0, l = z1 - z0;
        bool hero = body.Def.Id == "body_hero";
        float deck = d.Body switch { BodyType.Walking => hero ? 0.62f : 0.42f, BodyType.Driving => 0.26f, BodyType.Flying => 0.1f, _ => 0.5f };
        switch (d.Body)
        {
            case BodyType.Walking:
                float lw = Math.Max(0.16f, w / 2 + 0.06f), ll = Math.Max(0.14f, l * 0.32f);
                foreach (int sx in new[] { -1, 1 })
                {
                    if (hero) { b.Box(sx * 0.13f, 0.3f, 0, 0.12f, 0.6f, 0.16f, Pal.White).Box(sx * 0.13f, 0.05f, -0.06f, 0.15f, 0.1f, 0.28f, main); continue; }
                    foreach (int sz in new[] { -1, 1 }) b.Box(mx + sx * lw, 0.2f, mz + sz * ll, 0.08f, 0.4f, 0.1f, main).Box(mx + sx * lw * 0.7f, 0.38f, mz + sz * ll, lw * 0.6f, 0.07f, 0.08f, Pal.Grey);
                }
                break;
            case BodyType.Driving:
                foreach (int sx in new[] { -1, 1 }) b.Box(mx + sx * (w / 2 + 0.05f), 0.13f, mz, 0.14f, 0.24f, l + 0.14f, main).Box(mx + sx * (w / 2 + 0.05f), 0.13f, mz, 0.17f, 0.1f, l * 0.7f, Pal.Dark);
                break;
            case BodyType.Flying:
                b.Box(mx, deck + 0.02f, mz + 0.05f, w + 0.75f, 0.05f, 0.2f, main).Box(mx, deck + 0.02f, z1 + 0.12f, 0.36f, 0.05f, 0.12f, main);
                b.Box(mx - w / 2 - 0.28f, deck + 0.07f, mz + 0.05f, 0.12f, 0.14f, 0.26f, Pal.White).Box(mx + w / 2 + 0.28f, deck + 0.07f, mz + 0.05f, 0.12f, 0.14f, 0.26f, Pal.White);
                break;
            default:
                b.Box(0, 0.14f, 0, 1.5f, 0.28f, 1.5f, main).Box(0, 0.36f, 0, 0.9f, 0.2f, 0.9f, Pal.Grey);
                break;
        }
        foreach (var p in d.Placements)
            foreach (var c in p.Cells())
            {
                float x = (c.X - ox) * s, z = (c.Y - oy) * s;
                switch (p.Def.Kind)
                {
                    case ModuleKind.Body:
                        b.Box(x, deck + 0.13f, z, s, 0.26f, s, main);
                        if (hero) b.Box(0, deck + 0.36f, 0.02f, 0.18f, 0.2f, 0.18f, Pal.White).Box(0, deck + 0.37f, -0.08f, 0.14f, 0.06f, 0.05f, Pal.Yellow);
                        break;
                    case ModuleKind.Connector: b.Box(x, deck + 0.06f, z, s, 0.1f, s, Pal.TeamDark(team)); break;
                    case ModuleKind.Passive:
                        b.Box(x, deck + 0.08f, z, s * 0.9f, 0.14f, s * 0.9f, Pal.Dark).Box(x, deck + 0.19f, z, s * 0.55f, 0.1f, s * 0.55f, Pal.Module(p.Def));
                        break;
                    case ModuleKind.Weapon:
                        var (fx, fz) = p.Facing switch { 0 => (0, -1), 1 => (1, 0), 2 => (0, 1), _ => (-1, 0) };
                        float len = p.Def.DamageType switch { DamageType.Artillery => 0.34f, DamageType.Piercing => 0.42f, DamageType.Flame => 0.16f, _ => 0.26f }, thick = p.Def.DamageType switch { DamageType.Artillery => 0.15f, DamageType.Piercing => 0.06f, DamageType.Flame => 0.16f, _ => 0.1f };
                        float bx = x + fx * (0.06f + len / 2), bz = z + fz * (0.06f + len / 2);
                        b.Box(x, deck + 0.13f, z, s * 0.88f, 0.22f, s * 0.88f, Pal.White);
                        b.Box(bx, deck + 0.16f, bz, fx != 0 ? len : thick, thick, fz != 0 ? len : thick, Pal.Shot(p.Def.DamageType));
                        break;
                }
            }
        return _designs[(d, team)] = b.Done();
    }

    public ArrayMesh Named(string name, int team) => Fixed(name, team);
    public ArrayMesh Preview(Design d, int team) => ForDesign(d, team);

    ArrayMesh Fixed(string name, int team)
    {
        string key = name + team;
        if (_fixed.TryGetValue(key, out var m)) return m;
        var t = Pal.Team(team);
        var b = new Builder();
        switch (name)
        {
            case "worker":
                b.Box(0, 0.16f, 0, 0.26f, 0.2f, 0.34f, t).Box(0, 0.32f, -0.05f, 0.16f, 0.12f, 0.16f, Pal.White).Box(-0.14f, 0.14f, -0.2f, 0.05f, 0.06f, 0.2f, Pal.Yellow).Box(0.14f, 0.14f, -0.2f, 0.05f, 0.06f, 0.2f, Pal.Yellow);
                break;
            case "base":
                b.Box(0, 0.2f, 0, 3.9f, 0.4f, 3.9f, Pal.Grey).Box(0, 0.7f, 0, 2.8f, 0.7f, 2.8f, t).Box(0, 1.3f, 0, 1.6f, 0.6f, 1.6f, Pal.Grey).Box(0, 1.85f, 0, 0.5f, 0.7f, 0.5f, t).Box(0, 2.3f, 0, 0.16f, 0.4f, 0.16f, Pal.Yellow);
                foreach (var (x, z) in new[] { (-1.6f, -1.6f), (1.6f, -1.6f), (-1.6f, 1.6f), (1.6f, 1.6f) }) b.Box(x, 0.6f, z, 0.5f, 0.6f, 0.5f, t);
                break;
            case "depot":
                b.Box(0, 0.12f, 0, 1.9f, 0.24f, 1.9f, Pal.Grey);
                foreach (var (x, z) in new[] { (-0.45f, -0.45f), (0.45f, -0.45f), (-0.45f, 0.45f), (0.45f, 0.45f) }) b.Box(x, 0.45f, z, 0.7f, 0.5f, 0.7f, t).Box(x, 0.74f, z, 0.4f, 0.1f, 0.4f, Pal.White);
                break;
            case "factory1": case "factory2": case "factory3":
                int tier = name[^1] - '0';
                b.Box(0, 0.15f, 0, 2.9f, 0.3f, 2.9f, Pal.Grey).Box(-0.3f, 0.7f, -0.2f, 2.0f, 0.9f, 2.2f, t).Box(1.05f, 0.45f, 0.2f, 0.6f, 0.4f, 1.8f, Pal.Dark);
                for (int i = 0; i < tier; i++) b.Box(-0.95f + i * 0.65f, 1.4f, -0.8f, 0.3f, 0.7f, 0.3f, Pal.Grey).Box(-0.95f + i * 0.65f, 1.2f, 0.4f, 0.45f, 0.14f, 0.9f, Pal.Yellow);
                break;
            case "shop":
                b.Box(0, 0.12f, 0, 1.9f, 0.24f, 1.9f, Pal.Grey).Box(0, 0.6f, 0.1f, 1.4f, 0.8f, 1.2f, t).Box(0, 1.15f, 0.1f, 1.7f, 0.16f, 1.6f, Pal.Yellow).Box(0, 1.6f, 0.1f, 0.3f, 0.7f, 0.3f, Pal.LGreen);
                break;
            case "carbon":
                b.Box(0, 0.25f, 0, 0.8f, 0.5f, 0.7f, Pal.Dark).Box(0.3f, 0.2f, 0.3f, 0.5f, 0.4f, 0.4f, Pal.Grey).Box(-0.3f, 0.4f, -0.1f, 0.35f, 0.6f, 0.35f, Pal.Grey).Box(0.05f, 0.55f, 0, 0.2f, 0.2f, 0.2f, Pal.White);
                break;
            case "silicon":
                b.Box(0, 0.45f, 0, 0.25f, 0.9f, 0.25f, Pal.LBlue).Box(0.3f, 0.3f, 0.15f, 0.2f, 0.6f, 0.2f, Pal.LBlue).Box(-0.3f, 0.25f, 0.2f, 0.2f, 0.5f, 0.2f, Pal.LBlue).Box(0, 0.93f, 0, 0.12f, 0.12f, 0.12f, Pal.White).Box(-0.1f, 0.2f, -0.3f, 0.2f, 0.4f, 0.2f, Pal.LBlue);
                break;
            case "carbon0": // mined out: a dark hollow with rubble around it
                b.Box(0, 0.03f, 0, 0.9f, 0.06f, 0.8f, Pal.Dark).Box(0, 0.05f, 0, 0.5f, 0.06f, 0.45f, Pal.Black).Box(0.4f, 0.08f, 0.25f, 0.2f, 0.14f, 0.18f, Pal.Dark).Box(-0.38f, 0.07f, -0.2f, 0.16f, 0.12f, 0.2f, Pal.Dark);
                break;
            case "silicon0": // mined out: broken stumps
                b.Box(0, 0.03f, 0, 0.9f, 0.06f, 0.8f, Pal.Dark).Box(0, 0.09f, 0, 0.22f, 0.14f, 0.22f, Pal.Blue).Box(0.3f, 0.07f, 0.15f, 0.18f, 0.1f, 0.18f, Pal.Blue).Box(-0.28f, 0.06f, 0.2f, 0.3f, 0.08f, 0.12f, Pal.Blue).Box(-0.1f, 0.06f, -0.28f, 0.14f, 0.08f, 0.16f, Pal.Blue);
                break;
            case "chest1": case "chest2": case "chest3":
                var trim = name[^1] switch { '1' => Pal.Grey, '2' => Pal.LGreen, _ => Pal.Yellow };
                b.Box(0, 0.2f, 0, 0.8f, 0.4f, 0.55f, Pal.Brown).Box(0, 0.45f, 0, 0.85f, 0.14f, 0.6f, trim).Box(0, 0.35f, 0.3f, 0.16f, 0.2f, 0.06f, Pal.White);
                break;
            case "item0": case "item1": case "item2": case "item3":
                var c = name[^1] switch { '0' => Pal.LCyan, '1' => Pal.Grey, '2' => Pal.LRed, _ => Pal.Yellow };
                b.Box(0, 0.3f, 0, 0.3f, 0.3f, 0.3f, c).Box(0, 0.3f, 0, 0.12f, 0.4f, 0.12f, Pal.White);
                break;
        }
        return _fixed[key] = b.Done();
    }
}
