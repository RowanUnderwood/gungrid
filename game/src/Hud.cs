using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

namespace GunGrid.Game;

/// <summary>Resource bar, minimap, selection panel, command card, shop and messages.</summary>
public sealed class Hud(Main m)
{
    sealed record Cmd(Key Key, string Label, string Tip, Action Act, bool Enabled = true, bool On = false, Color? Colour = null, string? Name = null);

    public const int BarH = 76;
    const int MiniW = 148;
    readonly List<(string text, ulong until, Color colour)> _log = [];
    readonly List<Cmd> _cmds = [];
    ImageTexture? _mini; Map? _miniMap; int _miniNext;
    Vector2 _size = new(640, 360);

    public void Reset() { _log.Clear(); _mini = null; _miniNext = 0; }
    public void Say(string s, Color? colour = null)
    {
        _log.RemoveAll(l => l.text == s);
        _log.Add((s, Time.GetTicksMsec() + 5000, colour ?? Pal.White));
        if (_log.Count > 5) _log.RemoveAt(0);
    }

    /// <summary>For tests: whether a recent message begins like this.</summary>
    public bool Said(string start) => _log.Any(l => l.text.StartsWith(start));

    public void Hotkey(Key k)
    {
        if (_cmds.FirstOrDefault(c => c.Key == k) is not { } c) return;
        if (c.Enabled) { m.Sfx.Play("click"); c.Act(); } else m.Sfx.Play("error");
    }

    // ---------------------------------------------------------------- wheels

    public bool HasCommands => _cmds.Count > 0;

    /// <summary>The command card for the wheel: each key keeps its place. The card's first two rows are one page, its last row the next.</summary>
    public Wheel.Slice?[] CommandSlices() => [.. Slots.Select(k => _cmds.FirstOrDefault(c => c.Key == k) is { } c
        ? new Wheel.Slice(c.Name ?? c.Label switch
        {
            "ATTK" => "ATTACK", "RETRN" => "RETREAT", "UNLCK" => "UNLOCK", "FACT" => "FACTORY", "UPGR" => "UPGRADE", "WORKR" => "WORKER", "UNDO" => "CANCEL LAST", "NEW" => "NEW DESIGN",
            _ => c.Label.Replace("GRP", "GROUP"),
        }, c.Tip, c.Act, c.Enabled, c.On, c.Colour) : null)];

    public Wheel.Slice?[] GeneralSlices()
    {
        var mine = m.W.Entities.Where(e => e.Team == m.Me).ToList();
        void Go(IEnumerable<Entity> es) { m.Select(es.Select(e => e.Id)); m.Centre(m.Selected); }
        var army = mine.Where(e => e.Kind is Kind.Unit or Kind.Hero).ToList(); var plants = mine.Where(e => e.Kind == Kind.Factory).ToList(); int idle = m.IdleWorkers.Count;
        bool match = !m.W.Options.Arena;
        return
        [
            new("DESIGN", "Design units on the grid", () => m.Designer.Open(), Colour: Pal.LCyan),
            match ? new("SHOP", "Buy and sell modules", m.ToggleShop, Colour: Pal.Yellow) : null,
            match ? new("HERO GEAR", "Equip modules on the hero", () => m.Designer.Open(-1), Colour: Pal.Yellow) : null,
            match ? new($"IDLE {idle}", "Select the workers with nothing to do", m.SelectIdle, idle > 0) : null,
            match ? new("BASE", "Select the main base and go there", () => Go(mine.Where(e => e.Kind == Kind.Base))) : null,
            match ? new($"FACTORIES {plants.Count}", "Select every factory. Orders go to the one that finishes first.", () => Go(plants), plants.Count > 0) : null,
            new($"ARMY {army.Count}", "Select every fighter and go there", () => Go(army), army.Count > 0),
            m.Online ? new("MENU", "Help, pause, surrender", () => m.Paused = true) : new("PAUSE", "Pause and help", () => m.Paused = true),
        ];
    }

    public Wheel.Slice?[] GroupSlices() => [.. Enumerable.Range(1, 8).Select(n =>
    {
        m.Group(n).RemoveWhere(id => m.W.Find(id) == null);
        int count = m.Group(n).Count;
        void Put() { var ids = m.Selected.Where(e => e.Team == m.Me).Select(e => e.Id).ToList(); if (ids.Count == 0) { Say("Nothing selected"); return; } m.Assign(ids, n, true); Say($"Group {n}: {m.Group(n).Count}"); }
        return new Wheel.Slice(n == 1 ? $"1 ARMY {count}" : $"{n}\n{(count > 0 ? count : "-")}", (count > 0 ? "Select this group." : "Empty.") + (n == 1 ? " New units and the hero join group 1 on their own." : " Units put in here leave group 1."),
            () => m.Select(m.Group(n)), count > 0, count > 0 && m.Sel.SetEquals(m.Group(n)), Second: Put, Third: () => m.Assign([], n, false));
    })];

