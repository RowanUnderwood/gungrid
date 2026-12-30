using System.Text.RegularExpressions;

namespace GunGrid.Sim.Tests;

public class SimMathTests
{
    [Fact]
    public void AgreesWithTheSystemLibrary()
    {
        for (float x = -60; x < 60; x += 0.0137f)
        {
            Assert.Equal(Math.Sin(x), SimMath.Sin(x), 2e-7);
            Assert.Equal(Math.Cos(x), SimMath.Cos(x), 2e-7);
            Assert.Equal(Math.Atan(x), SimMath.Atan(x), 2e-7);
            for (float y = -3; y <= 3; y += 0.75f) Assert.Equal(Math.Atan2(y, x), SimMath.Atan2(y, x), 3e-7);
        }
        for (float x = 0.1f; x < 9000; x *= 1.07f)
            foreach (float y in new[] { 0.55f, 1.5f, -0.7f, 2 }) Assert.InRange(SimMath.Pow(x, y) / Math.Pow(x, y), 1 - 3e-7, 1 + 3e-7);
        Assert.Equal(0, SimMath.Atan2(0, 0));
        Assert.Equal(MathF.PI, SimMath.Atan2(0, -1));
    }

    /// <summary>The system's own functions give other last digits on other platforms.</summary>
    [Fact]
    public void TheSimulationUsesNoSystemMaths()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "sim", "GunGrid.Sim"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var bad = new Regex(@"\bMathF?\.(Sin|Cos|SinCos|Tan|Asin|Acos|Atan|Atan2|Exp|Pow|Log|Log2|Log10|Cbrt|FusedMultiplyAdd)\(|Vector2\.Lerp\(");
        foreach (var file in Directory.GetFiles(Path.Combine(dir!.FullName, "sim", "GunGrid.Sim"), "*.cs"))
            Assert.False(bad.IsMatch(File.ReadAllText(file)), Path.GetFileName(file) + " uses system maths: take SimMath");
    }
}
