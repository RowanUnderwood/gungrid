using Godot;

namespace GunGrid.Game;

/// <summary>Buttons by position, named after an Xbox controller. The order is that of the columns in assets/glyphs.png.</summary>
public enum Btn { A, B, X, Y, LB, RB, LT, RT, View, Menu, LS, RS, R3, Pad, Up, Right, Down, Left, Sideways }

/// <summary>Whose buttons to show. The order is that of the rows in assets/glyphs.png.</summary>
public enum Family { Xbox, PS5, Deck }

/// <summary>Pictures and names of controller buttons. The pictures are by Kenney (CC0), made with tools/glyphs.py.</summary>
public static class Glyphs
{
    public const int Size = 16;
    static ImageTexture? _sheet;

    static ImageTexture Sheet()
    {
        if (_sheet != null) return _sheet;
        // Part of the assembly, so it needs no import step.
        using var s = typeof(Glyphs).Assembly.GetManifestResourceStream("glyphs.png")!;
        var data = new byte[s.Length]; s.ReadExactly(data);
        using var img = new Image(); img.LoadPngFromBuffer(data);
        return _sheet = ImageTexture.CreateFromImage(img);
    }

    public static void Draw(Ui ui, Family f, Btn b, float x, float y) =>
        ui.DrawTextureRectRegion(Sheet(), new Rect2(MathF.Floor(x), MathF.Floor(y), Size, Size), new Rect2((int)b * Size, (int)f * Size, Size, Size));

    /// <summary>For running text, where a picture does not fit.</summary>
    public static string Name(Family f, Btn b) => (f, b) switch
    {
        (Family.PS5, Btn.A) => "Cross", (Family.PS5, Btn.B) => "Circle", (Family.PS5, Btn.X) => "Square", (Family.PS5, Btn.Y) => "Triangle",
        (Family.PS5, Btn.View) => "Create", (Family.PS5, Btn.Menu) => "Options",
        (Family.PS5 or Family.Deck, Btn.LB) => "L1", (Family.PS5 or Family.Deck, Btn.RB) => "R1", (Family.PS5 or Family.Deck, Btn.LT) => "L2", (Family.PS5 or Family.Deck, Btn.RT) => "R2",
        (_, Btn.LS) => "Left stick", (_, Btn.RS) => "Right stick", (_, Btn.R3) => "Press right stick", (_, Btn.Pad) => "D-pad",
        _ => b.ToString(),
    };

    /// <summary>
    /// The family by USB ids. Behind Steam Input the engine still reports the real controller, as long as Steam started the game.
    /// Otherwise all that is left is Steam's own virtual pad, which on a Deck is most likely the Deck.
    /// </summary>
    public static Family Of(int vendor, int product, bool onDeck) => vendor switch
    {
        0x054C => Family.PS5,
        0x28DE when product != 0x11FF || onDeck => Family.Deck,
        _ => Family.Xbox,
    };
}
