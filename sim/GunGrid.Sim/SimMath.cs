using System.Numerics;

namespace GunGrid.Sim;

/// <summary>
/// Sine, arctangent and powers from plain arithmetic. MathF takes them from the maths library of the system, whose last digits
/// differ between Windows, Linux and ARM, and the two sides of a multiplayer match would slowly drift apart. Adding, multiplying,
/// dividing, rounding and square roots are exact by standard everywhere, so only those are used here.
/// </summary>
public static class SimMath
{
    // Half of pi in two parts, so that taking away many of them stays accurate.
    const double HalfPiHigh = 1.5707963267341256, HalfPiLow = 6.077100506506192e-11, Ln2 = 0.6931471805599453;

    public static float Sin(float x) => Wave(x, 0);
    public static float Cos(float x) => Wave(x, 1);
    /// <summary>The unit vector at this angle.</summary>
    public static Vector2 Direction(float angle) => new(Cos(angle), Sin(angle));

    static float Wave(float x, int shift)
    {
        if (!float.IsFinite(x)) return float.NaN;
        double turns = Math.Round(x / (Math.PI / 2)), r = x - turns * HalfPiHigh - turns * HalfPiLow, q = r * r;
        int part = (int)((long)turns + shift & 3);
        double v = (part & 1) == 0
            ? r * (1 + q * (-1.0 / 6 + q * (1.0 / 120 + q * (-1.0 / 5040 + q * (1.0 / 362880 + q * (-1.0 / 39916800))))))
            : 1 + q * (-1.0 / 2 + q * (1.0 / 24 + q * (-1.0 / 720 + q * (1.0 / 40320 + q * (-1.0 / 3628800 + q * (1.0 / 479001600))))));
        return (float)(part < 2 ? v : -v);
    }

    public static float Atan(float x) => (float)Arc(x);

    static double Arc(double x)
    {
        if (x < 0) return -Arc(-x);
        if (x > 1) return Math.PI / 2 - Arc(1 / x);
        // Halving the angle twice leaves at most 0.2, where few terms are enough.
        x /= 1 + Math.Sqrt(1 + x * x);
        x /= 1 + Math.Sqrt(1 + x * x);
        double q = x * x;
        return 4 * x * (1 + q * (-1.0 / 3 + q * (1.0 / 5 + q * (-1.0 / 7 + q * (1.0 / 9 + q * (-1.0 / 11 + q * (1.0 / 13)))))));
    }

    public static float Atan2(float y, float x)
    {
        if (x == 0 && y == 0) return 0;
        double a = Math.Abs((double)y) > Math.Abs((double)x) ? Math.PI / 2 - Arc(Math.Abs((double)x) / Math.Abs((double)y)) : Arc(Math.Abs((double)y) / Math.Abs((double)x));
        if (x < 0) a = Math.PI - a;
        return (float)(y < 0 ? -a : a);
    }

    /// <summary>x to the power y, for x above 0.</summary>
    public static float Pow(float x, float y)
    {
        if (!(x > 0)) return 0;
        // x = m * 2^e with m near 1, and ln m as a series.
        double m = x; int e = 0;
        while (m > 1.4142135623730951) { m /= 2; e++; }
        while (m < 0.7071067811865476) { m *= 2; e--; }
        double z = (m - 1) / (m + 1), q = z * z, sum = 0;
        for (int k = 21; k >= 1; k -= 2) sum = sum * q + 1.0 / k;
        double p = y * (2 * z * sum + e * Ln2), whole = Math.Round(p / Ln2), r = p - whole * Ln2, v = 1;
        for (int k = 14; k >= 1; k--) v = 1 + v * r / k;
        for (; whole > 0; whole--) v *= 2;
        for (; whole < 0; whole++) v /= 2;
        return (float)v;
    }

    /// <summary>Vector2.Lerp may round differently depending on the processor.</summary>
    public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => a + (b - a) * t;
}