    public void Draw(Ui ui)
    {
        _size = ui.Size;
        TopBar(ui);
        float y = _size.Y - BarH;
        ui.Panel(new(0, y, MiniW, BarH)); Minimap(ui);
        ui.Panel(new(MiniW - 1, y, _size.X - MiniW - 150 + 2, BarH));
        var sel = m.Selected.ToList();
        Selection(ui, sel, MiniW + 6, y + 6, _size.X - MiniW - 150 - 10);
        ui.Panel(new(_size.X - 150, y, 150, BarH));
        BuildCommands(sel);
        Card(ui);
        for (int i = 0; i < _log.Count; i++) if (_log[i].until > Time.GetTicksMsec()) ui.Text(6, y - 12 - (_log.Count - 1 - i) * 10, _log[i].text, _log[i].colour);
        if (m.W.Options.Arena) ArenaPanel(ui);
        else if (m.ShopOpen) Shop(ui);
        if (m.Cursor != Main.Mode.None)
            ui.Text(ui.Mouse.X + 10, ui.Mouse.Y + 6, m.Cursor switch { Main.Mode.AttackMove => "ATTACK", Main.Mode.Spawn => "SPAWN", Main.Mode.Sneak => "SNEAK", _ => m.PlaceWhy ?? Title(m.PlaceWhat) + (m.Pad.Active ? "" : " (Shift: more)") }, m.Cursor == Main.Mode.AttackMove || m.Cursor == Main.Mode.Place && m.PlaceWhy != null ? Pal.LRed : Pal.LGreen);
    }

    string HeroNews(Team t)
    {
        if (!m.W.HeroQueued(t)) return "HERO DOWN";
        var hall = m.W.Find(t.BaseId)!;
        return hall.Production[0] == World.HeroJob ? $"Hero in {World.HeroSeconds - hall.Progress:0}s" : "Hero queued";
    }

    void TopBar(Ui ui)
    {
        var t = m.My;
        ui.Panel(new(0, 0, _size.X, 13));
        if (!m.W.Options.Arena)
        {
            ui.Text(5, 3, $"C {t.Carbon}", Pal.White); ui.Text(55, 3, $"Si {t.Silicon}", Pal.LBlue);
            ui.Text(115, 3, $"Cap {t.CapUsed}/{t.CapMax}", t.CapUsed + 4 > t.CapMax ? Pal.LRed : Pal.LGreen);
            int pool = t.Modules.Values.Count(o => o.State == ModuleState.Pool);
            ui.Text(205, 3, $"Modules {pool}", pool > 0 ? Pal.Yellow : Pal.Grey);
            if (t.HeroId == 0) ui.Text(280, 3, HeroNews(t), Pal.LRed);
            if (m.IdleWorkers.Count is > 0 and var idle && ui.Button(new(368, 1, 50, 11), $"Idle {idle}", tip: "Workers with nothing to do. Click to select them (F4), again to go there.", colour: Pal.Yellow)) m.SelectIdle();
        }
        else ui.Text(5, 3, "DESIGN ARENA", Pal.Yellow);
        float x = _size.X - 4;
        bool B(string label, string tip, bool on = false) { float w = label.Length * 6 + 7; x -= w; return ui.Button(new(x, 1, w - 1, 11), label, on: on, tip: tip); }
        if (B("MENU", m.Online ? "Help, pause, surrender (Esc). The match goes on." : "Pause and help (Esc)")) m.Paused = !m.Paused;
        if (!m.W.Options.Arena && B("SHOP", "Buy and sell modules (B)", m.ShopOpen)) m.ShopOpen = !m.ShopOpen;
        if (B("DESIGN", "Design units on the grid (G)", m.Designer.IsOpen)) { if (m.Designer.IsOpen) m.Designer.Close(); else m.Designer.Open(); }
        ui.Text(x - 38, 3, $"{(int)m.W.Seconds / 60}:{(int)m.W.Seconds % 60:00}", Pal.Grey);
    }

    // ---------------------------------------------------------------- minimap, turned to match the view

    Vector2 MiniCentre => new(MiniW / 2f, _size.Y - BarH / 2f);
    float MiniScale => 142f / (m.W.Map.Size * MathF.Sqrt(2));
    Vector2 ToMini(NVec p)
    {
        var d = p - new NVec(m.W.Map.Size / 2f);
        return MiniCentre + new Vector2(d.X - d.Y, (d.X + d.Y) * 0.5f) * (MiniScale / MathF.Sqrt(2));
    }

