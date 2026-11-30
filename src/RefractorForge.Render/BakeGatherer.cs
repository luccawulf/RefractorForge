using System;
using System.Numerics;
using System.Threading.Tasks;
using RefractorForge.Formats.Terrain;

namespace RefractorForge.Render;

/// <summary>
/// Something that traces the traced bake's sample points somewhere other than this CPU - the graphics card
/// (<c>RefractorForge.VkTrace.VulkanBakeGatherer</c>). It computes exactly what <see cref="LightTracer.Gather"/> and
/// the bake's direct <see cref="LampLight.Display"/> compute for each point, over the same scene, light and lamps it
/// was prepared with; everything around that - rasterising the unwrap, filling and denoising the soft light, the
/// solve against the engine - stays on the CPU and does not change.
/// </summary>
public interface IBakeGatherer
{
    /// <summary>
    /// Trace <paramref name="count"/> points. <paramref name="pos"/> is already moved off its surface.
    /// </summary>
    /// <param name="soft">Non-zero where the point traces the hemisphere (sky and bounce) with
    /// <paramref name="budget"/>'s HemiSamples; zero traces the sun alone.</param>
    /// <param name="lampSamples">Shadow rays per lamp for the point's own lamp light (the objects' lamps); 0 for none.</param>
    /// <param name="lampLinear">The lamps' light at the point, already through <see cref="DaylightModel.FromDisplay"/>.</param>
    /// <returns>False when the card could not do it; the caller then traces these points on the CPU.</returns>
    bool Gather(int count, Vector3[] pos, Vector3[] nrm, uint[] seed, uint[] soft, LightTracer.Budget budget, int lampSamples,
                float[] sun, Vector3[] sky, Vector3[] indirect, Vector3[] lampLinear);
}

/// <summary>
/// The CPU reference for <see cref="IBakeGatherer"/> - what the bake has always done for a batch - and the check that
/// a gatherer agrees with it before a bake trusts it.
/// </summary>
public static class BakeGatherCheck
{
    /// <summary>One batch on the CPU, exactly as <see cref="ObjectLightmapBaker.BakePhysical"/> traces it.</summary>
    public static void Cpu(RayScene scene, DaylightModel day, LightRig? rig, int count, Vector3[] pos, Vector3[] nrm, uint[] seed,
                           uint[] soft, LightTracer.Budget budget, int lampSamples,
                           float[] sun, Vector3[] sky, Vector3[] indirect, Vector3[] lampLinear)
    {
        var withSoft = budget;
        var sunOnly = budget with { HemiSamples = 0 };
        bool lamps = rig is not null && rig.Lights.Count > 0;
        Parallel.For(0, count, i =>
        {
            var l = LightTracer.Gather(scene, day, pos[i], nrm[i], soft[i] != 0 ? withSoft : sunOnly, seed[i], lamps ? rig : null);
            sun[i] = l.Sun; sky[i] = l.Sky; indirect[i] = l.Indirect;
            lampLinear[i] = lamps && lampSamples > 0
                ? day.FromDisplay(LampLight.Display(scene, rig!, pos[i], nrm[i], lampSamples, false, seed[i]))
                : Vector3.Zero;
        });
    }

    /// <summary>How far a gatherer's batch is from the CPU's for the same points.</summary>
    /// <param name="SunMismatch">Share of points whose sun visibility differs by more than one ray's worth.</param>
    /// <param name="SoftError">Mean |difference| of sky + bounce + lamps over their mean (relative).</param>
    public readonly record struct Agreement(float SunMismatch, float SoftError, float CpuMs, float GpuMs)
    {
        /// <summary>Close enough to bake with: the directions and seeds are the same, so the two differ only where a
        /// ray grazes an edge and float rounding sends it the other way.</summary>
        public bool Ok => SunMismatch <= 0.01f && SoftError <= 0.03f;
    }

    /// <summary>
    /// Trace a spread of real sample points both ways and compare: sun-only points and soft points, with the lamps.
    /// A gatherer that fails or disagrees is not used for the bake.
    /// </summary>
    public static Agreement? Compare(IBakeGatherer gpu, RayScene scene, DaylightModel day, LightRig? rig,
                                     Vector3[] pos, Vector3[] nrm, LightTracer.Budget budget, int lampSamples)
    {
        int n = pos.Length;
        if (n == 0) return null;
        var seed = new uint[n]; var soft = new uint[n];
        for (int i = 0; i < n; i++) { seed[i] = LightTracer.Mix((uint)i, 0xC0FFEEu); soft[i] = (uint)(i % 3 == 0 ? 1 : 0); }
        var cs = new float[n]; var cSky = new Vector3[n]; var cInd = new Vector3[n]; var cLamp = new Vector3[n];
        var gs = new float[n]; var gSky = new Vector3[n]; var gInd = new Vector3[n]; var gLamp = new Vector3[n];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Cpu(scene, day, rig, n, pos, nrm, seed, soft, budget, lampSamples, cs, cSky, cInd, cLamp);
        float cpuMs = (float)sw.Elapsed.TotalMilliseconds;
        sw.Restart();
        if (!gpu.Gather(n, pos, nrm, seed, soft, budget, lampSamples, gs, gSky, gInd, gLamp)) return null;
        float gpuMs = (float)sw.Elapsed.TotalMilliseconds;
        int sunMiss = 0; double diff = 0, mag = 0;
        float ray = 1f / Math.Max(1, budget.SunSamples);
        for (int i = 0; i < n; i++)
        {
            if (!float.IsFinite(gs[i]) || MathF.Abs(gs[i] - cs[i]) > ray + 1e-4f) sunMiss++;
            var c = cSky[i] + cInd[i] + cLamp[i];
            var g = gSky[i] + gInd[i] + gLamp[i];
            if (!float.IsFinite(g.X + g.Y + g.Z)) { diff += 1e9; continue; }
            diff += MathF.Abs(c.X - g.X) + MathF.Abs(c.Y - g.Y) + MathF.Abs(c.Z - g.Z);
            mag += MathF.Abs(c.X) + MathF.Abs(c.Y) + MathF.Abs(c.Z);
        }
        float soft01 = mag > 1e-9 ? (float)(diff / mag) : (diff > 1e-6 ? 1f : 0f);
        return new Agreement(sunMiss / (float)n, soft01, cpuMs, gpuMs);
    }
}
