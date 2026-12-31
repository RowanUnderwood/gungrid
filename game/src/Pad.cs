using Godot;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;

namespace GunGrid.Game;

/// <summary>
/// Controller input. The left stick moves the same pointer the mouse does, and A and X press its buttons, so selecting, orders,
/// placement, the shop and the designer work without code of their own. The layout follows Halo Wars and Age of Empires IV.
/// </summary>
public sealed class Pad
{
    /// <summary>Tests use a number of their own: a real controller that is plugged in drifts a little and would interfere.</summary>
    public const int TestDevice = 15;
    const float Dead = 0.18f, PointerSpeed = 330, PanSpeed = 520;
    readonly Main m;
    readonly HashSet<JoyButton> _down = [];
    Vector2 _left, _right, _at;
    bool _lt, _rt, _pressing, _spent;
    int _device = -1;
    Family _found;
    ulong _lastUsed, _lastBumper; JoyButton _lastBumperButton;
    double _scrollWait, _repeatWait;
    readonly Dictionary<int, Vector2> _fingers = [];

    public Wheel Wheel { get; }
    /// <summary>Texts and pictures are for a controller.</summary>
    public bool Active { get; private set; }
    /// <summary>The pointer was last moved by the stick, so the game draws it and the system's is hidden.</summary>
    public bool Drives { get; private set; }
    /// <summary>An event made here is on its way through the mouse code.</summary>
    public bool Feeding { get; private set; }
    public bool Shift => _lt;

    /// <summary>Setting: 0 follows the controller, otherwise a family + 1.</summary>
    public int Style;
    public float Speed = 1;
    public bool Rumble = true, SlowWheel = true;
    public Family Look => Style > 0 ? (Family)(Style - 1) : _found;
    public string Name(Btn b) => Glyphs.Name(Look, b);
    /// <summary>For the match log: what the player really uses, not which pictures they chose.</summary>
    public string Scheme => !Active ? "Mouse and keyboard" : _found switch { Family.PS5 => "PS5 controller", Family.Deck => "Steam Deck controls", _ => "Xbox controller" };

    public Pad(Main main)
    {
        m = main; Wheel = new(main, this);
        _found = Main.OnSteamDeck() ? Family.Deck : Family.Xbox;
        Input.Singleton.JoyConnectionChanged += (device, connected) => { if (!connected) Lost((int)device); };
    }

    // ---------------------------------------------------------------- events

    public void Feed(InputEvent ev)
    {
        if (!m.HasFocus) return; // for instance under the Steam overlay
        if (m.Testing && ev.Device != TestDevice) return;
        switch (ev)
        {
            case InputEventJoypadButton b:
                Use(b.Device);
                if (b.Pressed ? !_down.Add(b.ButtonIndex) : !_down.Remove(b.ButtonIndex)) return;
                Button(b.ButtonIndex, b.Pressed);
                break;
            case InputEventJoypadMotion a:
                if (a.Device != _device) { if (MathF.Abs(a.AxisValue) < 0.5f) return; } // another pad's stick does not take over by drifting
                if (MathF.Abs(a.AxisValue) > 0.4f) Use(a.Device);
                switch (a.Axis)
                {
                    case JoyAxis.LeftX: _left.X = a.AxisValue; break;
                    case JoyAxis.LeftY: _left.Y = a.AxisValue; break;
                    case JoyAxis.RightX: _right.X = a.AxisValue; break;
                    case JoyAxis.RightY: _right.Y = a.AxisValue; break;
                    case JoyAxis.TriggerLeft: _lt = a.AxisValue > (_lt ? 0.3f : 0.5f); break;
                    case JoyAxis.TriggerRight:
                        bool now = a.AxisValue > (_rt ? 0.3f : 0.5f);
                        if (now == _rt) return;
                        _rt = now;
                        if (now) { _spent = false; OpenWheel(); } else if (Wheel.IsOpen) { if (_spent) Wheel.Close(); else Wheel.Release(); }
                        break;
                }
                break;
        }
    }

