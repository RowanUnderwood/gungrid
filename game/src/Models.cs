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
        readonly List<Vector2> _uv = [];
        static readonly (Vector3 n, Vector3 a, Vector3 b)[] Faces =
        [
            (Vector3.Up, Vector3.Right, Vector3.Forward), (Vector3.Right, Vector3.Forward, Vector3.Up), (Vector3.Left, Vector3.Back, Vector3.Up),
            (Vector3.Back, Vector3.Right, Vector3.Up), (Vector3.Forward, Vector3.Left, Vector3.Up), (Vector3.Down, Vector3.Right, Vector3.Back),
        ];

        /// <summary>Centre and full size. texSlot: 0=untextured, 1=base, 2=factory, 3=depot, 4=shop.</summary>
        public Builder Box(float x, float y, float z, float w, float h, float d, Color c, int texSlot = 0)
        {
            var s = new Vector3(w, h, d) / 2; var m = new Vector3(x, y, z);
            float alpha = texSlot switch { 1 => 0.2f, 2 => 0.4f, 3 => 0.6f, 4 => 0.8f, _ => 1.0f };
            var col = new Color(c.R, c.G, c.B, alpha);
            const float tileScale = 1.6f; // world units per 64x64 panel repeat
            foreach (var (n, a, b) in Faces)
            {
                float su = MathF.Abs(a.X) * w + MathF.Abs(a.Y) * h + MathF.Abs(a.Z) * d;
                float sv = MathF.Abs(b.X) * w + MathF.Abs(b.Y) * h + MathF.Abs(b.Z) * d;
                foreach (var (i, j) in new[] { (-1f, -1f), (1f, 1f), (1f, -1f), (-1f, -1f), (-1f, 1f), (1f, 1f) })
                {
                    _v.Add(m + (n + a * i + b * j) * s);
                    _n.Add(n);
                    _c.Add(col);
                    _uv.Add(new((i * 0.5f + 0.5f) * su / tileScale, (j * 0.5f + 0.5f) * sv / tileScale));
                }
            }
            return this;
        }

        /// <summary>Regular 8-sided vertical prism (flat-aligned at 22.5 deg), CW front-face winding to match Box.</summary>
        public Builder Octagon(float x, float y, float z, float r, float h, Color c, int texSlot = 0)
        {
            float alpha = texSlot switch { 1 => 0.2f, 2 => 0.4f, 3 => 0.6f, 4 => 0.8f, _ => 1.0f };
            var col = new Color(c.R, c.G, c.B, alpha);
            const float tileScale = 1.6f;
            float y0 = y - h / 2, y1 = y + h / 2;
            var ring = new (float px, float pz)[8];
            for (int k = 0; k < 8; k++)
            {
                float a = (k + 0.5f) * MathF.Tau / 8f;
                ring[k] = (x + MathF.Cos(a) * r, z + MathF.Sin(a) * r);
            }
            float edgeLen = 2f * r * MathF.Sin(MathF.PI / 8f);
            for (int k = 0; k < 8; k++)
            {
                var (x0, z0) = ring[k];
                var (x1, z1) = ring[(k + 1) % 8];
                // Top cap (CW from +Y)
                void Add(Vector3 p, Vector3 n, Vector2 uv) { _v.Add(p); _n.Add(n); _c.Add(col); _uv.Add(uv); }
                Add(new(x, y1, z), Vector3.Up, new(0.5f, 0.5f));
                Add(new(x0, y1, z0), Vector3.Up, new(0.5f + (x0 - x) / tileScale, 0.5f + (z0 - z) / tileScale));
                Add(new(x1, y1, z1), Vector3.Up, new(0.5f + (x1 - x) / tileScale, 0.5f + (z1 - z) / tileScale));
                // Outward side quad (CW from outside)
                float mid = (k + 1f) * MathF.Tau / 8f;
                var n = new Vector3(MathF.Cos(mid), 0, MathF.Sin(mid));
                float u0 = k * edgeLen / tileScale, u1 = (k + 1) * edgeLen / tileScale, vh = h / tileScale;
                Vector3 t0 = new(x0, y1, z0), t1 = new(x1, y1, z1), b1 = new(x1, y0, z1), b0 = new(x0, y0, z0);
                Add(t0, n, new(u0, vh)); Add(b0, n, new(u0, 0)); Add(b1, n, new(u1, 0));
                Add(t0, n, new(u0, vh)); Add(b1, n, new(u1, 0)); Add(t1, n, new(u1, vh));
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
            arrays[(int)Mesh.ArrayType.TexUV] = _uv.ToArray();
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
                // Asymmetric fortified HQ compound: foundation pad, command hall + bridge visor + comms mast,
                // octagonal reactor core, recessed worker loading bay, and east sensor/generator annex.
                b.Box(0, 0.14f, 0, 3.9f, 0.28f, 3.9f, Pal.Grey, 1)
                 // Main command wing (back-left) + bridge deck + glowing visor + roof vents + comms spire
                 .Box(-0.62f, 0.66f, -0.45f, 1.95f, 0.78f, 2.05f, t, 1)
                 .Box(-0.80f, 1.24f, -0.78f, 1.22f, 0.42f, 1.05f, Pal.Grey, 1)
                 .Box(-0.76f, 1.30f, -0.22f, 0.86f, 0.14f, 0.10f, Pal.Yellow)
                 .Box(-0.35f, 1.11f, 0.15f, 0.36f, 0.14f, 0.50f, Pal.Dark)
                 .Box(-0.95f, 1.11f, 0.15f, 0.36f, 0.14f, 0.50f, Pal.Dark)
                 .Box(-1.22f, 1.72f, -1.12f, 0.24f, 0.64f, 0.24f, Pal.Dark)
                 .Box(-1.22f, 2.12f, -1.12f, 0.12f, 0.30f, 0.12f, Pal.Grey)
                 .Box(-1.22f, 2.26f, -1.12f, 0.56f, 0.12f, 0.10f, Pal.Yellow)
                 // Octagonal armored reactor / power core (front-right) + connecting conduit
                 .Box(0.18f, 0.48f, 0.20f, 0.76f, 0.46f, 0.58f, Pal.Dark, 1)
                 .Octagon(0.86f, 0.62f, 0.62f, 0.86f, 0.72f, t, 1)
                 .Octagon(0.86f, 1.06f, 0.62f, 0.62f, 0.18f, Pal.Grey, 1)
                 .Octagon(0.86f, 1.20f, 0.62f, 0.40f, 0.12f, Pal.Dark)
                 .Octagon(0.86f, 1.30f, 0.62f, 0.22f, 0.10f, Pal.White)
                 // Worker drop-off / hangar bay (front-left) + guide pylons + landing strip light
                 .Box(-0.78f, 0.44f, 1.12f, 1.38f, 0.36f, 0.88f, Pal.Dark, 1)
                 .Box(-1.52f, 0.48f, 1.12f, 0.28f, 0.46f, 0.96f, Pal.Grey, 1)
                 .Box(-0.04f, 0.48f, 1.12f, 0.28f, 0.46f, 0.96f, Pal.Grey, 1)
                 .Box(-0.78f, 0.66f, 1.36f, 0.82f, 0.08f, 0.14f, Pal.Yellow)
                 // Sensor / generator annex (back-right) + cross-bridge + exhaust stacks
                 .Box(0.45f, 0.48f, -0.96f, 0.50f, 0.46f, 0.54f, Pal.Dark, 1)
                 .Box(1.06f, 0.58f, -0.96f, 1.12f, 0.62f, 1.12f, Pal.Grey, 1)
                 .Box(1.06f, 0.96f, -0.96f, 0.78f, 0.18f, 0.78f, t, 1)
                 .Box(0.86f, 1.22f, -1.24f, 0.16f, 0.40f, 0.16f, Pal.Dark)
                 .Box(1.24f, 1.22f, -1.24f, 0.16f, 0.40f, 0.16f, Pal.Dark)
                 .Box(0.86f, 1.44f, -1.24f, 0.20f, 0.06f, 0.20f, Pal.Grey)
                 .Box(1.24f, 1.44f, -1.24f, 0.20f, 0.06f, 0.20f, Pal.Grey);
                break;
            case "depot":
                b.Box(0, 0.12f, 0, 1.9f, 0.24f, 1.9f, Pal.Grey, 3);
                foreach (var (x, z) in new[] { (-0.45f, -0.45f), (0.45f, -0.45f), (-0.45f, 0.45f), (0.45f, 0.45f) }) b.Box(x, 0.45f, z, 0.7f, 0.5f, 0.7f, t, 3).Box(x, 0.74f, z, 0.4f, 0.1f, 0.4f, Pal.White);
                break;
            case "factory1": case "factory2": case "factory3":
                int tier = name[^1] - '0';
                b.Box(0, 0.15f, 0, 2.9f, 0.3f, 2.9f, Pal.Grey, 2).Box(-0.3f, 0.7f, -0.2f, 2.0f, 0.9f, 2.2f, t, 2).Box(1.05f, 0.45f, 0.2f, 0.6f, 0.4f, 1.8f, Pal.Dark, 2);
                for (int i = 0; i < tier; i++) b.Box(-0.95f + i * 0.65f, 1.4f, -0.8f, 0.3f, 0.7f, 0.3f, Pal.Grey).Box(-0.95f + i * 0.65f, 1.2f, 0.4f, 0.45f, 0.14f, 0.9f, Pal.Yellow);
                break;
            case "shop":
                b.Box(0, 0.12f, 0, 1.9f, 0.24f, 1.9f, Pal.Grey, 4).Box(0, 0.6f, 0.1f, 1.4f, 0.8f, 1.2f, t, 4).Box(0, 1.15f, 0.1f, 1.7f, 0.16f, 1.6f, Pal.Yellow).Box(0, 1.6f, 0.1f, 0.3f, 0.7f, 0.3f, Pal.LGreen);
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
