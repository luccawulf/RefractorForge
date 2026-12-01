using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>24-bit lightmaps cost the 32-bit game four times an 8-bit one; a level baked without a budget ran the
/// client out of memory (<see cref="LightmapBudget"/>).</summary>
public class LightmapBudgetTests
{
    private static Texture2D Flat(int side, byte r, byte g, byte b)
    {
        var px = new byte[side * side * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255; }
        return new Texture2D(side, side, px);
    }

    [Fact]
    public void A_grey_map_goes_back_to_eight_bits_and_a_coloured_one_stays()
    {
        var plan = LightmapBudget.Fit(new[] { Flat(64, 120, 122, 119), Flat(64, 200, 150, 90) }, long.MaxValue);
        Assert.False(plan[0].Colour);
        Assert.True(plan[1].Colour);
        Assert.Equal(0, plan[1].Halvings);
    }

    [Fact]
    public void The_largest_maps_are_halved_until_the_colour_maps_fit()
    {
        var maps = new[] { Flat(1024, 200, 150, 90), Flat(1024, 90, 150, 200), Flat(256, 200, 150, 90) };
        long full = 2L * 1024 * 1024 * 3 + 256 * 256 * 3;
        var plan = LightmapBudget.Fit(maps, full - 1);
        Assert.Equal(1, plan[0].Halvings);            // the first of the two largest gives way, and that is enough
        Assert.Equal(0, plan[1].Halvings);
        Assert.Equal(0, plan[2].Halvings);

        var tight = LightmapBudget.Fit(maps, 1);      // nothing fits: everything stops at the floor, nothing loops
        Assert.All(tight, c => Assert.True(c.Colour));
        Assert.Equal(1024 >> tight[0].Halvings, LightmapBudget.MinSide);
        Assert.Equal(256 >> tight[2].Halvings, LightmapBudget.MinSide);
    }

    /// <summary>A DXT1 map counts like a 24-bit one (the game unpacks it), and
    /// what is written decodes back to the map (the game reads it so - rf_lmdds, 2026-11-30).</summary>
    [Fact]
    public void Dxt1_maps_count_in_full_and_decode_back()
    {
        var maps = new[] { Flat(1024, 200, 150, 90), Flat(1024, 90, 150, 200), Flat(256, 200, 150, 90) };
        long full24 = 2L * 1024 * 1024 * 3 + 256 * 256 * 3;
        Assert.Contains(LightmapBudget.Fit(maps, full24 / 4), c => c.Halvings > 0);                         // 24-bit: shrunk
        // DXT1 counts in full: the game unpacks it (al_vietnas at full size, counted as an eighth, crashed on load).
        Assert.Contains(LightmapBudget.Fit(maps, full24 / 4, LightmapBudget.Dxt1CostPerTexel), c => c.Halvings > 0);

        var dds = DxtEncoder.EncodeDxt1Mipped(maps[2]);
        var back = DdsTexture.Decode(dds)!;
        Assert.Equal(256, back.Width);
        Assert.InRange(back.Rgba[0], 195, 205); Assert.InRange(back.Rgba[1], 145, 155); Assert.InRange(back.Rgba[2], 85, 95);
        Assert.True(dds.Length < 256 * 256 * 3 / 4, "a DXT1 file with its mipmaps is far smaller than the 24-bit one");
    }

    /// <summary>The careful DXT1 fit is never worse than the plain one, and on a dark gradient - a lightmap - clearly
    /// better: 5:6:5 endpoints there are what tint and step a lightmap.</summary>
    [Fact]
    public void The_careful_dxt1_fit_beats_the_plain_one_on_a_dark_gradient()
    {
        var px = new byte[64 * 64 * 4];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                int o = (y * 64 + x) * 4, v = 8 + x / 3 + y / 5;          // dark, smooth, slightly warm
                px[o] = (byte)(v + 3); px[o + 1] = (byte)v; px[o + 2] = (byte)Math.Max(0, v - 2); px[o + 3] = 255;
            }
        var t = new Texture2D(64, 64, px);
        double Err(byte[] dds)
        {
            var back = DdsTexture.Decode(dds)!; double e = 0;
            for (int i = 0; i < px.Length; i++) if ((i & 3) != 3) e += Math.Abs(back.Rgba[i] - px[i]);
            return e / (64 * 64 * 3);
        }
        double plain = Err(DxtEncoder.EncodeDxt1Mipped(t)), careful = Err(DxtEncoder.EncodeDxt1MippedCareful(t));
        Assert.True(careful <= plain, $"careful {careful:0.00} vs plain {plain:0.00}");
        Assert.True(careful < 1.0, $"careful {careful:0.00}");
        Assert.Equal(DxtEncoder.EncodeDxt1Mipped(t).Length, DxtEncoder.EncodeDxt1MippedCareful(t).Length);
    }

    [Fact]
    public void Halving_averages_four_texels_and_grey_keeps_brightness()
    {
        var t = new Texture2D(2, 2, new byte[] { 0, 0, 0, 255, 100, 100, 100, 255, 200, 200, 200, 255, 100, 100, 100, 255 });
        var h = LightmapBudget.Halve(t);
        Assert.Equal(1, h.Width);
        Assert.Equal(100, h.Rgba[0]);
        var g = LightmapBudget.Grey(Flat(4, 255, 0, 0));
        Assert.Equal(54, g.Rgba[0]);
        Assert.Equal(g.Rgba[0], g.Rgba[2]);
    }

    /// <summary>al_vietnas, 2026-11-30: halving the largest maps first cut the big buildings to 256 px (1-3 texels a
    /// metre) while small props kept theirs, and interior shadows came out as blobs. With each map's surface known, the
    /// map with the most texels a metre goes first.</summary>
    [Fact]
    public void With_the_surface_known_the_sharpest_map_is_halved_first()
    {
        // A 1024 map on a big building whose unwrap spreads 100 m of surface across the map
        // and a 512 map on a crate with 2 m across it: the crate is far sharper.
        var maps = new[] { Flat(1024, 200, 150, 90), Flat(512, 200, 150, 90) };
        var metresPerUv = new[] { 100.0, 2.0 };       // building: 10.2 texels/m; crate: 256 texels/m
        long full = 1024L * 1024 * 3 + 512L * 512 * 3;
        var plan = LightmapBudget.Fit(maps, full - 1, 3.0, metresPerUv);
        Assert.Equal(0, plan[0].Halvings);            // the building keeps its 1024
        Assert.Equal(1, plan[1].Halvings);            // the crate gives way, and that is enough

        var old = LightmapBudget.Fit(maps, full - 1, 3.0);
        Assert.Equal(1, old[0].Halvings);             // the size rule would have taken it from the building
    }
}