    void Use(int device)
    {
        _lastUsed = Time.GetTicksMsec();
        Active = true;
        if (device == _device) return;
        if (_device >= 0) LetGo();
        _device = device;
        if (m.Testing) return;
        var info = Input.GetJoyInfo(device);
        int Id(string key) => info.TryGetValue(key, out var v) && int.TryParse(v.ToString(), out int n) ? n : 0;
        _found = Glyphs.Of(Id("vendor_id"), Id("product_id"), Main.OnSteamDeck());
    }

    /// <summary>For tests: act as if this kind of controller were in use.</summary>
    public void Pretend(Family f) { Active = Drives = true; Style = (int)f + 1; _at = m.Ui.Mouse; }

    /// <summary>
    /// Mouse and keyboard events that did not come from here. A Deck touchpad is a mouse to the game, so motion never changes
    /// the texts, and clicks do only when no controller has been touched for a while. Returns true to drop the event.
    /// </summary>
    public bool Other(InputEvent ev)
    {
        if (ev is InputEventKey { Pressed: true }) { Active = false; if (Wheel.What != Game.Wheel.Kind.Chat) Wheel.Close(); }
        if (ev is InputEventMouseButton && Look != Family.Deck && Time.GetTicksMsec() - _lastUsed > 2000) Active = false;
        if (ev is not InputEventMouse || !Drives) return false;
        Drives = false;
        if (m.Testing || ev is not InputEventMouseMotion) return false;
        m.GetViewport().WarpMouse(m.Ui.Mouse); // go on from where the stick left the pointer
        return true;
    }

    public void Lost(int device)
    {
        if (device != _device) return;
        LetGo(); _device = -1; Drives = false;
        if (!Active) return;
        Active = false;
        if (m.Playing && !m.Over) { m.Paused = true; m.PauseMatch(true); m.Hud.Say("Controller disconnected"); }
    }

    /// <summary>Forgets everything that is held down.</summary>
    public void LetGo()
    {
        _left = _right = Vector2.Zero; _lt = _rt = false; _down.Clear(); _fingers.Clear(); Wheel.Close();
        if (_pressing) Click(MouseButton.Left, false);
    }

    // ---------------------------------------------------------------- acting as a mouse

    void Send(InputEvent ev) { Feeding = true; try { m._Input(ev); } finally { Feeding = false; } }

    void Click(MouseButton b, bool down)
    {
        if (b == MouseButton.Left) _pressing = down;
        Send(new InputEventMouseButton { ButtonIndex = b, Pressed = down, ShiftPressed = _lt, Position = m.Ui.Mouse, GlobalPosition = m.Ui.Mouse });
    }

    public void MoveTo(Vector2 p)
    {
        _at = p.Clamp(Vector2.Zero, m.Ui.Size - Vector2.One);
        Drives = true;
        if (_at.Floor() != m.Ui.Mouse) Send(new InputEventMouseMotion { Position = _at, GlobalPosition = _at, Relative = _at.Floor() - m.Ui.Mouse });
    }

    static Vector2 Curve(Vector2 v)
    {
        float l = v.Length();
        if (l < Dead) return Vector2.Zero;
        float k = Math.Min(1, (l - Dead) / (0.95f - Dead));
        return v / l * MathF.Pow(k, 1.7f);
    }

