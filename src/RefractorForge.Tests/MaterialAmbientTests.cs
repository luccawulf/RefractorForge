using System.Numerics;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// <c>materialAmbient</c> is read from a .rs, so the viewport's game lighting can draw an object with no lightmap by
/// the game's formula: materialDiffuse x the two lights + materialAmbient x ambient + selfillum.
/// </summary>
public class MaterialAmbientTests
{
    // BfVietnam's F_Palmtree02_M1.rs, as it ships.
    private const string Palm = """
subshader "F_Palmtree02_M1_Material0" "StandardMesh/Default"
{
	lighting true;
	lightingSpecular true;
	transparent false;
	alphatestref 0.45;
	highEndPerPixel true;
	materialDiffuse .5 .5 .5;
	materialAmbient  .4 .4 .4;
	selfillum .3 .3 .3;
	materialSpecular 0.898039 0.898039 0.898039;
	materialSpecularPower 12.5;
	texture "texture/C01F_Palmtree01";
}
""";

    [Fact]
    public void A_palm_reads_its_three_material_numbers()
    {
        var m = RsShaderSet.Parse(Palm).Materials["F_Palmtree02_M1_Material0"];
        Assert.Equal(new Vector3(0.5f), m.Diffuse);
        Assert.Equal(new Vector3(0.4f), m.Ambient);
        Assert.Equal(new Vector3(0.3f), m.SelfIllum);
    }

    [Fact]
    public void An_ordinary_material_keeps_one_one_zero()
    {
        var m = RsShaderSet.Parse("subshader \"A\" \"StandardMesh/Default\"\n{\n\tlighting true;\n\ttexture \"texture/x\";\n}\n").Materials["A"];
        Assert.Equal(Vector3.One, m.Diffuse);
        Assert.Equal(Vector3.One, m.Ambient);
        Assert.Equal(Vector3.Zero, m.SelfIllum);
    }

    [Fact]
    public void The_palm_drawn_by_the_game_formula_is_flatter_than_without_its_material()
    {
        // al_vietnas: sun 1.215, back .36, ambient .17 (Init.con). A frond facing the sun, by the engine's formula
        // with and without the palm's material.
        var c = new EngineLight.Colours(new Vector3(1.215f), new Vector3(0.36f), new Vector3(0.17f), new Vector3(0.15f));
        var sun = Vector3.Normalize(new Vector3(0.5f, 0.7f, 0.5f));
        var palm = new EngineLight.Material(new Vector3(0.5f), new Vector3(0.4f), new Vector3(0.3f));
        var withMat = EngineLight.Dynamic(sun, sun, c, palm);
        var plain = EngineLight.Dynamic(sun, sun, c, EngineLight.Material.Default);
        Assert.Equal(1f, plain.X, 3);                       // clipped white without the material
        Assert.InRange(withMat.X, 0.96f, 0.98f);            // .5 x 1.215 + .4 x .17 + .3
    }
}
