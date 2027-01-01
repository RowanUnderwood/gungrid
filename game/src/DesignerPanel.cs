using Godot;
using GunGrid.Sim;

namespace GunGrid.Game;

/// <summary>The factory grid: pick modules from the pool, rotate and place them, and see what they do.</summary>
public sealed class DesignerPanel(Main m)
{
    public bool IsOpen { get; private set; }
    public int Grid => _grid;
    public int Parts => _draft.Count;
    public int LastFacing => _draft[^1].Facing;
    int _editing;          // design id; 0 is new, -1 the hero
    int _grid = 4, _rot, _scroll, _filter = -1;
    string _name = "";
    readonly List<Placement> _draft = [];
    Module? _held;
    readonly Rng _rng = new(99);

    int MaxGrid => m.W.Options.Arena ? 8 : Math.Max(4, m.W.Entities.Where(e => e.Team == m.Me && e.Kind == Kind.Factory && e.Done).Select(e => World.GridForTier(e.Tier)).DefaultIfEmpty(4).Max());

    // Unsaved work is kept per design until it is saved, reverted or the match ends.
    sealed record Draft(int Grid, string Name, List<Placement> Parts);
    readonly Dictionary<int, Draft> _drafts = [];
    bool _loaded;
    Design? _base;          // the saved version the draft started from
    Placement? _heldFrom;   // where the held module was picked up on the grid

    Design? SavedVersion => _editing == -1 ? m.My.HeroDesign : m.My.Designs.GetValueOrDefault(_editing);
    /// <summary>Whether the design on screen differs from its saved version.</summary>
    public bool Dirty => _base == null ? _draft.Count > 0 : _grid != _base.GridSize || _draft.Count != _base.Placements.Count || _draft.Except(_base.Placements).Any();

    public void Open(int? edit = null)
    {
        IsOpen = true; m.ShopOpen = false; m.Cursor = Main.Mode.None;
        int last = m.My.Designs.Count > 0 ? m.My.Designs.Keys.Last() : 0;
        if (_loaded && _editing > 0 && SavedVersion == null) _loaded = false;
        int want = edit ?? (_loaded ? _editing : last);
        if (!_loaded || want != _editing || !Dirty) Load(want);
    }

    public void Close()
    {
        PutBack();
        if (EquipDraft()) Discard();
        IsOpen = false;
    }

    /// <summary>Hero gear needs no saving: what is on the grid is put on when the player leaves it. A layout that does not work stays a draft.</summary>
    bool EquipDraft()
    {
        if (!IsOpen || !_loaded || _editing != -1 || !Dirty || m.Over || m.My.Out || m.My.GaveUp) return false;
        var d = new Design(_grid, _draft);
        if (!d.Valid) { m.Hud.Say($"Hero keeps the old gear: {d.Error}"); m.Sfx.Play("error"); return false; }
        Equip();
        return true;
    }

    void Equip()
    {
        m.Send(new() { Type = CommandType.EquipHero, Layout = Layout() });
        m.Sfx.Play("built"); m.Hud.Say("Hero equipped");
    }

    LayoutItem[] Layout() => [.. _draft.Where(p => p.Def.Id != "body_hero").Select(p => new LayoutItem(p.Module.Uid, p.X, p.Y, p.Rot))];

    /// <summary>Forgets everything. Module ids mean other modules in the next match.</summary>
    public void Reset() { IsOpen = _loaded = false; _editing = _scroll = 0; _filter = -1; _base = null; _held = null; _heldFrom = null; _draft.Clear(); _drafts.Clear(); }

    /// <summary>A module picked up from the grid returns to its place when the panel closes or changes design.</summary>
    void PutBack()
    {
        if (_held != null && _heldFrom is { } p && p.Cells().All(c => c.X < _grid && c.Y < _grid && !_draft.Any(q => q.Cells().Contains(c)))) _draft.Add(p);
        _held = null; _heldFrom = null;
    }

