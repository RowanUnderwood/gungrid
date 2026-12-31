using Godot;
using GunGrid.Net;
using GunGrid.Sim;
using NVec = System.Numerics.Vector2;
using Signal = GunGrid.Sim.Signal;

namespace GunGrid.Game;

/// <summary>
/// Typed messages between people, and the wheel of quick messages. Those to the team are orders with a place, so that AI team
/// mates understand them too; everything else is only text and never reaches the simulation or the match log.
/// </summary>
public sealed class Chat(Main m)
{
    const ulong Shown = 12000;
    const int Wide = 98;
    static readonly string[] Phrases = ["GOOD LUCK", "GOOD GAME", "NICE", "ONE MOMENT", "READY", "SORRY"];

    readonly List<(ChatLine line, string text, ulong until)> _lines = [];
    /// <summary>Lobby ids of people whose messages are not shown.</summary>
    readonly HashSet<int> _muted = [];
    /// <summary>The lobby id of each player in the match, or -1 for the AI.</summary>
    int[] _ids = [];
    string _text = ""; bool _all; NVec? _at;
    public bool Typing { get; private set; }

    Session? S => m.Net.Session;
    /// <summary>Somebody is there to read it, and no other screen needs the keys.</summary>
    bool CanTalk => S is { Phase: Phase.Lobby or Phase.Playing, Lobby.Humans: > 1 } && (m.Playing ? m.Online && !m.Designer.IsOpen && !m.Plans.IsOpen : m.Net.InLobby);
    bool Allies => m.Playing && m.W.Winner < 0 && m.W.Teams.Any(t => t.Index != m.Me && !t.Out && m.W.Allied(t.Index, m.Me));
    /// <summary>A person on the own side. Without one, Enter writes to everybody.</summary>
    bool Friends => m.Playing && m.W.Winner < 0 && m.W.Teams.Any(t => t.Index != m.Me && t.Human && m.W.Allied(t.Index, m.Me));

    public void Clear() { _lines.Clear(); _muted.Clear(); _ids = []; Typing = false; if (WheelOpen) m.Pad.Wheel.Close(); }
    /// <summary>Remembers who is who, since a seat is empty once its player has left.</summary>
    public void Begin(MatchStart s, Lobby l) => _ids = [.. s.Players.Select((p, i) => p.Human ? l.Seats.Where(x => x.Kind == SeatKind.Human && l.PlayerOf(x.Id) == i).Select(x => x.Id).DefaultIfEmpty(-1).First() : -1)];

    public void Hear(ChatLine c)
    {
        if (_muted.Contains(c.From)) return;
        string to = !m.Playing ? "" : c.All ? "[ALL] " : "[TEAM] ";
        foreach (string row in Ui.Wrap($"{to}{c.Name}: {c.Text}", Wide).Split('\n')) _lines.Add((c, row, Time.GetTicksMsec() + Shown));
        if (_lines.Count > 60) _lines.RemoveRange(0, _lines.Count - 60);
        if (S?.Id != c.From) m.Sfx.Play("click");
    }

    /// <summary>For tests.</summary>
    public bool Heard(string text) => _lines.Any(l => l.text.Contains(text));

    public bool Muted(int id) => _muted.Contains(id);
    public void Mute(int id) { if (!_muted.Remove(id)) _muted.Add(id); }
    /// <summary>The same by player, for quick messages in a match.</summary>
    public bool MutedPlayer(int team) => m.Online && team < _ids.Length && _ids[team] >= 0 && _muted.Contains(_ids[team]);
    /// <summary>Other people who are still in the match.</summary>
    public IEnumerable<(int id, int team)> Others => m.Online ? _ids.Select((id, t) => (id, t)).Where(p => p.id >= 0 && p.t != m.Me && m.W.Teams[p.t].Human) : [];

    // ---------------------------------------------------------------- typing

