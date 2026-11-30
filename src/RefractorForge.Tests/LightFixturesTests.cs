using System.Numerics;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>The fittings modelled inside one mesh (the sewer's 48 bulbs): split by shared vertex position, small ones kept.</summary>
public class LightFixturesTests
{
    // A unit box at a point, 12 triangles; its corners are duplicated per face the way a mesh splits them along UV seams.
    static void Box(List<Vector3> pos, List<int> idx, Vector3 c, float s)
    {
        var faces = new[]
        {
            (new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(1, 1, -1), new Vector3(-1, 1, -1)),
            (new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1)),
            (new Vector3(-1, -1, -1), new Vector3(-1, 1, -1), new Vector3(-1, 1, 1), new Vector3(-1, -1, 1)),
            (new Vector3(1, -1, -1), new Vector3(1, 1, -1), new Vector3(1, 1, 1), new Vector3(1, -1, 1)),
            (new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(1, -1, 1), new Vector3(-1, -1, 1)),
            (new Vector3(-1, 1, -1), new Vector3(1, 1, -1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1)),
        };
        foreach (var (a, b, cc, d) in faces)
        {
            int o = pos.Count;
            foreach (var q in new[] { a, b, cc, d }) pos.Add(c + q * (s / 2));
            idx.AddRange(new[] { o, o + 1, o + 2, o, o + 2, o + 3 });
        }
    }

    [Fact]
    public void Separate_bulbs_give_one_centre_each_and_seams_do_not_split_them()
    {
        var pos = new List<Vector3>(); var idx = new List<int>();
        Box(pos, idx, new Vector3(10, 3, 5), 0.4f);
        Box(pos, idx, new Vector3(-20, 3, 5), 0.4f);
        Box(pos, idx, new Vector3(0, 2, -7), 0.4f);
        var c = LightFixtures.Pieces(pos.ToArray(), idx.ToArray());
        Assert.Equal(3, c.Count);
        Assert.True(Vector3.Distance(c[0], new Vector3(-20, 3, 5)) < 1e-4f);   // sorted by X
        Assert.True(Vector3.Distance(c[2], new Vector3(10, 3, 5)) < 1e-4f);
    }

    [Fact]
    public void A_piece_bigger_than_a_fitting_is_not_one()
    {
        var pos = new List<Vector3>(); var idx = new List<int>();
        Box(pos, idx, new Vector3(0, 0, 0), LightFixtures.MaxFittingSize + 1f);   // a pipe run, a wall
        Box(pos, idx, new Vector3(5, 0, 0), 0.3f);
        var c = LightFixtures.Pieces(pos.ToArray(), idx.ToArray());
        Assert.Single(c);
    }

    [Fact]
    public void Light_goes_out_of_the_wall_or_down_from_the_ceiling()
    {
        // A wall in the plane x = 0 and a ceiling at y = 3, each two big triangles.
        var walls = new List<(Vector3, Vector3, Vector3)>
        {
            (new(0, -5, -5), new(0, 5, -5), new(0, 5, 5)), (new(0, -5, -5), new(0, 5, 5), new(0, -5, 5)),
            (new(-5, 3, -5), new(5, 3, -5), new(5, 3, 5)), (new(-5, 3, -5), new(5, 3, 5), new(-5, 3, 5)),
        };
        var wallLamp = LightFixtures.OutwardFrom(new Vector3(0.23f, 1, 0), walls);
        Assert.True(Vector3.Distance(wallLamp, Vector3.UnitX) < 1e-4f);
        var ceilingLamp = LightFixtures.OutwardFrom(new Vector3(2, 2.8f, 0), walls);
        Assert.True(Vector3.Distance(ceilingLamp, -Vector3.UnitY) < 1e-4f);
        var f = new LightFixtures.Fitting(new Vector3(0.23f, 1, 0), wallLamp);
        Assert.Equal(0.23f + LightFixtures.OutwardOffset, f.LightAt.X, 4);
        Assert.Equal(Vector3.Zero, LightFixtures.OutwardFrom(new Vector3(50, 50, 50), walls));   // nothing near: stays put
    }

    [Theory]
    [InlineData("texture/saigon_sewer_lights", true)]
    [InlineData("Texture\\StreetLamp01", true)]
    [InlineData("texture/lightbulb", true)]
    [InlineData("texture/sewer_wall", false)]
    [InlineData("lights/sewer_wall", false)]   // only the leaf name counts
    [InlineData(null, false)]
    public void Fitting_texture_is_read_from_the_leaf_name(string? tex, bool expect) => Assert.Equal(expect, LightFixtures.IsFittingTexture(tex));
}
