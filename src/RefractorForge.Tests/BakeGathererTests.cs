using System.Numerics;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Terrain;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// The traced bake handing its rays to a gatherer (the graphics card): the hand-over itself must change nothing. A
/// gatherer that does exactly the CPU's work must give the same map to the bit, and one that fails must leave the bake
/// to the CPU. The card's own agreement is checked on a real level by <c>lightcal gpubake</c> and at the start of every
/// bake (<see cref="BakeGatherCheck.Compare"/>).
/// </summary>
public class BakeGathererTests
{
    /// <summary>The CPU's own work, through the gatherer interface.</summary>
    private sealed class CpuGatherer(RayScene scene, DaylightModel day, LightRig? rig) : IBakeGatherer
    {
        public int Calls, Points;
        public bool Gather(int count, Vector3[] pos, Vector3[] nrm, uint[] seed, uint[] soft, LightTracer.Budget budget, int lampSamples,
                           float[] sun, Vector3[] sky, Vector3[] indirect, Vector3[] lampLinear)
        {
            lock (this) { Calls++; Points += count; }
            BakeGatherCheck.Cpu(scene, day, rig, count, pos, nrm, seed, soft, budget, lampSamples, sun, sky, indirect, lampLinear);
            return true;
        }
    }

    private sealed class FailingGatherer : IBakeGatherer
    {
        public int Calls;
        public bool Gather(int count, Vector3[] pos, Vector3[] nrm, uint[] seed, uint[] soft, LightTracer.Budget budget, int lampSamples,
                           float[] sun, Vector3[] sky, Vector3[] indirect, Vector3[] lampLinear) { Calls++; return false; }
    }

    private static (MeshLibrary.Mesh Mesh, ObjectLightmapBaker.Physical Ph, LightRig Rig) Setup()
    {
        var mesh = RealisticLightingTests.FloorAndRoof();
        var scene = RealisticLightingTests.SceneOf(mesh);
        var day = new Daylight { ToSun = Vector3.Normalize(new Vector3(0.15f, 1f, 0.1f)), SkyStrength = 0.2f, GroundAlbedo = new Vector3(0.18f) }.Build();
        var rig = new LightRig { Lights = { new PointLight { Position = new Vec3(2f, 2.5f, 1f), Radius = 15f, Intensity = 1.2f, SourceSize = 0.3f } } };
        var ph = new ObjectLightmapBaker.Physical(scene, day, day.Fit().Colours, new LightTracer.Budget(4, 16, 2));
        return (mesh, ph, rig);
    }

    [Fact]
    public void A_gatherer_doing_the_cpus_work_gives_the_same_map_to_the_bit()
    {
        var (mesh, ph, rig) = Setup();
        var cpu = ObjectLightmapBaker.BakePhysical(mesh, Matrix4x4.Identity, 64, 2, ph, rig, 2)!;
        var g = new CpuGatherer(ph.Scene, ph.Day, rig);
        var via = ObjectLightmapBaker.BakePhysical(mesh, Matrix4x4.Identity, 64, 2, ph with { Gpu = g }, rig, 2)!;
        Assert.True(g.Calls > 0 && g.Points > 0, "the bake handed its points over");
        Assert.Equal(cpu.Map.Rgba, via.Map.Rgba);
        Assert.Equal(cpu.Colour, via.Colour);
    }

    [Fact]
    public void A_gatherer_that_fails_leaves_the_bake_to_the_cpu()
    {
        var (mesh, ph, rig) = Setup();
        var cpu = ObjectLightmapBaker.BakePhysical(mesh, Matrix4x4.Identity, 64, 2, ph, rig, 2)!;
        var g = new FailingGatherer();
        var via = ObjectLightmapBaker.BakePhysical(mesh, Matrix4x4.Identity, 64, 2, ph with { Gpu = g }, rig, 2)!;
        Assert.True(g.Calls > 0);
        Assert.Equal(cpu.Map.Rgba, via.Map.Rgba);
    }

    [Fact]
    public void The_check_accepts_a_matching_gatherer_and_refuses_a_wrong_one()
    {
        var (_, ph, rig) = Setup();
        var pos = new Vector3[200]; var nrm = new Vector3[200];
        for (int i = 0; i < pos.Length; i++) { pos[i] = new Vector3(i % 20 - 10, 0.01f, i / 20 - 5); nrm[i] = Vector3.UnitY; }
        var good = BakeGatherCheck.Compare(new CpuGatherer(ph.Scene, ph.Day, rig), ph.Scene, ph.Day, rig, pos, nrm, ph.Budget, 2);
        Assert.True(good is { Ok: true }, $"{good}");
        // A card that sees no shadows at all.
        var open = BakeGatherCheck.Compare(new CpuGatherer(RayScene.Build(new[] { (new Vector3(500, 500, 500), new Vector3(501, 500, 500), new Vector3(500, 500, 501)) })!, ph.Day, rig),
                                           ph.Scene, ph.Day, rig, pos, nrm, ph.Budget, 2);
        Assert.False(open is { Ok: true }, $"{open}");
        Assert.Null(BakeGatherCheck.Compare(new FailingGatherer(), ph.Scene, ph.Day, rig, pos, nrm, ph.Budget, 2));
    }
}