    public void Write(bool all) { if (!CanTalk) return; m.Pad.Wheel.Close(); Typing = true; _text = ""; _all = all || !Friends; }

    /// <summary>One step back. True if there was something to close.</summary>
    public bool Back() { bool was = Typing; Typing = false; return was; }

    void Say(string text, bool all) { if (S?.Say(text, all) == false) { if (m.Playing) m.Hud.Say("Not so fast"); m.Sfx.Play("error"); } }

    bool WheelOpen => m.Pad.Wheel is { IsOpen: true, What: Wheel.Kind.Chat };

    /// <summary>Returns true if the input was meant for the chat.</summary>
    public bool Take(InputEvent ev)
    {
        if (ev is InputEventMouseButton b && WheelOpen && !m.Pad.Active)
        {
            if (b.Pressed && b.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown) m.Pad.Wheel.Turn(b.ButtonIndex == MouseButton.WheelUp ? -1 : 1);
            else if (b.Pressed) { if (b.ButtonIndex == MouseButton.Left && m.Pad.Wheel.PointAt(b.Position)) m.Pad.Wheel.Run(); m.Pad.Wheel.Close(); }
            return true;
        }
        if (ev is not InputEventKey { Pressed: true } k) return false;
        if (Typing && !CanTalk) Typing = false;
        if (Typing)
        {
            if (k.Keycode == Key.Escape) Typing = false;
            else if (k.Keycode is Key.Enter or Key.KpEnter) { if (k.Echo) return true; Typing = false; if (_text.Trim().Length > 0) Say(_text, _all); }
            else if (k.Keycode == Key.Tab) { if (Friends) _all = !_all; }
            else if (k.Keycode == Key.Backspace) { if (_text.Length > 0) _text = _text[..^1]; }
            else if (k.Keycode == Key.V && k.CtrlPressed) Add(DisplayServer.ClipboardGet().Trim());
            else if (k.Unicode is >= 32 and < 127 && !k.CtrlPressed) Add(((char)k.Unicode).ToString());
            return true;
        }
        if (WheelOpen)
        {
            var key = k.PhysicalKeycode == Key.None ? k.Keycode : k.PhysicalKeycode;
            if (k.Echo) return true;
            if (key is >= Key.Key1 and <= Key.Key8) { m.Pad.Wheel.Choose((int)(key - Key.Key1)); m.Pad.Wheel.Run(); }
            else if (key is Key.H or Key.Tab) { if (!m.Pad.Wheel.Turn(1)) m.Pad.Wheel.Close(); }
            else m.Pad.Wheel.Close();
            return true;
        }
        if (k.Echo) return false;
        if (k.Keycode is Key.Enter or Key.KpEnter && CanTalk) { Write(k.ShiftPressed); return true; }
        if ((k.PhysicalKeycode == Key.None ? k.Keycode : k.PhysicalKeycode) == Key.H && (m.InWorld || CanTalk)) { OpenWheel(); return true; }
        return false;
    }

    void Add(string s) { _text = new string([.. (_text + s).Where(c => c is >= ' ' and <= '~').Take(Session.MaxChat)]); }

    // ---------------------------------------------------------------- the wheel

    /// <summary>Quick messages. The place they mean is where the pointer was when the wheel opened.</summary>
    public void OpenWheel()
    {
        if (WheelOpen) { m.Pad.Wheel.Close(); return; }
        if (m.Playing && (m.Designer.IsOpen || m.Plans.IsOpen)) return;
        _at = m.Playing ? m.Hud.MinimapPoint(m.Ui.Mouse) ?? m.View!.GroundAt(m.Ui.Mouse) : null;
        if (Slices().All(s => s == null)) { if (m.InWorld) m.Hud.Say("Nobody to talk to"); return; }
        Typing = false; m.Pad.Wheel.Open(Wheel.Kind.Chat);
    }

