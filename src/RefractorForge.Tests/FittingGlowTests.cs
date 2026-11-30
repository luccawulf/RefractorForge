using System.Linq;
using System.Numerics;
using RefractorForge.Formats.Con;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Rfa;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>FittingGlow: the glass is told from the frame by the texture under it, each fitting gets its own pair of
/// shells, and placing the glow on the lamps can be run again without doubling it.</summary>
public class FittingGlowTests
{
    // A 2 x 2 texture: left column pale glass, right column dark metal.
    private static readonly byte[] Tex = { 230, 225, 180, 255, 40, 40, 40, 255, 230, 225, 180, 255, 40, 40, 40, 255 };

    private static SmMaterial Quads()
    {
        // Two separate unit quads far apart: one mapped onto the glass half of the texture, one onto the metal half.
        var v = new[] { new Vec3(0, 0, 0), new Vec3(1, 0, 0), new Vec3(1, 1, 0), new Vec3(0, 1, 0),
                        new Vec3(10, 0, 0), new Vec3(11, 0, 0), new Vec3(11, 1, 0), new Vec3(10, 1, 0) };
        var n = Enumerable.Repeat(new Vec3(0, 0, -1), 8).ToArray();
        var uv = new (float, float)[] { (0.05f, 0.05f), (0.45f, 0.05f), (0.45f, 0.95f), (0.05f, 0.95f),
                                        (0.55f, 0.05f), (0.95f, 0.05f), (0.95f, 0.95f), (0.55f, 0.95f) };
        return new SmMaterial { Name = "m", Vertices = v, Normals = n, Uvs = uv, NumVertices = 8,
                                Faces = new[] { (0, 1, 2), (0, 2, 3), (4, 5, 6), (4, 6, 7) } };
    }

    [Fact]
    public void Only_the_glass_is_selected_and_each_fitting_gets_two_shells()
    {
        var glass = FittingGlow.SelectGlass(Quads(), Tex, 2, 2);
        Assert.Equal(2, glass.Count);                                   // the metal quad is left out
        Assert.All(glass, t => Assert.True(t.A.X < 5));
        var mesh = FittingGlow.Shells(glass, "g");
        Assert.Equal(4, mesh.SubMeshes[0].Faces.Count);                 // inner + outer
        // the outer shell is larger, about the fitting's centre, and maps into the bottom half of the glow texture
        var xs = mesh.SubMeshes[0].Positions.Select(p => p.X).ToArray();
        Assert.True(xs.Min() < -0.1f && xs.Max() > 1.1f);
        Assert.Contains(mesh.SubMeshes[0].Uvs, uv => uv.V > 0.5f);
        Assert.Contains(mesh.SubMeshes[0].Uvs, uv => uv.V < 0.5f);
    }

    [Fact]
    public void Placing_on_the_lamps_again_replaces_the_earlier_glows()
    {
        const string so = "object.create lamp_m1\r\nobject.absolutePosition 1/2/3\r\nobject.rotation 90/0/0\r\n" +
                          "object.create crate_m1\r\nobject.absolutePosition 5/5/5\r\n";
        var once = FittingGlow.PlaceOnLamps(so, "lamp_m1", "rf_fitglow_lamp", out int n1);
        var twice = FittingGlow.PlaceOnLamps(once, "lamp_m1", "rf_fitglow_lamp", out int n2);
        Assert.Equal(1, n1); Assert.Equal(1, n2);
        Assert.Equal(1, twice.Split('\n').Count(l => l.Trim() == "object.create rf_fitglow_lamp"));
        Assert.Contains("object.absolutePosition 1/2/3\r\nobject.rotation 90/0/0", twice);
        Assert.Contains("object.create crate_m1", twice);
    }
}
