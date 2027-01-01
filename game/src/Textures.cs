using Godot;

namespace GunGrid.Game;

/// <summary>Loads embedded lossless PNG textures so palette colours stay exact on every platform without a Godot import step.</summary>
public static class Textures
{
    static readonly Dictionary<string, ImageTexture> _cache = [];

    public static ImageTexture Get(string name)
    {
        if (_cache.TryGetValue(name, out var tex)) return tex;
        using var s = typeof(Textures).Assembly.GetManifestResourceStream("textures/" + name)
            ?? throw new FileNotFoundException($"Embedded texture not found: textures/{name}");
        var data = new byte[s.Length]; s.ReadExactly(data);
        using var img = new Image(); img.LoadPngFromBuffer(data);
        return _cache[name] = ImageTexture.CreateFromImage(img);
    }
}
