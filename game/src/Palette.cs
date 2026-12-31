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

    /// <summary>The side this player has.</summary>
    public static int Mine;
    /// <summary>You are always cyan and the opponent red, whichever side you have. Rogues are magenta.</summary>
    public static Color Team(int t) => t >= World.Neutral ? LMagenta : t == Mine ? LCyan : LRed;
    public static Color TeamDark(int t) => t >= World.Neutral ? Magenta : t == Mine ? Cyan : Red;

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
