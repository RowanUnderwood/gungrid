namespace GunGrid.Sim;

/// <summary>Small seeded generator (SplitMix64). Every random stream in the sim uses its own instance.</summary>
public sealed class Rng(ulong seed)
{
    public ulong State { get; private set; } = seed;

    public ulong NextULong()
    {
        ulong z = State += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public int Next(int maxExclusive) => (int)(NextULong() % (ulong)maxExclusive);
    public int Range(int min, int maxInclusive) => min + Next(maxInclusive - min + 1);
    public float NextFloat() => (NextULong() >> 40) / (float)(1UL << 24);
    public float Range(float min, float max) => min + (max - min) * NextFloat();

    public void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
