using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

namespace GunGrid.Game;

/// <summary>Runs the simulation, handles input and owns the screens.</summary>
public sealed partial class Main : Node3D
{
    public enum Mode { None, AttackMove, Place, Spawn, Sneak }

    public World W = null!;
    public WorldView? View;
    public Ui Ui = null!;
    public Sfx Sfx = null!;
    public Hud Hud = null!;
    public Chat Chat = null!;
    public DesignerPanel Designer = null!;
    public PlansPanel Plans = null!;
    public Pad Pad = null!;
    readonly List<Bot> _bots = [];
    double _acc;
    public bool Playing, Paused, SlowMo = true, ShopOpen, HelpOpen, EdgeScroll = true;
    public int Me = 0;
    public Team My => W.Teams[Me];
    public readonly SortedSet<int> Sel = [];
    public readonly Dictionary<int, HashSet<int>> Groups = [];
    public Mode Cursor;
    public string PlaceWhat = "";
    public int PlaceDesign, SpawnTeam;
    public Design? SpawnDesign;
    Vector2? _drag;
    ulong _lastClickAt, _lastGroupAt; int _lastClickId, _lastGroup;
    bool _panning, _miniDrag;
    public ulong Seed = 1;
    static readonly Dictionary<string, string> _args = [];
    public static string? Arg(string name) => _args.GetValueOrDefault(name);
    public UpdateMenu Updates = null!;

    public override void _Ready()
    {
        foreach (var a in OS.GetCmdlineUserArgs()) { var kv = a.TrimStart('-').Split('=', 2); _args[kv[0]] = kv.Length > 1 ? kv[1] : "1"; }
        // Numbers in logs must look the same on every computer, whatever its language.
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        if (_args.TryGetValue("bridge", out var port)) { new Bridge(int.TryParse(port, out int p) && p > 1 ? p : 7777).Run(); GetTree().Quit(); return; }

        Sfx = new Sfx(); AddChild(Sfx);
        Pad = new Pad(this);
        var layer = new CanvasLayer(); AddChild(layer);
        Ui = new Ui { Paint = Paint, Clicked = () => Sfx.Play("click"), Reword = Reword, Top = u => { Pad.Hints(u); if (Pad.Drives && !Pad.Wheel.IsOpen) u.Pointer(); } }; layer.AddChild(Ui);
        Net = new NetMenu(this); Updates = new UpdateMenu(this);
        Sharing = new Share(LogFolder(), _args.GetValueOrDefault("relay", ShareAddress.Relay));
        Hud = new Hud(this); Chat = new Chat(this); Designer = new DesignerPanel(this); Plans = new PlansPanel(this);
        GetWindow().MinSize = new(640, 360);
        Seed = (ulong)Time.GetUnixTimeFromSystem() % 100000;
        if (_args.ContainsKey("scene")) TestSetup();
        else { LoadSettings(); Updates.Started(); if (_shareData) Sharing.Send(); if (OnSteamDeck()) DisplayServer.WindowSetMode(DisplayServer.WindowMode.Fullscreen); }
    }

    // ---------------------------------------------------------------- settings

    public static readonly (string name, float boost, string tip)[] Levels =
        [("NORMAL", 1, "Both sides deal the same damage"), ("EASY", 1.25f, "Your side deals 25% more damage"), ("VERY EASY", 1.5f, "Your side deals 50% more damage")];
    public int Difficulty;
    sealed record Settings(int Difficulty = 0, bool EdgeScroll = true, bool SlowMo = true, bool Muted = false,
        int PadStyle = 0, float PadSpeed = 1, bool PadSlowWheel = true, bool PadRumble = true,
        string Name = "", int Port = GunGrid.Net.Session.DefaultPort, string JoinAddress = "", bool ShareData = false, bool FriendFoe = false);

    /// <summary>Beside the match logs' folder, for the same reason.</summary>
    static string SettingsFile => Path.Combine(Path.GetDirectoryName(LogFolder())!, "gungrid-settings.json");

