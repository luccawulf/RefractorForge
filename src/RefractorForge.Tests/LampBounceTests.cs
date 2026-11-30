using System.Numerics;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Terrain;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>LightRig.LampBounce: how much of the lamps' light bounces in the traced bake. 0 must leave exactly the
/// bounce there would be with no lamps at all; 1 is unchanged from before the setting existed.</summary>
public class LampBounceTests
{
    // A closed box, 4 m a side, with a lamp inside: the case (a sewer) where the walls passing the light on matters.
    private static RayScene Box()
    {
        var t = new List<(Vector3, Vector3, Vector3)>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { t.Add((a, b, c)); t.Add((a, c, d)); }
        Vector3 P(float x, float y, float z) => new(x, y, z);
        Quad(P(-2, 0, -2), P(2, 0, -2), P(2, 0, 2), P(-2, 0, 2));
        Quad(P(-2, 4, -2), P(-2, 4, 2), P(2, 4, 2), P(2, 4, -2));
        Quad(P(-2, 0, -2), P(-2, 4, -2), P(2, 4, -2), P(2, 0, -2));
        Quad(P(-2, 0, 2), P(2, 0, 2), P(2, 4, 2), P(-2, 4, 2));
        Quad(P(-2, 0, -2), P(-2, 0, 2), P(-2, 4, 2), P(-2, 4, -2));
        Quad(P(2, 0, -2), P(2, 4, -2), P(2, 4, 2), P(2, 0, 2));
        return RayScene.Build(t, Enumerable.Repeat(new Vector3(0.6f), t.Count).ToList())!;
    }

    private static Vector3 Indirect(float? bounce)
    {
        var day = new Daylight { ToSun = Vector3.UnitY, SkyStrength = 0.2f }.Build();
        LightRig? rig = bounce is null ? null : new LightRig
        {
            LampBounce = bounce.Value,
            Lights = { new PointLight { Position = new Vec3(0f, 3f, 0f), Radius = 10f, Intensity = 1.2f, SourceSize = 0f } },
        };
        var sum = Vector3.Zero;
        for (uint s = 0; s < 8; s++)
            sum += LightTracer.Gather(Box(), day, new Vector3(1f, 0.01f, 1f), Vector3.UnitY, new LightTracer.Budget(0, 64, 2), s, rig).Indirect;
        return sum;
    }

    [Fact]
    public void No_lamp_bounce_is_the_bounce_with_no_lamps_and_full_bounce_is_more()
    {
        var none = Indirect(null);
        var zero = Indirect(0f);
        var half = Indirect(0.5f);
        var full = Indirect(1f);
        Assert.Equal(none, zero);
        Assert.True(full.X > half.X && half.X > zero.X, $"{zero} {half} {full}");
        // Linear in the setting: half way is half the lamps' share.
        Assert.InRange((half.X - zero.X) / (full.X - zero.X), 0.49f, 0.51f);
    }
}
