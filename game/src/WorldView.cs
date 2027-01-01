using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

namespace GunGrid.Game;

/// <summary>Draws the simulation: units, projectiles, particles, markers and the camera. Never changes it.</summary>
public sealed partial class WorldView : Node3D
{
    sealed class View { public MeshInstance3D Node = null!; public Mesh? Mesh; public int Flash = -100; public bool FlashOn, GhostOn, Spent, Air; }
    static readonly StringName FlashParam = "flash", GhostParam = "ghost"; // cached: creating these per call feeds the garbage collector
    struct Particle { public Vector3 Pos, Vel; public float Life, Size, Gravity; public Color Colour; }

    public const float FlyHeight = 1.7f;
    World _w = null!;
    public TerrainView Ground { get; private set; } = null!;
    public Camera3D Camera { get; private set; } = null!;
    public readonly Models Models = new();
    readonly Dictionary<int, View> _views = [];
    readonly List<Particle> _particles = [];
    readonly Random _rand = new(1);
    readonly List<(Vector3 a, Vector3 b, float life, Color c)> _arcs = [];
    MultiMesh _cubes = null!, _shadows = null!, _rings = null!;
    ShaderMaterial _unitMat = null!;
    MeshInstance3D _ghost = null!;
    readonly List<MeshInstance3D> _plans = [];
    public readonly HashSet<int> Selected = [];
    public int ViewTeam;
    public bool Reveal;
    public int DrawnProjectiles { get; private set; }

    public NVec Focus;
    public float ViewHeight = 13; // world units from top to bottom of the screen
    public float Shake;
    static readonly Vector3 Right = new Vector3(1, 0, -1).Normalized(), UpGround = new Vector3(-1, 0, -1).Normalized();

    public void Load(World w)
    {
        _w = w;
        string biome = !w.Options.Arena && w.Options.Map == Map.Large ? "vesta" : "ceres";
        Ground = new TerrainView(); AddChild(Ground); Ground.Build(w.Map, biome);
        Camera = new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Near = 1, Far = 160, KeepAspect = Camera3D.KeepAspectEnum.Height };
        AddChild(Camera);
        _unitMat = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/unit.gdshader") };
        _unitMat.SetShaderParameter("tex_base", Textures.Get("struct_base.png"));
        _unitMat.SetShaderParameter("tex_factory", Textures.Get("struct_factory.png"));
        _unitMat.SetShaderParameter("tex_depot", Textures.Get("struct_depot.png"));
        _unitMat.SetShaderParameter("tex_shop", Textures.Get("struct_shop.png"));
        var flat = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/flat.gdshader") };
        _cubes = Multi(new BoxMesh { Size = Vector3.One, Material = flat }, 12000);
        _shadows = Multi(new PlaneMesh { Size = Vector2.One, Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shaders/shadow.gdshader") } }, 2400);
        _rings = Multi(Ring(flat), 2400);
        _ghost = NewGhost();
        Focus = new NVec(w.Map.Size / 2f);
    }

    MeshInstance3D NewGhost()
    {
        var g = new MeshInstance3D { MaterialOverride = _unitMat, Visible = false }; AddChild(g);
        g.SetInstanceShaderParameter(GhostParam, 1f);
        return g;
    }

    MultiMesh Multi(Mesh mesh, int n)
    {
        var mm = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, UseColors = true, Mesh = mesh, InstanceCount = n, VisibleInstanceCount = 0 };
        AddChild(new MultiMeshInstance3D { Multimesh = mm, CustomAabb = new Aabb(new(-50, -10, -50), new(200, 50, 200)) });
        return mm;
    }