    public NVec? MinimapPoint(Vector2 s)
    {
        var d = (s - MiniCentre) / (MiniScale / MathF.Sqrt(2));
        var p = new NVec(m.W.Map.Size / 2f) + new NVec(d.X / 2 + d.Y, d.Y - d.X / 2);
        return p.X < 0 || p.Y < 0 || p.X >= m.W.Map.Size || p.Y >= m.W.Map.Size ? null : p;
    }

    /// <summary>The minimap shows sides rather than players: you cyan, team mates green, enemies red.</summary>
    public bool FriendFoe;

    void Minimap(Ui ui)
    {
        var map = m.W.Map; int n = map.Size;
        if (_mini == null || _miniMap != map || m.W.Tick >= _miniNext)
        {
            _miniNext = m.W.Tick + 15;
            using var img = Image.CreateEmpty(n, n, false, Image.Format.Rgba8);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    int i = map.Index(x, y);
                    var c = map.Terrain[i] switch { Terrain.Water => Pal.Blue, Terrain.Rock => Pal.Brown, Terrain.Ramp => Pal.Grey, _ => map.Height[i] > 0 ? Pal.Dark : new Color(0.2f, 0.2f, 0.2f) };
                    if (!m.View!.Reveal && !m.My.Explored[i]) c = Pal.Black;
                    else if (!m.View.Reveal && !m.My.Visible[i] && (x + y) % 2 == 0) c = Pal.Black;
                    img.SetPixel(x, y, c);
                }
            if (_mini == null || _miniMap != map) _mini = ImageTexture.CreateFromImage(img); else _mini.Update(img);
            _miniMap = map;
        }
        float k = MiniScale / MathF.Sqrt(2);
        ui.DrawSetTransformMatrix(new Transform2D(new Vector2(k, k / 2), new Vector2(-k, k / 2), ToMini(NVec.Zero)));
        ui.DrawTextureRect(_mini, new Rect2(0, 0, n, n), false);
        ui.DrawSetTransform(Vector2.Zero);
        foreach (var e in m.W.Entities)
        {
            if (!m.View!.Shown(e) || e.Kind == Kind.Item) continue;
            // With more than two players yellow and green belong to people, so chests and shops are hollow squares then.
            if (m.Many && (e.Kind is Kind.Chest or Kind.Shop)) { ui.Box(new((ToMini(e.Pos) - new Vector2(1.5f, 1.5f)).Floor(), new(3, 3)), e.Kind == Kind.Chest ? Pal.White : Pal.LMagenta); continue; }
            var c = e.Kind switch { Kind.Resource => e.IsSilicon ? Pal.LBlue : Pal.White, Kind.Chest => Pal.Yellow, Kind.Shop => Pal.LGreen, _ => m.Many && FriendFoe ? Pal.Side(e.Team) : Pal.Team(e.Team) };
            float s = e.IsBuilding ? 3 : 2;
            var corner = (ToMini(e.Pos) - Vector2.One * s / 2).Floor();
            ui.Fill(new(corner, new(s, s)), c);
            if (m.Many && !FriendFoe && e.IsBuilding && e.Team < World.Neutral && e.Team != m.Me && m.W.Allied(e.Team, m.Me)) ui.Fill(new(corner + Vector2.One, Vector2.One), Pal.White);
        }
        foreach (var (at, until, c) in m.Alarms)
        {
            ulong now = Time.GetTicksMsec();
            if (until > now && now / 250 % 2 == 0) { float r = 3 + (until - now) / 1500f; var p = ToMini(at).Floor(); ui.Box(new(p.X - r, p.Y - r, r * 2 + 1, r * 2 + 1), c); }
        }
        if (m.Many && ui.Button(new(2, _size.Y - 13, 11, 11), "F", on: FriendFoe, tip: "Minimap colours: players, or friend and foe")) { FriendFoe = !FriendFoe; m.SaveSettings(); }
        var f = ToMini(m.View!.Focus); float hh = m.View.ViewHeight * k * 0.5f * 2 / MathF.Sqrt(2) , hw = m.View.ViewHeight * _size.X / _size.Y * k / MathF.Sqrt(2);
        ui.Box(new(f.X - hw, f.Y - hh / 1f, hw * 2, hh * 2), Pal.White);
    }

    // ---------------------------------------------------------------- selection

    static string Title(string what) => what switch { "depot" => "Depot", "turret" => "Turret", _ => "Factory" };

    static string NameOf(Entity e) => e.Kind switch
    {
        Kind.Unit or Kind.Turret => e.Design!.Name, Kind.Factory => $"Factory T{e.Tier}", Kind.Resource => e.IsSilicon ? "Silicon" : "Carbon",
        Kind.Chest => $"Chest T{e.Tier}", Kind.Item => e.Item!.Def.Name, Kind.Base => "Main Base", Kind.Shop => "Rogue Shop", _ => e.Kind.ToString(),
    };

    static void Bar(Ui ui, float x, float y, float w, float k, Color c) { ui.Fill(new(x, y, w, 3), Pal.Dark); ui.Fill(new(x, y, MathF.Round(w * Math.Clamp(k, 0, 1)), 3), c); }
    static Color HpColour(Entity e) => e.Hp > e.MaxHp * 0.6f ? Pal.LGreen : e.Hp > e.MaxHp * 0.3f ? Pal.Yellow : Pal.LRed;

    void Selection(Ui ui, List<Entity> sel, float x, float y, float w)
    {
        if (sel.Count == 0) { ui.Text(x, y, "Nothing selected", Pal.Dark); return; }
        if (sel.Count > 1)
        {
            int per = (int)(w / 30);
            for (int i = 0; i < Math.Min(sel.Count, per * 3); i++)
            {
                var e = sel[i];
                var r = new Rect2(x + i % per * 30, y + i / per * 22, 28, 20);
                if (ui.Button(r, NameOf(e)[..Math.Min(4, NameOf(e).Length)], tip: NameOf(e))) { m.Select([e.Id]); return; }
                Bar(ui, r.Position.X + 2, r.End.Y - 4, 24, e.Hp / e.MaxHp, HpColour(e));
            }
            return;
        }
        var s = sel[0];
        ui.Text(x, y, NameOf(s), Pal.Team(s.Team));
        if (s.Kind == Kind.Resource)
        {
            bool now = m.View!.EventVisible(s.Pos);
            int crew = m.W.Entities.Count(e => e.Kind == Kind.Worker && e.Team == m.Me && e.Order.Type == OrderType.Gather && e.Order.Target == s.Id);
            ui.Text(x, y + 12, m.View.KnownSpent(s) ? "Mined out: gives a trickle" : now ? $"{s.Amount} left" : "Not in sight", Pal.White);
            ui.Text(x, y + 22, $"Your workers here: {crew} of {World.NodeSlots}", Pal.Grey);
            return;
        }
        if (s.Kind == Kind.Chest) { ui.Text(x, y + 12, m.W.ChestGuarded(s) ? "Guarded. Defeat the Rogues first." : m.Pad.Active ? $"Select the hero, point here and press {m.Pad.Name(Btn.X)} to open." : "Right-click with the hero to open.", Pal.White); return; }
        if (s.Kind == Kind.Shop) { ui.Text(x, y + 12, m.Pad.Active ? $"Bring a unit here, then open the shop: {m.Pad.Name(Btn.LT)} + {m.Pad.Name(Btn.View)}." : "Bring a unit here, then press B.", Pal.White); return; }
        if (s.Kind == Kind.Item) { ui.Text(x, y + 12, Ui.Wrap(s.Item!.Def.Desc, (int)(w / 6)), Pal.White); return; }
        Bar(ui, x, y + 10, 90, s.Hp / s.MaxHp, HpColour(s));
        ui.Text(x + 96, y + 8, $"{Math.Ceiling(s.Hp)}/{s.MaxHp:0}" + (s.MaxShield > 0 ? $" +{s.Shield:0}" : ""), Pal.White);
        if (!s.Done) { ui.Text(x, y + 20, $"Building {100 * (1 - s.BuildLeft / s.BuildTotal):0}%", Pal.Yellow); return; }
        if (s.Design != null)
        {
            var d = s.Design.Stats; float k = s.DamageMul * (s.Locked ? World.LockDamage : 1);
            ui.Text(x, y + 18, $"DPS F{d.DisplayDps(0) * k:0} R{d.DisplayDps(1) * k:0} B{d.DisplayDps(2) * k:0} L{d.DisplayDps(3) * k:0}" + (s.Mounts.Any(g => g.Omni) ? $" +{s.Mounts.Where(g => g.Omni).Sum(g => g.Dps) * s.DamageMul:0} all round" : "") + (s.Mounts.Length > 0 ? $"  Range {s.Mounts.Max(g => g.Range):0.#}" : ""), Pal.Grey);
            ui.Text(x, y + 28, $"Speed {s.Speed:0.0}  Cap {s.Cap}" + (s.Locked ? "  LOCKED" : s.LockProgress > 0 ? "  Locking" : "") + (s.Order.Type == OrderType.Sneak ? s.Order.Arrived ? "  In ambush" : "  Sneaking" : s.Order.Type == OrderType.Hold ? "  Holding" : "") + (d.Stealth ? "  Cloak" : "") + (d.DetectRange > 0 ? "  Detector" : "") + (s.ReplicateSeconds > 0 ? $"  Copy {s.ReplicateTimer:0}s" : ""), Pal.Grey);
            if (s.Support && (s.Team == m.Me || m.W.Allied(s.Team, m.Me)))
            {
                float cy = y + (s.Kind == Kind.Hero ? 48 : 38);
                string State(bool on, bool waits) => on ? "ON" : waits ? "empty" : "ready";
                ui.Text(x, cy, (s.HealMax > 0 ? $"Repair {s.HealCharge:0}/{s.HealMax:0} {State(s.PatientId != 0, s.HealWaits)}" : "") + (s.HealMax > 0 && s.BubbleMax > 0 ? "  " : "") + (s.BubbleMax > 0 ? $"Bubble {s.BubbleCharge:0.0}/{s.BubbleMax:0}s {State(s.BubbleOn, s.BubbleWaits)}" : ""), s.PatientId != 0 || s.BubbleOn ? Pal.LGreen : s.HealWaits || s.BubbleWaits ? Pal.Yellow : Pal.Grey);
            }
            if (s.Kind == Kind.Hero) ui.Text(x, y + 38, $"Hero: health x{m.W.Teams[s.Team].HeroHp:0.0} damage x{m.W.Teams[s.Team].HeroDamage:0.0}", Pal.Grey);
            if (s.Carried.Count > 0) ui.Text(x, y + (s.Support ? 58 : 48), Ui.Wrap("Carrying " + string.Join(", ", s.Carried.Select(c => c.Def.Name)) + ". Return to base.", (int)(w / 6)), Pal.Yellow);
        }
        if (s.Team == m.Me && s.IsBuilding && s.Production.Count > 0)
        {
            for (int i = 0; i < Math.Min(8, s.Production.Count); i++)
            {
                string n = JobName(s.Production[i]);
                int index = i;
                if (ui.Button(new(x + i % 5 * 36, y + 20 + i / 5 * 17, 34, 15), n[..Math.Min(5, n.Length)], tip: "Click to cancel")) m.Send(new() { Type = CommandType.CancelQueue, Units = [s.Id], Arg = index });
            }
            if (s.UpgradeLeft <= 0) Work(ui, s, x, y + 53, Math.Min(w, 300));
        }
        if (s.Team == m.Me && s.UpgradeLeft > 0)
        {
            ui.Text(x, y + 53, $"Upgrading to tier {s.Tier + 1}: {s.UpgradeLeft:0}s left" + (s.Production.Count > 0 ? ", production waits" : ""), Pal.Yellow);
            Bar(ui, x, y + 63, Math.Min(w, 300), 1 - s.UpgradeLeft / s.UpgradeTotal, Pal.Yellow);
        }
    }

    string JobName(int job) => job switch { 0 => "Worker", World.HeroJob => "Hero", _ => m.My.Designs.TryGetValue(job, out var d) ? d.Name : "?" };

    /// <summary>Progress of the first job. For a unit the bar is divided into its modules, and the one being fitted is named.</summary>
    void Work(Ui ui, Entity s, float x, float y, float w)
    {
        int job = s.Production[0];
        float total = World.JobSeconds(m.My, job);
        if (!m.My.Designs.TryGetValue(job, out var d))
        {
            ui.Text(x, y, s.Progress > 0 ? $"{JobName(job)}: {Math.Max(0, total - s.Progress):0}s left" : $"{JobName(job)}: waiting", Pal.White);
            Bar(ui, x, y + 10, w, s.Progress / total, Pal.LCyan);
            return;
        }
        int step = d.BuildStep(s.Progress);
        ui.Text(x, y, s.Progress > 0 ? $"Fitting {d.BuildOrder[step].Def.Name} ({step + 1} of {d.BuildOrder.Count})" : "Waiting for unit cap or resources", s.Progress > 0 ? Pal.White : Pal.Yellow);
        float from = 0;
        for (int i = 0; i < d.BuildOrder.Count; i++)
        {
            var part = d.BuildOrder[i].Def;
            float x0 = MathF.Round(x + w * from / total), x1 = MathF.Round(x + w * (from + part.BuildTime) / total) - 1;
            ui.Fill(new(x0, y + 10, x1 - x0, 5), Pal.Dark);
            ui.Fill(new(x0, y + 10, MathF.Round((x1 - x0) * Math.Clamp((s.Progress - from) / part.BuildTime, 0, 1)), 5), i == step ? Pal.White : Pal.Module(part));
            if (i == step) ui.Box(new(x0 - 1, y + 9, x1 - x0 + 2, 7), Pal.White);
            from += part.BuildTime;
        }
    }

    // ---------------------------------------------------------------- command card

    static readonly Key[] Slots = [Key.Q, Key.W, Key.E, Key.R, Key.A, Key.S, Key.D, Key.F, Key.Z, Key.X, Key.C, Key.V];

    void BuildCommands(List<Entity> sel)
    {
        _cmds.Clear();
        var mine = sel.Where(e => e.Team == m.Me).ToList();
        if (mine.Count == 0) return;
        var t = m.My;
        int[] ids = [.. mine.Select(e => e.Id)];
        void Add(Key k, string label, string tip, Action act, bool ok = true, bool on = false, Color? c = null, string? name = null) => _cmds.Add(new(k, label, tip, act, ok, on, c, name));
        string Price(int c, int s) => $"{c} carbon" + (s > 0 ? $", {s} silicon" : "");

        if (mine.Any(e => e.Mobile))
        {
            if (mine.Any(e => e.Mounts.Length > 0 || e.Aide)) Add(Key.A, "ATTK", "Attack-move: go there and fight anything on the way", () => m.Cursor = Main.Mode.AttackMove, on: m.Cursor == Main.Mode.AttackMove, c: Pal.LRed);
            Add(Key.S, "STOP", "Stop", () => m.Send(new() { Type = CommandType.Stop, Units = ids }));
            Add(Key.D, "HOLD", "Stand here, turn and fire at anything in range. Never chases, so nobody lures these units away. Any other order ends it.", () => m.Send(new() { Type = CommandType.Hold, Units = ids }), on: mine.Where(e => e.Mobile).All(e => e.Order.Type == OrderType.Hold));
        }
        if (mine.Any(e => e.Mobile))
            Add(Key.R, "RETRN", "Fall back to the nearest base or depot. Units with modules bring them to the main base.", () => m.Send(new() { Type = CommandType.Return, Units = ids }), c: Pal.Yellow);
        if (mine.Any(e => e.Mobile && e.Stealth))
        {
            int open = mine.Count(e => e.Mobile && !e.Stealth);
            Add(Key.Q, "SNEAK", $"Move together without firing, so cloaks hold, and wait there in ambush. The first volley out of the cloak does +{(World.AmbushDamage - 1) * 100:0}% damage. Detectors spoil both." + (open > 0 ? $"\nWarning: {open} of these have no cloak." : ""),
                () => m.Cursor = Main.Mode.Sneak, on: m.Cursor == Main.Mode.Sneak, c: Pal.LCyan);
        }
        if (mine.Any(e => e.CanLock))
        {
            bool locked = mine.Where(e => e.CanLock).All(e => e.LockWanted);
            Add(Key.F, locked ? "UNLCK" : "LOCK", $"Siege Anchor: stand still for +{(World.LockDamage - 1) * 100:0}% damage and +{(World.LockRange - 1) * 100:0}% range. Takes {World.LockSeconds:0.#} seconds. It sees no further, so bring a scout.",
                () => m.Send(new() { Type = CommandType.Lock, Units = ids, Arg = locked ? 0 : 1 }), on: locked, c: Pal.LGreen);
        }
        if (mine.Any(e => e.Kind == Kind.Hero)) Add(Key.E, "EQUIP", "Equip modules on the hero. Equipped modules cannot be used in designs.", () => m.Designer.Open(-1), c: Pal.Yellow);
        if (mine.All(e => e.Kind == Kind.Worker))
        {
            void Build(Key k, string label, string what, string tip)
            {
                var (c, s, _) = World.BuildCost(t, what, 0);
                Add(k, label, $"{tip}\n{Price(c, s)}", () => { m.Cursor = Main.Mode.Place; m.PlaceWhat = what; }, t.Carbon >= c && t.Silicon >= s);
            }
            Build(Key.Q, "DEPOT", "depot", "Depot: +15 module cap. Workers deliver here and gather nearby. Not within 2 tiles of a node.");
            Build(Key.W, "FACT", "factory1", "Factory: builds 4x4 designs. Upgrade it for 6x6 and 8x8.");
            int i = 0;
            foreach (var d in t.Designs.Values.Where(d => d.Body == BodyType.Structure).Take(4))
                Add(Slots[8 + i++], Short(d), $"Turret: {d.Name}\n{Price(d.Stats.Carbon, d.Stats.Silicon)}, cap {d.Stats.Cap}", () => { m.Cursor = Main.Mode.Place; m.PlaceWhat = "turret"; m.PlaceDesign = d.Id; }, t.Carbon >= d.Stats.Carbon && t.Silicon >= d.Stats.Silicon, c: Pal.LCyan, name: d.Name);
        }
        else if (mine.All(e => e.Kind == Kind.Factory))
        {
            int i = 0, best = mine.Where(e => e.Done).Select(e => World.GridForTier(e.Tier)).DefaultIfEmpty(0).Max();
            foreach (var d in t.Designs.Values.Where(d => d.Body != BodyType.Structure).Take(8))
                Add(Slots[i++], Short(d), $"{d.Name} ({d.GridSize}x{d.GridSize} {d.Body})\n{Price(d.Stats.Carbon, d.Stats.Silicon)}, cap {d.Stats.Cap}, {d.Stats.BuildSeconds / World.FactorySpeed(mine.Max(e => e.Tier)):0} seconds\nQueued where it finishes first", () => m.Send(new() { Type = CommandType.Produce, Units = ids, Arg = d.Id }),
                    d.GridSize <= best && t.Carbon >= d.Stats.Carbon && t.Silicon >= d.Stats.Silicon, c: Pal.LCyan, name: d.Name);
            int g = mine[0].AutoGroup;
            Add(Key.Z, g == 0 ? "GRP -" : $"GRP {g}", "New units join this control group. Click to change. Group 1 is the main army; -: none.", () => m.Send(new() { Type = CommandType.AutoGroup, Units = ids, Arg = (g + 1) % 10 }), on: g > 0);
            Add(Key.X, "UNDO", "Cancel the last queued unit and get the cost back", () => { var f = mine.MaxBy(e => e.Production.Count)!; m.Send(new() { Type = CommandType.CancelQueue, Units = [f.Id], Arg = f.Production.Count - 1 }); }, mine.Any(e => e.Production.Count > 0));
            Add(Key.C, "NEW", "Design a new unit (G)", () => m.Designer.Open(0), c: Pal.Yellow);
            if (mine.Any(e => e.UpgradeLeft > 0))
                Add(Key.V, "ABORT", "Stop the upgrade and get the cost back", () => m.Send(new() { Type = CommandType.CancelQueue, Units = [.. mine.Where(e => e.UpgradeLeft > 0).Select(e => e.Id)], Arg = -1 }), c: Pal.LRed);
            else if (mine.Where(e => e.Done && e.Tier < 3).MinBy(e => e.Tier) is { } low)
            {
                var (uc, us, ut) = World.UpgradeCost(low.Tier); int size = World.GridForTier(low.Tier + 1);
                Add(Key.V, "UPGR", $"Upgrade to tier {low.Tier + 1}: designs up to {size}x{size}, works {(World.FactorySpeed(low.Tier + 1) - 1) * 100:0}% faster than tier 1\n{Price(uc, us)}, {ut:0} seconds. Production pauses meanwhile.",
                    () => m.Send(new() { Type = CommandType.Upgrade, Units = [low.Id] }), t.Carbon >= uc && t.Silicon >= us, c: Pal.LGreen);
            }
        }
        else if (mine.Any(e => e.Kind == Kind.Base))
        {
            Add(Key.Q, "WORKR", $"Train a worker\n{World.WorkerCost} carbon", () => m.Send(new() { Type = CommandType.TrainWorker }), t.Carbon >= World.WorkerCost || !m.W.Entities.Any(e => e.Kind == Kind.Worker && e.Team == m.Me));
            Add(Key.W, "SHOP", "Buy and sell modules (B)", () => m.ShopOpen = !m.ShopOpen, on: m.ShopOpen);
            var (c, s) = m.W.ResurrectCost(t);
            if (t.HeroId == 0) Add(Key.E, "HERO", m.W.HeroQueued(t) ? "The hero is in the queue" : $"Bring the hero back\n{Price(c, s)}, {World.HeroSeconds:0} seconds. Costs more each time.", () => m.Send(new() { Type = CommandType.Resurrect }), !m.W.HeroQueued(t) && t.Carbon >= c && t.Silicon >= s, c: Pal.LRed);
            Add(Key.R, "GEAR", "Change hero equipment, even while the hero is down", () => m.Designer.Open(-1));
        }
    }

    static string Short(Design d) => d.Name[..Math.Min(5, d.Name.Length)];

    void Card(Ui ui)
    {
        float x0 = _size.X - 146, y0 = _size.Y - BarH + 4;
        for (int i = 0; i < Slots.Length; i++)
        {
            var r = new Rect2(x0 + i % 4 * 36, y0 + i / 4 * 23, 35, 22);
            var c = _cmds.FirstOrDefault(c => c.Key == Slots[i]);
            if (c == null) { ui.Box(r, new Color(0.2f, 0.2f, 0.2f)); continue; }
            if (ui.Button(r, c.Label, c.Enabled, c.On, $"[{c.Key}] {c.Tip}", c.Colour)) { c.Act(); return; }
        }
    }

    // ---------------------------------------------------------------- shop

    void Shop(Ui ui)
    {
        var t = m.My;
        var rogue = m.W.Entities.FirstOrDefault(e => e.Kind == Kind.Shop && m.W.Entities.Any(u => u.Team == m.Me && u.Kind is Kind.Hero or Kind.Unit && u.Team == m.Me && NVec.Distance(u.Pos, e.Pos) < 4));
        float w = 300, x = _size.X - w - 4, y = 16;
        var sell = t.Modules.Values.Where(o => o.State == ModuleState.Pool).ToList();
        ui.Panel(new(x, y, w, 226), Pal.Yellow);
        ui.Text(x + 6, y + 5, "BASE SHOP", Pal.Yellow);
        int left = (World.RestockTicks - m.W.Tick % World.RestockTicks) / World.TicksPerSecond;
        ui.Text(x + 150, y + 5, $"New stock in {left}s", Pal.Grey);
        if (ui.Button(new(x + w - 15, y + 2, 13, 11), "X")) { m.ShopOpen = false; return; }
        Offers(ui, t.Shop, 0, x + 6, y + 16);
        ui.Text(x + 6, y + 70, rogue != null ? "ROGUE SHOP" : "Rogue shops: bring a unit to one to trade", rogue != null ? Pal.LMagenta : Pal.Dark);
        if (rogue != null) Offers(ui, rogue.Offers, rogue.Id, x + 6, y + 81);
        ui.Text(x + 6, y + 136, "SELL FOR HALF (unused modules)", Pal.Grey);
        for (int i = 0; i < Math.Min(sell.Count, 16); i++)
        {
            var o = sell[i]; var d = o.Module.Def; var (c, s) = World.Price(d);
            var r = new Rect2(x + 6 + i % 8 * 36, y + 147 + i / 8 * 37, 35, 35);
            if (ui.Button(r, "", tip: $"{d.Name}\nSell for {c / 2} carbon, {s / 2} silicon")) { m.Send(new() { Type = CommandType.Sell, Arg = o.Module.Uid }); return; }
            DesignerPanel.Icon(ui, o.Module, r);
        }
    }

    void Offers(Ui ui, Offer?[] offers, int shop, float x, float y)
    {
        for (int i = 0; i < offers.Length; i++)
        {
            var r = new Rect2(x + i * 73, y, 70, 48);
            if (offers[i] is not { } o) { ui.Box(r, Pal.Dark); ui.Centre(r, "SOLD", Pal.Dark); continue; }
            bool ok = m.My.Carbon >= o.Carbon && m.My.Silicon >= o.Silicon;
            if (ui.Button(r, "", ok, tip: $"{o.Module.Def.Name}\n{DesignerPanel.Describe(o.Module)}")) { m.Send(new() { Type = CommandType.Buy, Arg = i, Target = shop }); m.Sfx.Play("pickup"); return; }
            DesignerPanel.Icon(ui, o.Module, new(r.Position, new(70, 36)));
            ui.Text(r.Position.X + 4, r.End.Y - 10, $"{o.Carbon}", ok ? Pal.White : Pal.Dark); ui.Text(r.Position.X + 40, r.End.Y - 10, $"{o.Silicon}", ok ? Pal.LBlue : Pal.Dark);
        }
    }

    // ---------------------------------------------------------------- arena

    void ArenaPanel(Ui ui)
    {
        if (m.Designer.IsOpen) return;
        float x = _size.X - 126, y = 16;
        var designs = m.My.Designs.Values.Where(d => d.Body != BodyType.Structure).ToList();
        ui.Panel(new(x, y, 124, 34 + 15 * Math.Max(1, designs.Count) + 66), Pal.LCyan);
        ui.Text(x + 6, y + 5, m.Pad.Active ? $"SPAWN ({m.Pad.Name(Btn.LT)}: more)" : "SPAWN (Shift: more)", Pal.LCyan);
        float yy = y + 16;
        void Row(Design d, int team, Rect2 r, string label)
        {
            if (ui.Button(r, label, on: m.Cursor == Main.Mode.Spawn && m.SpawnDesign == d && m.SpawnTeam == team, colour: Pal.Team(team))) { m.Cursor = Main.Mode.Spawn; m.SpawnDesign = d; m.SpawnTeam = team; }
        }
        if (designs.Count == 0) { ui.Text(x + 6, yy + 3, m.Pad.Active ? $"{m.Pad.Name(Btn.View)}: design" : "Press G to design", Pal.Grey); yy += 15; }
        foreach (var d in designs) { Row(d, 0, new(x + 5, yy, 76, 13), d.Name[..Math.Min(12, d.Name.Length)]); Row(d, 1, new(x + 83, yy, 36, 13), "ENEMY"); yy += 15; }
        ui.Text(x + 6, yy + 3, "Rogues", Pal.LMagenta); yy += 13;
        int i = 0;
        foreach (var d in Guards.All) { Row(d, 1, new(x + 5 + i % 2 * 57, yy + i / 2 * 14, 56, 13), d.Name[..Math.Min(9, d.Name.Length)]); i++; }
        yy += (i + 1) / 2 * 14 + 3;
        if (ui.Button(new(x + 5, yy, 114, 13), "CLEAR FIELD")) foreach (var e in m.W.Entities) if (e.Kind == Kind.Unit) e.Hp = 0;
    }
}
