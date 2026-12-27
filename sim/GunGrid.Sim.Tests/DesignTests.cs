namespace GunGrid.Sim.Tests;

public static class Make
{
    static int _uid = 1;
    /// <summary>A module with every edge usable, so tests do not depend on rolled connection points.</summary>
    public static Module Mod(string id)
    {
        var d = ModuleDb.Get(id);
        var m = Module.Create(_uid++, d, new Rng(1));
        return d.Kind == ModuleKind.Connector ? new Module(m.Uid, d, d.Edges) : m;
    }
    public static Placement At(string id, int x, int y, int rot = 0) => new(Mod(id), x, y, rot);
    public static Design D(int size, params Placement[] p) => new(size, p);
}

public class DesignTests
{
    [Fact]
    public void WeaponMountsDirectlyOnBody()
    {
        var d = Make.D(4, Make.At("body_walk", 1, 2), Make.At("wpn_cannon", 1, 1));
        Assert.Null(d.Error);
        Assert.Equal(0, d.Stats.Mounts.Single().Dir);
        Assert.Equal(3, d.Stats.Cap);
    }

    [Theory]
    [InlineData("needs body")]
    [InlineData("two bodies")]
    [InlineData("off grid")]
    [InlineData("overlap")]
    [InlineData("loose")]
    [InlineData("blocked")]
    [InlineData("muzzle to body")]
    [InlineData("weapon does not carry")]
    public void RejectsIllegalLayouts(string which)
    {
        var body = Make.At("body_walk", 1, 1);
        var d = which switch
        {
            "needs body" => Make.D(4, Make.At("wpn_cannon", 0, 0)),
            "two bodies" => Make.D(4, body, Make.At("body_walk", 2, 1)),
            "off grid" => Make.D(4, body, Make.At("con_i4", 1, 2)),
            "overlap" => Make.D(4, body, Make.At("con_i2", 0, 1)),
            "loose" => Make.D(4, body, Make.At("wpn_cannon", 3, 3)),
            "blocked" => Make.D(4, body, Make.At("wpn_cannon", 1, 2, 2), Make.At("con_i2", 2, 1, 1), Make.At("pas_rate", 1, 3)),
            "muzzle to body" => Make.D(4, body, Make.At("wpn_cannon", 1, 2, 0)),
            _ => Make.D(4, body, Make.At("wpn_cannon", 2, 1, 0), Make.At("pas_rate", 3, 1)),
        };
        Assert.NotNull(d.Error);
    }

    [Fact]
    public void MissingPortBreaksConnection()
    {
        var def = ModuleDb.Get("con_i2");
        var strut = new Module(99, def, [new Port(new Cell(1, 0), 1)]);
        var d = Make.D(4, Make.At("body_walk", 0, 1), new Placement(strut, 0, 0, 0));
        Assert.Contains("not connected", d.Error);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public void RotatedPortsStayOnShapeEdges(int rot)
    {
        foreach (var def in ModuleDb.All)
        {
            var p = new Placement(new Module(1, def, def.Edges), 0, 0, rot);
            var cells = p.Cells().ToHashSet();
            Assert.All(cells, c => Assert.True(c.X >= 0 && c.Y >= 0));
            Assert.Equal(def.Cells.Length, cells.Count);
            Assert.All(p.Ports(), q => { Assert.Contains(q.Cell, cells); Assert.DoesNotContain(q.Cell.Step(q.Dir), cells); });
        }
    }

    [Fact]
    public void PassiveOnlyAffectsItsConnectorGroup()
    {
        // Left strut carries a cannon and Overclock; the right cannon is on the body.
        var d = Make.D(4,
            Make.At("body_walk", 2, 2),
            Make.At("con_i2", 0, 2),
            Make.At("wpn_cannon", 0, 1), Make.At("pas_rate", 0, 3),
            Make.At("wpn_cannon", 2, 1));
        Assert.Null(d.Error);
        var boosted = d.Stats.Mounts.Single(m => m.OffX < 0);
        var plain = d.Stats.Mounts.Single(m => m.OffX == 0);
        Assert.Equal(0.8f / 1.4f, boosted.Cooldown, 3);
        Assert.Equal(0.8f, plain.Cooldown, 3);
    }

    [Fact]
    public void JoinedConnectorsShareOneGroup()
    {
        var d = Make.D(6,
            Make.At("body_walk", 2, 3),
            Make.At("con_i2", 2, 2), Make.At("con_i2", 4, 2),
            Make.At("wpn_cannon", 2, 1), Make.At("pas_multi", 5, 3));
        Assert.Null(d.Error);
        Assert.Equal(2, d.Stats.Mounts.Single().Shots);
    }

    [Fact]
    public void FlyerHasWeightLimitAndOneMount()
    {
        var ok = Make.D(4, Make.At("body_fly", 1, 2), Make.At("wpn_cannon", 1, 1));
        Assert.Null(ok.Error);
        var second = Make.D(4, Make.At("body_fly", 1, 2), Make.At("wpn_cannon", 1, 1), Make.At("wpn_cannon", 2, 2, 0));
        Assert.Contains("not connected", second.Error);
        var heavy = Make.D(6, Make.At("body_fly", 2, 3), Make.At("con_i4", 1, 2),
            Make.At("wpn_arty", 1, 1), Make.At("wpn_arty", 2, 1), Make.At("wpn_arty", 3, 1), Make.At("wpn_arty", 4, 1));
        Assert.Contains("heavy", heavy.Error);
    }

    [Fact]
    public void CrossfireNeedsOppositeWeapon()
    {
        Design With(int rot, int x, int y) => Make.D(4, Make.At("body_walk", 1, 1), Make.At("wpn_cannon", 1, 0), Make.At("wpn_cannon", x, y, rot), Make.At("pas_crossfire", 0, 1));
        Assert.Equal(17.5f, With(2, 1, 2).Stats.Mounts[0].Damage, 2);
        Assert.Equal(10, With(1, 2, 1).Stats.Mounts[0].Damage, 2);
    }

    [Fact]
    public void ConnectorRollsAreRepeatable()
    {
        var def = ModuleDb.Get("con_x");
        Assert.Equal(Module.Create(1, def, new Rng(7)).Ports, Module.Create(1, def, new Rng(7)).Ports);
        for (ulong s = 0; s < 50; s++) Assert.InRange(Module.Create(1, def, new Rng(s)).Ports.Length, def.PortsMin, def.PortsMax);
    }
}