    void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsFile) || System.Text.Json.JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) is not { } s) return;
            (Difficulty, EdgeScroll, SlowMo, Sfx.Muted) = (Math.Clamp(s.Difficulty, 0, Levels.Length - 1), s.EdgeScroll, s.SlowMo, s.Muted);
            (Pad.Style, Pad.Speed, Pad.SlowWheel, Pad.Rumble) = (Math.Clamp(s.PadStyle, 0, 3), Math.Clamp(s.PadSpeed, 0.5f, 2), s.PadSlowWheel, s.PadRumble);
            (Net.Name, Net.Port, Net.Address) = (NetMenu.Trim(s.Name, 12), s.Port is > 0 and < 65536 ? s.Port : Net.Port, NetMenu.Trim(s.JoinAddress, 40)); _shareData = s.ShareData; Hud.FriendFoe = s.FriendFoe;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { GD.Print("Settings not read: " + e.Message); }
    }

    public void SaveSettings()
    {
        if (_args.ContainsKey("scene")) return; // tests must not change the player's settings
        try { File.WriteAllText(SettingsFile, System.Text.Json.JsonSerializer.Serialize(new Settings(Difficulty, EdgeScroll, SlowMo, Sfx.Muted, Pad.Style, Pad.Speed, Pad.SlowWheel, Pad.Rumble, Net.Name, Net.Port, Net.Address, _shareData, Hud.FriendFoe))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { GD.Print("Settings not saved: " + e.Message); }
    }

    // ---------------------------------------------------------------- games

    MatchLog? _log; double _designing, _pausing; string? _scheme;

    /// <summary>
    /// Match logs go in playtests/ next to the build/ folder of the project, or beside the program when it was copied elsewhere.
    /// Never in Godot's user folder, which is on the system drive.
    /// </summary>
    static string LogFolder()
    {
        if (_args.TryGetValue("logs", out var asked)) return asked;
        if (OS.HasFeature("editor")) return Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", "playtests"));
        string beside = Path.GetDirectoryName(UpdateMenu.Program)!;
        for (var d = new DirectoryInfo(beside); d.Parent != null; d = d.Parent)
            if (d.Name == "build" && Directory.Exists(Path.Combine(d.Parent.FullName, "sim"))) return Path.Combine(d.Parent.FullName, "playtests");
        return Path.Combine(beside, "playtests");
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest || what == NotificationExitTree) { Net?.Leave(quitting: true); EndLog(); }
    }

    /// <param name="setup">Set for a match from a lobby; otherwise one against one at the chosen difficulty.</param>
    /// <param name="online">The lobby was a multiplayer one.</param>
    public void Start(bool arena, GunGrid.Net.MatchStart? setup = null, bool online = false)
    {
        EndLog();
        View?.QueueFree();
        _online = online; _cut = null; _setup = setup;
        Me = setup?.You ?? 0;
        Names = setup?.Players.Select(p => p.Name).ToArray() ?? ["Player", "AI"];
        _level = arena || setup != null ? 0 : Difficulty;
        W = new World(setup?.Options() ?? (!arena && _loadTest != null ? _loadTest : new() { Seed = Seed, Arena = arena, Players = [new(0, arena ? 1 : Levels[_level].boost), new(1, Human: false)] }));
        while (Names.Length < W.Teams.Length) Names = [.. Names, $"AI {Names.Length}"]; // --scene=load
        Pal.Use(W, Me, setup?.Players.Select(p => p.Colour).ToArray());
        View = new WorldView { ViewTeam = Me }; AddChild(View); View.Load(W);
        View.Reveal = arena;
        _bots.Clear(); _crew = arena || online ? null : new Crew(W); // online the host's session has them
        if (arena) GiveArenaModules();
        Sel.Clear(); Groups.Clear(); _idleSince.Clear(); Cursor = Mode.None; Paused = ShopOpen = false; _acc = 0;
        Designer.Reset(); Plans.Close(); Hud.Reset(); ResetAlerts();
        if (W.Find(My.BaseId) is { } b) View.Focus = b.Pos + (W.Teams.Length > 2 || W.Map.Size > 72 ? NVec.Normalize(new NVec(W.Map.Size / 2f) - b.Pos) * 4.2f : b.Pos.Y > b.Pos.X ? new NVec(3, -3) : new NVec(-3, 3)); // toward the middle of the map
        _heroGroup = 1;
        if (My.HeroId != 0) { Group(1).Add(My.HeroId); Select([My.HeroId]); }
        Playing = true;
        if (!arena && (!_args.ContainsKey("scene") || _args.ContainsKey("log")))
            _log = new MatchLog(W, LogFolder(), Names, setup?.When, setup == null ? new(Version, [Platform]) : new(Version, [.. setup.Players.Select(p => p.Platform)], online ? setup.Connection : null));
        _designing = _pausing = 0; _scheme = null;
        if (arena) Designer.Open();
    }

    int _level; // difficulty of the match being played
    WorldOptions? _loadTest; // --scene=load
    GunGrid.Net.MatchStart? _setup; Crew? _crew;
    /// <summary>Of every player, in their order.</summary>
    public string[] Names = ["Player", "AI"];
    /// <summary>More than two players, or a side of several.</summary>
    public bool Many => W.Teams.Length > 2;
    public bool Won => W.Winner == My.Side;

    void GiveArenaModules()
    {
        foreach (var d in ModuleDb.All.Where(m => m.Drop))
            for (int i = 0; i < d.Kind switch { ModuleKind.Weapon => 4, ModuleKind.Body => 2, _ => 2 }; i++) W.Give(My, d.Id, 5);
    }

    public void Send(Command c)
    {
        if (!Over && (My.Out || My.GaveUp)) { Hud.Say(My.Out ? "You are out. You can watch, or leave in the menu." : "You gave up. The AI plays on for you."); return; }
        c.Team = Me; if (_online) Net.Session?.Submit(c); else W.Submit(c);
    }

    public override void _Process(double delta)
    {
        Updates.Step();
        float dt = Scripted ? 1 / 60f : (float)Math.Min(delta, 0.1);
        if (Scripted) _scriptMs += 1000 / 60.0;
        Pad.Process(dt);
        Net.Process();
        if (!Playing || View == null) { HoldMouse(); StepScript(); return; }
        HoldMouse();
        Scroll(dt);
        TakeNotes(dt);
        if (!Paused) _giveUp = false;
        bool slow = !_online && (SlowMo && Designer.IsOpen || Pad.SlowWheel && Pad.Wheel.IsOpen), still = _online ? Net.Session?.PausedBy >= 0 || _cut != null : Paused;
        // A paused arena still processes orders, so designs can be built and placed.
        if (_online) RunOnline(dt);
        else if (!Paused)
        {
            _acc += dt * (slow ? 0.25 : 1);
            for (int n = 0; _acc >= World.Dt && n < 4; n++) { _acc -= World.Dt; Advance(); }
            if (_acc > World.Dt) _acc = 0;
        }
        Sel.RemoveWhere(id => W.Find(id) == null);
        View.Selected.Clear(); View.Selected.UnionWith(Sel);
        View.Ground.UpdateFog(My, View.Reveal);
        View.Frame(Math.Clamp((float)(_acc / World.Dt), 0, 1), still ? 0 : dt * (slow ? 0.25f : 1));
        Markers();
        View.EndFrame();
        TestTick(delta);
        StepScript();
    }

    void Advance()
    {
        long began = System.Diagnostics.Stopwatch.GetTimestamp();
        int before = W.Winner;
        foreach (var b in _bots) b.Step();
        _crew?.Step();
        W.Step();
        if (_log is { } log) { bool fine = log.Failure == null; log.Step(); if (fine && log.Failure != null) Hud.Say("Match log could not be saved: " + log.Failure); }
        if (_online) Net.Session?.EndTick(W);
        _lastAdvance = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
        foreach (var e in W.Entities)
            if (e.Kind == Kind.Worker && e.Team == Me && e.Order.Type is OrderType.Idle or OrderType.Hold) _idleSince.TryAdd(e.Id, W.Tick); else _idleSince.Remove(e.Id);
        View!.Consume(W.Events);
        foreach (var e in W.Events)
        {
            if (e.Type == EventType.Message) { if (e.Team == Me) { Hud.Say(e.Text!); if (e.Text!.Contains("not", StringComparison.OrdinalIgnoreCase)) Sfx.Play("error"); } continue; }
            if (e.Type == EventType.Deposit && e.Team == Me) Hud.Say("Banked: " + e.Text);
            if (e.Type == EventType.Pickup && e.Team == Me) Hud.Say("Picked up " + e.Text);
            if (e.Type == EventType.Produced && W.Find(e.Id) is { } u && u.Team == Me)
            {
                if (u.Kind == Kind.Hero) { if (_heroGroup > 0) Group(_heroGroup).Add(u.Id); }
                else if (u.BornGroup > 0) Group(u.BornGroup).Add(u.Id);
            }
            // A copy joins every control group its original is in.
            if (e.Type == EventType.Produced && e.Parent != 0 && e.Team == Me) foreach (var g in Groups.Values) if (g.Contains(e.Parent)) g.Add(e.Id);
            if (e.Type is EventType.Hit or EventType.Crit && e.Team != Me && W.Find(e.Id) is { } hurt && hurt.Team == Me) Alert(hurt);
            else if (e.Type is EventType.Hit or EventType.Crit && Many && W.Find(e.Id) is { IsBuilding: true } theirs && theirs.Team < World.Neutral && W.Allied(theirs.Team, Me) && !W.Allied(e.Team, Me)) AlertMate(theirs);
            if (e.Type is EventType.PlayerOut or EventType.PlayerLeft or EventType.Signal) { News(e); continue; }
            if (!View.EventVisible(e.A)) continue;
            float far = NVec.Distance(e.A, View.Focus), vol = -Math.Max(0, far - 10) * 0.9f;
            if (vol < -30) continue;
            string? s = e.Type switch
            {
                EventType.Shot => e.Damage.ToString().ToLowerInvariant(), EventType.Hit => "hit", EventType.Explosion => "blast", EventType.Death => "boom", EventType.Chain => "chain",
                EventType.Heal => "heal", EventType.Bubble => "bubble", EventType.Crit => "crit", EventType.Chest => "chest", EventType.Pickup or EventType.Deposit when e.Team == Me => "pickup", EventType.Built or EventType.Produced when e.Team == Me => "built", _ => null,
            };
            if (s != null) Sfx.Play(s, vol);
        }
        WatchForEnemies();
        if (Many) WatchBases();
        if (before < 0 && W.Winner >= 0) { Pad.Wheel.Close(); Designer.Close(); ShopOpen = false; Cursor = Mode.None; }
        if (before < 0 && W.Winner >= 0) Sfx.Play(Won ? "win" : "lose");
    }

    readonly Dictionary<int, int> _idleSince = [];
    /// <summary>Workers with nothing to do. A moment's pause between two trips does not count.</summary>
    public List<Entity> IdleWorkers => [.. W.Entities.Where(e => _idleSince.TryGetValue(e.Id, out int since) && W.Tick - since > 45)];
    public void SelectIdle()
    {
        var idle = IdleWorkers;
        if (idle.Count == 0) { Hud.Say("No idle workers"); return; }
        if (Sel.SetEquals(idle.Select(e => e.Id))) Centre(idle.Take(1)); // again: go there
        Select(idle.Select(e => e.Id));
    }

    int _heroGroup = 1; // the hero has a new id after every return

    /// <summary>
    /// Puts units into a control group. Group 1 is the main army, which new units and the hero join on their own: units leave it
    /// for another group, and leave the others when they come back, so that an order to the army does not call off a raid.
    /// </summary>
    public void Assign(IEnumerable<int> units, int n, bool add)
    {
        int[] ids = [.. units];
        if (!add) Group(n).Clear();
        Group(n).UnionWith(ids);
        Send(new() { Type = CommandType.Group, Units = ids, Arg = n, Target = add ? 1 : 0 }); // the rules let members help each other
        foreach (var (k, g) in Groups) if (k != n && (n == 1 || k == 1)) g.ExceptWith(ids);
        if (My.HeroId != 0) _heroGroup = Groups.Where(g => g.Value.Contains(My.HeroId)).Select(g => g.Key).DefaultIfEmpty(0).Min();
    }

    public HashSet<int> Group(int n) { if (!Groups.TryGetValue(n, out var g)) Groups[n] = g = []; return g; }
    public IEnumerable<Entity> Selected => Sel.Select(W.Find).OfType<Entity>();
    public void Select(IEnumerable<int> ids, bool add = false) { if (!add) Sel.Clear(); Sel.UnionWith(ids); }

    // ---------------------------------------------------------------- camera and markers

    const int EdgeZone = 6;

    /// <summary>
    /// Keeps the pointer inside the window during play, so it can rest on the edge to scroll. Without this it slips out of a
    /// window before the edge registers. It is let go for menus, the designer and whenever the window loses focus.
    /// </summary>
    bool Holding => EdgeScroll && Playing && !Paused && !Designer.IsOpen && !Over && (_args.ContainsKey("scene") ? _edgeTest : GetWindow().HasFocus());
    bool _edgeTest;

    // ---- for the controller
    public bool Testing => _args.ContainsKey("scene");
    /// <summary>The interface tests count frames, not time, so a slow or busy computer gives the same result.</summary>
    static bool Scripted => _args.GetValueOrDefault("scene") is "ui" or "pad";
    static double _scriptMs;
    /// <summary>Milliseconds for double clicks and taps.</summary>
    public static ulong Now => Scripted ? (ulong)_scriptMs : Time.GetTicksMsec();
    public bool HasFocus => Testing || GetWindow().HasFocus();
    /// <summary>A match is on and no screen covers it.</summary>
    public bool InWorld => Playing && View != null && !Designer.IsOpen && !Plans.IsOpen && !Over && (!Paused || W.Options.Arena && !_pauseShown);
    bool _pauseShown;
    public void DropBox() => _drag = null;
    public void ToggleShop() { if (!W.Options.Arena) ShopOpen = !ShopOpen; }
    public void ToggleSlowMo() { if (_online) { Hud.Say("No slow-mo against other players"); return; } SlowMo = !SlowMo; SaveSettings(); Hud.Say(SlowMo ? "Slow-mo in designer: on" : "Slow-mo in designer: off"); }

    /// <summary>One step back out of whatever is open; with nothing open, drops the selection.</summary>
    public void Back()
    {
        if (Chat.Back()) return;
        if (!Playing) { if (Updates.IsOpen) Updates.Back(); else if (Net.IsOpen) Net.Back(); else if (_dataOpen) _dataOpen = false; else _settingsOpen = HelpOpen = false; return; }
        if (Plans.IsOpen) Plans.Close();
        else if (Designer.IsOpen) Designer.OnKey(Key.Escape);
        else if (Cursor != Mode.None) Cursor = Mode.None;
        else if (HelpOpen) HelpOpen = false;
        else if (Paused) Paused = false;
        else if (ShopOpen) ShopOpen = false;
        else Sel.Clear();
    }

    static readonly System.Text.RegularExpressions.Regex KeyHints = new(@"^\[\w+\] |,? ?\((G|B|T|Esc|F4|Enter|G or Esc)\)| \(F4\)", System.Text.RegularExpressions.RegexOptions.Compiled);
    /// <summary>Takes keyboard keys out of a text while a controller is in use.</summary>
    string Reword(string s) => Pad.Active ? KeyHints.Replace(s, "") : s;
    void HoldMouse()
    {
        if (_args.ContainsKey("scene")) return; // tests must not catch the real pointer
        var want = Pad.Drives ? Holding ? Input.MouseModeEnum.ConfinedHidden : Input.MouseModeEnum.Hidden : Holding ? Input.MouseModeEnum.Confined : Input.MouseModeEnum.Visible;
        if (Input.MouseMode != want) Input.MouseMode = want;
    }

    void Scroll(float dt)
    {
        var v = Vector2.Zero;
        if (!Designer.IsOpen)
        {
            if (Input.IsKeyPressed(Key.Left)) v.X--; if (Input.IsKeyPressed(Key.Right)) v.X++;
            if (Input.IsKeyPressed(Key.Up)) v.Y--; if (Input.IsKeyPressed(Key.Down)) v.Y++;
            var size = Ui.Size;
            if (Holding && _drag == null && !_miniDrag && !Pad.Drives)
            {
                float z = Ui.Hovering ? 2 : EdgeZone; // narrower over panels, so their buttons can be reached
                if (Ui.Mouse.X < z) v.X--; if (Ui.Mouse.X >= size.X - z) v.X++;
                if (Ui.Mouse.Y < z) v.Y--; if (Ui.Mouse.Y >= size.Y - z) v.Y++;
            }
        }
        if (v != Vector2.Zero) View!.Pan(v.Normalized() * 420 * dt);
    }

    void Markers()
    {
        int ranged = 0;
        foreach (var e in Selected)
        {
            if (e.Team != Me) continue;
            if (e.IsBuilding && e.Rally is { } r) View!.Marker(r, 0.35f, Pal.LGreen);
            if (e.Mounts.Length > 0 && ranged++ < 4) View!.Circle(e.Pos, e.Mounts.Max(g => g.Range), Pal.Grey);
            if (e.Mobile && e.Kind != Kind.Worker && e.Order.Type == OrderType.Hold) View!.Marker(e.Pos, e.Radius + 0.35f, Pal.White);
            if (e.Mobile && e.Order.Type is OrderType.Move or OrderType.AttackMove or OrderType.Sneak && !e.Order.Arrived) View!.Marker(e.Order.Pos, 0.15f, e.Order.Type switch { OrderType.Move => Pal.LGreen, OrderType.Sneak => Pal.LCyan, _ => Pal.LRed });
        }
        foreach (var (at, until, c) in _pings) { float left = (float)(until - Time.GetTicksMsec()) / 400f; if (left > 0) View!.Marker(at, 0.15f + left * 0.5f, c); }
        _pings.RemoveAll(p => p.until <= Time.GetTicksMsec());
        View!.Ghost(null, default);
        foreach (var e in W.Entities)
        {
            if (e.Kind != Kind.Worker || e.Team != Me) continue;
            foreach (var o in e.Queue.Prepend(e.Order))
                if (o.Type == OrderType.Build && o.Target == 0) { View.Plan(BuildingMesh(o.Build, o.DesignId), o.Pos); View.Marker(o.Pos, World.BuildSize(o.Build) * 0.72f, Pal.Yellow); }
        }
        PlaceWhy = null;
        if (Cursor is Mode.Place or Mode.Spawn && !Ui.Hovering)
        {
            var at = View.GroundAt(Ui.Mouse);
            if (Cursor == Mode.Spawn && SpawnDesign != null) { View.Ghost(View.Models.Preview(SpawnDesign, SpawnTeam), at); return; }
            int size = World.BuildSize(PlaceWhat);
            at = Snap(at, size);
            PlaceWhy = W.BuildProblem(Me, PlaceWhat, at);
            View.Ghost(BuildingMesh(PlaceWhat, PlaceDesign), at);
            View.Marker(at, size * 0.72f, PlaceWhy == null ? Pal.LGreen : Pal.LRed);
            if (PlaceWhat == "turret" && My.Designs.TryGetValue(PlaceDesign, out var gun)) View.Circle(at, gun.Stats.MaxRange, Pal.Grey);
        }
    }

    /// <summary>Why the building under the pointer cannot go there, or null.</summary>
    public string? PlaceWhy;
    Mesh BuildingMesh(string what, int design) => what == "turret" && My.Designs.TryGetValue(design, out var d) ? View!.Models.Preview(d, Me) : View!.Models.Named(what, Me);

    readonly List<(NVec at, ulong until, Color c)> _pings = [];
    void Ping(NVec at, Color c) => _pings.Add((at, Time.GetTicksMsec() + 400, c));

    static NVec Snap(NVec p, int size) => size % 2 == 1 ? new(MathF.Floor(p.X) + 0.5f, MathF.Floor(p.Y) + 0.5f) : new(MathF.Round(p.X), MathF.Round(p.Y));

    // ---------------------------------------------------------------- input

    public override void _Input(InputEvent ev)
    {
        if (Ui == null) return;
        // A test hears only its own mouse and keys, not those of somebody using the computer meanwhile.
        if (_script != null && !Pad.Feeding && ev.Device != Pad.TestDevice) return;
        if (ev is InputEventJoypadButton or InputEventJoypadMotion) { Pad.Feed(ev); return; }
        if (!Pad.Feeding && Pad.Other(ev)) return;
        if (Chat.Take(ev)) return;
        Ui.Feed(ev);
        if (!Playing || View == null) { if (ev is InputEventKey { Pressed: true } typed) { if (typed.Keycode == Key.F11) { if (!typed.Echo) Borderless(); } else if (typed.Keycode == Key.Escape && !Net.IsOpen) { if (!typed.Echo) Back(); } else Net.OnKey(typed); } return; }
        if (ev is InputEventKey { Pressed: true, Echo: false } k) { OnKey(k); return; }
        if (ev is InputEventMouseMotion m)
        {
            if (_panning) View.Pan(-m.Relative);
            if (_miniDrag && Hud.MinimapPoint(m.Position) is { } mp) View.Focus = mp;
        }
        if (ev is not InputEventMouseButton b) return;
        var pos = b.Position;
        if (b.ButtonIndex == MouseButton.Middle) { _panning = b.Pressed; return; }
        if (b.ButtonIndex == MouseButton.Left && !b.Pressed)
        {
            _miniDrag = false;
            if (_drag is { } start) { _drag = null; EndDrag(start, pos, b); }
            return;
        }
        if (!b.Pressed) return;
        if (Hud.MinimapPoint(pos) is { } spot && !Designer.IsOpen)
        {
            if (b.ButtonIndex == MouseButton.Left) { if (Cursor is Mode.AttackMove or Mode.Sneak) { Order(Cursor == Mode.Sneak ? CommandType.Sneak : CommandType.AttackMove, spot, b.ShiftPressed); if (!b.ShiftPressed) Cursor = Mode.None; } else { _miniDrag = true; View.Focus = spot; } }
            if (b.ButtonIndex == MouseButton.Right) Order(CommandType.Move, spot, b.ShiftPressed);
            return;
        }
        if (Ui.Hovering || Designer.IsOpen) return;
        if (b.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            View.ViewHeight = Math.Clamp(View.ViewHeight + (b.ButtonIndex == MouseButton.WheelUp ? -1 : 1), 9, 22);
            return;
        }
        var ground = View.GroundAt(pos);
        if (b.ButtonIndex == MouseButton.Left)
        {
            switch (Cursor)
            {
                case Mode.AttackMove:
                    if (Pick(pos) is { } foe && foe.Team != Me && foe.Targetable) { Send(new() { Type = CommandType.Attack, Units = [.. Sel], Target = foe.Id, Queue = b.ShiftPressed }); Ping(foe.Pos, Pal.LRed); }
                    else Order(CommandType.AttackMove, ground, b.ShiftPressed);
                    if (!b.ShiftPressed) Cursor = Mode.None;
                    return;
                case Mode.Sneak:
                    Order(CommandType.Sneak, ground, b.ShiftPressed);
                    if (!b.ShiftPressed) Cursor = Mode.None;
                    return;
                case Mode.Place:
                    var at = Snap(ground, World.BuildSize(PlaceWhat));
                    if (W.BuildProblem(Me, PlaceWhat, at) is { } why) { Hud.Say(why); Sfx.Play("error"); return; }
                    // The simulation picks the least busy worker, so Shift-clicks are shared out.
                    int[] crew = [.. Selected.Where(e => e.Kind == Kind.Worker && e.Team == Me).Select(e => e.Id)];
                    if (crew.Length > 0) { Send(new() { Type = CommandType.Build, Units = crew, Text = PlaceWhat, Arg = PlaceDesign, X = at.X, Y = at.Y, Queue = b.ShiftPressed }); Sfx.Play("place"); Ping(at, Pal.LGreen); }
                    if (!b.ShiftPressed) Cursor = Mode.None;
                    return;
                case Mode.Spawn when SpawnDesign != null:
                    var spawned = W.SpawnUnit(SpawnTeam, SpawnDesign, ground, SpawnTeam == 0 ? -0.78f : 2.3f);
                    if (SpawnTeam == Me) Assign([spawned.Id], 1, true); else spawned.Groups = 1 << 1;
                    Sfx.Play("place");
                    if (!b.ShiftPressed) Cursor = Mode.None;
                    return;
            }
            _drag = pos;
        }
        else if (b.ButtonIndex == MouseButton.Right)
        {
            if (Cursor != Mode.None) { Cursor = Mode.None; return; }
            SmartOrder(pos, ground, b.ShiftPressed);
        }
    }

    public Entity? Pick(Vector2 at)
    {
        Entity? best = null; float score = float.MaxValue;
        foreach (var e in W.Entities)
        {
            if (!View!.Shown(e)) continue;
            float r = Math.Max(9, (e.Footprint > 0 ? e.Footprint * 0.62f : e.Radius + 0.1f) * View.PixelsPerUnit);
            float d = View.ScreenOf(e, e.Footprint > 0 ? 0.5f : 0.3f).DistanceTo(at);
            if (d > r) continue;
            d = d / r + (e.IsBuilding ? 0.6f : 0);
            if (d < score) { score = d; best = e; }
        }
        return best;
    }

    void EndDrag(Vector2 a, Vector2 b, InputEventMouseButton ev)
    {
        if (a.DistanceTo(b) < 5)
        {
            var e = Pick(b);
            if (e == null) { if (!ev.ShiftPressed) Sel.Clear(); return; }
            bool twice = e.Id == _lastClickId && Now - _lastClickAt < 350;
            _lastClickId = e.Id; _lastClickAt = Now;
            if ((twice || ev.CtrlPressed) && e.Team == Me)
            {
                var screen = new Rect2(Vector2.Zero, Ui.Size);
                Select(W.Entities.Where(o => o.Team == Me && Same(o, e) && screen.HasPoint(View!.ScreenOf(o))).Select(o => o.Id), ev.ShiftPressed);
                return;
            }
            if (ev.ShiftPressed && e.Team == Me && !Selected.Any(s => s.Team != Me)) { if (!Sel.Remove(e.Id)) Sel.Add(e.Id); }
            else Select([e.Id]);
            return;
        }
        var box = new Rect2(a, b - a).Abs();
        var inside = W.Entities.Where(e => e.Team == Me && box.HasPoint(View!.ScreenOf(e))).ToList();
        // Prefer fighters, then workers, then buildings.
        var pick = inside.Where(e => e.Kind is Kind.Unit or Kind.Hero).ToList();
        if (pick.Count == 0) pick = [.. inside.Where(e => e.Kind == Kind.Worker)];
        if (pick.Count == 0) pick = inside;
        if (pick.Count > 0 || !ev.ShiftPressed) Select(pick.Select(e => e.Id), ev.ShiftPressed);
    }

    static bool Same(Entity a, Entity b) => a.Kind == b.Kind && (a.Design?.Id ?? 0) == (b.Design?.Id ?? 0) && (a.Kind != Kind.Factory || a.Tier == b.Tier);

    void Order(CommandType t, NVec at, bool queue)
    {
        var mine = Selected.Where(e => e.Team == Me).ToList();
        if (mine.Count == 0) return;
        if (mine.All(e => e.IsBuilding)) { Send(new() { Type = CommandType.Rally, Units = [.. Sel], X = at.X, Y = at.Y }); Ping(at, Pal.LGreen); return; }
        Send(new() { Type = t, Units = [.. Sel], X = at.X, Y = at.Y, Queue = queue });
        Ping(at, t switch { CommandType.Move => Pal.LGreen, CommandType.Sneak => Pal.LCyan, _ => Pal.LRed });
        Sfx.Play("order");
    }

    void SmartOrder(Vector2 screen, NVec ground, bool queue)
    {
        var e = Pick(screen);
        int[] ids = [.. Sel];
        var mine = Selected.Where(s => s.Team == Me).ToList();
        if (mine.Count == 0) return;
        bool workers = mine.Any(s => s.Kind == Kind.Worker);
        Command? c = e switch
        {
            { Targetable: true } when e.Team != Me => new() { Type = CommandType.Attack, Units = ids, Target = e.Id, Queue = queue },
            { Kind: Kind.Resource } when workers => new() { Type = CommandType.Gather, Units = ids, Target = e.Id, Queue = queue },
            { Kind: Kind.Chest } when !workers => new() { Type = CommandType.OpenChest, Units = ids, Target = e.Id, Queue = queue },
            { Kind: Kind.Item } when !workers => new() { Type = CommandType.Pickup, Units = ids, Target = e.Id, Queue = queue },
            { Done: false } when e.Team == Me && workers => new() { Type = CommandType.Build, Units = ids, Text = "depot", Target = e.Id, Queue = queue },
            _ => null,
        };
        if (c == null) { Order(CommandType.Move, ground, queue); return; }
        Send(c); Ping(e!.Pos, c.Type == CommandType.Attack ? Pal.LRed : Pal.LGreen); Sfx.Play("order");
    }

    void OnKey(InputEventKey k)
    {
        var key = k.PhysicalKeycode == Key.None ? k.Keycode : k.PhysicalKeycode;
        if (Plans.IsOpen) { if (key == Key.Escape) Plans.Close(); else if (key == Key.F11) Borderless(); return; }
        if (Designer.IsOpen && Designer.OnKey(key)) return;
        if (key is >= Key.Key0 and <= Key.Key9)
        {
            int n = key == Key.Key0 ? 10 : (int)(key - Key.Key0);
            if (k.CtrlPressed || k.ShiftPressed) { Assign(Selected.Where(e => e.Team == Me).Select(e => e.Id), n, k.ShiftPressed); return; }
            Group(n).RemoveWhere(id => W.Find(id) == null);
            if (Group(n).Count == 0) return;
            bool twice = _lastGroup == n && Now - _lastGroupAt < 350;
            (_lastGroup, _lastGroupAt) = (n, Now);
            Select(Group(n));
            if (twice) Centre(Selected);
            return;
        }
        switch (key)
        {
            case Key.Escape:
                if (Cursor != Mode.None) Cursor = Mode.None;
                else if (HelpOpen) HelpOpen = false;
                else if (ShopOpen) ShopOpen = false;
                else Paused = !Paused;
                return;
            case Key.P: if (_online) PauseMatch(); else Paused = !Paused; return;
            case Key.G: if (!Over) Designer.Open(); return;
            case Key.B: ShopOpen = !ShopOpen; return;
            case Key.T: ToggleSlowMo(); return;
            case Key.M: Sfx.Muted = !Sfx.Muted; SaveSettings(); return;
            case Key.F1: case Key.Space: if (My.HeroId != 0) { Select([My.HeroId]); if (key == Key.Space || k.ShiftPressed) Centre(Selected); } return;
            case Key.F2: Select(W.Entities.Where(e => e.Team == Me && e.Kind == Kind.Unit).Select(e => e.Id)); return;
            case Key.F4: SelectIdle(); return;
            case Key.Tab: GoToAlert(); return;
            case Key.F11: Borderless(); return;
            case Key.F3: Select(W.Entities.Where(e => e.Team == Me && e.Kind == Kind.Factory).Select(e => e.Id)); return;
        }
        Hud.Hotkey(key);
    }

    /// <summary>Steam sets the variable for games it starts; the board name (LCD and OLED model) covers a start from the desktop.</summary>
    public static bool OnSteamDeck()
    {
        if (!OperatingSystem.IsLinux()) return false;
        if (System.Environment.GetEnvironmentVariable("SteamDeck") == "1") return true;
        try { return File.ReadAllText("/sys/class/dmi/id/product_name").Trim() is "Jupiter" or "Galileo"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static void Borderless()
    {
        bool full = DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Fullscreen;
        DisplayServer.WindowSetMode(full ? DisplayServer.WindowMode.Windowed : DisplayServer.WindowMode.Fullscreen);
    }

    public void Centre(IEnumerable<Entity> es)
    {
        var l = es.ToList();
        if (l.Count > 0) View!.Focus = l.Aggregate(NVec.Zero, (s, e) => s + e.Pos) / l.Count;
    }

    // ---------------------------------------------------------------- screens

    void Paint(Ui ui)
    {
        if (!Playing) { Menu(ui); return; }
        if (_drag is { } a && a.DistanceTo(ui.Mouse) >= 5) ui.Box(new Rect2(a, ui.Mouse - a).Abs(), Pal.LGreen);
        Hud.Draw(ui);
        Designer.Draw(ui);
        if (Plans.IsOpen) Plans.Draw(ui);
        else if (Over) EndScreen(ui);
        else if (_pauseShown = Paused && !Designer.IsOpen) PauseScreen(ui);
        if (_online && !Over) NetState(ui);
        Chat.Draw(ui);
        Pad.Wheel.Draw(ui);
    }

    static readonly string Help =
        "GOAL  Destroy the main base of every enemy.\n\n" +
        "Left click / drag  select    Double or Ctrl-click  same type\n" +
        "Right click  move, attack, gather, open, pick up, rally\n" +
        "Shift  queue orders and buildings, or add to selection\n" +
        "Ctrl+1-9  set group    1-9  select    twice  jump there\n" +
        "Arrows, screen edge, middle drag  scroll    Wheel  zoom\n\n" +
        "G  design units    B  shop    T  slow-mo in designer\n" +
        "Space  hero   F2  army   F3  factories   F4  idle workers\n" +
        "A  attack-move    R  retreat    Q  sneak (cloaked units)\n" +
        "S  stop    D  hold: stand and fire, never chase\n" +
        "Tab  go to the last warning    P  pause    F11  full screen\n" +
        "H  quick messages    Enter  write    Shift+Enter  to all\n\n" +
        "1. Workers gather on their own. Build a factory (W).\n" +
        "2. Press G and design a unit from your modules.\n" +
        "3. Send the hero to guarded chests, then bring loot home.\n" +
        "4. Upgrade the factory (V) for bigger grids and faster work.\n" +
        "5. Four workers fit on a node. Build depots at new ones.";

    /// <summary>The same for a controller, with its own names for the buttons.</summary>
    string PadHelp()
    {
        string N(Btn b) => Pad.Name(b);
        string Row(string a, string b, string c, string d) => $"{a,-12}{b,-21}{c,-14}{d}\n";
        return "GOAL  Destroy the main base of every enemy.\n\n" +
            Row(N(Btn.A), "select, twice: type", "Left st.", "pointer") +
            Row("Hold " + N(Btn.A), "select with a box", "Right st.", "scroll") +
            Row(N(Btn.X), "move, attack, use", N(Btn.LT) + " + stick", "zoom") +
            Row(N(Btn.Y), "attack-move", "D-pad up", "hero") +
            Row(N(Btn.B), "back, deselect", "down", "idle workers") +
            Row(N(Btn.LB) + ", " + N(Btn.RB), "all, visible army", "left", "base, factories") +
            Row(N(Btn.RT), "command wheel", "right", "last warning") +
            Row(N(Btn.LT), "add, queue, several", N(Btn.View), "designer") +
            Row($"{N(Btn.LT)} + {N(Btn.RT)}", "group wheel", $"{N(Btn.LT)} + {N(Btn.View)}", "shop") +
            Row("Press left stick", " quick messages, chat", "", "") + "\n" +
            Help[Help.IndexOf("1. Workers", StringComparison.Ordinal)..].Replace(" (W)", "").Replace("Press G and design", "Design").Replace(" (V)", "");
    }
    string HelpText => Pad.Active ? PadHelp() : Help;

    bool _settingsOpen, _giveUp;

    void Menu(Ui ui)
    {
        float cx = ui.Size.X / 2, y = 60;
        ui.Fill(new(0, 0, ui.Size.X, ui.Size.Y), Pal.Black);
        ui.DrawSetTransform(new(cx - 7 * 24 / 2f, y), 0, new(4, 4)); ui.Text(0, 0, "GUNGRID", Pal.LCyan); ui.DrawSetTransform(Vector2.Zero);
        ui.Text(cx - 28 * 3, y + 38, "Build it. Break it. Loot it.", Pal.Yellow);
        if (_dataOpen) { DataScreen(ui); return; }
        if (_settingsOpen)
        {
            ui.Panel(new(cx - 130, 114, 260, 228)); ui.Text(cx - 118, 122, "DIFFICULTY, from the next match on", Pal.Grey);
            for (int i = 0; i < Levels.Length; i++)
                if (ui.Button(new(cx - 119 + i * 80, 134, 78, 18), Levels[i].name, on: Difficulty == i, tip: Levels[i].tip)) { Difficulty = i; SaveSettings(); }
            ui.Text(cx - 118, 157, Levels[Difficulty].tip, Pal.LGreen);
            bool Switch(float at, string what, bool on, string tip) => ui.Button(new(cx - 119, at, 238, 15), $"{what}: {(on ? "ON" : "OFF")}", on: on, tip: tip);
            if (Switch(176, "SCROLL AT SCREEN EDGE", EdgeScroll, "Also keeps the pointer inside the window while you play")) { EdgeScroll = !EdgeScroll; SaveSettings(); }
            if (Switch(194, "SLOW-MO IN DESIGNER", SlowMo, "The match runs at a quarter of its speed while you design (T)")) { SlowMo = !SlowMo; SaveSettings(); }
            if (Switch(212, "SOUND", !Sfx.Muted, "Also with M during a match")) { Sfx.Muted = !Sfx.Muted; SaveSettings(); }
            ui.Text(cx - 118, 231, "CONTROLLER", Pal.Grey);
            string[] styles = ["AUTO", "XBOX", "PS5", "STEAM DECK"];
            if (ui.Button(new(cx - 119, 241, 118, 15), $"SHOW: {styles[Pad.Style]}", tip: "Whose buttons to show. Auto follows the controller in use.")) { Pad.Style = (Pad.Style + 1) % styles.Length; SaveSettings(); }
            if (ui.Button(new(cx + 1, 241, 118, 15), $"POINTER: {Pad.Speed * 100:0}%", tip: "How fast the stick moves the pointer")) { Pad.Speed = Pad.Speed >= 1.99f ? 0.5f : Pad.Speed + 0.25f; SaveSettings(); }
            if (Switch(259, "SLOW-MO IN WHEELS", Pad.SlowWheel, "The match runs at a quarter of its speed while a command wheel is open")) { Pad.SlowWheel = !Pad.SlowWheel; SaveSettings(); }
            if (Switch(277, "RUMBLE", Pad.Rumble, "A short buzz when you are attacked out of view")) { Pad.Rumble = !Pad.Rumble; SaveSettings(); }
            if (ui.Button(new(cx - 119, 295, 238, 15), $"PLAY DATA... (sharing {(_shareData && Sharing.Possible ? "ON" : "OFF")})", tip: "The match logs: where they are, and sending them to the developer")) _dataOpen = true;
            if (ui.Button(new(cx - 40, 318, 80, 18), "BACK")) _settingsOpen = false;
            return;
        }
        if (Updates.IsOpen) { Updates.Draw(ui); return; }
        if (Net.IsOpen) { Net.Draw(ui); Chat.Draw(ui); if (Net.InLobby) Pad.Wheel.Draw(ui); return; }
        if (HelpOpen)
        {
            ui.Panel(new(cx - 200, 114, 400, 190)); ui.Text(cx - 190, 120, HelpText, Pal.White);
            if (ui.Button(new(cx - 40, 308, 80, 18), "BACK")) HelpOpen = false;
            return;
        }
        float at = 128;
        bool Item(string label, string? tip = null, Color? c = null) { var hit = ui.Button(new(cx - 80, at, 160, 22), label, tip: tip, colour: c); at += 25; return hit; }
        if (Item("SKIRMISH VS AI", "One against one, at the difficulty in the settings", Pal.LCyan)) Start(false);
        if (Item("TEAMS AND FREE-FOR-ALL", "Up to four players: AI team mates, AI opponents, your own setup", Pal.LCyan)) Net.OpenSolo();
        if (Item("MULTIPLAYER", "Play against someone on your network or over the internet", Pal.LCyan)) Net.Open();
        if (Item("DESIGN ARENA", "Every module unlocked. Design units and fight them right away.")) Start(true);
        if (Item("HOW TO PLAY")) HelpOpen = true;
        if (Item("SETTINGS")) _settingsOpen = true;
        if (Item("CHECK FOR UPDATES", "Asks GitHub whether there is a newer version. You decide whether to install it.")) Updates.Open();
        if (Item("QUIT")) GetTree().Quit();
        ui.Text(cx - 80, at + 6, $"Seed {Seed}", Pal.Grey);
        if (ui.Button(new(cx + 40, at + 2, 40, 15), "ROLL")) Seed = (ulong)GD.RandRange(1, 99999);
        ui.Text(4, ui.Size.Y - 10, $"Prototype {Version}", Pal.Dark);
    }

    void PauseScreen(Ui ui)
    {
        float cx = ui.Size.X / 2;
        ui.Panel(new(cx - 200, 24, 400, 252), Pal.LCyan);
        ui.Text(cx - (_online ? 12 : 18), 29, _online ? "MENU" : "PAUSED", Pal.LCyan); ui.Text(cx - 190, 40, HelpText, Pal.White);
        if (ui.Button(new(cx - 130, 232, 260, 15), EdgeScroll ? "SCROLL AT SCREEN EDGE: ON" : "SCROLL AT SCREEN EDGE: OFF", on: EdgeScroll, tip: "Also keeps the pointer inside the window while you play")) { EdgeScroll = !EdgeScroll; SaveSettings(); }
        bool match = !W.Options.Arena;
        float x = cx - (match ? 175 : 130);
        bool held = Net.Session?.PausedBy >= 0;
        bool Next(string label, string? tip = null, Color? c = null) { var hit = ui.Button(new(x, 252, 80, 18), label, tip: tip, colour: c); x += 90; return hit; }
        if (Next(_online ? "CLOSE" : "RESUME")) Paused = false;
        // Carried out as an order, so time has to run again; the log then has a proper end.
        if (match && Next(_giveUp ? "REALLY?" : "SURRENDER", Many && W.Teams.Any(t => t.Index != Me && t.Human && !t.GaveUp && !t.Out && W.Allied(t.Index, Me)) ? "The AI plays on for you. Your side gives up once every person on it has." : "Give up. Saves the match log and shows the result and everybody's plans.", Pal.LRed)) { if (_giveUp) { Send(new() { Type = CommandType.Surrender }); Paused = false; } else _giveUp = true; }
        if (_online) { if (Next(held ? "GO ON" : "PAUSE", $"Stops the match for everybody. Anybody can go on. {Net.Session?.PausesLeft(Me)} pauses left. (P)")) PauseMatch(); }
        else if (Next("RESTART")) { Start(W.Options.Arena, _setup); return; }
        if (Next(_online ? "LEAVE" : "MENU", _online ? Net.Session?.IsHost == true ? "You host: this ends the match for everybody" : Many ? "The AI plays on for you" : "Ends the match and tells the other player" : null)) { Leave(); return; }
        if (Chat.Others.ToList() is not { Count: > 0 } others) return;
        ui.Panel(new(cx - 200, 279, 400, 20), Pal.LCyan); ui.Text(cx - 190, 285, "MUTE", Pal.Grey);
        for (int i = 0; i < others.Count; i++)
        {
            var (id, team) = others[i];
            if (ui.Button(new(cx - 155 + i * 95, 281, 90, 16), Names[team], on: Chat.Muted(id), tip: "Hides everything this player writes", colour: Pal.Team(team))) Chat.Mute(id);
        }
    }

    void EndScreen(Ui ui)
    {
        float cx = ui.Size.X / 2;
        if (Many) ui.Panel(new(cx - 190, 80, 380, 146), _cut != null ? Pal.Yellow : Won ? Pal.LGreen : Pal.LRed);
        else ui.Panel(new(cx - 130, 80, 260, 146), _cut != null ? Pal.Yellow : Won ? Pal.LGreen : Pal.LRed);
        string s = _cut != null ? "STOPPED" : Won ? "VICTORY" : W.Winner == World.Draw ? "DRAW" : "DEFEAT";
        ui.DrawSetTransform(new(cx - s.Length * 9, 90), 0, new(3, 3)); ui.Text(0, 0, s, _cut != null ? Pal.Yellow : Won ? Pal.LGreen : Pal.LRed); ui.DrawSetTransform(Vector2.Zero);
        int row = 0;
        if (Many)
        {
            float x = cx - 178;
            ui.Text(x, 118, $"{"",-16}{"Built",7}{"Lost",7}{"Looted",9}{"Damage",9}", Pal.Grey);
            foreach (var t in W.Teams.OrderBy(t => t.Side == W.Winner ? -1 : t.Side).ThenBy(t => t.Index).Take(4)) // the winners first
            {
                float y = 129 + row++ * 10;
                ui.Text(x, y, $"{Names[t.Index],-14}{(char)('A' + t.Side)}", Pal.Team(t.Index)); ui.Text(x + 96, y, $"{t.UnitsBuilt,7}{t.UnitsLost,7}{t.ModulesFound,9}{(int)t.DamageDealt,9}{(t.Side == W.Winner ? "  won" : "")}", Pal.White);
            }
        }
        else
        {
            ui.Text(cx - 118, 122, $"{"",-16}{"YOU",7}{"ENEMY",9}", Pal.Grey);
            var (a, b) = (My, W.Teams[1 - Me]);
            void Row(string n, int x, int y) => ui.Text(cx - 118, 134 + row++ * 10, $"{n,-16}{x,7}{y,9}", Pal.White);
            Row("Units built", a.UnitsBuilt, b.UnitsBuilt); Row("Units lost", a.UnitsLost, b.UnitsLost); Row("Modules looted", a.ModulesFound, b.ModulesFound); Row("Damage", (int)a.DamageDealt, (int)b.DamageDealt);
        }
        if (_cut != null) ui.Text(cx - 118, 178, $"{_cut} at {(int)W.Seconds / 60}:{(int)W.Seconds % 60:00}", Pal.Yellow);
        else ui.Text(cx - 118, 178, $"Time {(int)W.Seconds / 60}:{(int)W.Seconds % 60:00}   Seed {W.Options.Seed}" + (_level > 0 ? "   " + Levels[_level].name : ""), Pal.Grey);
        if (_log is { Failure: null, SummaryPath: { } saved }) ui.Text(cx - 118, 214, "Log: playtests/" + Path.GetFileName(saved), Pal.Dark);
        if (ui.Button(new(cx - 119, 194, 76, 18), "PLANS", tip: "See every unit plan that was used, and how it did", colour: Pal.LCyan)) Plans.Open();
        else if (_online) { if (ui.Button(new(cx - 38, 194, 76, 18), "AGAIN", tip: "Back to the lobby")) ToLobby(); else if (ui.Button(new(cx + 43, 194, 76, 18), "LEAVE")) Leave(); }
        else if (ui.Button(new(cx - 38, 194, 76, 18), "AGAIN")) { Seed++; Start(false, _setup is { } same ? same with { Seed = Seed, When = DateTime.Now } : null); }
        else if (ui.Button(new(cx + 43, 194, 76, 18), "MENU")) Leave();
    }

    public void Leave() { if (_online) Net.Leave(); CloseMatch(); }
    void CloseMatch() { EndLog(); Playing = _online = false; Designer.Reset(); Plans.Close(); View?.QueueFree(); View = null; }

    // ---------------------------------------------------------------- automated checks

    double _lastAdvance, _testClock; int _frames; double _worst; bool _shot;
    readonly List<double> _times = [];

    /// <summary>--scene=game|arena|stress|load|menu [--seconds=N] [--open=designer|shop|hero] [--shot=file.png] [--seed=N] [--size=WxH] [--autoplay]</summary>
    void TestSetup()
    {
        Sfx.Muted = true;
        Input.UseAccumulatedInput = false; // or the engine merges the real mouse into the test's
        if (_args.TryGetValue("seed", out var s)) Seed = ulong.Parse(s); else Seed = 1;
        if (_args.TryGetValue("pad", out var look0)) GetTree().CreateTimer(0.05).Timeout += () => { Pad.Pretend(Enum.Parse<Family>(look0, true)); if (_args.TryGetValue("at", out var at0)) { var c = at0.Split(','); Pad.MoveTo(new(float.Parse(c[0]), float.Parse(c[1]))); } if (_args.TryGetValue("wheel", out var w0)) { Pad.Wheel.Open(Enum.Parse<Wheel.Kind>(w0, true)); if (_args.ContainsKey("page")) Pad.Wheel.Turn(1); Pad.Wheel.Point(Vector2.Up.Rotated(float.Parse(_args.GetValueOrDefault("pick", "0")) * MathF.Tau / 8)); } };
        if (_args.TryGetValue("size", out var z)) { var p = z.Split('x'); GetWindow().Size = new(int.Parse(p[0]), int.Parse(p[1])); }
        string scene = _args["scene"];
        if (scene == "ui") { Start(true); _script = UiTest(); return; }
        if (scene == "pad") { Start(true); int bad = 0; _script = Only(); return; IEnumerator<int> Only() { foreach (var _ in PadTest((what, ok) => { GD.Print($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; })) yield return 0; GD.Print(bad == 0 ? "PAD TEST PASSED" : $"PAD TEST FAILED: {bad}"); Shoot(); } }
        if (scene == "share") { _script = ShareTest(); return; }
        if (scene is "update" or "updated") { _script = UpdateTest(scene == "updated"); return; }
        if (scene == "net") { _script = NetTest(); return; }
        if (scene == "menu") { _settingsOpen = _args.GetValueOrDefault("open") == "settings"; HelpOpen = _args.GetValueOrDefault("open") == "help"; _dataOpen = _args.GetValueOrDefault("open") == "data"; if (_args.GetValueOrDefault("open") is "net" or "join" or "host" or "invite" or "solo") Net.Show(_args["open"]); if (_args.GetValueOrDefault("open") == "update") Updates.Open(); GetTree().CreateTimer(0.5).Timeout += Shoot; return; }
        if (scene == "load")
        {
            // --sides=0011 --seconds=600: an AI for each, all in view; frame times over 20 seconds after that time.
            string sides = _args.GetValueOrDefault("sides", "0123");
            _loadTest = new() { Seed = Seed, Map = sides.Length > 4 ? Map.Load : Map.Large, Players = [.. sides.Select(c => new PlayerSetup(c - '0'))] };
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        }
        // --scene=teams --sides=0011: a match from the setup screen, against the AI.
        if (scene == "teams") { Net.OpenSolo(); Net.StartSolo(_args.GetValueOrDefault("sides", "0011")); }
        else Start(scene is "arena" or "stress");
        if (scene == "load") { _crew = null; _bots.AddRange(W.Teams.Select(t => new Bot(W, t.Index, Seed))); View!.Reveal = true; }
        if (_args.ContainsKey("autoplay")) { _bots.Add(new Bot(W, 0, Seed)); View!.Reveal = _args.ContainsKey("reveal"); }
        if (scene == "stress")
        {
            Designer.Close();
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
            int many = int.Parse(_args.GetValueOrDefault("units", "200")), across = many > 200 ? 13 : 10; float down = 20f / (many / 2f / across);
            for (int i = 0; i < many; i++)
            {
                int team = i % 2;
                var u = W.SpawnUnit(team, StressDesign(i), new NVec((many > 200 ? 3 : 6) + i / 2 % across * 1.1f + team * (many > 200 ? 16 : 14), 8 + i / 2 / across * Math.Min(2f, down)), 0);
                u.MaxHp = u.Hp = 1e7f;
                foreach (var mount in u.Mounts) mount.Shots = 9; // enough for 2,000 projectiles in the air
            }
            View!.ViewHeight = 22;
        }
        int ticks = (int)(float.Parse(_args.GetValueOrDefault("seconds", "0")) * World.TicksPerSecond);
        for (int i = 0; i < ticks; i++) Advance();
        switch (_args.GetValueOrDefault("open")) { case "designer": Designer.Open(); break; case "shop": ShopOpen = true; break; case "hero": Designer.Open(-1); break; }
        if (_args.TryGetValue("look", out var whose)) View!.Focus = W.Find(W.Teams[int.Parse(whose)].BaseId)!.Pos; // at this player's base
        if (_args.ContainsKey("auto")) Designer.Auto();
        if (_args.TryGetValue("hold", out var part)) { Designer.Hold(part); Ui.Feed(new InputEventMouseMotion { Position = new(24 + 48 * 3 + 20, 49 + 48 * 1 + 20) }); }
        if (_args.ContainsKey("paused")) Paused = true;
        if (_args.ContainsKey("surrender")) { Send(new() { Type = CommandType.Surrender }); Advance(); if (_args.GetValueOrDefault("open") == "plans") Plans.Open(); }
        if (_args.TryGetValue("battle", out var n)) TestBattle(int.Parse(n));
        if (_args.ContainsKey("stage")) Stage();
        if (_args.ContainsKey("support")) TestSupport(float.Parse(_args["support"]));
        if (_args.ContainsKey("air")) TestAir();
        if (_args.TryGetValue("select", out var what))
            Select(W.Entities.Where(e => e.Team == Me && e.Kind.ToString().Equals(what, StringComparison.OrdinalIgnoreCase)).Select(e => e.Id));
        if (_args.TryGetValue("look", out var look))
        {
            if (look == "fight") { var hot = W.Entities.Where(e => e.Kind == Kind.Unit && W.Tick - e.LastHitTick < 90 && !e.Pos.Equals(e.Home)).ToList(); if (hot.Count > 0) View!.Focus = hot[hot.Count / 2].Pos; }
            else if (look.Contains(',')) { var c = look.Split(','); View!.Focus = new(float.Parse(c[0]), float.Parse(c[1])); }
            else Centre(Selected);
        }
        if (_args.TryGetValue("zoom", out var zoom)) View!.ViewHeight = float.Parse(zoom);
    }

    /// <summary>Puts building sites, an upgrade, mined-out nodes and units on a ramp next to the base, for pictures.</summary>
    /// <summary>Two small armies with a medic and a bubble each, some seconds into their fight.</summary>
    void TestSupport(float seconds)
    {
        Designer.Close();
        var mid = new NVec(W.Map.Size / 2f);
        Placement Put(string id, int x, int y) => new(Module.Create(0, ModuleDb.Get(id), new Rng(1)), x, y, 0);
        for (int team = 0; team < 2; team++)
        {
            int k = team == 0 ? -1 : 1;
            for (int i = 0; i < 6; i++) { var u = W.SpawnUnit(team, StressDesign(i), mid + new NVec(k * (4 + i % 2), (i - 2.5f) * 1.4f)); u.MaxHp = u.Hp *= 4; }
            var aide = W.SpawnUnit(team, new Design(4, [Put("body_walk", 1, 1), Put("pas_medic", 1, 0), Put("pas_bubble", 0, 1)], "Mender"), mid + new NVec(k * 6.5f, 0));
            aide.MaxHp = aide.Hp *= 4;
            if (team == Me) Select([aide.Id]);
            W.Submit(new() { Type = CommandType.AttackMove, Team = team, Units = [.. W.Entities.Where(e => e.Team == team).Select(e => e.Id)], X = mid.X - k * 6, Y = mid.Y });
        }
        for (int i = 0; i < seconds * World.TicksPerSecond; i++) Advance();
        View!.Focus = mid;
    }

    void Stage()
    {
        My.Carbon = My.Silicon = 9000;
        int[] crew = [.. W.Entities.Where(e => e.Kind == Kind.Worker && e.Team == Me).Select(e => e.Id)];
        void Build(string what, float x, float y) => Send(new() { Type = CommandType.Build, Units = crew, Text = what, X = x, Y = y, Queue = true });
        Build("factory1", 15.5f, 55.5f); for (int i = 0; i < 900; i++) Advance();
        foreach (var f in W.Entities.Where(e => e.Kind == Kind.Factory).ToList()) Send(new() { Type = CommandType.Upgrade, Units = [f.Id] });
        foreach (var n in W.Entities.Where(e => e.Kind == Kind.Resource && NVec.Distance(e.Pos, new(10, 60)) < 9).Skip(1)) n.Amount = 0;
        for (int i = 0; i < 300; i++) Advance();
        foreach (var (x, y) in new[] { (15, 60), (15, 63), (12, 54), (18, 63), (9, 54), (6, 54) }) Build("depot", x, y);
        int before = W.Entities.Count(e => e.Kind == Kind.Depot);
        for (int i = 0; i < 300 && W.Entities.Count(e => e.Kind == Kind.Depot) == before; i++) Advance(); // stop on the first frame of building
        for (int i = 0; i < 5; i++) W.SpawnUnit(Me, StressDesign(i), new NVec(20.5f + i * 1.3f, 59.5f), 0);
        Advance();
    }

    /// <summary>Guns on the ground against flyers in the arena, to see where the shots go.</summary>
    void TestAir()
    {
        Designer.Close();
        Placement P(string id, int x, int y) { var d = ModuleDb.Get(id); return new(new Module(0, d, d.Edges), x, y, 0); }
        string[] guns = ["wpn_cannon", "wpn_flak", "wpn_ap", "wpn_ice"];
        for (int i = 0; i < guns.Length; i++)
        {
            string gun = ModuleDb.All.Any(m => m.Id == guns[i]) ? guns[i] : "wpn_cannon";
            var ground = W.SpawnUnit(0, new Design(4, [P("body_walk", 1, 2), P(gun, 1, 1), P("pas_chain", 1, 3)], "Gun"), new NVec(14, 13 + i * 3), 0);
            var flyer = W.SpawnUnit(1, new Design(4, [P("body_fly", 1, 2), P("wpn_cannon", 1, 1)], "Flyer"), new NVec(18, 13 + i * 3), MathF.PI);
            foreach (var e in new[] { ground, flyer }) { e.MaxHp = e.Hp = 1e6f; Submit(e); }
        }
        void Submit(Entity e) => W.Submit(new() { Type = CommandType.Hold, Team = e.Team, Units = [e.Id] });
        for (int i = 0; i < 75; i++) Advance();
        View!.Focus = new(16, 17);
    }

    /// <summary>Fights generated designs in the arena.</summary>
    void TestBattle(int n)
    {
        Designer.Close();
        var rng = new Rng(Seed);
        var mods = My.Modules.Values.Select(o => o.Module).ToList();
        for (int i = 0; i < n * 2; i++)
        {
            var body = mods.Where(b => b.Def.Kind == ModuleKind.Body && b.Def.Body != BodyType.Structure).ElementAt(rng.Next(6));
            int grid = 4 + rng.Next(3) * 2;
            if (DesignSearch.Best(mods, body, grid, 200, 14, rng, DesignSearch.Score) is { } p) W.SpawnUnit(i % 2, new Design(grid, p, "Test"), new NVec(12 + i % 2 * 10, 18 - n * 0.7f + i / 2 * 1.4f), i % 2 * MathF.PI);
        }
        for (int i = 0; i < int.Parse(_args.GetValueOrDefault("run", "60")); i++) Advance();
        View!.Focus = new(18, 18);
    }

    // ---- scripted interface test: real input events, checked against the simulation

    IEnumerator<int>? _script; int _scriptWait;
    void StepScript() { if (_script != null && ++_scriptWait > 4) { _scriptWait = 0; try { if (!_script.MoveNext()) _script = null; } catch (Exception e) { GD.PrintErr("TEST STOPPED: " + e); _script = null; Shoot(); } } }

    void Mouse(Vector2 p, MouseButton b = MouseButton.None, bool down = true, bool shift = false)
    {
        var at = p * (GetWindow().Size.Y / Ui.Size.Y);
        if (b == MouseButton.None) Input.ParseInputEvent(new InputEventMouseMotion { Device = Pad.TestDevice, Position = at, GlobalPosition = at });
        else Input.ParseInputEvent(new InputEventMouseButton { Device = Pad.TestDevice, Position = at, GlobalPosition = at, ButtonIndex = b, Pressed = down, ShiftPressed = shift });
    }

    void Press(Key k, bool ctrl = false) { Input.ParseInputEvent(new InputEventKey { Device = Pad.TestDevice, Keycode = k, PhysicalKeycode = k, Pressed = true, CtrlPressed = ctrl }); Input.ParseInputEvent(new InputEventKey { Device = Pad.TestDevice, Keycode = k, PhysicalKeycode = k, Pressed = false }); }

    static void Joy(JoyButton b, bool down) => Input.ParseInputEvent(new InputEventJoypadButton { Device = Pad.TestDevice, ButtonIndex = b, Pressed = down });
    static void Axis(JoyAxis a, float v) => Input.ParseInputEvent(new InputEventJoypadMotion { Device = Pad.TestDevice, Axis = a, AxisValue = v });

    /// <summary>The controller, by its own events only. Continues the interface test.</summary>
    IEnumerable<int> PadTest(Action<string, bool> check)
    {
        IEnumerable<int> Tap(JoyButton b) { Joy(b, true); yield return 0; Joy(b, false); yield return 0; }
        IEnumerable<int> Wheel(int place, bool shift = false, JoyButton? press = null, int page = 0)
        {
            if (shift) Axis(JoyAxis.TriggerLeft, 1);
            Axis(JoyAxis.TriggerRight, 1); yield return 0;
            for (int i = 0; i < page; i++) foreach (var _ in Tap(JoyButton.DpadRight)) yield return 0;
            var d = Vector2.Up.Rotated(place * MathF.Tau / 8);
            Axis(JoyAxis.LeftX, d.X); Axis(JoyAxis.LeftY, d.Y); yield return 0;
            Axis(JoyAxis.LeftX, 0); Axis(JoyAxis.LeftY, 0); yield return 0;
            if (press is { } b) foreach (var _ in Tap(b)) yield return 0;
            Axis(JoyAxis.TriggerRight, 0); yield return 0;
            if (shift) Axis(JoyAxis.TriggerLeft, 0);
            yield return 0;
        }
        Vector2 At(float x, float y) => View!.Camera.UnprojectPosition(new(x, View.Ground.HeightAt(new(x, y)), y));
        void Skip(float seconds) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) Advance(); }

        Leave(); Input.FlushBufferedEvents(); yield return 0;
        foreach (var _ in Tap(JoyButton.DpadDown)) yield return 0;
        check("a controller takes over the texts and the pointer", Pad.Active && Pad.Drives && Ui.OverButton);
        for (int i = 0; i < 6; i++) foreach (var _ in Tap(JoyButton.DpadUp)) yield return 0;
        foreach (var _ in Tap(JoyButton.A)) yield return 0;
        check("D-pad and A start a skirmish", Playing && !W.Options.Arena);
        My.Carbon = My.Silicon = 9000; View!.Focus = new(15, 56); View.ViewHeight = 16; yield return 0;

        // pointer, camera
        var was = Ui.Mouse; Axis(JoyAxis.LeftX, 1); yield return 0; yield return 0; Axis(JoyAxis.LeftX, 0); yield return 0;
        check("left stick moves the pointer", Ui.Mouse.X > was.X + 5 && Math.Abs(Ui.Mouse.Y - was.Y) < 2);
        var focus = View.Focus; Pad.MoveTo(new(0, 150)); Axis(JoyAxis.LeftX, -1); yield return 0; yield return 0; Axis(JoyAxis.LeftX, 0); yield return 0;
        check("pushing at the edge scrolls", View.Focus != focus);
        focus = View.Focus; yield return 0; yield return 0;
        check("resting at the edge does not", View.Focus == focus);
        Axis(JoyAxis.RightX, 1); yield return 0; yield return 0; Axis(JoyAxis.RightX, 0); yield return 0;
        check("right stick scrolls", View.Focus != focus);
        float zoom = View.ViewHeight; Axis(JoyAxis.TriggerLeft, 1); Axis(JoyAxis.RightY, -1); yield return 0; yield return 0; Axis(JoyAxis.RightY, 0); Axis(JoyAxis.TriggerLeft, 0); yield return 0;
        check("and zooms with the left trigger", View.ViewHeight < zoom);
        View.Focus = new(15, 56); View.ViewHeight = 16; yield return 0;

        // selecting and orders
        foreach (var _ in Tap(JoyButton.DpadUp)) yield return 0;
        check("D-pad up selects the hero", Sel.SetEquals([My.HeroId]));
        Pad.MoveTo(At(20, 57)); yield return 0;
        foreach (var _ in Tap(JoyButton.X)) yield return 0;
        yield return 0;
        var hero = W.Find(My.HeroId)!; hero.Hp = hero.MaxHp = 1e6f; // must outlive the test
        check("X sends the hero", hero.Order.Type == OrderType.Move && NVec.Distance(hero.Order.Pos, new(20, 57)) < 1.5f);
        Axis(JoyAxis.TriggerLeft, 1); Pad.MoveTo(At(22, 60)); yield return 0;
        foreach (var _ in Tap(JoyButton.X)) yield return 0;
        Axis(JoyAxis.TriggerLeft, 0); yield return 0;
        check("left trigger and X add an order", hero.Queue.Count == 1);
        Pad.MoveTo(At(20, 58)); yield return 0;
        foreach (var _ in Tap(JoyButton.Y)) yield return 0;
        yield return 0;
        check("Y is attack-move", hero.Order.Type == OrderType.AttackMove && Cursor == Mode.None);
        foreach (var _ in Tap(JoyButton.B)) yield return 0;
        check("B deselects", Sel.Count == 0 && !Paused);
        var workers = W.Entities.Where(e => e.Kind == Kind.Worker && e.Team == Me).ToList();
        for (int i = 0; i < workers.Count; i++) { Send(new() { Type = CommandType.Stop, Units = [workers[i].Id] }); workers[i].Pos = workers[i].PrevPos = new(16 + i, 58); }
        hero.Pos = hero.PrevPos = new(24, 50); yield return 0; yield return 0;
        Pad.MoveTo(View.ScreenOf(workers[0])); yield return 0;
        foreach (var _ in Tap(JoyButton.A)) yield return 0;
        check("A selects", Sel.SetEquals([workers[0].Id]));
        foreach (var _ in Tap(JoyButton.A)) yield return 0;
        check("A twice selects the same type", Sel.Count == workers.Count);
        Sel.Clear();
        Vector2 a = View.ScreenOf(workers[0]) - new Vector2(24, 24), z = View.ScreenOf(workers[1]) + new Vector2(12, 14);
        Pad.MoveTo(a); yield return 0; Joy(JoyButton.A, true); yield return 0; Pad.MoveTo(z); yield return 0; Joy(JoyButton.A, false); yield return 0;
        check("holding A draws a box", Sel.Count >= 2);
        foreach (var _ in Tap(JoyButton.LeftShoulder)) yield return 0;
        check("LB selects the army", Sel.SetEquals([My.HeroId]));

        // command wheel: build
        Select(workers.Select(e => e.Id)); yield return 0;
        double acc = 0; int tick = W.Tick; Axis(JoyAxis.TriggerRight, 1); yield return 0;
        check("right trigger opens the command wheel", Pad.Wheel is { IsOpen: true, What: Game.Wheel.Kind.Commands });
        ulong t0 = Now; tick = W.Tick; for (int i = 0; i < 12; i++) yield return 0;
        acc = (Now - t0) / 1000.0;
        check("time is slow while it is open", W.Tick - tick < acc * World.TicksPerSecond * 0.5);
        foreach (var _ in Tap(JoyButton.B)) yield return 0;
        Axis(JoyAxis.TriggerRight, 0); yield return 0;
        check("B closes it and does nothing else", !Pad.Wheel.IsOpen && Sel.Count == workers.Count);
        foreach (var _ in Wheel(1)) yield return 0;
        check("factory chosen on the wheel", Cursor == Mode.Place && PlaceWhat == "factory1");
        View.Focus = new(15, 56); yield return 0; Pad.MoveTo(At(16.5f, 60.5f)); yield return 0;
        foreach (var _ in Tap(JoyButton.A)) yield return 0;
        yield return 0; Skip(30); yield return 0;
        var plant = W.Entities.FirstOrDefault(e => e.Kind == Kind.Factory && e.Team == Me);
        check("factory placed and built", plant?.Done == true && Cursor == Mode.None);

        // design with the controller
        foreach (var _ in Tap(JoyButton.Back)) yield return 0;
        check("View opens the designer", Designer.IsOpen);
        foreach (var _ in Wheel(1)) yield return 0;
        check("tool wheel fills the grid", Designer.IsOpen && Designer.Parts >= 2);
        int parts = Designer.Parts;
        Pad.MoveTo(new(24 + 24, 49 + 24)); yield return 0;
        for (int i = 0; i < 16 && Designer.Parts == parts; i++) { Pad.MoveTo(new(24 + 48 * (i % 4) + 24, 49 + 48 * (i / 4) + 24)); yield return 0; foreach (var _ in Tap(JoyButton.A)) yield return 0; }
        check("A picks a part up", Designer.Holding && Designer.Parts == parts - 1);
        foreach (var _ in Tap(JoyButton.B)) yield return 0;
        check("B lets go of it, and the designer stays", !Designer.Holding && Designer.IsOpen);
        foreach (var _ in Wheel(1)) yield return 0;
        foreach (var _ in Tap(JoyButton.Y)) yield return 0;
        yield return 0; yield return 0;
        check("Y saves the design", My.Designs.Count == 1 && !Designer.IsOpen);

        // factory: cycle, produce several, second page
        Sel.Clear(); foreach (var _ in Tap(JoyButton.DpadLeft)) yield return 0;
        check("D-pad left selects the base", Sel.SetEquals([My.BaseId]));
        foreach (var _ in Tap(JoyButton.DpadLeft)) yield return 0;
        check("and then the factory", plant != null && Sel.SetEquals([plant.Id]));
        My.Carbon = My.Silicon = 9000; yield return 0;
        Axis(JoyAxis.TriggerRight, 1); yield return 0; Axis(JoyAxis.LeftY, -1); yield return 0;
        foreach (var _ in Tap(JoyButton.A)) yield return 0; foreach (var _ in Tap(JoyButton.A)) yield return 0; Skip(0.1f); // orders are carried out on the next tick
        check("A on the wheel queues two units and keeps it open", Pad.Wheel.IsOpen && plant!.Production.Count == 2);
        Axis(JoyAxis.LeftY, 0); Axis(JoyAxis.TriggerRight, 0); yield return 0; yield return 0;
        check("letting go afterwards adds no third", !Pad.Wheel.IsOpen && plant!.Production.Count == 2);
        foreach (var _ in Wheel(3, page: 1)) yield return 0;
        yield return 0;
        check("upgrade is on the second page", plant!.UpgradeLeft > 0);
        Send(new() { Type = CommandType.CancelQueue, Units = [plant.Id], Arg = -1 }); Skip(60); yield return 0;
        check("new units are in group 1", Group(1).Count(id => W.Find(id)?.Kind == Kind.Unit) == 2);

        // groups
        var scout = W.Entities.First(e => e.Kind == Kind.Unit && e.Team == Me); Select([scout.Id]); yield return 0;
        foreach (var _ in Wheel(2, shift: true, press: JoyButton.X)) yield return 0;
        check("X on the group wheel moves a unit to group 3", Group(3).SetEquals([scout.Id]) && !Group(1).Contains(scout.Id));
        foreach (var _ in Wheel(0, shift: true)) yield return 0;
        check("letting go on group 1 selects it", Sel.SetEquals(Group(1)) && Sel.Count == 2);
        foreach (var _ in Wheel(2, shift: true, press: JoyButton.Y)) yield return 0;
        check("Y empties a group", Group(3).Count == 0);

        // shop
        Sel.Clear(); yield return 0; My.Carbon = My.Silicon = 9000;
        foreach (var _ in Wheel(1)) yield return 0;
        check("the general wheel opens the shop", ShopOpen);
        int owned = My.Modules.Count; Pad.MoveTo(new(Ui.Size.X - 298 + 30, 32 + 20)); yield return 0;
        foreach (var _ in Tap(JoyButton.DpadRight)) yield return 0;
        foreach (var _ in Tap(JoyButton.A)) yield return 0;
        yield return 0;
        check("a module is bought", My.Modules.Count == owned + 1);
        foreach (var _ in Tap(JoyButton.B)) yield return 0;
        check("B closes the shop", !ShopOpen && !Paused);

        // alert, pause, connection, texts
        hero = W.Find(My.HeroId)!; hero.Pos = hero.PrevPos = new(20, 58); View.Focus = new(45, 20); yield return 0;
        W.SpawnUnit(1, StressDesign(0), new NVec(23, 58)); Skip(4); yield return 0;
        foreach (var _ in Tap(JoyButton.DpadRight)) yield return 0;
        check("D-pad right goes to the last attack", LastAlert is { } spot && NVec.Distance(View.Focus, spot) < 1);
        foreach (var _ in Tap(JoyButton.Start)) yield return 0;
        check("Menu pauses", Paused);
        foreach (var _ in Tap(JoyButton.B)) yield return 0;
        check("B resumes", !Paused);
        Input.ParseInputEvent(new InputEventMouseMotion { Device = Pad.TestDevice, Position = new(100, 100), GlobalPosition = new(100, 100) }); yield return 0;
        check("mouse motion moves the pointer but not the texts", Pad.Active && !Pad.Drives);
        Press(Key.F2); yield return 0;
        check("a key brings the keyboard texts back", !Pad.Active);
        foreach (var _ in Tap(JoyButton.LeftShoulder)) yield return 0;
        Pad.Lost(Pad.TestDevice); yield return 0;
        check("a lost controller pauses the match", Paused && !Pad.Active);
        check("ids map to the right buttons", Glyphs.Of(0x54C, 0xCE6, false) == Family.PS5 && Glyphs.Of(0x28DE, 0x1205, false) == Family.Deck && Glyphs.Of(0x28DE, 0x11FF, true) == Family.Deck
            && Glyphs.Of(0x28DE, 0x11FF, false) == Family.Xbox && Glyphs.Of(0x45E, 0xB13, true) == Family.Xbox);
        Paused = false;
    }

    IEnumerator<int> UiTest()
    {
        int bad = 0;
        void Check(string what, bool ok) { GD.Print($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; }
        IEnumerable<int> Click(Vector2 p, MouseButton b = MouseButton.Left, bool shift = false) { Mouse(p); yield return 0; Mouse(p, b, true, shift); yield return 0; Mouse(p, b, false, shift); yield return 0; }
        Vector2 At(float x, float y) => View!.Camera.UnprojectPosition(new(x, View.Ground.HeightAt(new(x, y)), y));
        Vector2 Card(int i) => new(Ui.Size.X - 146 + i % 4 * 36 + 17, Ui.Size.Y - 72 + i / 4 * 23 + 11);
        void Skip(float seconds) { for (int i = 0; i < seconds * World.TicksPerSecond; i++) Advance(); }
        IEnumerable<int> Drag(Vector2 a, Vector2 b) { Mouse(a); yield return 0; Mouse(a, MouseButton.Left); yield return 0; Mouse(b); yield return 0; Mouse(b, MouseButton.Left, false); yield return 0; }

        Check("designer opens in the arena", Designer.IsOpen);
        // 4x4 grid; cells are 48 px from (24, 49). Slots start at (378, 53) and are 38 px apart.
        Vector2 Cell(int x, int y) => new(24 + 48 * x + 24, 49 + 48 * y + 24);
        Vector2 Slot(int i) => new(378 + 18 + i * 38, 53 + 18);
        Vector2 Filter(int i) => new(378 + 16 + i * 34, 43);
        foreach (var _ in Click(new(285, 43))) yield return 0;
        Check("4x4 grid", Designer.Grid == 4);
        foreach (var _ in Click(Slot(0))) yield return 0;
        foreach (var _ in Click(Cell(1, 2))) yield return 0;
        Check("body placed", Designer.Parts == 1);
        foreach (var _ in Click(Filter(3))) yield return 0;
        foreach (var _ in Click(Slot(0))) yield return 0;
        foreach (var _ in Click(Cell(1, 1))) yield return 0;
        Check("weapon placed", Designer.Parts == 2);
        foreach (var _ in Click(Slot(0))) yield return 0;
        Press(Key.R); yield return 0;
        foreach (var _ in Click(Cell(2, 2))) yield return 0;
        Check("rotated weapon placed", Designer.Parts == 3 && Designer.LastFacing == 1);
        foreach (var _ in Click(Slot(0))) yield return 0;
        foreach (var _ in Click(Cell(1, 1))) yield return 0;
        Check("overlap refused", Designer.Parts == 3);
        foreach (var _ in Click(Cell(0, 0), MouseButton.Right)) yield return 0;
        Press(Key.Enter); yield return 0; yield return 0;
        Check("design saved", My.Designs.Count == 1 && !Designer.IsOpen);
        foreach (var _ in Click(new(Ui.Size.X - 90, 38))) yield return 0;
        Check("spawn chosen", Cursor == Mode.Spawn);
        foreach (var _ in Click(new(250, 160))) yield return 0;
        Check("unit spawned", W.Entities.Count(e => e.Kind == Kind.Unit && e.Team == 0) == 1);
        foreach (var _ in Click(new(Ui.Size.X - 30, 38))) yield return 0;
        foreach (var _ in Click(new(560, 250))) yield return 0;
        Check("enemy spawned", W.Entities.Count(e => e.Kind == Kind.Unit && e.Team == 1) == 1);
        foreach (var _ in Drag(new(150, 80), new(350, 240))) yield return 0;
        Check("box select", Sel.Count == 1 && W.Find(Sel.First())!.Team == 0);
        Press(Key.Key3, ctrl: true); yield return 0;
        foreach (var _ in Click(new(60, 220))) yield return 0;
        Check("click on ground deselects", Sel.Count == 0);
        Press(Key.Key3); yield return 0;
        Check("control group recalled", Sel.Count == 1);
        Check("a unit in group 3 has left group 1", Group(1).Count == 0);
        Press(Key.Key1, ctrl: true); yield return 0;
        Check("and leaves group 3 when it comes back", Group(1).Count == 1 && Group(3).Count == 0);
        yield return 0; Skip(0.1f);
        Check("the rules know the group", Selected.First().Groups == 1 << 1);
        Press(Key.D); yield return 0; yield return 0; Skip(0.1f);
        Check("D holds", Selected.First().Order.Type == OrderType.Hold);
        void Picture(string name) { if (_args.TryGetValue("shots", out var into) && DisplayServer.GetName() != "headless") GetViewport().GetTexture().GetImage().SavePng(Path.Combine(into, name + ".png")); }
        yield return 0; yield return 0; Picture("hold"); Paused = true; yield return 0; yield return 0; Picture("paused"); Paused = false; yield return 0;
        foreach (var _ in Click(new(200, 200), MouseButton.Right)) yield return 0;
        Check("right-click moves", Selected.First().Order.Type == OrderType.Move);
        Press(Key.A); yield return 0;
        Check("attack cursor", Cursor == Mode.AttackMove);
        foreach (var _ in Click(new(400, 230))) yield return 0;
        Check("attack-move given", Selected.First().Order.Type == OrderType.AttackMove && Cursor == Mode.None);

        Start(false); yield return 0;
        Check("the hero starts in group 1", Group(1).SetEquals([My.HeroId]));
        // warnings, with mouse and keyboard
        var post = W.Find(My.BaseId)!; View!.Focus = new(50, 20); yield return 0;
        var raider = W.SpawnUnit(1, StressDesign(0), post.Pos + new NVec(9, 0)); raider.Hp = raider.MaxHp = 1e6f; raider.Cooldowns[0] = 1.5f;
        Skip(0.8f); yield return 0;
        Check("an enemy near the base is reported before it fires", LastAlert != null && _alertRank == Danger.Sighted && Alarms.Count == 1);
        post.LastHitTick = 0; LastAlert = null; raider.Pos = post.Pos + new NVec(5, 0); Skip(4); yield return 0;
        Check("an attack is reported", LastAlert != null && _alertRank > Danger.Sighted);
        while (Time.GetTicksMsec() / 250 % 2 == 1) yield return 0; yield return 0; Picture("warning");
        Press(Key.Tab); yield return 0;
        Check("Tab goes there", NVec.Distance(View.Focus, LastAlert!.Value) < 1);
        Start(false); yield return 0;
        var worker = W.Entities.First(e => e.Kind == Kind.Worker && e.Team == 0);
        Select([worker.Id]); yield return 0;
        Press(Key.Q); yield return 0;
        Check("depot placement", Cursor == Mode.Place && PlaceWhat == "depot");
        foreach (var _ in Click(new(420, 170))) yield return 0;
        Check("worker sent to build", worker.Order.Type == OrderType.Build);
        Press(Key.B); yield return 0; Check("shop opens", ShopOpen); Press(Key.Escape); yield return 0;
        Check("escape closes shop only", !ShopOpen && !Paused);
        Press(Key.G); yield return 0; Check("designer opens", Designer.IsOpen);
        int tick = W.Tick; for (int i = 0; i < 12; i++) yield return 0;
        Check("time still runs in the designer", W.Tick > tick);
        Press(Key.G); yield return 0;
        Press(Key.Escape); yield return 0; Check("pause", Paused); tick = W.Tick; yield return 0; yield return 0; Check("paused time stands still", W.Tick == tick);
        Press(Key.Escape); yield return 0;

        // Second pass: queued building, upgrades, idle workers, loot return, anchor, copies, hero queue
        Start(false); My.Carbon = My.Silicon = 9000; View!.Focus = new(15, 56); View.ViewHeight = 16; yield return 0;
        var crew = W.Entities.Where(e => e.Kind == Kind.Worker && e.Team == 0).Take(2).ToList();
        Select(crew.Select(e => e.Id)); yield return 0;
        Press(Key.Q); yield return 0;
        foreach (var x in new[] { 14f, 17f, 20f }) foreach (var _ in Click(At(x, 54), shift: true)) yield return 0;
        yield return 0;
        Check("shift-click queues three depots over two workers", crew.All(e => e.Order.Type == OrderType.Build) && crew.Sum(e => e.Queue.Count) == 1 && Cursor == Mode.Place);
        foreach (var _ in Click(At(17, 54), shift: true)) yield return 0;
        yield return 0;
        Check("a planned site cannot be used twice", crew.Sum(e => e.Queue.Count) == 1 && PlaceWhy != null);
        foreach (var _ in Click(At(17, 54), MouseButton.Right)) yield return 0;
        Check("right-click ends placement", Cursor == Mode.None);
        Skip(45); yield return 0;
        Check("three depots stand", W.Entities.Count(e => e.Kind == Kind.Depot && e.Done && e.Team == 0) == 3);

        Select([crew[0].Id]); yield return 0;
        foreach (var _ in Click(Card(1))) yield return 0;
        Check("factory button", Cursor == Mode.Place && PlaceWhat == "factory1");
        foreach (var _ in Click(At(16.5f, 60.5f))) yield return 0;
        Skip(28); yield return 0;
        var fac = W.Entities.FirstOrDefault(e => e.Kind == Kind.Factory && e.Team == 0);
        Check("factory stands", fac?.Done == true);
        Select([fac!.Id]); yield return 0;
        foreach (var _ in Click(Card(11))) yield return 0;
        yield return 0; yield return 0;
        Check("upgrade starts", fac.UpgradeLeft > 0);
        Press(Key.V); yield return 0; yield return 0;
        Check("upgrade stops", fac.UpgradeLeft == 0);
        Press(Key.V); yield return 0; yield return 0; Skip(41);
        Check("factory is tier 2", fac.Tier == 2);

        Select([crew[1].Id]); yield return 0; Press(Key.S); yield return 0; yield return 0; Skip(2); yield return 0;
        Sel.Clear(); Press(Key.F4); yield return 0;
        Check("F4 selects idle workers", Sel.Contains(crew[1].Id));
        Sel.Clear(); yield return 0; foreach (var _ in Click(new(390, 6))) yield return 0;
        Check("idle button selects them too", Sel.Contains(crew[1].Id));

        var hero = W.Find(My.HeroId)!; hero.Pos = new(22, 58); hero.Carried.Add(W.Give(My, "pas_rate", 5)); My.Modules.Remove(hero.Carried[0].Uid);
        Select([hero.Id]); yield return 0;
        foreach (var _ in Click(Card(3))) yield return 0;
        yield return 0; Skip(6);
        Check("return button banks the loot", hero.Carried.Count == 0);
        hero.Hp = 0; Advance(); Select([My.BaseId]); yield return 0;
        Press(Key.Q); Press(Key.E); yield return 0; yield return 0; yield return 0;
        Check("hero waits behind the worker", W.Find(My.BaseId)!.Production.SequenceEqual([0, World.HeroJob]));
        for (int i = 0; i < 90 * World.TicksPerSecond && My.HeroId == 0; i++) Advance();
        Check("the hero returns to group 1", My.HeroId != 0 && Group(1).Contains(My.HeroId));

        Module Part(string id) => W.Give(My, id, 5);
        Placement Put(string id, int x, int y) => new(Part(id), x, y, 0);
        var siege = W.SpawnUnit(0, new Design(4, [Put("body_walk", 1, 1), Put("wpn_cannon", 1, 0), Put("pas_anchor", 0, 1), Put("pas_replicate", 1, 2)], "Siege"), new NVec(20, 58));
        Select([siege.Id]); Press(Key.Key5, ctrl: true); yield return 0;
        Press(Key.F); yield return 0; yield return 0; Skip(2);
        Check("F locks the anchor", siege.Locked);
        Press(Key.F); yield return 0; yield return 0; Skip(2);
        Check("F frees it", siege.LockProgress == 0);
        Skip(42);
        Check("copies join the control group", Group(5).Count == 2);
        yield return 0;

        _edgeTest = true; View.Focus = new(30, 40); Select([]); Mouse(new(320, 150)); yield return 0;
        var stay = View.Focus; yield return 0;
        Check("camera rests with the pointer in the middle", View.Focus == stay);
        Mouse(new(4, 150)); yield return 0; yield return 0;
        Check("camera moves with the pointer near the edge", View.Focus != stay);
        EdgeScroll = false; yield return 0; stay = View.Focus; yield return 0; yield return 0;
        Check("edge scrolling can be turned off", View.Focus == stay);
        EdgeScroll = true; _edgeTest = false;

        // Third pass: drafts, retreat, sneaking, settings, surrender, plans
        Difficulty = 1; Start(false); yield return 0;
        Check("difficulty reaches the match", W.Options.Players[0].Damage == 1.25f && W.Options.Players[1].Damage == 1);
        Difficulty = 0;
        Press(Key.G); yield return 0; yield return 0;
        Check("no draft from an earlier match", Designer.IsOpen && Designer.Parts == 0 && !Designer.Dirty);
        foreach (var _ in Click(Slot(0))) yield return 0;
        foreach (var _ in Click(Cell(1, 2))) yield return 0;
        foreach (var _ in Click(Filter(3))) yield return 0;
        foreach (var _ in Click(Slot(0))) yield return 0;
        foreach (var _ in Click(Cell(1, 1))) yield return 0;
        Check("draft has two parts", Designer.Parts == 2 && Designer.Dirty);
        Press(Key.G); yield return 0; Designer.Open(0); yield return 0;
        Check("draft survives closing and NEW", Designer.Parts == 2);
        foreach (var _ in Click(new(20, 25))) yield return 0;
        Check("hero tab", Designer.Parts == 1 && !Designer.Dirty);
        Press(Key.G); yield return 0; Designer.Open(0); yield return 0;
        Check("draft survives another tab", Designer.Parts == 2);
        foreach (var _ in Click(Cell(1, 1))) yield return 0;
        Check("part picked up", Designer.Parts == 1);
        Press(Key.G); yield return 0; Press(Key.G); yield return 0;
        Check("a held part returns to its place", Designer.Parts == 2);
        Press(Key.Enter); yield return 0; yield return 0; yield return 0; Skip(0.2f);
        Check("draft saved", My.Designs.Count == 1 && !Designer.IsOpen);
        Press(Key.G); yield return 0; yield return 0;
        Check("the saved design opens clean", Designer.Parts == 2 && !Designer.Dirty);
        foreach (var _ in Click(Cell(1, 1), MouseButton.Right)) yield return 0;
        Check("removing a part is a change", Designer.Parts == 1 && Designer.Dirty);
        Vector2 Below(int col, int row) => new(240 + 64 * col + 31, 184 + 17 * row + 7);
        foreach (var _ in Click(Below(0, 2))) yield return 0;
        Check("revert", Designer.Parts == 2 && !Designer.Dirty);
        foreach (var _ in Click(Below(1, 1))) yield return 0;
        yield return 0; Skip(0.2f); yield return 0;
        Check("scrapped modules are back at once", My.Designs.Count == 0 && My.Modules.Values.All(o => o.State == ModuleState.Pool));
        Press(Key.G); yield return 0;

        // Hero gear is put on when the player leaves it, with or without the button.
        bool Worn(int parts) => My.HeroDesign.Placements.Count == parts && W.Find(My.HeroId)!.Design == My.HeroDesign && My.Modules.Values.Count(o => o.State == ModuleState.Used) == parts - 1;
        Designer.Open(-1); Designer.Auto(); yield return 0;
        int gear = Designer.Parts;
        Press(Key.G); yield return 0; Skip(0.2f); yield return 0;
        Check("closing the designer equips the hero", !Designer.IsOpen && gear > 1 && Worn(gear));
        Designer.Open(-1); yield return 0; yield return 0;
        Check("the hero tab shows the gear", Designer.Parts == gear && !Designer.Dirty);
        foreach (var _ in Click(Below(0, 1) - new Vector2(0, 18))) yield return 0;
        Check("hero grid cleared", Designer.Parts == 1 && Designer.Dirty);
        Press(Key.G); yield return 0; Skip(0.2f); yield return 0;
        Check("gear taken off the grid is off the hero", Worn(1));
        Designer.Open(-1); Designer.Auto(); yield return 0;
        Designer.Open(0); yield return 0; Skip(0.2f); yield return 0;
        Check("so does changing to a design", Designer.IsOpen && Worn(gear));
        Designer.Open(-1); yield return 0;
        foreach (var _ in Click(Below(0, 1) - new Vector2(0, 18))) yield return 0;
        Press(Key.G); yield return 0; Skip(0.2f); yield return 0;

        var spy = W.SpawnUnit(0, new Design(4, [Put("body_walk", 1, 1), Put("wpn_cannon", 1, 0), Put("pas_stealth", 0, 1)], "Spy"), new NVec(20, 58));
        View.Focus = new(20, 57); Select([spy.Id]); yield return 0; yield return 0;
        Press(Key.Q); yield return 0;
        Check("sneak cursor", Cursor == Mode.Sneak);
        foreach (var _ in Click(At(24, 58))) yield return 0;
        yield return 0; yield return 0;
        Check("sneak order given", spy.Order.Type == OrderType.Sneak && Cursor == Mode.None);
        Press(Key.R); yield return 0; yield return 0; yield return 0;
        Check("retreat without loot", spy.Order.Type == OrderType.Move);

        Press(Key.Escape); yield return 0;
        Vector2 giveUp = new(Ui.Size.X / 2 - 45, 261);
        foreach (var _ in Click(giveUp)) yield return 0;
        Check("surrender asks first", W.Winner < 0 && Paused);
        foreach (var _ in Click(giveUp)) yield return 0;
        yield return 0; yield return 0; yield return 0;
        Check("surrender ends the match", W.Winner == 1 && W.Surrendered == 0);
        foreach (var _ in Click(new(Ui.Size.X / 2 - 80, 203))) yield return 0;
        Check("plans open on the enemy", Plans.IsOpen && Plans.Side == 1 && Plans.Count > 0);
        foreach (var _ in Click(new(50, 25))) yield return 0;
        Check("own plans", Plans.Side == 0);
        Press(Key.Escape); yield return 0;
        Check("escape returns to the result", !Plans.IsOpen && !Paused);
        foreach (var _ in PadTest(Check)) yield return 0;

        // A team match from the setup screen.
        CloseMatch(); Net.Leave(); yield return 0; yield return 0;
        IEnumerable<int> Push(string label) { if (Ui.Find(label) is { } at) foreach (var _ in Click(at)) yield return 0; else Check("there is a button " + label, false); yield return 0; }
        foreach (string b in new[] { "TEAMS AND FREE-FOR-ALL", "FREE-FOR-ALL", "2 V 2", "START" }) foreach (var _ in Push(b)) yield return 0;
        Check("a match of two teams starts", Playing && !Online && W.Teams.Length == 4 && W.Allied(0, 1) && !W.Allied(0, 2) && W.Map.Size == 112 && Names[1] == "Red AI");
        Check("everybody has a colour", W.Teams.Select(t => Pal.Team(t.Index)).SequenceEqual([Pal.LCyan, Pal.LRed, Pal.Yellow, Pal.LGreen]) && Pal.Side(1) == Pal.LGreen && Pal.Side(2) == Pal.LRed);
        Press(Key.H); yield return 0;
        Check("H opens the quick messages", Pad.Wheel is { IsOpen: true, What: Game.Wheel.Kind.Chat });
        Press(Key.Key1); yield return 0; Skip(0.2f); yield return 0;
        Check("a number sends one to the side", !Pad.Wheel.IsOpen && Hud.Said("You: ATTACK HERE") && My.Said.what == Sim.Signal.Attack);
        Skip(1); Press(Key.H); yield return 0; foreach (var _ in Click(new(Ui.Size.X / 2 - 90 + 60, (Ui.Size.Y - Hud.BarH) / 2 + 4))) yield return 0; Skip(0.2f); yield return 0;
        Check("so does a click", !Pad.Wheel.IsOpen && My.Said.what == Sim.Signal.FallBack);
        Skip(1); foreach (var _ in new[] { JoyButton.LeftStick }) { Joy(_, true); yield return 0; Joy(_, false); yield return 0; }
        Axis(JoyAxis.LeftX, 0.7f); Axis(JoyAxis.LeftY, -0.7f); yield return 0; Axis(JoyAxis.LeftX, 0); Axis(JoyAxis.LeftY, 0); yield return 0;
        Joy(JoyButton.A, true); yield return 0; Joy(JoyButton.A, false); yield return 0; Skip(0.2f); yield return 0;
        Check("and the left stick with A", !Pad.Wheel.IsOpen && My.Said.what == Sim.Signal.Help);
        foreach (var _ in Push("F")) yield return 0;
        Check("the minimap switches to friend and foe", Hud.FriendFoe);
        W.Find(My.BaseId)!.Hp = 0; Skip(0.2f); yield return 0;
        Check("without a base the match goes on", W.Winner < 0 && !My.Out && Hud.Said("Your base is gone"));
        W.Find(W.Teams[2].BaseId)!.Hp = 0; W.Find(W.Teams[3].BaseId)!.Hp = 0; Skip(0.2f); yield return 0; yield return 0;
        Check("the side wins together", Over && Won && W.Winner == 0);
        foreach (var _ in Push("PLANS")) yield return 0;
        Check("plans open on an opponent", Plans.IsOpen && Plans.Side == 2);
        foreach (var _ in Push("Red AI")) yield return 0;
        Check("and show everybody", Plans.Side == 1);
        Press(Key.Escape); yield return 0; yield return 0;
        foreach (var _ in Push("AGAIN")) yield return 0;
        Check("the same setup again", Playing && !Over && W.Teams.Length == 4);
        Send(new() { Type = CommandType.Surrender }); Skip(0.2f); yield return 0;
        Check("nobody but the AI is left on the side, so giving up ends it", Over && !Won);

        Leave(); Net.OpenSolo(); Net.StartSolo("0123"); yield return 0;
        W.Find(My.BaseId)!.Hp = 0; Skip(0.2f); yield return 0;
        Check("a beaten player watches", !Over && My.Out && View!.Reveal && Hud.Said("You are out"));
        Leave(); yield return 0;
        GD.Print(bad == 0 ? "UI TEST PASSED" : $"UI TEST FAILED: {bad}");
        string shots = Path.Combine(Path.GetDirectoryName(LogFolder())!, "build", "shots"); // res:// is not a folder in an exported game
        Directory.CreateDirectory(shots);
        _args["shot"] = Path.Combine(shots, "ui.png");
        Shoot();
    }

    static Design StressDesign(int i)
    {
        Placement P(string id, int x, int y, int rot = 0) { var d = ModuleDb.Get(id); return new(new Module(0, d, d.Kind == ModuleKind.Weapon ? [.. d.Edges.Where(e => e.Dir != 0)] : d.Edges), x, y, rot); }
        string gun = new[] { "wpn_cannon", "wpn_flak", "wpn_ice", "wpn_acid" }[i / 2 % 4];
        return new(6, [P(i % 3 == 0 ? "body_walk" : "body_drive", 2, 3), P("con_i4", 1, 2), P(gun, 1, 1), P(gun, 2, 1), P("wpn_cannon", 3, 1), P(gun, 4, 1), P("pas_multi", 1, 3), P("pas_multi", 4, 3), P("pas_multi", 0, 2), P("pas_multi", 5, 2), P("pas_rate", 3, 3)]);
    }

    /// <summary>--stray=30: moves the mouse about once in 30 frames, as somebody using the computer would. Tests must not care.</summary>
    readonly Random _stray = new();

    void TestTick(double delta)
    {
        if (!_args.TryGetValue("scene", out var scene)) return;
        _testClock += delta; _frames++;
        if (_args.TryGetValue("stray", out var every) && _stray.Next(int.Parse(every)) == 0)
        {
            var spot = new Vector2(_stray.Next(GetWindow().Size.X), _stray.Next(GetWindow().Size.Y));
            Input.ParseInputEvent(new InputEventMouseMotion { Position = spot, GlobalPosition = spot });
        }
        if (scene is "ui" or "pad" or "net" or "share" or "update" or "updated") return;
        if (scene is "stress" or "load")
        {
            if (_testClock < 2) return;
            if (delta > 0.0167) GD.Print($"  slow frame at {_testClock:0.00}s: {delta * 1000:0.0} ms, GCs {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}, last tick {_lastAdvance:0.0} ms");
            _times.Add(delta * 1000); _worst = Math.Max(_worst, W.Projectiles.Count);
            if (_testClock < (scene == "load" ? 22 : 12) && W.Winner < 0) return;
            _times.Sort();
            GD.Print($"{scene}: {W.Entities.Count(e => e.Kind is Kind.Unit or Kind.Hero && e.Team < World.Neutral)} units, up to {_worst} projectiles, frame ms avg {_times.Average():0.00} p99 {_times[(int)(_times.Count * .99)]:0.00} max {_times[^1]:0.00}, frames over 16.7 ms: {_times.Count(t => t > 16.7)} of {_times.Count}");
            Shoot();
        }
        else if (_testClock > float.Parse(_args.GetValueOrDefault("wait", "0.6"))) Shoot();
    }

    void Shoot()
    {
        if (_shot) return;
        _shot = true;
        if (_args.TryGetValue("shot", out var path)) GD.Print($"shot {path}: {GetViewport().GetTexture().GetImage().SavePng(path)} {GetViewport().GetVisibleRect().Size}");
        GetTree().Quit();
    }
}