    public void Process(float dt)
    {
        if (!m.HasFocus) { if (_down.Count > 0 || _lt || _rt || _pressing || _left != Vector2.Zero || _right != Vector2.Zero) LetGo(); return; }
        if (_device < 0) return;
        if (!Drives) _at = m.Ui.Mouse;
        var push = Curve(_left); var look = Curve(_right);
        if (Wheel.IsOpen) { Wheel.Point(_left.Length() > _right.Length() ? _left : _right); return; }

        bool world = m.InWorld;
        if (push != Vector2.Zero)
        {
            // Slower over anything that can be picked, which makes it easier to stop there.
            float k = m.Ui.OverButton ? 0.6f : world && !m.Ui.Hovering && m.Pick(m.Ui.Mouse) != null ? 0.5f : 1;
            var to = _at + push * PointerSpeed * Speed * k * dt;
            var over = to - to.Clamp(Vector2.Zero, m.Ui.Size - Vector2.One);
            MoveTo(to);
            if (world && over != Vector2.Zero) m.View!.Pan(new Vector2(Math.Sign(over.X) * MathF.Abs(push.X), Math.Sign(over.Y) * MathF.Abs(push.Y)) * 420 * dt);
        }
        Touchpad();
        if (look != Vector2.Zero)
        {
            if (world && _lt) m.View!.ViewHeight = Math.Clamp(m.View.ViewHeight + look.Y * 14 * dt, 9, 22);
            else if (world) m.View!.Pan(look * PanSpeed * dt);
            else if ((_scrollWait -= dt) <= 0 && MathF.Abs(look.Y) > 0.2f) { _scrollWait = 0.12; Click(look.Y > 0 ? MouseButton.WheelDown : MouseButton.WheelUp, true); }
        }
        else _scrollWait = 0;
        if (Direction() is { } d && !QuickSelects) { if ((_repeatWait -= dt) <= 0) { _repeatWait = 0.11; Jump(d); } }
    }

    /// <summary>A PlayStation touchpad moves the pointer when the engine can read it. Under Steam, touchpads arrive as a mouse.</summary>
    void Touchpad()
    {
        if (m.Testing || Input.GetJoyNumTouchpads(_device) == 0) return;
        var now = Input.GetJoyTouchpadFingers(_device, 0);
        foreach (int gone in _fingers.Keys.Where(f => !now.Contains(f)).ToList()) _fingers.Remove(gone);
        foreach (int f in now)
        {
            var p = Input.GetJoyTouchpadFingerPosition(_device, 0, f);
            if (_fingers.Count == 1 && _fingers.TryGetValue(f, out var before) && p != before) { MoveTo(_at + (p - before) * new Vector2(1, 0.45f) * 520 * Speed); _lastUsed = Time.GetTicksMsec(); Active = true; }
            _fingers[f] = p;
        }
    }

    // ---------------------------------------------------------------- buttons

    void Button(JoyButton b, bool down)
    {
        if (b is JoyButton.A or JoyButton.Touchpad && !down) { if (_pressing) Click(MouseButton.Left, false); return; }
        if (!down) return;
        if (Wheel.IsOpen)
        {
            switch (b)
            {
                case JoyButton.A: Wheel.Run(); _spent = true; break;
                case JoyButton.B: Wheel.Close(); _spent = true; break;
                case JoyButton.LeftStick: if (Wheel.What == Game.Wheel.Kind.Chat) Wheel.Close(); break;
                case JoyButton.X: Wheel.Second(); break;
                case JoyButton.Y: Wheel.Third(); break;
                case JoyButton.DpadLeft or JoyButton.LeftShoulder: Wheel.Turn(-1); break;
                case JoyButton.DpadRight or JoyButton.RightShoulder: Wheel.Turn(1); break;
            }
            return;
        }
        bool design = m.Playing && m.Designer.IsOpen;
        switch (b)
        {
            case JoyButton.A or JoyButton.Touchpad: Drives = true; Click(MouseButton.Left, true); break;
            case JoyButton.B: if (_pressing) { _pressing = false; m.DropBox(); } else m.Back(); break;
            case JoyButton.X: if (design || m.InWorld) Click(MouseButton.Right, true); break;
            case JoyButton.Y: if (design) m.Designer.OnKey(Key.Enter); else if (m.InWorld) AttackMove(); break;
            case JoyButton.LeftShoulder or JoyButton.RightShoulder:
                int side = b == JoyButton.LeftShoulder ? -1 : 1;
                if (design) m.Designer.Rotate(side);
                else if (m.Playing && m.Plans.IsOpen) m.Plans.Flip();
                else if (m.InWorld) Fighters(b);
                break;
            case JoyButton.LeftStick: if (!_pressing) m.Chat.OpenWheel(); break;
            case JoyButton.RightStick: if (m.InWorld) m.Centre(m.Selected); break;
            case JoyButton.Start:
                if (!m.Playing || m.Over) { if (m.Playing && m.Plans.IsOpen) m.Plans.Close(); break; }
                if (design) m.Designer.Close(); else m.Paused = !m.Paused;
                break;
            case JoyButton.Back:
                if (!m.Playing || m.Over || m.Paused && !m.W.Options.Arena) break;
                if (design) m.Designer.Close();
                else if (_lt) m.ToggleShop();
                else m.Designer.Open();
                break;
            case JoyButton.DpadUp or JoyButton.DpadDown or JoyButton.DpadLeft or JoyButton.DpadRight:
                if (QuickSelects) Quick(b); else { _repeatWait = 0.35; Jump(Direction() ?? Vector2.Zero); }
                break;
        }
    }