    static ArrayMesh Ring(Material mat)
    {
        var st = new SurfaceTool(); st.Begin(Mesh.PrimitiveType.Triangles);
        const int n = 20;
        for (int i = 0; i < n; i++)
        {
            Vector3 P(int k, float r) => new(MathF.Cos(k * MathF.Tau / n) * r, 0, MathF.Sin(k * MathF.Tau / n) * r);
            foreach (var p in new[] { P(i, 1), P(i + 1, 1), P(i + 1, 0.88f), P(i, 1), P(i + 1, 0.88f), P(i, 0.88f) }) { st.SetColor(Colors.White); st.AddVertex(p); }
        }
        st.SetMaterial(mat);
        return st.Commit();
    }

    // ---------------------------------------------------------------- camera

    public float PixelsPerUnit => GetViewport().GetVisibleRect().Size.Y / ViewHeight;

    /// <summary>
    /// Camera step in game pixels. Set back to 1 now that ground art and explored fog have no fine 1px dither (see docs/ART.md).
    /// </summary>
    const int CameraStep = 1;

    void PlaceCamera()
    {
        // Snap the view to whole pixels, so tile edges stay crisp while scrolling.
        float ppu = PixelsPerUnit, half = 0.5f;
        const int step = CameraStep;
        var f = new Vector3(Focus.X, 0, Focus.Y);
        float sx = MathF.Round(f.Dot(Right) * ppu / step) * step, sy = MathF.Round(f.Dot(UpGround) * half * ppu / step) * step;
        if (Shake > 0) { float by = Math.Max(step, MathF.Ceiling(Shake)); sx += _rand.Next(-1, 2) * by; sy += _rand.Next(-1, 2) * by; }
        var g = Right * (sx / ppu) + UpGround * (sy / half / ppu);
        var back = new Vector3(1, 0, 1).Normalized() * MathF.Cos(MathF.PI / 6) + Vector3.Up * 0.5f;
        Camera.Size = ViewHeight;
        Camera.LookAtFromPosition(g + back * 70, g, Vector3.Up);
    }

    public void Pan(Vector2 pixels)
    {
        float ppu = PixelsPerUnit;
        var d = Right * (pixels.X / ppu) - UpGround * (pixels.Y / 0.5f / ppu);
        Focus = NVec.Clamp(Focus + new NVec(d.X, d.Z), new(2), new(_w.Map.Size - 2));
    }

    public NVec GroundAt(Vector2 screen)
    {
        var o = Camera.ProjectRayOrigin(screen); var d = Camera.ProjectRayNormal(screen);
        float h = TerrainView.Step;
        Vector3 p = default;
        for (int i = 0; i < 6; i++)
        {
            p = o + d * ((h - o.Y) / d.Y);
            h = Mathf.Lerp(h, Ground.HeightAt(new(p.X, p.Z)), i < 2 ? 1 : 0.6f);
        }
        return NVec.Clamp(new(p.X, p.Z), new(0.1f), new(_w.Map.Size - 0.1f));
    }

    public Vector3 PosOf(Entity e, float alpha)
    {
        var p = NVec.Lerp(e.PrevPos, e.Pos, alpha);
        return new(p.X, Ground.HeightAt(p) + (e.Body == BodyType.Flying && e.Mobile ? FlyHeight : 0), p.Y);
    }

    public Vector2 ScreenOf(Entity e, float lift = 0.3f) => Camera.UnprojectPosition(PosOf(e, 1) + Vector3.Up * lift);

    public bool Shown(Entity e)
    {
        if (Reveal || _w.CanSee(ViewTeam, e)) return true;
        // Fixed landmarks stay on screen once found.
        return e.Kind is Kind.Resource or Kind.Chest or Kind.Shop && _w.Teams[ViewTeam].Explored[_w.Map.IndexOf(e.Pos)];
    }

    // ---------------------------------------------------------------- frame

    int _cube, _shadow, _ring, _plan;
    readonly HashSet<int> _alive = [];

    /// <param name="pitch">Angle upwards, for long shapes whose length is along X.</param>
    void Cube(Vector3 p, Vector3 size, Color c, float yaw = 0, float pitch = 0)
    {
        if (_cube >= _cubes.InstanceCount) return;
        _cubes.SetInstanceTransform(_cube, new Transform3D((pitch == 0 ? new Basis(Vector3.Up, yaw) : new Basis(Vector3.Up, yaw) * new Basis(Vector3.Back, pitch)).ScaledLocal(size), p));
        _cubes.SetInstanceColor(_cube++, c);
    }

