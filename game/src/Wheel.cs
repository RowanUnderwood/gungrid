using Godot;
using GunGrid.Sim;

namespace GunGrid.Game;

/// <summary>
/// The command wheel: hold the trigger, point with a stick, let go. Every action keeps its place, so that it can be learned.
/// Its contents are asked for anew each frame, because prices and production change while it is open.
/// </summary>
public sealed class Wheel(Main m, Pad pad)
{
    public enum Kind { Commands, General, Groups, Designer, Chat }

    /// <param name="Second">Done by X, <paramref name="Third"/> by Y. Only the group wheel uses them.</param>
    public sealed record Slice(string Label, string Tip, Action Act, bool Enabled = true, bool On = false, Color? Colour = null, Action? Second = null, Action? Third = null);

    const int Count = 8;
    const float Inner = 30, Outer = 96;
    public bool IsOpen { get; private set; }
    public Kind What { get; private set; }
    public int Page { get; private set; }
    public int Pick { get; private set; } = -1;

    public void Open(Kind what) { (IsOpen, What, Page, Pick) = (true, what, 0, -1); m.Sfx.Play("click", -8); }
    public void Close() => IsOpen = false;

    /// <summary>Pages with something on them, each of eight places clockwise from the top.</summary>
    List<Slice?[]> Pages()
    {
        var all = What switch { Kind.Commands => m.Hud.CommandSlices(), Kind.General => m.Hud.GeneralSlices(), Kind.Groups => m.Hud.GroupSlices(), Kind.Chat => m.Chat.Slices(), _ => m.Designer.Slices() };
        var pages = all.Chunk(Count).Where(p => p.Any(s => s != null)).ToList();
        Page = Math.Clamp(Page, 0, Math.Max(0, pages.Count - 1));
        return pages;
    }

    Slice? Current() => Pages() is { Count: > 0 } p && Pick >= 0 && Pick < p[Page].Length ? p[Page][Pick] : null;

    /// <summary>The choice stays when the stick returns to the middle, so that letting go of both at once works.</summary>
    public void Point(Vector2 stick)
    {
        if (stick.Length() < 0.55f) return;
        int to = Mathf.PosMod(Mathf.RoundToInt((stick.Angle() + MathF.PI / 2) / (MathF.Tau / Count)), Count);
        if (to != Pick) { Pick = to; if (Current() != null) m.Sfx.Play("click", -16); }
    }

    /// <summary>The same with the mouse. False: not on the wheel.</summary>
    public bool PointAt(Vector2 mouse) { var d = mouse - At(m.Ui); if (d.Length() is < Inner or > Outer + 4) return false; Point(d.Normalized()); return Current() != null; }
    public void Choose(int place) => Pick = place;

    /// <summary>False if there is only one page.</summary>
    public bool Turn(int by) { int n = Pages().Count; if (n > 1) { Page = Mathf.PosMod(Page + by, n); m.Sfx.Play("click", -8); } return n > 1; }

    /// <summary>Does what is pointed at and stays open, unless that led somewhere else. Returns true if the wheel has closed.</summary>
    public bool Run()
    {
        if (Current() is not { } s) return false;
        if (!s.Enabled) { m.Sfx.Play("error"); return false; }
        m.Sfx.Play("click");
        bool designing = m.Designer.IsOpen, shop = m.ShopOpen;
        s.Act();
        if (m.Cursor != Main.Mode.None || m.Designer.IsOpen != designing || m.ShopOpen != shop || m.Paused || What is Kind.General or Kind.Groups or Kind.Chat) Close();
        return !IsOpen;
    }

    public void Release() { Run(); Close(); }
    public void Second() { if (Current()?.Second is { } a) { a(); m.Sfx.Play("click"); } }
    public void Third() { if (Current()?.Third is { } a) { a(); m.Sfx.Play("click"); } }

    // ---------------------------------------------------------------- drawing

    static Vector2 At(Ui ui) => new(MathF.Floor(ui.Size.X / 2) - 90, MathF.Floor((ui.Size.Y - Hud.BarH) / 2) + 4);
    static Vector2 Dir(float turn) => Vector2.Up.Rotated(turn * MathF.Tau / Count);