    void Load(int id)
    {
        if (_loaded)
        {
            PutBack();
            if (Dirty && (id == _editing || !EquipDraft())) _drafts[_editing] = new(_grid, _name, [.. _draft]); else _drafts.Remove(_editing);
        }
        _editing = id; _base = SavedVersion; _loaded = true; _held = null; _heldFrom = null; _draft.Clear();
        if (_base == null) _editing = 0;
        if (_drafts.Remove(_editing, out var kept)) { _grid = kept.Grid; _name = kept.Name; _draft.AddRange(kept.Parts); }
        else if (_base == null) { _grid = MaxGrid; _name = ""; }
        else { _grid = _base.GridSize; _name = _base.Name; _draft.AddRange(_base.Placements); }
        DropMissing();
    }

    /// <summary>Back to the saved version.</summary>
    void Discard() { _drafts.Remove(_editing); _loaded = false; _draft.Clear(); _held = null; _heldFrom = null; }

    /// <summary>Takes modules out of the draft that were sold or went into another design meanwhile.</summary>
    bool DropMissing()
    {
        int n = _draft.RemoveAll(p => p.Def.Id != "body_hero" && !(m.My.Modules.TryGetValue(p.Module.Uid, out var o) && (o.State == ModuleState.Pool || (o.DesignId == _editing && _editing != 0))));
        if (n > 0) m.Hud.Say(n == 1 ? "A module of this draft was sold or used elsewhere" : $"{n} modules of this draft were sold or used elsewhere");
        return n > 0;
    }

    List<Module> Available()
    {
        var used = _draft.Select(p => p.Module.Uid).ToHashSet();
        if (_held != null) used.Add(_held.Uid);
        return [.. m.My.Modules.Values.Where(o => !used.Contains(o.Module.Uid) && (o.State == ModuleState.Pool || (o.State == ModuleState.Used && o.DesignId == _editing && _editing != 0)))
            .Select(o => o.Module).Where(x => !(_editing == -1 && x.Def.Kind == ModuleKind.Body)).OrderBy(x => x.Def.Kind).ThenBy(x => x.Def.Id, StringComparer.Ordinal).ThenBy(x => x.Uid)];
    }

    public bool OnKey(Key k)
    {
        switch (k)
        {
            case Key.R: _rot = (_rot + 1) % 4; return true;
            case Key.Escape: if (_held != null) { _held = null; _heldFrom = null; } else Close(); return true;
            case Key.G: Close(); return true;
            case Key.Enter: Save(); return true;
            case Key.Delete or Key.Backspace: _held = null; _heldFrom = null; return true;
            case Key.T or Key.P or Key.Space: return false;
        }
        return true;
    }

    public bool Holding => _held != null;
    public void Rotate(int by) => _rot = (_rot + by + 4) % 4;

    /// <summary>The designer's tools for the wheel.</summary>
    public Wheel.Slice?[] Slices()
    {
        void Size(int g) { _grid = g; _draft.RemoveAll(p => p.Cells().Any(c => c.X >= g || c.Y >= g)); }
        void Load0(int id) { m.Sfx.Play("click"); Load(id); }
        Wheel.Slice? Grid(int g) => _editing == -1 ? null : new($"GRID {g}x{g}", g <= MaxGrid ? "Size of the grid" : $"Needs a tier {g / 2 - 1} factory", () => Size(g), g <= MaxGrid, _grid == g);
        var tools = new Wheel.Slice?[]
        {
            new(SaveName, SaveTip, Save, new Design(_grid, _draft).Valid, Colour: Pal.LGreen),
            new("AUTO FILL", "Fill the grid with a good layout from the modules you have", Auto),
            new("NEW DESIGN", "Start a new design", () => Load0(0), Colour: Pal.LCyan),
            m.W.Options.Arena ? null : new("HERO", "Hero equipment", () => Load0(-1), Colour: Pal.Yellow),
            _editing > 0 ? new("SCRAP", "Dismantle this design. Its modules return at once; units already built stay.", () => { m.Send(new() { Type = CommandType.Dismantle, Arg = _editing }); Discard(); Load(0); }, Colour: Pal.LRed) : null,
            new("CLEAR", "Take every part off the grid", () => { _draft.RemoveAll(p => p.Def.Id != "body_hero"); _held = null; _heldFrom = null; }, _draft.Count > 0),
            _editing != 0 ? new("REVERT", "Drop the unsaved changes and go back to the saved version", () => { int id = _editing; Discard(); Load(id); }, Dirty) : null,
            m.Online ? null : new("SLOW-MO", "The match runs at a quarter of its speed while you design", m.ToggleSlowMo, On: m.SlowMo),
            Grid(4), null, Grid(6), null, Grid(8), null, null, null,
        };
        return [.. tools, .. m.My.Designs.Values.Take(8).Select(d => new Wheel.Slice(d.Name, "Change this design", () => Load0(d.Id), On: _editing == d.Id))];
    }