    /// <summary>A flat shape of this size lying along the ground, so it neither sinks into a ramp nor floats over it.</summary>
    Basis Lying(Vector3 p, float size) { var s = Ground.SlopeAt(new(p.X, p.Z)) * size; return new(new(size, s.X, 0), Vector3.Up, new(0, s.Y, size)); }

    void RingAt(Vector3 p, float r, Color c)
    {
        if (_ring >= _rings.InstanceCount) return;
        _rings.SetInstanceTransform(_ring, new Transform3D(Lying(p, r), p + Vector3.Up * 0.09f));
        _rings.SetInstanceColor(_ring++, c);
    }

    /// <summary>A dotted circle that follows the ground, for weapon ranges.</summary>
    public void Circle(NVec at, float r, Color c)
    {
        int n = Math.Max(16, (int)(r * 5));
        for (int i = 0; i < n; i++)
        {
            float a = i * MathF.Tau / n;
            var p = at + new NVec(MathF.Cos(a), MathF.Sin(a)) * r;
            if (p.X < 0 || p.Y < 0 || p.X >= _w.Map.Size || p.Y >= _w.Map.Size) continue;
            Cube(new(p.X, Ground.HeightAt(p) + 0.08f, p.Y), Vector3.One * 0.1f, c);
        }
    }

    /// <summary>A building that a worker has been told to put up later.</summary>
    public void Plan(Mesh mesh, NVec at)
    {
        if (_plan == _plans.Count) _plans.Add(NewGhost());
        var g = _plans[_plan++];
        g.Visible = true; g.Mesh = mesh;
        g.Position = new(at.X, Ground.HeightAt(at), at.Y);
    }

    /// <summary>Whether the player has seen that this node is mined out.</summary>
    public bool KnownSpent(Entity e) => _views.TryGetValue(e.Id, out var v) && v.Spent;

    /// <summary>Foundation, posts and a rail that climbs with the work, so a site is visible from its first moment.</summary>
    void Scaffold(Vector3 p, float size, float height, float done)
    {
        float h = size / 2 - 0.08f, rail = 0.2f + (height - 0.2f) * done;
        if (done < 1) Cube(p + Vector3.Up * 0.05f, new(size - 0.04f, 0.1f, size - 0.04f), Pal.Dark);
        foreach (int x in new[] { -1, 1 })
            foreach (int z in new[] { -1, 1 }) Cube(p + new Vector3(x * h, height / 2, z * h), new(0.09f, height, 0.09f), Pal.Yellow);
        foreach (int k in new[] { -1, 1 })
        {
            Cube(p + new Vector3(0, rail, k * h), new(size - 0.16f, 0.07f, 0.07f), Pal.White);
            Cube(p + new Vector3(k * h, rail, 0), new(0.07f, 0.07f, size - 0.16f), Pal.White);
        }
    }

    static float HeightOf(Entity e) => e.Kind == Kind.Factory ? 1.75f : 0.85f;

    public void Marker(NVec at, float r, Color c) => RingAt(new(at.X, Ground.HeightAt(at), at.Y), r, c);

    public void Ghost(Mesh? mesh, NVec at)
    {
        _ghost.Visible = mesh != null;
        if (mesh == null) return;
        _ghost.Mesh = mesh;
        _ghost.Position = new(at.X, Ground.HeightAt(at), at.Y);
    }

