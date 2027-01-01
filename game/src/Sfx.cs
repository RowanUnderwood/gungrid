using Godot;

namespace GunGrid.Game;

/// <summary>sfxr-style sounds, synthesised at startup. No audio files.</summary>
public sealed partial class Sfx : Node
{
    const int Rate = 22050;
    readonly Dictionary<string, AudioStreamWav> _sounds = [];
    readonly Dictionary<string, double> _last = [];
    readonly List<AudioStreamPlayer> _players = [];
    double _now;
    int _next;
    public bool Muted;

    enum Wave { Square, Saw, Noise, Sine }

    static AudioStreamWav Make(Wave w, float f0, float f1, float seconds, float volume, float noise = 0, float step = 0, float stepAt = 0.5f)
    {
        int n = (int)(seconds * Rate);
        var data = new byte[n * 2];
        var r = new Random(7);
        float phase = 0, hold = 0;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n, f = f0 * MathF.Pow(f1 / f0, t) * (step > 0 && t > stepAt ? step : 1);
            float before = phase;
            phase += f / Rate;
            if ((int)(phase * 8) != (int)(before * 8)) hold = r.NextSingle() * 2 - 1; // noise pitched by the same sweep
            float p = phase % 1;
            float s = w switch { Wave.Square => p < 0.5f ? 1 : -1, Wave.Saw => p * 2 - 1, Wave.Sine => MathF.Sin(p * MathF.Tau), _ => hold };
            s = s * (1 - noise) + hold * noise;
            s *= volume * MathF.Min(1, i / 60f) * MathF.Pow(1 - t, 1.6f);
            short v = (short)(Math.Clamp(s, -1, 1) * 32000);
            data[i * 2] = (byte)v; data[i * 2 + 1] = (byte)(v >> 8);
        }
        return new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Data = data };
    }

    public override void _Ready()
    {
        for (int i = 0; i < 20; i++) { var p = new AudioStreamPlayer(); AddChild(p); _players.Add(p); }
        _sounds["cannon"] = Make(Wave.Square, 520, 110, 0.13f, 0.35f, 0.25f);
        _sounds["flame"] = Make(Wave.Noise, 900, 300, 0.14f, 0.18f);
        _sounds["acid"] = Make(Wave.Sine, 260, 700, 0.18f, 0.35f, 0.2f);
        _sounds["ice"] = Make(Wave.Square, 1500, 900, 0.12f, 0.2f);
        _sounds["artillery"] = Make(Wave.Square, 160, 40, 0.35f, 0.55f, 0.5f);
        _sounds["piercing"] = Make(Wave.Saw, 1900, 160, 0.24f, 0.32f);
        _sounds["flak"] = Make(Wave.Noise, 1500, 500, 0.09f, 0.3f);
        _sounds["hit"] = Make(Wave.Noise, 700, 250, 0.07f, 0.16f);
        _sounds["boom"] = Make(Wave.Noise, 420, 40, 0.5f, 0.6f);
        _sounds["blast"] = Make(Wave.Noise, 600, 90, 0.25f, 0.35f);
        _sounds["chain"] = Make(Wave.Saw, 2200, 1200, 0.08f, 0.18f, 0.5f);
        _sounds["crit"] = Make(Wave.Square, 900, 1500, 0.12f, 0.3f);
        _sounds["chest"] = Make(Wave.Square, 440, 460, 0.6f, 0.35f, 0, 1.5f, 0.3f);
        _sounds["pickup"] = Make(Wave.Square, 660, 670, 0.2f, 0.3f, 0, 1.5f, 0.35f);
        _sounds["built"] = Make(Wave.Square, 330, 335, 0.35f, 0.3f, 0, 1.33f, 0.4f);
        _sounds["heal"] = Make(Wave.Sine, 500, 900, 0.3f, 0.2f);
        _sounds["bubble"] = Make(Wave.Sine, 420, 130, 0.45f, 0.35f);
        _sounds["click"] = Make(Wave.Square, 800, 700, 0.04f, 0.2f);
        _sounds["place"] = Make(Wave.Square, 300, 420, 0.07f, 0.3f);
        _sounds["error"] = Make(Wave.Saw, 160, 120, 0.2f, 0.3f);
        _sounds["order"] = Make(Wave.Square, 520, 620, 0.06f, 0.16f);
        _sounds["alarm"] = Make(Wave.Square, 740, 745, 0.45f, 0.4f, 0, 0.7f, 0.4f);
        _sounds["sighted"] = Make(Wave.Square, 500, 505, 0.3f, 0.3f, 0, 1.25f, 0.5f);
        _sounds["win"] = Make(Wave.Square, 392, 400, 1.2f, 0.4f, 0, 1.5f, 0.25f);
        _sounds["lose"] = Make(Wave.Saw, 300, 90, 1.3f, 0.4f);
    }

    public override void _Process(double delta) => _now += delta;

    public void Play(string name, float volumeDb = 0)
    {
        // A short gap per sound keeps big battles from turning into noise.
        if (Muted || !_sounds.TryGetValue(name, out var s) || _now - _last.GetValueOrDefault(name, -1) < 0.05) return;
        _last[name] = _now;
        var p = _players[_next++ % _players.Count];
        p.Stream = s; p.VolumeDb = volumeDb - 8; p.PitchScale = 0.94f + GD.Randf() * 0.12f;
        p.Play();
    }
}