    string SaveName => _editing == -1 ? "EQUIP" : "SAVE";
    string SaveTip => _editing == -1 ? "Equip the hero (Enter). Closing does the same." : "Save (Enter). Units already built keep the old design.";

    void Save()
    {
        PutBack();
        if (DropMissing()) { m.Sfx.Play("error"); return; }
        if (_editing == 0 && m.My.Designs.Count >= World.MaxDesigns) { m.Hud.Say("Design slots are full: scrap one first"); m.Sfx.Play("error"); return; }
        var d = new Design(_grid, _draft, _name);
        if (!d.Valid) { m.Hud.Say(d.Error!); m.Sfx.Play("error"); return; }
        if (_editing == -1) Equip();
        else
        {
            m.Send(new() { Type = CommandType.SaveDesign, Arg = _editing, Grid = _grid, Text = _name.Length > 0 ? _name : AutoName(d), Layout = Layout() });
            m.Sfx.Play("built");
            m.Hud.Say(d.Body == BodyType.Structure ? "Turret saved. A worker can build it." : "Design saved. Build it from a factory.");
        }
        Discard();
        Close();
    }

    static string AutoName(Design d)
    {
        string gun = d.Placements.Where(p => p.Def.Kind == ModuleKind.Weapon).GroupBy(p => p.Def.DamageType).OrderByDescending(g => g.Count()).Select(g => g.Key switch
        { DamageType.Flame => "Pyro", DamageType.Acid => "Acid", DamageType.Ice => "Frost", DamageType.Artillery => "Siege", DamageType.Piercing => "Lance", DamageType.Flak => "Flak", _ => "Gun" }).FirstOrDefault() ?? "Scout";
        return gun + d.Body switch { BodyType.Walking => "Strider", BodyType.Driving => "Rover", BodyType.Flying => "Wing", _ => "Bunker" };
    }

    // ---------------------------------------------------------------- drawing