    static void Sector(Ui ui, Vector2 at, int i, float r0, float r1, Color c)
    {
        const int steps = 5; const float gap = 0.03f;
        var p = new Vector2[(steps + 1) * 2];
        for (int k = 0; k <= steps; k++)
        {
            float a = i - 0.5f + gap + (1 - 2 * gap) * k / steps;
            p[k] = at + Dir(a) * r1; p[^(k + 1)] = at + Dir(a) * r0;
        }
        ui.DrawColoredPolygon(p, c);
    }

    public void Draw(Ui ui)
    {
        if (!IsOpen) return;
        var pages = Pages();
        if (pages.Count == 0) { Close(); return; }
        var page = pages[Page];
        var at = At(ui);
        if (What == Kind.Chat && !pad.Active) PointAt(ui.Mouse);
        ui.DrawCircle(at, Outer + 4, Pal.Black);
        for (int i = 0; i < Count; i++)
        {
            var s = i < page.Length ? page[i] : null;
            bool here = i == Pick && s != null;
            Sector(ui, at, i, Inner, Outer + (here ? 3 : 0), here ? (s!.Enabled ? Pal.White : Pal.Grey) : s == null ? Pal.Black : s.On ? Pal.LCyan : Pal.Dark);
            Sector(ui, at, i, Inner + 2, Outer - 2 + (here ? 3 : 0), here && s!.Enabled || s is { On: true } ? Pal.Blue : Pal.Black);
            if (s == null) continue;
            var lines = Ui.Wrap(s.Label, 9).Split('\n');
            var mid = at + Dir(i) * (Inner + Outer + 6) / 2;
            for (int k = 0; k < lines.Length; k++)
            {
                string line = lines[k][..Math.Min(9, lines[k].Length)];
                ui.Text(mid.X - line.Length * 3, mid.Y - lines.Length * 4.5f + k * 9 + 1, line, s.Enabled ? s.Colour ?? Pal.White : Pal.Dark);
            }
        }
        string middle = pages.Count > 1 ? $"{Page + 1}/{pages.Count}" : "";
        ui.Text(at.X - middle.Length * 3, at.Y - 3, middle, Pal.Yellow);

        // Beside it: what the choice does, then the buttons.
        float x = at.X + Outer + 14, y = at.Y - 66; const int w = 212;
        string title = What switch { Kind.Commands => "COMMANDS", Kind.General => "MENU", Kind.Groups => "GROUPS", Kind.Chat => "QUICK MESSAGES", _ => "TOOLS" };
        string tip = Pick >= 0 && Pick < page.Length && page[Pick] is { } chosen ? ui.Plain(chosen.Label.Replace('\n', ' ') + "\n" + chosen.Tip) + (chosen.Enabled ? "" : "\nNot possible right now.") : pad.Active ? "Point with a stick" : "Press a number or click";
        tip = Ui.Wrap(tip, w / 6 - 2);
        int rows = tip.Count(c => c == '\n') + 1;
        ui.Fill(new(x, y, w, rows * 9 + 22), Pal.Black); ui.Box(new(x, y, w, rows * 9 + 22), Pal.LCyan);
        ui.Text(x + 6, y + 5, title, Pal.LCyan); ui.Text(x + 6, y + 17, tip, Pal.White);
        y += rows * 9 + 26;
        void Line(params (Btn, string)[] h) { var l = h.ToList(); pad.Strip(ui, l, x + 3 + l.Sum(k => Glyphs.Size + (k.Item2.Length > 0 ? k.Item2.Length * 6 + 8 : 1)), y); y += 18; }
        if (What == Kind.Chat && !pad.Active) { string keys = pages.Count > 1 ? "Esc  close    H  other page" : "Esc  close"; ui.Fill(new(x, y, keys.Length * 6 + 8, 11), Pal.Black); ui.Text(x + 4, y + 2, keys, Pal.Grey); return; }
        if (What == Kind.Chat) Line((Btn.A, "Send"), (Btn.B, "Close")); else Line((Btn.RT, "Release: do it"), (Btn.B, "Close"));
        if (What == Kind.Chat) { }
        else if (What == Kind.Groups) Line((Btn.X, "Put selection in"), (Btn.Y, "Empty"));
        else if (What != Kind.General) Line((Btn.A, "Do it, stay open"));
        if (pages.Count > 1) Line((Btn.Sideways, "Other page"));
    }
}
