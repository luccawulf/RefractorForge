using System.Numerics;
using System.Reflection;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>A colour lightmap keeps the hue of the light that made it: over-bright light is scaled as a whole, and the
/// denoiser makes one edge decision for all three channels (filtered apart, an orange lamp's shadow line grew green and
/// magenta fringes in the o_sewers_A_lm_M1 bake).</summary>
public class LightmapHueTests
{
    [Fact]
    public void Over_bright_orange_stays_orange()
    {
        var c = ObjectLightmapBaker.FitHue(new Vector3(2f, 1.2f, 0f));
        Assert.Equal(1f, c.X, 4); Assert.Equal(0.6f, c.Y, 4); Assert.Equal(0f, c.Z, 4);
        Assert.Equal(new Vector3(0.5f, 0.3f, 0.1f), ObjectLightmapBaker.FitHue(new Vector3(0.5f, 0.3f, 0.1f)));
    }

    [Fact]
    public void Denoise_does_not_shift_hue_at_a_shadow_edge()
    {
        // A flat 32 x 32 wall, lit orange (1, 0.6, 0) on the left half and dark orange on the right. Red jumps by 0.4,
        // green by 0.24 - with separate filters and an edge threshold between them, green would smear and red not.
        const int size = 32;
        var r = new float[size * size]; var g = new float[size * size]; var b = new float[size * size];
        var cover = new bool[size * size]; var pos = new Vector3[size * size]; var nrm = new Vector3[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x; cover[i] = true;
                pos[i] = new Vector3(x * 0.05f, y * 0.05f, 0f); nrm[i] = Vector3.UnitZ;
                float k = x < size / 2 ? 0.5f : 0.1f;
                r[i] = k; g[i] = k * 0.6f; b[i] = 0f;
            }
        var adv = new ObjectLightmapBaker.Advanced(DenoiseIterations: 3, DenoiseEdgeSensitivity: 0.3f);
        typeof(ObjectLightmapBaker).GetMethod("DenoiseRgb", BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object[] { r, g, b, cover, pos, nrm, size, adv });
        for (int i = 0; i < size * size; i++)
        {
            Assert.Equal(0f, b[i]);
            Assert.Equal(0.6f, g[i] / r[i], 3);   // every texel the same orange, whatever the filter did to brightness
        }
    }
}
