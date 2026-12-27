using Godot;

namespace GunGrid.Game;

/// <summary>Immediate-mode drawing and widgets at the game's native resolution, with a built-in 5x7 pixel font.</summary>
public sealed partial class Ui : Control
{
    // One string of five column bytes per character from space to tilde; bit 0 is the top row.
    const string Glyphs =
        "0000000000 00005F0000 0007000700 147F147F14 242A7F2A12 2313086462 3649552250 0005030000 001C224100 0041221C00 14083E0814 08083E0808 0050300000 0808080808 0060600000 2010080402 " +
        "3E5149453E 00427F4000 4261514946 2141454B31 1814127F10 2745454539 3C4A494930 0171090503 3649494936 064949291E 0036360000 0056360000 0814224100 1414141414 0041221408 0201510906 " +
        "324979413E 7E1111117E 7F49494936 3E41414122 7F4141221C 7F49494941 7F09090901 3E4149497A 7F0808087F 00417F4100 2040413F01 7F08142241 7F40404040 7F020C027F 7F0408107F 3E4141413E " +
        "7F09090906 3E4151215E 7F09192946 4649494931 01017F0101 3F4040403F 1F2040201F 3F4038403F 6314081463 0708700807 6151494543 007F414100 0204081020 0041417F00 0402010204 4040404040 " +
        "0001020400 2054545478 7F48444438 3844444420 384444487F 3854545418 087E090102 0C5252523E 7F08040478 00447D4000 2040443D00 7F10284400 00417F4000 7C04180478 7C08040478 3844444438 " +
        "7C14141408 081414187C 7C08040408 4854545420 043F444020 3C4040207C 1C2040201C 3C4030403C 4428102844 0C5050503C 4464544C44 0008364100 00007F0000 0041360800 1008081008";

    ImageTexture _font = null!;
    public Vector2 Mouse { get; private set; }
    public bool Pressed { get; private set; }
    public bool RightPressed { get; private set; }
    public bool Down { get; private set; }
    /// <summary>True when the pointer is over a panel, so the world should ignore it.</summary>
    public bool Hovering { get; private set; }
    public int Wheel { get; private set; }
    bool _hoverNext;
    readonly List<(Vector2 pos, string text)> _tip = [];
    public Action<Ui>? Paint;
    public Action? Clicked;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        TextureFilter = TextureFilterEnum.Nearest;
        var img = Image.CreateEmpty(95 * 6, 8, false, Image.Format.Rgba8);
        var parts = Glyphs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int g = 0; g < parts.Length; g++)
            for (int x = 0; x < 5; x++)
            {
                int col = Convert.ToInt32(parts[g].Substring(x * 2, 2), 16);
                for (int y = 0; y < 8; y++) if ((col >> y & 1) != 0) img.SetPixel(g * 6 + x, y, Colors.White);
            }
        _font = ImageTexture.CreateFromImage(img);
    }

    public void Feed(InputEvent e)
    {
        if (e is InputEventMouse at) Mouse = at.Position.Floor();
        if (e is InputEventMouseButton b)
        {
            if (b.ButtonIndex == MouseButton.Left) { Down = b.Pressed; Pressed |= b.Pressed; }
            if (b.ButtonIndex == MouseButton.Right) RightPressed |= b.Pressed;
            if (b.Pressed && b.ButtonIndex == MouseButton.WheelUp) Wheel--;
            if (b.Pressed && b.ButtonIndex == MouseButton.WheelDown) Wheel++;
        }
    }

    public override void _Process(double delta) { QueueRedraw(); }

    public override void _Draw()
    {
        _hoverNext = false;
        _tip.Clear();
        Paint?.Invoke(this);
        foreach (var (p, t) in _tip) DrawTip(p, t);
        Hovering = _hoverNext;
        Pressed = RightPressed = false;
        Wheel = 0;
    }

    /// <summary>Uses up this frame's click so widgets underneath do not also react.</summary>
    public void Consume() { Pressed = RightPressed = false; }

    // ---------------------------------------------------------------- drawing

    public void Text(float x, float y, string s, Color c, bool shadow = true)
    {
        if (shadow) Glyph(x + 1, y + 1, s, Pal.Black);
        Glyph(x, y, s, c);
    }

    void Glyph(float x, float y, string s, Color c)
    {
        float cx = MathF.Floor(x); y = MathF.Floor(y);
        foreach (char ch in s)
        {
            if (ch == '\n') { cx = MathF.Floor(x); y += 9; continue; }
            int i = ch - 32;
            if (i is > 0 and < 95) DrawTextureRectRegion(_font, new Rect2(cx, y, 5, 8), new Rect2(i * 6, 0, 5, 8), c);
            cx += 6;
        }
    }

    public void Centre(Rect2 r, string s, Color c) => Text(r.Position.X + (r.Size.X - s.Length * 6 + 1) / 2, r.Position.Y + (r.Size.Y - 7) / 2, s, c);
    public void Fill(Rect2 r, Color c) => DrawRect(r, c);
    public void Box(Rect2 r, Color c)
    {
        DrawRect(new(r.Position, new(r.Size.X, 1)), c); DrawRect(new(r.Position.X, r.End.Y - 1, r.Size.X, 1), c);
        DrawRect(new(r.Position, new(1, r.Size.Y)), c); DrawRect(new(r.End.X - 1, r.Position.Y, 1, r.Size.Y), c);
    }

    public bool Over(Rect2 r) => r.HasPoint(Mouse);

    public void Panel(Rect2 r, Color? edge = null)
    {
        Fill(r, Pal.Black);
        Box(r, edge ?? Pal.Dark);
        if (Over(r)) _hoverNext = true;
    }

    public bool Button(Rect2 r, string label, bool enabled = true, bool on = false, string? tip = null, Color? colour = null)
    {
        bool over = Over(r);
        if (over) _hoverNext = true;
        var c = !enabled ? Pal.Dark : colour ?? Pal.White;
        Fill(r, on ? Pal.Blue : over && enabled ? Pal.Dark : Pal.Black);
        Box(r, on ? Pal.LCyan : over && enabled ? Pal.White : Pal.Dark);
        Centre(r, label, over && !enabled ? Pal.Grey : c);
        if (over && tip != null) Tip(tip);
        if (!over || !Pressed) return false;
        Consume();
        if (enabled) Clicked?.Invoke();
        return enabled;
    }

    public void Tip(string text) => _tip.Add((Mouse, text));

    void DrawTip(Vector2 p, string t)
    {
        t = Wrap(t, 38);
        var lines = t.Split('\n');
        float w = lines.Max(l => l.Length) * 6 + 7, h = lines.Length * 9 + 6;
        float x = Math.Clamp(p.X + 10, 1, Size.X - w - 1), y = p.Y - h - 4;
        if (y < 1) y = Math.Min(p.Y + 14, Size.Y - h - 1);
        Fill(new(x, y, w, h), Pal.Black); Box(new(x, y, w, h), Pal.Yellow);
        Text(x + 4, y + 4, t, Pal.White, false);
    }

    public static string Wrap(string s, int width)
    {
        var o = new System.Text.StringBuilder();
        foreach (var para in s.Split('\n'))
        {
            int n = 0;
            foreach (var word in para.Split(' '))
            {
                if (n > 0 && n + 1 + word.Length > width) { o.Append('\n'); n = 0; }
                if (n > 0) { o.Append(' '); n++; }
                o.Append(word); n += word.Length;
            }
            o.Append('\n');
        }
        return o.ToString().TrimEnd('\n');
    }
}