    public void Draw(Ui ui)
    {
        if (!IsOpen) return;
        var team = m.My;
        // A save or equip order was carried out since this was loaded.
        if (SavedVersion != _base) { bool dirty = Dirty; if (_editing > 0 && SavedVersion == null) { Discard(); Load(0); } else if (dirty) _base = SavedVersion; else { Discard(); Load(_editing); } }
        DropMissing();
        var panel = new Rect2(4, 15, ui.Size.X - 8, ui.Size.Y - 15 - 79);
        ui.Panel(panel, Pal.LCyan);
        float x = panel.Position.X + 6, y = panel.Position.Y + 4;

        // Tabs
        float tx = x;
        bool Tab(string s, bool on, string tip, Color c) { float w = s.Length * 6 + 8; var hit = ui.Button(new(tx, y, w, 13), s, on: on, tip: tip, colour: c); tx += w + 2; return hit; }
        if (!m.W.Options.Arena && Tab("HERO" + Star(-1), _editing == -1, "Hero equipment", Pal.Yellow)) Load(-1);
        foreach (var t in team.Designs.Values.ToList()) if (Tab(t.Name[..Math.Min(8, t.Name.Length)] + Star(t.Id), _editing == t.Id, $"{t.Name} ({t.GridSize}x{t.GridSize})" + (Star(t.Id) != "" ? "\nUnsaved changes" : ""), t.Body == BodyType.Structure ? Pal.LGreen : Pal.White)) Load(t.Id);
        if (Tab("+ NEW" + Star(0), _editing == 0, "Start a new design", Pal.LCyan)) Load(0);
        if (ui.Button(new(panel.End.X - 16, y, 13, 13), "X", tip: "Close (G or Esc)")) { Close(); return; }

        string Star(int id) => (id == _editing ? Dirty : _drafts.ContainsKey(id)) ? "*" : "";

        // Grid
        const float area = 192;
        float cs = area / _grid, gx = x + 14, gy = y + 30;
        var d = new Design(_grid, _draft);
        var over = new Cell((int)MathF.Floor((ui.Mouse.X - gx) / cs), (int)MathF.Floor((ui.Mouse.Y - gy) / cs));
        bool inGrid = over.X >= 0 && over.Y >= 0 && over.X < _grid && over.Y < _grid;
        int hover = DrawLayout(ui, d, gx, gy, area, _held == null);
        for (int j = 0; j < _grid; j++) for (int i = 0; i < _grid; i++) ui.Spot(new(gx + i * cs, gy + j * cs, cs, cs));
        if (_held != null)
        {
            if (ui.Wheel != 0 && !m.Pad.Active) _rot = (_rot + (ui.Wheel > 0 ? 1 : 3)) % 4;
            if (ui.RightPressed) { _held = null; _heldFrom = null; ui.Consume(); }
            else
            {
                var ghost = new Placement(_held, 0, 0, _rot);
                var cells = ghost.Cells().ToList();
                // Hold the piece by the middle of its shape.
                var grab = new Cell((cells.Max(c => c.X)) / 2, (cells.Max(c => c.Y)) / 2);
                ghost = ghost with { X = over.X - grab.X, Y = over.Y - grab.Y };
                bool ok = inGrid && ghost.Cells().All(c => c.X >= 0 && c.Y >= 0 && c.X < _grid && c.Y < _grid && !_draft.Any(p => p.Cells().Contains(c)));
                // Points on the grid that the held piece could join.
                bool blink = Time.GetTicksMsec() / 250 % 2 == 0;
                foreach (var p in _draft)
                    if (Design.Carries(_held.Def) || Design.Carries(p.Def))
                        foreach (var q in p.Ports())
                        {
                            var o = q.Cell.Step(q.Dir);
                            if (o.X >= 0 && o.Y >= 0 && o.X < _grid && o.Y < _grid && !_draft.Any(k => k.Cells().Contains(o))) DrawPort(ui, q, gx, gy, cs, blink ? Pal.White : Pal.LGreen);
                        }
                if (inGrid) DrawPlaced(ui, ghost, gx, gy, cs, false, ok ? Pal.LGreen : Pal.LRed, ok ? Design.Joins([.. _draft, ghost]).Select(j => j.port).ToHashSet() : null);
                else DrawPlaced(ui, new Placement(_held, 0, 0, _rot), ui.Mouse.X - cs / 2, ui.Mouse.Y - cs / 2, cs, false, Pal.White);
                if (ui.Pressed && inGrid)
                {
                    ui.Consume();
                    if (ok) { _draft.Add(ghost); _held = null; _heldFrom = null; m.Sfx.Play("place"); } else m.Sfx.Play("error");
                }
            }
        }
        else if (hover >= 0)
        {
            var p = _draft[hover];
            PartTip(ui, d, hover);
            bool frame = p.Def.Id == "body_hero";
            if (ui.Pressed && !frame) { ui.Consume(); _held = p.Module; _heldFrom = p; _rot = p.Rot; _draft.RemoveAt(hover); m.Sfx.Play("click"); }
            else if (ui.RightPressed && !frame) { ui.Consume(); _draft.RemoveAt(hover); m.Sfx.Play("click"); }
        }

        Stats(ui, d, gx + area + 24, y + 19);
        Pool(ui, gx + area + 162, y + 19, panel.End.X - 6, panel.End.Y - 4);
    }