    public Wheel.Slice?[] Slices()
    {
        var all = new Wheel.Slice?[16];
        string N(int i) => m.Pad.Active ? "" : $"{i + 1} ";
        if (Allies && !m.My.Out && !m.My.GaveUp)
            foreach (var s in Enum.GetValues<Signal>())
                all[(int)s] = new(N((int)s) + Main.Said(s), "To your side. " + s switch
                {
                    Signal.Attack => "AI team mates join an attack where the pointer is.", Signal.Help => "AI team mates send help to where the pointer is.", Signal.FallBack => "AI team mates break off their attack.",
                    Signal.EnemyHere => "Marks the place under the pointer.", _ => "Just a word.",
                }, () => { var at = _at ?? m.View!.Focus; m.Send(new() { Type = CommandType.Signal, Arg = (int)s, X = at.X, Y = at.Y }); }, Colour: s is Signal.Attack or Signal.Help or Signal.EnemyHere ? Pal.Yellow : null);
        if (CanTalk)
        {
            for (int i = 0; i < Phrases.Length; i++) { string p = Phrases[i]; all[8 + i] = new(N(i) + p, "To everybody", () => Say(p, true)); }
            string how = m.Pad.Look == Family.Deck ? " On a Steam Deck, Steam + X opens the keyboard." : "";
            if (Friends) all[14] = new(N(6) + "WRITE TO TEAM", "Type a message to your side." + how, () => Write(false), Colour: Pal.LCyan);
            all[15] = new(N(7) + "WRITE TO ALL", "Type a message to everybody." + how, () => Write(true), Colour: Pal.LCyan);
        }
        return all;
    }

    // ---------------------------------------------------------------- drawing

    Color Colour(ChatLine c)
    {
        if (m.Playing) return Pal.Team(c.Team);
        return S?.Lobby is { } l && l.Seats.Length > 2 && l.SeatOf(c.From) is >= 0 and var at ? Pal.Player(l.Seats[at].Colour) : c.From == S?.Id ? Pal.LCyan : Pal.LRed;
    }

    public void Draw(Ui ui)
    {
        bool lobby = !m.Playing;
        if (S == null || lobby && !m.Net.InLobby || !lobby && !m.Online) return;
        if (Typing && !CanTalk) Typing = false;
        // Each screen leaves another part free: the row for typing, and how many rows of messages fit above it.
        bool covered = !lobby && (m.Designer.IsOpen || m.Plans.IsOpen);
        float y = lobby ? ui.Size.Y - 26 : covered ? ui.Size.Y - 1 : ui.Size.Y - Hud.BarH - (m.Over || m.Paused ? 12 : 64);
        int rows = lobby ? 3 : covered || m.Paused && !m.Over ? 1 : 5;
        var seen = _lines.Where(l => lobby || l.until > Time.GetTicksMsec()).TakeLast(rows).ToList();
        for (int i = 0; i < seen.Count; i++)
        {
            float at = y - (seen.Count - i) * 10;
            ui.Fill(new(4, at - 1, seen[i].text.Length * 6 + 4, 10), Pal.Black); ui.Text(6, at, seen[i].text, Colour(seen[i].line));
        }
        if (Typing)
        {
            string line = $"{(lobby ? "Say" : _all ? "To all" : "To team")}: {_text}{(Time.GetTicksMsec() % 800 < 400 ? "_" : " ")}";
            int fit = (int)(ui.Size.X - 16) / 6; if (line.Length > fit) line = ".." + line[^(fit - 2)..];
            ui.Fill(new(3, y - 2, ui.Size.X - 6, 12), Pal.Black); ui.Box(new(3, y - 2, ui.Size.X - 6, 12), _all || lobby ? Pal.White : Pal.LGreen); ui.Text(7, y, line, Pal.White);
        }
        else if (lobby && CanTalk) ui.Text(6, y, m.Pad.Active ? "Press the left stick to talk" : "Enter  write    H  quick messages", Pal.Grey);
    }
}
