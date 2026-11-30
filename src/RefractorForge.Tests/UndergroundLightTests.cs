using System.Numerics;
using RefractorForge.Formats.Terrain;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// BfVietnam tunnel lights. The classic lamp bake marches the heightmap between a lamp and the point it lights; the
/// terrain is a surface, so two points both under it (a tunnel lamp and the tunnel wall) must see each other.
/// </summary>
public class UndergroundLightTests
{
    // A flat world at 20 m: raw 20 x 256 with yScale 1.
    private static (Heightmap, TerrainConfig) Flat20()
    {
        var hm = new Heightmap(16, 16);
        for (int y = 0; y < 16; y++) for (int x = 0; x < 16; x++) hm[x, y] = 20 * 256;
        return (hm, new TerrainConfig { MaterialSize = 16, WorldSize = 256, YScale = 1f });
    }

    [Fact]
    public void Two_points_in_a_tunnel_see_each_other()
    {
        var (hm, cfg) = Flat20();
        Assert.True(NightBake.TerrainClear(hm, cfg, new Vector3(100, 14, 100), new Vector3(130, 15, 120)));
    }

    [Fact]
    public void The_terrain_still_shadows_above_ground()
    {
        var (hm, cfg) = Flat20();
        // Above the surface the whole way: clear.
        Assert.True(NightBake.TerrainClear(hm, cfg, new Vector3(100, 25, 100), new Vector3(130, 24, 120)));
        // From above the surface to below it: the ground is in the way, as before.
        Assert.False(NightBake.TerrainClear(hm, cfg, new Vector3(100, 25, 100), new Vector3(130, 10, 120)));
    }

    [Fact]
    public void A_tunnel_light_round_trips_through_the_sidecar()
    {
        var rig = new LightRig();
        rig.Lights.Add(new PointLight { Name = "Tunnel", Underground = true, OnGround = false, Position = new RefractorForge.Formats.Geometry.Vec3(1, -3, 2) });
        var back = LightRig.FromJson(rig.ToJson());
        Assert.True(back.Lights[0].Underground);
        Assert.False(back.Lights[0].OnGround);
        Assert.False(LightRig.FromJson("{\"Lights\":[{\"Name\":\"Old\"}]}").Lights[0].Underground);   // older sidecars
    }
}
