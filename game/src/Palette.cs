using Godot;
using GunGrid.Sim;

namespace GunGrid.Game;

/// <summary>The Tandy 1000 / CGA 16 colours. Bright ones are kept for units, shots and the interface.</summary>
public static class Pal
{
    static Color C(uint rgb) => new((rgb << 8) | 0xFF);
    public static readonly Color Black = C(0x000000), Blue = C(0x0000AA), Green = C(0x00AA00), Cyan = C(0x00AAAA), Red = C(0xAA0000), Magenta = C(0xAA00AA),
        Brown = C(0xAA5500), Grey = C(0xAAAAAA), Dark = C(0x555555), LBlue = C(0x5555FF), LGreen = C(0x55FF55), LCyan = C(0x55FFFF), LRed = C(0xFF5555),
        LMagenta = C(0xFF55FF), Yellow = C(0xFFFF55), White = C(0xFFFFFF);

    /// <summary>In the order of Lobby.Colours.</summary>
    static readonly (Color light, Color dark)[] Players = [(LCyan, Cyan), (LRed, Red), (Yellow, Brown), (LGreen, Green), (LBlue, Blue), (White, Grey), (Grey, Dark), (Brown, Dark)];
    public static Color Player(int colour) => Players[colour].light;

    static World? _w; static int _me; static int[]? _colours;
    /// <summary>With two players you are always cyan and the opponent red. With more, everybody has the colour chosen in the lobby, on every screen.</summary>
    public static void Use(World w, int me, int[]? colours) { _w = w; _me = me; _colours = w.Teams.Length > 2 ? colours ?? [.. w.Teams.Select(t => t.Index)] : null; }
    static (Color light, Color dark) Of(int t) => t >= World.Neutral ? (LMagenta, Magenta) : _colours is { } c && t < c.Length ? Players[c[t]] : Players[t == _me ? 0 : 1];
    public static Color Team(int t) => Of(t).light;
    public static Color TeamDark(int t) => Of(t).dark;
    /// <summary>Friend or foe, whatever the player's colour.</summary>
    public static Color Side(int t) => t >= World.Neutral ? LMagenta : t == _me ? LCyan : _w!.Allied(t, _me) ? LGreen : LRed;

    public static Color Shot(DamageType d) => d switch
    {
        DamageType.Flame => LRed, DamageType.Acid => LGreen, DamageType.Ice => LBlue, DamageType.Artillery => White,
        DamageType.Piercing => LMagenta, DamageType.Flak => Grey, _ => Yellow,
    };

    public static Color Module(ModuleDef d) => d.Kind switch
    {
        ModuleKind.Body => LCyan,
        ModuleKind.Connector => Grey,
        ModuleKind.Weapon => Shot(d.DamageType),
        _ => d.Global ? LGreen : Yellow,
    };
}
