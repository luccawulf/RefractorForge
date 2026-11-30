using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>After a bake the viewport gets every mesh's own map (a Bundle's children - a split sewer's pieces - draw
/// with theirs), and a far LOD never replaces the near one, exactly as when the maps are loaded from disk.</summary>
public class ObjectLightmapsBakedTests
{
    private static Texture2D Px(byte v) => new(1, 1, new byte[] { v, v, v, 255 });

    [Fact]
    public void Each_child_mesh_gets_its_own_map_and_a_far_LOD_never_wins()
    {
        var olm = new ObjectLightmaps();
        var p0 = Px(10); var p5 = Px(50); var lod2 = Px(99);
        olm.AddBaked("o_sewers_a_lm_m1", 591, -4, 288, p0);
        olm.AddBakedMesh("o_sewers_A_lm_p00_M1", 591, -4, 288, p0);
        olm.AddBakedMesh("o_sewers_A_lm_p05_M1", 591, -4, 288, p5);
        Assert.Same(p5, olm.Match("o_sewers_A_lm_p05_M1", 591.5f, -4.2f, 288.1f));
        Assert.Same(p0, olm.Match("o_sewers_a_lm_m1", 591.5f, -4.2f, 288.1f));

        var near = Px(1);
        olm.AddBaked("hut_m1", 10, 0, 10, near);
        olm.AddBakedMesh("hut_M1", 10, 0, 10, near);
        olm.AddBakedMesh("hut_M2", 10, 0, 10, lod2);       // the far LOD, baked on its own unwrap
        Assert.Same(near, olm.Match("hut_m1", 10, 0, 10));
    }
}
