using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>The copy of the ground kept before the first bake, scaled to a ground saved larger since. The bake must
/// start from THIS, never from the already-baked ground (which darkened al_vietnas a little more with every bake).</summary>
public class GroundScaleTests
{
    [Fact]
    public void Scaling_the_kept_copy_up_keeps_its_colours_where_they_were()
    {
        // Four flat quadrants, 8 x 8.
        var px = new byte[8 * 8 * 4];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
            {
                int o = (y * 8 + x) * 4;
                byte v = (byte)(x < 4 ? (y < 4 ? 40 : 120) : (y < 4 ? 200 : 250));
                px[o] = v; px[o + 1] = v; px[o + 2] = v; px[o + 3] = 255;
            }
        var src = new Texture2D(8, 8, px);
        var big = GroundLightBake.ScaledTo(src, 16, 16);
        Assert.Equal(16, big.Width);
        byte At(int x, int y) => big.Rgba[(y * 16 + x) * 4];
        Assert.Equal(40, At(2, 2)); Assert.Equal(120, At(2, 13)); Assert.Equal(200, At(13, 2)); Assert.Equal(250, At(13, 13));
        double mean = 0; for (int i = 0; i < 256; i++) mean += big.Rgba[i * 4];
        Assert.InRange(mean / 256, 150.0, 155.0);                       // the copy's own mean, 152.5
        Assert.Same(src, GroundLightBake.ScaledTo(src, 8, 8));          // the same size is the copy itself
    }
}