    void Stats(Ui ui, Design d, float x, float y)
    {
        if (_editing != -1)
        {
            ui.Text(x, y + 2, "GRID", Pal.Grey);
            for (int i = 0; i < 3; i++)
            {
                int g = 4 + i * 2;
                if (ui.Button(new(x + 30 + i * 32, y - 1, 30, 13), $"{g}x{g}", g <= MaxGrid, _grid == g, g <= MaxGrid ? null : $"Needs a tier {i + 1} factory")) { _grid = g; _draft.RemoveAll(p => p.Cells().Any(c => c.X >= g || c.Y >= g)); }
            }
            y += 18;
        }
        Figures(ui, d, x, y, _editing != -1, m.My);
        string? idle = d.Valid ? d.Idle().FirstOrDefault() : null;
        ui.Text(x, y + 102, Ui.Wrap(_draft.Count == 0 ? "Pick a body to start" : d.Error ?? idle ?? "Ready", 21), !d.Valid ? Pal.LRed : idle != null ? Pal.Yellow : Pal.LGreen);

        float by = y + 128;
        if (ui.Button(new(x, by, 62, 15), SaveName, d.Valid, tip: SaveTip, colour: Pal.LGreen)) { Save(); return; }
        if (ui.Button(new(x + 64, by, 62, 15), "AUTO", tip: "Fill the grid with a good layout from the modules you have")) Auto();
        if (ui.Button(new(x, by + 17, 62, 15), "CLEAR", _draft.Count > 0)) { _draft.RemoveAll(p => p.Def.Id != "body_hero"); _held = null; _heldFrom = null; }
        if (_editing > 0 && ui.Button(new(x + 64, by + 17, 62, 15), "SCRAP", tip: "Dismantle this design. Its modules return at once; units already built stay.", colour: Pal.LRed)) { m.Send(new() { Type = CommandType.Dismantle, Arg = _editing }); Discard(); Load(0); return; }
        if (_editing != 0 && ui.Button(new(x, by + 34, 62, 15), "REVERT", Dirty, tip: "Drop the unsaved changes and go back to the saved version")) { int id = _editing; Discard(); Load(id); return; }
        ui.Text(x, by + 54, m.Online ? "No slow-mo online" : ui.Plain(m.SlowMo ? "Slow-mo ON (T)" : "Slow-mo OFF (T)"), m.SlowMo && !m.Online ? Pal.LGreen : Pal.Dark);
        ui.Text(x, by + 64, m.Pad.Active ? $"{m.Pad.Name(Btn.LB)}/{m.Pad.Name(Btn.RB)}: rotate" : "R/wheel: rotate", Pal.Dark);
    }

    // ---------------------------------------------------------------- shared with the plan viewer