    public void Frame(float alpha, float dt)
    {
        Shake = Math.Max(0, Shake - dt * 6);
        PlaceCamera();
        _cube = _shadow = _ring = _plan = 0;
        foreach (var g in _plans) g.Visible = false;
        var alive = _alive; alive.Clear();
        foreach (var e in _w.Entities)
        {
            alive.Add(e.Id);
            if (!_views.TryGetValue(e.Id, out var v)) { _views[e.Id] = v = new View { Air = Airborne(e), Node = new MeshInstance3D { MaterialOverride = _unitMat } }; AddChild(v.Node); }
            bool shown = Shown(e);
            v.Node.Visible = shown;
            if (!shown) continue;
            if (e.Kind == Kind.Resource && e.Amount == 0 && !v.Spent && EventVisible(e.Pos)) v.Spent = true;
            var mesh = Models.For(e, v.Spent);
            if (v.Mesh != mesh) { v.Mesh = mesh; v.Node.Mesh = mesh; }
            var p = PosOf(e, alpha);
            float facing = e.PrevFacing + Mathf.Wrap(e.Facing - e.PrevFacing, -MathF.PI, MathF.PI) * alpha;
            var at = p;
            float t = _w.Tick * World.Dt;
            if (e.Kind is Kind.Unit or Kind.Hero && e.Body == BodyType.Walking && e.Vel.LengthSquared() > 0.2f) at.Y += MathF.Abs(MathF.Sin(t * 9 + e.Id)) * 0.07f;
            if (e.Kind == Kind.Unit && e.Body == BodyType.Flying) at.Y += MathF.Sin(t * 2 + e.Id) * 0.06f;
            if (e.Kind == Kind.Item) { at.Y += 0.12f + MathF.Sin(t * 4 + e.Id) * 0.08f; facing = t * 2; }
            if (!e.Done)
            {
                float left = e.BuildLeft / e.BuildTotal;
                at.Y -= HeightOf(e) * left;
                Scaffold(p, e.Footprint, HeightOf(e) + 0.15f, 1 - left);
            }
            else if (e.UpgradeLeft > 0) Scaffold(p, e.Footprint, HeightOf(e) + 0.5f, 1 - e.UpgradeLeft / e.UpgradeTotal);
            v.Node.Position = at;
            if (e.Mobile || e.Kind is Kind.Turret or Kind.Item) v.Node.Rotation = new(0, -facing - MathF.PI / 2, 0);
            // Brief, spaced-out flashes: under constant fire a unit must stay recognisable.
            if (_w.Tick - e.LastHitTick < 2 && _w.Tick - v.Flash > 14) v.Flash = _w.Tick;
            bool flash = _w.Tick - v.Flash < 2, ghost = e.Cloaked(_w.Tick);
            if (flash != v.FlashOn) { v.FlashOn = flash; v.Node.SetInstanceShaderParameter(FlashParam, flash ? 1f : 0f); }
            if (ghost != v.GhostOn) { v.GhostOn = ghost; v.Node.SetInstanceShaderParameter(GhostParam, ghost ? 1f : 0f); }

            var ground = new Vector3(p.X, p.Y - (e.Body == BodyType.Flying && e.Mobile ? FlyHeight : 0), p.Z);
            if (e.Mobile && _shadow < _shadows.InstanceCount)
                _shadows.SetInstanceTransform(_shadow++, new Transform3D(Lying(ground, e.Radius * 2.2f), ground + Vector3.Up * 0.05f));
            if (e.LockProgress > 0)
                foreach (int x in new[] { -1, 1 })
                    foreach (int z in new[] { -1, 1 }) Cube(ground + new Vector3(x, 0, z) * (e.Radius * (0.6f + 0.5f * e.LockProgress)) + Vector3.Up * 0.12f, new(0.14f, 0.24f, 0.14f), e.Locked ? Pal.Yellow : Pal.Grey);
            if (Selected.Contains(e.Id))
            {
                RingAt(ground, e.Footprint > 0 ? e.Footprint * 0.72f : e.Radius + 0.16f, e.Team == ViewTeam ? Pal.LGreen : e.Team >= World.Neutral ? Pal.Yellow : _w.Allied(e.Team, ViewTeam) ? Pal.LCyan : Pal.LRed);
                if (e.MaxShield > 0 && e.Shield > 0) RingAt(ground, e.Radius + 0.28f, Pal.LBlue);
            }
            if (e.Kind == Kind.Worker && e.Cargo > 0) Cube(at + Vector3.Up * 0.48f, Vector3.One * 0.16f, e.CargoSilicon ? Pal.LBlue : Pal.White);
            // Team mates carry a white mark, so that their colour need not be learned.
            if (e.Team < World.Neutral && e.Team != ViewTeam && _w.Allied(e.Team, ViewTeam))
                Cube(at + Vector3.Up * (e.Kind switch { Kind.Base => 2.75f, Kind.Factory => 2.1f, _ => 1.05f }), Vector3.One * (e.IsBuilding ? 0.26f : 0.15f), Pal.White, MathF.PI / 4);
            if (e.Support) DrawSupport(e, at, ground, alpha);
            if (now(e)) Cube(at + Vector3.Up * 0.75f, Vector3.One * 0.1f, Pal.LBlue);
        }
        bool now(Entity e) => e.SlowUntil > _w.Seconds || e.Bubbled;
        foreach (int id in _views.Keys.Where(id => !alive.Contains(id)).ToList()) { _views[id].Node.QueueFree(); _views.Remove(id); }

        // Projectiles
        DrawnProjectiles = 0;
        foreach (var p in _w.Projectiles)
        {
            var at = NVec.Lerp(p.Prev, p.Pos, alpha);
            if (!Reveal && !_w.Teams[ViewTeam].Visible[_w.Map.IndexOf(at)]) continue;
            DrawnProjectiles++;
            var c = Pal.Shot(p.Type);
            float y = Math.Max(Ground.HeightAt(at), 0) + (p.FromAir ? 1.5f : 0.5f), yaw = -MathF.Atan2(p.Vel.Y, p.Vel.X), pitch = 0;
            if ((p.ToAir || p.FromAir) && !p.Lob) (y, pitch) = AirPath(p, at);
            if (p.Lob) { float k = 1 - p.Life / p.LobTotal; y = Ground.HeightAt(at) + 0.5f + MathF.Sin(k * MathF.PI) * 2.4f; }
            var size = p.Type switch
            {
                DamageType.Piercing => new Vector3(0.7f, 0.07f, 0.07f), DamageType.Flame => Vector3.One * (0.12f + 0.12f * _rand.NextSingle()),
                DamageType.Artillery => Vector3.One * 0.2f, DamageType.Acid => Vector3.One * 0.17f, DamageType.Ice => new Vector3(0.35f, 0.08f, 0.08f), _ => new Vector3(0.24f, 0.09f, 0.09f),
            };
            if (p.Crit) { size *= 1.5f; c = Pal.White; }
            if (p.Type == DamageType.Flame && _rand.Next(3) == 0) c = Pal.Yellow;
            Cube(new(at.X, y, at.Y), size, c, yaw, pitch);
        }

        for (int i = _arcs.Count - 1; i >= 0; i--)
        {
            var (a, b, life, c) = _arcs[i];
            var prev = a;
            int n = Math.Max(3, (int)(a.DistanceTo(b) * 5));
            for (int k = 1; k <= n; k++)
            {
                var q = a.Lerp(b, k / (float)n) + (k == n ? Vector3.Zero : new Vector3(_rand.NextSingle() - .5f, _rand.NextSingle() - .5f, _rand.NextSingle() - .5f) * 0.35f);
                Cube((prev + q) / 2, new(prev.DistanceTo(q), 0.05f, 0.05f), k % 2 == 0 ? Pal.White : c, -MathF.Atan2(q.Z - prev.Z, q.X - prev.X));
                prev = q;
            }
            if (life - dt <= 0) _arcs.RemoveAt(i); else _arcs[i] = (a, b, life - dt, c);
        }

        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.Life -= dt;
            if (p.Life <= 0) { _particles[i] = _particles[^1]; _particles.RemoveAt(_particles.Count - 1); continue; }
            p.Vel.Y -= p.Gravity * dt; p.Pos += p.Vel * dt;
            _particles[i] = p;
            Cube(p.Pos, Vector3.One * p.Size, p.Colour);
        }
        _shadows.VisibleInstanceCount = _shadow;
    }

    /// <summary>A thin closed circle on the ground. RingAt grows thicker with its radius.</summary>
    void Edge(Vector3 centre, float r, Color c)
    {
        int n = (int)(r * 12);
        for (int i = 0; i < n; i++)
        {
            float a = i * MathF.Tau / n; var p = new NVec(centre.X + MathF.Cos(a) * r, centre.Z + MathF.Sin(a) * r);
            if (p.X < 0 || p.Y < 0 || p.X >= _w.Map.Size || p.Y >= _w.Map.Size) continue;
            Cube(new(p.X, Ground.HeightAt(p) + 0.09f, p.Y), new(0.08f, 0.05f, MathF.Tau * r / n * 1.05f), c, -a);
        }
    }

    /// <summary>The beam of a medic, the ring of a bubble, and for the own side a bar with the charge left.</summary>
    void DrawSupport(Entity e, Vector3 at, Vector3 ground, float alpha)
    {
        if (e.PatientId != 0 && _w.Find(e.PatientId) is { } o && Shown(o))
        {
            Vector3 a = at + Vector3.Up * 0.55f, b = PosOf(o, alpha) + Vector3.Up * 0.35f, way = b - a;
            float flat = new Vector2(way.X, way.Z).Length();
            Cube((a + b) / 2, new(way.Length(), 0.08f, 0.08f), Pal.LGreen, -MathF.Atan2(way.Z, way.X), MathF.Atan2(way.Y, flat));
            Cube(b, Vector3.One * 0.2f, Pal.White, _w.Tick * 0.2f);
        }
        // The ring blinks shortly before the bubble ends.
        if (e.BubbleOn && (e.BubbleCharge > 1.5f || _w.Tick / 4 % 2 == 0)) Edge(ground, e.BubbleRadius, Pal.Team(e.Team));
        if (!_w.Allied(e.Team, ViewTeam)) return;
        float up = 0.95f;
        var right = new Vector3(1, 0, -1).Normalized(); // level on the screen
        void Charge(float share, bool waits, Color c)
        {
            const float w = 0.7f;
            Cube(at + Vector3.Up * up, new(w, 0.07f, 0.07f), Pal.Dark, MathF.PI / 4);
            if (share > 0.02f) Cube(at + Vector3.Up * (up + 0.01f) - right * (w * (1 - share) / 2), new(w * share, 0.09f, 0.09f), waits ? Pal.Grey : c, MathF.PI / 4);
            up += 0.16f;
        }
        if (e.HealMax > 0) Charge(e.HealCharge / e.HealMax, e.HealWaits, Pal.LGreen);
        if (e.BubbleMax > 0) Charge(e.BubbleCharge / e.BubbleMax, e.BubbleWaits, Pal.LBlue);
    }

    /// <summary>
    /// Height and climb of a shot that leaves or reaches a flyer: a straight line from the gun to its target, level after that.
    /// The simulation is flat, so this changes nothing about what is hit.
    /// </summary>
    (float y, float pitch) AirPath(Projectile p, NVec at)
    {
        const float air = FlyHeight + 0.15f, gun = 0.5f;
        float reach = Math.Max(0.5f, p.AimDistance), gone = NVec.Distance(p.From, at);
        var aim = p.From + (p.Vel.LengthSquared() > 0 ? NVec.Normalize(p.Vel) : default) * reach;
        aim = NVec.Clamp(aim, new(0.1f), new(_w.Map.Size - 0.1f));
        float a = Ground.HeightAt(p.From) + (p.FromAir ? air : gun), b = Ground.HeightAt(aim) + (p.ToAir ? air : gun);
        float y = Mathf.Lerp(a, b, Math.Min(1, gone / reach)), floor = Ground.HeightAt(at) + 0.2f;
        return y < floor ? (floor, 0) : (y, gone < reach ? MathF.Atan2(b - a, reach) : 0);
    }

    /// <summary>Middle of a unit above the ground: flyers are up in the air.</summary>
    float LiftOf(int id, float onGround) => (_w.Find(id) is { } e ? Airborne(e) : _views.TryGetValue(id, out var v) && v.Air) ? FlyHeight : onGround; // the dead are gone by now, but were drawn last frame
    static bool Airborne(Entity e) => e.Body == BodyType.Flying && e.Mobile;

    /// <summary>Call after all markers for the frame are added.</summary>
    public void EndFrame() { _rings.VisibleInstanceCount = _ring; _cubes.VisibleInstanceCount = _cube; }

    void Burst(Vector3 p, int n, Color c, float speed, float life, float size, float gravity = 6)
    {
        for (int i = 0; i < n && _particles.Count < 2500; i++)
        {
            float a = _rand.NextSingle() * MathF.Tau, s = speed * (0.4f + _rand.NextSingle() * 0.6f);
            _particles.Add(new Particle { Pos = p, Vel = new(MathF.Cos(a) * s, _rand.NextSingle() * speed, MathF.Sin(a) * s), Life = life * (0.5f + _rand.NextSingle() * 0.5f), Size = size, Gravity = gravity, Colour = c });
        }
    }

    public bool EventVisible(NVec p) => Reveal || _w.Teams[ViewTeam].Visible[_w.Map.IndexOf(p)];

    /// <summary>Turns this tick's events into effects.</summary>
    public void Consume(IEnumerable<SimEvent> events)
    {
        foreach (var e in events)
        {
            if (e.Type == EventType.Message || !EventVisible(e.A)) continue;
            float lift = LiftOf(e.Id, 0.35f);
            var p = new Vector3(e.A.X, Ground.HeightAt(e.A) + lift, e.A.Y);
            var c = Pal.Shot(e.Damage);
            switch (e.Type)
            {
                case EventType.Shot: if (e.Damage != DamageType.Flame) Burst(p + Vector3.Up * 0.12f, 2, Pal.White, 1.2f, 0.1f, 0.11f, 0); break;
                case EventType.Hit: Burst(p, 3, c, 2.2f, 0.25f, 0.07f); break;
                case EventType.Crit: Burst(p, 12, Pal.White, 3.5f, 0.35f, 0.1f); Burst(p, 6, Pal.Yellow, 2.5f, 0.4f, 0.1f); break;
                case EventType.Explosion: Burst(p, (int)(6 + e.B.X * 10), c, 1.5f + e.B.X * 2, 0.35f, 0.12f, 3); Burst(p, 4, Pal.Yellow, 1.5f, 0.2f, 0.16f, 0); break;
                case EventType.Chain: _arcs.Add((p, new(e.B.X, Ground.HeightAt(e.B) + LiftOf(e.Parent, 0.4f), e.B.Y), 0.1f, Pal.LCyan)); break;
                case EventType.Death:
                    Burst(p, 26, Pal.Yellow, 3.4f, 0.5f, 0.14f); Burst(p, 18, Pal.Team(e.Team), 2.6f, 0.8f, 0.12f); Burst(p, 8, Pal.White, 1.5f, 0.25f, 0.22f, 0);
                    Shake = Math.Min(2, Shake + 0.5f);
                    break;
                case EventType.Chest: Burst(p, 40, Pal.Yellow, 3, 0.9f, 0.1f, 4); Burst(p, 20, Pal.White, 2, 0.7f, 0.1f, 2); break;
                case EventType.Pickup: case EventType.Deposit: Burst(p, 12, Pal.LGreen, 1.6f, 0.5f, 0.08f, -2); break;
                case EventType.Built: case EventType.Produced: Burst(p, 14, Pal.Team(e.Team), 2, 0.5f, 0.08f, 2); break;
            }
        }
    }
}