    Vector2? Direction() => _down.Contains(JoyButton.DpadUp) ? Vector2.Up : _down.Contains(JoyButton.DpadDown) ? Vector2.Down : _down.Contains(JoyButton.DpadLeft) ? Vector2.Left : _down.Contains(JoyButton.DpadRight) ? Vector2.Right : null;

    /// <summary>In the open field the D-pad selects things; wherever there are buttons to press it steps between them.</summary>
    bool QuickSelects => m.InWorld && !m.ShopOpen && !(m.W.Options.Arena && m.Ui.Hovering);

    void Jump(Vector2 d) { if (m.Ui.Next(d) is { } p) { MoveTo(p); m.Sfx.Play("click", -12); } }

    void AttackMove()
    {
        if (m.Ui.Hovering && m.Hud.MinimapPoint(m.Ui.Mouse) == null) return;
        if (!m.Selected.Any(e => e.Team == m.Me && e.Mobile)) { m.Hud.Say("Select units first"); return; }
        m.Cursor = Main.Mode.AttackMove;
        Click(MouseButton.Left, true); Click(MouseButton.Left, false);
        m.Cursor = Main.Mode.None;
    }

    bool Twice(JoyButton b)
    {
        bool twice = _lastBumperButton == b && Time.GetTicksMsec() - _lastBumper < 400;
        (_lastBumperButton, _lastBumper) = (b, Time.GetTicksMsec());
        return twice;
    }

    void Fighters(JoyButton b)
    {
        bool all = b == JoyButton.LeftShoulder;
        var screen = new Rect2(0, 13, m.Ui.Size.X, m.Ui.Size.Y - 13 - Hud.BarH);
        var found = m.W.Entities.Where(e => e.Team == m.Me && e.Kind is Kind.Unit or Kind.Hero && e.Team == m.Me && (all || screen.HasPoint(m.View!.ScreenOf(e)))).Select(e => e.Id).ToList();
        if (found.Count == 0) { m.Hud.Say(all ? "No army yet" : "No fighters on screen"); return; }
        m.Select(found, _lt);
        if (Twice(b)) m.Centre(m.Selected);
    }

    void Quick(JoyButton b)
    {
        bool twice = Twice(b);
        switch (b)
        {
            case JoyButton.DpadUp:
                if (m.My.HeroId == 0) { m.Hud.Say("Your hero is down"); break; }
                m.Select([m.My.HeroId], _lt); if (twice) m.Centre(m.Selected);
                break;
            case JoyButton.DpadDown: m.SelectIdle(); break;
            case JoyButton.DpadLeft:
                var sites = m.W.Entities.Where(e => e.Team == m.Me && e.Kind is Kind.Base or Kind.Factory && e.Team == m.Me).OrderBy(e => e.Kind == Kind.Base ? 0 : 1).ThenBy(e => e.Id).ToList();
                if (sites.Count == 0) break;
                int at = sites.FindIndex(e => m.Sel.Count == 1 && m.Sel.Contains(e.Id));
                m.Select([sites[(at + 1) % sites.Count].Id]); m.Centre(m.Selected);
                break;
            case JoyButton.DpadRight: m.GoToAlert(); break;
        }
    }