    /// <summary>A design on its grid, with the damage to each side. Returns the part under the pointer, or -1.</summary>
    /// <param name="link">Outline everything that shares a connector group with the part under the pointer: that is what passives reach.</param>
    public static int DrawLayout(Ui ui, Design d, float gx, float gy, float area, bool link)
    {
        int n = d.GridSize; float cs = area / n;
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) ui.Box(new(gx + i * cs, gy + j * cs, cs, cs), new Color(0.2f, 0.2f, 0.2f));
        ui.Text(gx + area / 2 - 15, gy - 11, "FRONT", Pal.Grey);
        var over = new Cell((int)MathF.Floor((ui.Mouse.X - gx) / cs), (int)MathF.Floor((ui.Mouse.Y - gy) / cs));
        int hover = -1;
        for (int i = 0; i < d.Placements.Count; i++) if (d.Placements[i].Cells().Contains(over)) hover = i;
        var groups = d.Stats.Groups;
        var joined = Design.Joins(d.Placements).Select(j => j.port).ToHashSet();
        for (int i = 0; i < d.Placements.Count; i++)
            DrawPlaced(ui, d.Placements[i], gx, gy, cs, link && hover >= 0 && groups.Length == d.Placements.Count && groups[i].Intersect(groups[hover]).Any(), joined: joined);
        for (int i = 0; i < 4 && d.Stats.Mounts.Length > 0; i++)
        {
            float v = d.Stats.DisplayDps(i);
            if (v <= 0) continue;
            string s = $"{v:0}";
            var at = i switch { 0 => new Vector2(gx + area - 24, gy - 11), 1 => new(gx + area + 3, gy + area / 2 - 4), 2 => new(gx + area / 2 - 9, gy + area + 3), _ => new Vector2(gx - 1 - s.Length * 6, gy + area / 2 - 4) };
            ui.Text(at.X, at.Y, s, Pal.LRed);
        }
        return hover;
    }

    public static void PartTip(Ui ui, Design d, int part)
    {
        var p = d.Placements[part];
        var gun = d.Stats.Mounts.FirstOrDefault(g => g.Placement == part);
        ui.Tip($"{p.Def.Name}\n{Describe(p.Module)}" + (gun != null ? $"\nHere, with its passives: DPS {gun.Dps:0}, range {gun.Range:0.#}" : ""));
    }

    /// <summary>The figures of a design as a column of text. Returns the number of rows.</summary>
    /// <param name="purse">Marks the cost when this team cannot afford it.</param>
    public static int Figures(Ui ui, Design d, float x, float y, bool cost, Team? purse = null)
    {
        var s = d.Stats; bool any = d.Placements.Any(p => p.Def.Kind == ModuleKind.Body);
        int row = 0;
        void Line(string a, string b, Color? c = null) { ui.Text(x, y + row * 10, a, Pal.Grey); ui.Text(x + 54, y + row++ * 10, b, c ?? Pal.White); }
        Line("Body", any ? s.Body.ToString() : "none", any ? Pal.LCyan : Pal.LRed);
        Line("Health", $"{s.MaxHp:0}" + (s.MaxShield > 0 ? $" +{s.MaxShield:0}" : ""));
        Line("Speed", $"{s.Speed:0.0} turn {s.TurnRate:0.0}");
        Line("Weight", s.WeightLimit > 0 ? $"{s.Weight:0.#}/{s.WeightLimit:0}" : $"{s.Weight:0.#}", s.WeightLimit > 0 && s.Weight > s.WeightLimit ? Pal.LRed : null);
        if (cost) { Line("Cost", $"{s.Carbon}C {s.Silicon}Si", purse != null && (s.Carbon > purse.Carbon || s.Silicon > purse.Silicon) ? Pal.Yellow : null); Line("Cap", $"{s.Cap} time {s.BuildSeconds:0}s"); }
        // Guns by type and range, with passives applied.
        var guns = s.Mounts.GroupBy(g => (g.Def.DamageType, MathF.Round(g.Range, 1))).ToList();
        for (int i = 0; i < Math.Min(guns.Count, 3); i++)
            ui.Text(x, y + row++ * 10, i == 2 && guns.Count > 3 ? $"and {guns.Count - 2} more kinds" : $"{guns[i].Count()}x{Code(guns[i].First().Def)} {guns[i].Sum(g => g.Dps):0}dps rng {guns[i].Key.Item2:0.#}", Pal.Shot(guns[i].Key.DamageType));
        if (s.HealMax > 0) ui.Text(x, y + row++ * 10, $"Heals {s.HealRate:0}/s, {s.HealMax:0}", Pal.LGreen);
        if (s.BubbleMax > 0) ui.Text(x, y + row++ * 10, $"Bubble {s.BubbleMax:0}s rng {s.BubbleRadius:0.#}", Pal.LBlue);
        string extra = string.Join(" ", new[] { s.Stealth ? "Cloak" : "", s.DetectRange > 0 ? "Detector" : "", s.ReplicateSeconds > 0 ? "Copies" : "", s.Anchor ? "Anchor" : "", s.SightBonus > 0 ? $"Sight+{s.SightBonus:0}" : "" }.Where(e => e != ""));
        if (extra != "") ui.Text(x, y + row++ * 10, extra, Pal.LGreen);
        return row;
    }

    /// <summary>Picks up a module, for pictures.</summary>
    public void Hold(string id) => _held = m.My.Modules.Values.Select(o => o.Module).FirstOrDefault(x => x.Def.Id == id) ?? m.W.Give(m.My, id, 5);

    public void Auto()
    {
        var all = Available(); all.AddRange(_draft.Select(p => p.Module).Where(x => x.Def.Id != "body_hero"));
        List<Placement>? best = null; float score = 0;
        var hero = _editing == -1 ? _draft.First(p => p.Def.Id == "body_hero") : null;
        // Keep the chosen body if there is one.
        var chosen = hero?.Module ?? _draft.FirstOrDefault(p => p.Def.Kind == ModuleKind.Body)?.Module;
        foreach (var body in chosen != null ? [chosen] : all.Where(x => x.Def.Kind == ModuleKind.Body && x.Def.Body != BodyType.Structure).DistinctBy(x => x.Def.Id).ToList())
        {
            var b = DesignSearch.Best(all, body, _grid, 500, _grid switch { 4 => 9, 6 => 15, _ => 24 }, _rng, DesignSearch.Score, hero != null ? [hero] : null);
            if (b != null && DesignSearch.Score(new Design(_grid, b)) is var v && v > score) { score = v; best = b; }
        }
        if (best == null) { m.Hud.Say("Not enough modules for a design"); m.Sfx.Play("error"); return; }
        _draft.Clear(); _draft.AddRange(best); _held = null; _heldFrom = null;
    }

    void Pool(Ui ui, float x, float y, float right, float bottom)
    {
        string[] names = ["ALL", "BODY", "CONN", "GUN", "PASS"];
        for (int i = 0; i < 5; i++) if (ui.Button(new(x + i * 34, y - 1, 32, 13), names[i], on: _filter == i - 1)) { _filter = i - 1; _scroll = 0; }
        var list = Available().Where(p => _filter < 0 || (int)p.Def.Kind == _filter).ToList();
        float s = 38; int per = Math.Max(1, (int)((right - x) / s)), rows = (int)((bottom - y - 28) / s);
        if ((_held == null || m.Pad.Active) && (ui.Mouse.X > x || m.Pad.Active)) _scroll += ui.Wheel;
        _scroll = Math.Clamp(_scroll, 0, Math.Max(0, (list.Count + per - 1) / per - rows));
        for (int i = 0; i < rows * per; i++)
        {
            int k = i + _scroll * per;
            if (k >= list.Count) break;
            var r = new Rect2(x + i % per * s, y + 15 + i / per * s, s - 2, s - 2);
            var mod = list[k];
            if (ui.Button(r, "", tip: $"{mod.Def.Name}\n{Describe(mod)}")) { _held = mod; _heldFrom = null; _rot = 0; }
            Icon(ui, mod, r);
        }
        ui.Text(x, bottom - 9, $"{list.Count} available", Pal.Grey);
    }

    // ---------------------------------------------------------------- module pictures

    public static string Describe(Module x)
    {
        var d = x.Def;
        return d.Kind switch
        {
            ModuleKind.Connector => $"Connector, {x.Ports.Length} connection points. Passives affect every gun on the same connectors.\nParts join where two green squares meet.",
            ModuleKind.Weapon => $"{d.Desc}\nDPS {(d.Damage + d.Dot) / d.Cooldown:0}, range {d.Range:0.#}, weight {d.Weight:0.#}",
            ModuleKind.Body => $"{d.Desc}\nHealth {d.Hp:0}, speed {d.Speed:0.0}",
            _ => (d.Global ? "" : "All weapons on its connectors: ") + d.Desc,
        };
    }

    static string Code(ModuleDef d) => d.Kind switch
    {
        ModuleKind.Weapon => d.DamageType switch { DamageType.Flame => "FL", DamageType.Acid => "AC", DamageType.Ice => "IC", DamageType.Artillery => "HW", DamageType.Piercing => "RG", DamageType.Flak => "FK", _ => "CN" },
        ModuleKind.Passive => d.Effect switch
        {
            Effect.Multishot => "x2", Effect.Rate => "FR", Effect.Velocity => "VE", Effect.Range => "RN", Effect.Chain => "CH", Effect.Crit => "CR", Effect.Homing => "HO", Effect.Pierce => "PI",
            Effect.Crossfire => "XF", Effect.Shield => "SH", Effect.Servo => "SV", Effect.Stealth => "CL", Effect.Detect => "DE", Effect.Sight => "SE", Effect.Anchor => "AN", Effect.Medic => "ME", Effect.Bubble => "TB", _ => "RE",
        },
        ModuleKind.Body => d.Body switch { BodyType.Walking => d.Id == "body_hero" ? "HE" : "WA", BodyType.Driving => "RO", BodyType.Flying => "FY", _ => "BU" },
        _ => "",
    };

    static void DrawPort(Ui ui, Port q, float gx, float gy, float cs, Color colour)
    {
        float n = Math.Max(3, MathF.Floor(cs / 7));
        var c = new Vector2(gx + (q.Cell.X + 0.5f) * cs, gy + (q.Cell.Y + 0.5f) * cs);
        var (dx, dy) = q.Dir switch { 0 => (0, -1), 1 => (1, 0), 2 => (0, 1), _ => (-1, 0) };
        ui.Fill(new((c + new Vector2(dx, dy) * (cs / 2 - n / 2) - new Vector2(n, n) / 2).Round(), new(n, n)), colour);
    }

    /// <param name="joined">Connection points that meet another module: drawn bright. Open ones are dark green.</param>
    static void DrawPlaced(Ui ui, Placement p, float gx, float gy, float cs, bool linked, Color? edge = null, HashSet<Port>? joined = null)
    {
        var colour = Pal.Module(p.Def);
        var cells = p.Cells().ToList();
        foreach (var c in cells)
        {
            var r = new Rect2(gx + c.X * cs + 1, gy + c.Y * cs + 1, cs - 2, cs - 2);
            // Join cells of the same module.
            if (cells.Contains(c.Step(1))) r.Size += new Vector2(2, 0);
            if (cells.Contains(c.Step(2))) r.Size += new Vector2(0, 2);
            ui.Fill(r, p.Def.Kind == ModuleKind.Connector ? Pal.Dark : Pal.Black);
            var o = edge ?? (linked ? Pal.White : colour);
            float w = linked || edge != null ? 2 : 1, x0 = gx + c.X * cs + 1, y0 = gy + c.Y * cs + 1, l = cs - 2;
            if (!cells.Contains(c.Step(0))) ui.Fill(new(x0, y0, l, w), o);
            if (!cells.Contains(c.Step(1))) ui.Fill(new(x0 + l - w, y0, w, l), o);
            if (!cells.Contains(c.Step(2))) ui.Fill(new(x0, y0 + l - w, l, w), o);
            if (!cells.Contains(c.Step(3))) ui.Fill(new(x0, y0, w, l), o);
        }
        var f = cells[0]; var mid = new Vector2(gx + (f.X + 0.5f) * cs, gy + (f.Y + 0.5f) * cs);
        if (p.Def.Kind == ModuleKind.Weapon)
        {
            // Barrel toward the firing side.
            float len = cs * 0.42f, th = Math.Max(2, MathF.Floor(cs / 7));
            var (dx, dy) = p.Facing switch { 0 => (0, -1), 1 => (1, 0), 2 => (0, 1), _ => (-1, 0) };
            var a = mid + new Vector2(dx, dy) * cs * 0.18f; var b = mid + new Vector2(dx, dy) * (cs * 0.18f + len);
            ui.Fill(new Rect2(a, b - a).Abs().Grow(th / 2).Intersection(new Rect2(gx + f.X * cs - 2, gy + f.Y * cs - 2, cs + 4, cs + 4)), colour);
        }
        if (Code(p.Def) is { Length: > 0 } code) ui.Text(mid.X - 5, mid.Y - 3, code, p.Def.Kind == ModuleKind.Weapon ? Pal.White : colour);
        // Connection points. A module joins its neighbour where two of these meet.
        foreach (var q in p.Ports()) DrawPort(ui, q, gx, gy, cs, joined?.Contains(q) == true ? Pal.LGreen : Pal.Green);
    }

    /// <summary>Small picture of a module, fitted into a slot.</summary>
    public static void Icon(Ui ui, Module x, Rect2 r)
    {
        int w = x.Def.Shape[0].Length, h = x.Def.Shape.Length;
        float cs = MathF.Floor(Math.Min(r.Size.X - 4, r.Size.Y - 4) / Math.Max(Math.Max(w, h), 1.6f));
        DrawPlaced(ui, new Placement(x, 0, 0, 0), MathF.Floor(r.Position.X + (r.Size.X - w * cs) / 2), MathF.Floor(r.Position.Y + (r.Size.Y - h * cs) / 2), cs, false);
    }
}