    void OpenWheel()
    {
        if (_pressing) return;
        if (m.Playing && m.Designer.IsOpen) Wheel.Open(Wheel.Kind.Designer);
        else if (m.InWorld) Wheel.Open(_lt ? Wheel.Kind.Groups : m.Hud.HasCommands ? Wheel.Kind.Commands : Wheel.Kind.General);
    }

    public void Shake(float weak, float strong, float seconds) { if (Active && Rumble && _device >= 0 && !m.Testing) Input.StartJoyVibration(_device, weak, strong, seconds); }

    // ---------------------------------------------------------------- what the buttons do right now

    public void Hints(Ui ui)
    {
        if (!Active) return;
        var h = new List<(Btn, string)>();
        bool low = false; // over the bottom bar, where a panel covers the usual place
        if (!m.Playing) { h.AddRange([(Btn.Pad, "Move"), (Btn.A, "Select"), (Btn.B, "Back")]); low = true; }
        else if (Wheel.IsOpen) return;
        else if (m.Designer.IsOpen) { h.AddRange([(Btn.A, m.Designer.Holding ? "Place" : "Pick up"), (Btn.X, "Remove"), (Btn.LB, ""), (Btn.RB, "Turn"), (Btn.Y, "Save"), (Btn.RT, "Tools"), (Btn.B, m.Designer.Holding ? "Drop" : "Close")]); low = true; }
        else if (m.Plans.IsOpen) { h.AddRange([(Btn.LB, ""), (Btn.RB, "Side"), (Btn.A, "Select"), (Btn.B, "Back")]); low = true; }
        else if (m.Paused || m.Over) { h.AddRange([(Btn.Pad, "Move"), (Btn.A, "Select")]); if (!m.Over) h.Add((Btn.B, m.Online ? "Close" : "Resume")); }
        else if (m.ShopOpen) h.AddRange([(Btn.Pad, "Move"), (Btn.A, "Buy or sell"), (Btn.B, "Close")]);
        else if (m.Cursor != Main.Mode.None) h.AddRange([(Btn.A, m.Cursor is Main.Mode.Place or Main.Mode.Spawn ? "Place" : "Go"), (Btn.LT, "Several"), (Btn.B, "Cancel")]);
        else if (_lt) h.AddRange([(Btn.A, "Add"), (Btn.X, "Queue"), (Btn.RT, "Groups"), (Btn.RS, "Zoom"), (Btn.View, "Shop")]);
        else if (m.Hud.HasCommands) { h.Add((Btn.X, m.Selected.All(e => e.IsBuilding) ? "Rally" : "Order")); if (m.Selected.Any(e => e.Mounts.Length > 0 && e.Mobile)) h.Add((Btn.Y, "Attack")); h.AddRange([(Btn.RT, "Commands"), (Btn.LT, "More"), (Btn.B, "Deselect")]); }
        else h.AddRange([(Btn.A, "Select"), (Btn.LB, "Army"), (Btn.Pad, "Jump"), (Btn.RT, "Menu"), (Btn.View, "Design")]);
        Strip(ui, h, ui.Size.X - 4, low ? ui.Size.Y - 18 : ui.Size.Y - Hud.BarH - 18);
    }

    /// <summary>Buttons with their meaning in a row that ends at this x.</summary>
    public void Strip(Ui ui, List<(Btn b, string text)> hints, float right, float y)
    {
        float w = hints.Sum(h => Glyphs.Size + (h.text.Length > 0 ? h.text.Length * 6 + 8 : 1)), x = right - w;
        ui.Fill(new(x - 3, y, w, Glyphs.Size + 1), Pal.Black);
        foreach (var (b, text) in hints)
        {
            Glyphs.Draw(ui, Look, b, x, y); x += Glyphs.Size + 1;
            if (text.Length > 0) { ui.Text(x + 1, y + 5, text, Pal.White); x += text.Length * 6 + 7; }
        }
    }
}
