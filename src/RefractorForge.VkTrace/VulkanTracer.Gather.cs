using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using RefractorForge.Formats.Terrain;
using RefractorForge.Render;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;

namespace RefractorForge.VkTrace;

/// <summary>
/// The traced lightmap bake's light gathering (<c>Shaders/gather.comp</c>) on the same device and scene as the
/// traced view: one invocation per sample point, the sun, sky, bounce and lamps exactly as
/// <see cref="LightTracer.Gather"/> and <see cref="LampLight.Display"/> trace them on the CPU.
/// </summary>
public sealed unsafe partial class VulkanTracer
{
    private const int GatherUboBytes = 144;
    private const int SampleBytes = 48;            // vec4 p, vec4 n, uvec4 (seed, soft, -, -)

    private DescriptorSetLayout _gSetLayout;
    private PipelineLayout _gPipeLayout;
    private Pipeline _gPipeline;
    private DescriptorPool _gDescPool;
    private DescriptorSet _gSet;
    private Buf _gIn, _gOut, _gLamps, _gUbo, _gSoft;
    // The points and results in the card's own memory. The shader reading and writing them straight out of the PC's
    // memory over the bus was most of the card's time (measured: the cheap sun pass took four fifths of it, lamps or
    // no lamps); one bulk copy each way per batch is several times faster.
    private Buf _gInDev, _gOutDev;
    private int _gCap, _gLampCount;
    private bool _gDescriptorsStale = true;
    // Samples per submission. Like the traced view's bands: a command that runs two seconds is what Windows resets
    // a driver for, so a batch goes over in slices that each take a few tens of milliseconds, the slice growing once
    // they are known to be quick.
    private int _gSlice = 1024, _gSoftSlice = 64;

    /// <summary>Submissions the last <see cref="Gather"/> took and the longest of them, in milliseconds.</summary>
    /// <summary>Milliseconds spent so far in each pass: 0 = the sun and the point's lamps, 1 = the hemisphere.</summary>
    public double PassMs0 { get; private set; }
    public double PassMs1 { get; private set; }
    public int LastGatherSlices { get; private set; }
    public double LastGatherMaxSliceMs { get; private set; }

    private void CreateGatherPipeline()
    {
        var types = new[]
        {
            DescriptorType.AccelerationStructureKhr, DescriptorType.StorageBuffer, DescriptorType.StorageBuffer, DescriptorType.StorageBuffer,
            DescriptorType.StorageBuffer, DescriptorType.StorageBuffer, DescriptorType.StorageBuffer, DescriptorType.StorageBuffer,
            DescriptorType.UniformBuffer, DescriptorType.StorageBuffer,
        };
        var bindings = stackalloc DescriptorSetLayoutBinding[types.Length];
        for (int i = 0; i < types.Length; i++)
            bindings[i] = new DescriptorSetLayoutBinding { Binding = (uint)i, DescriptorType = types[i], DescriptorCount = 1, StageFlags = ShaderStageFlags.ComputeBit };
        var lci = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)types.Length, PBindings = bindings };
        Check(_vk.CreateDescriptorSetLayout(_device, &lci, null, out _gSetLayout), "creating the bake's descriptor layout");

        var sizes = stackalloc DescriptorPoolSize[3];
        sizes[0] = new DescriptorPoolSize { Type = DescriptorType.AccelerationStructureKhr, DescriptorCount = 1 };
        sizes[1] = new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 8 };
        sizes[2] = new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = 1 };
        var dpci = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 3, PPoolSizes = sizes };
        Check(_vk.CreateDescriptorPool(_device, &dpci, null, out _gDescPool), "creating the bake's descriptor pool");
        var layout = _gSetLayout;
        var dai = new DescriptorSetAllocateInfo { SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _gDescPool, DescriptorSetCount = 1, PSetLayouts = &layout };
        Check(_vk.AllocateDescriptorSets(_device, &dai, out _gSet), "allocating the bake's descriptor set");

        byte[] spirv;
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("gather.spv")
                       ?? throw new InvalidOperationException("the compiled shader (gather.spv) is not in the assembly"))
        {
            spirv = new byte[s.Length];
            s.ReadExactly(spirv);
        }
        ShaderModule module;
        fixed (byte* code = spirv)
        {
            var smci = new ShaderModuleCreateInfo { SType = StructureType.ShaderModuleCreateInfo, CodeSize = (nuint)spirv.Length, PCode = (uint*)code };
            Check(_vk.CreateShaderModule(_device, &smci, null, out module), "loading the bake shader");
        }
        var plci = new PipelineLayoutCreateInfo { SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout };
        Check(_vk.CreatePipelineLayout(_device, &plci, null, out _gPipeLayout), "creating the bake's pipeline layout");
        nint entry = SilkMarshal.StringToPtr("main");
        try
        {
            var stage = new PipelineShaderStageCreateInfo { SType = StructureType.PipelineShaderStageCreateInfo, Stage = ShaderStageFlags.ComputeBit, Module = module, PName = (byte*)entry };
            var cpci = new ComputePipelineCreateInfo { SType = StructureType.ComputePipelineCreateInfo, Stage = stage, Layout = _gPipeLayout };
            Check(_vk.CreateComputePipelines(_device, default, 1, &cpci, null, out _gPipeline), "creating the bake's compute pipeline");
        }
        finally
        {
            SilkMarshal.Free(entry);
            _vk.DestroyShaderModule(_device, module, null);
        }
        _gUbo = CreateBuffer(GatherUboBytes, BufferUsageFlags.UniformBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, map: true);
    }

    private void DestroyGather()
    {
        Destroy(ref _gIn); Destroy(ref _gOut); Destroy(ref _gLamps); Destroy(ref _gUbo); Destroy(ref _gSoft); Destroy(ref _gInDev); Destroy(ref _gOutDev);
        if (_gPipeline.Handle != 0) _vk.DestroyPipeline(_device, _gPipeline, null);
        if (_gPipeLayout.Handle != 0) _vk.DestroyPipelineLayout(_device, _gPipeLayout, null);
        if (_gDescPool.Handle != 0) _vk.DestroyDescriptorPool(_device, _gDescPool, null);
        if (_gSetLayout.Handle != 0) _vk.DestroyDescriptorSetLayout(_device, _gSetLayout, null);
        _gPipeline = default; _gPipeLayout = default; _gDescPool = default; _gSetLayout = default; _gCap = 0;
    }

    // Host-visible storage: written by the CPU, read by the shader (in) - or the other way round (out), where the
    // cached kind is asked for first because reading write-combined memory back is many times slower.
    private Buf CreateHostStorage(long bytes, bool readBack)
    {
        const MemoryPropertyFlags plain = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        const BufferUsageFlags use = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
        if (readBack)
            try { return CreateBuffer(bytes, use, plain | MemoryPropertyFlags.HostCachedBit, map: true); }
            catch (InvalidOperationException) { }
        return CreateBuffer(bytes, use, plain, map: true);
    }

    /// <summary>
    /// The light the bake traces: the sun and sky (<paramref name="day"/>) and every enabled lamp of
    /// <paramref name="rig"/>. Call after <see cref="SetScene"/> and before <see cref="Gather"/>.
    /// </summary>
    public void SetBakeLight(DaylightModel day, LightRig? rig)
    {
        if (!Available) throw new InvalidOperationException(Status);
        if (_gPipeline.Handle == 0) CreateGatherPipeline();
        float* f = (float*)_gUbo.Mapped;
        new Span<byte>(_gUbo.Mapped, GatherUboBytes).Clear();
        float half = MathF.Max(0f, day.Settings.SunAngularDiameterDeg) * 0.5f * MathF.PI / 180f;
        void V4(int at, Vector3 v, float w) { f[at] = v.X; f[at + 1] = v.Y; f[at + 2] = v.Z; f[at + 3] = w; }
        V4(0, day.ToSun, half <= 1e-6f ? 0f : MathF.Tan(half));
        V4(4, day.SunIrradiance, 0f);
        V4(8, day.SkyZenithRadiance, 0f);
        V4(12, day.SkyHorizonRadiance, 0f);
        V4(16, day.GroundRadiance, 0f);
        f[20] = day.Exposure; f[21] = day.DisplayGamma; f[22] = MathF.Max(day.Settings.BounceStrength, 0f);
        f[23] = Math.Clamp(rig?.LampBounce ?? 1f, 0f, 1f);

        // Every lamp that can light anything - no cap, unlike the traced view's uniform block.
        var lamps = new List<float>();
        if (rig is not null)
            foreach (var l in rig.Lights)
            {
                if (!l.Enabled || l.Intensity <= 0f || l.Radius <= 0f) continue;
                var d = l.Direction();
                float cone = Math.Clamp(l.ConeDeg, 1f, 179f);
                float outer = l.IsSpot ? MathF.Cos(cone * 0.5f * MathF.PI / 180f) : -2f;
                float inner = MathF.Cos(cone * 0.5f * (1f - Math.Clamp(l.ConeSoft, 0f, 1f)) * MathF.PI / 180f);
                int flags = (l.CastsShadows ? 1 : 0) | (l.OnGround ? 2 : 0) | (l.OnObjects ? 4 : 0);
                lamps.AddRange(new[]
                {
                    l.Position.X, l.Position.Y, l.Position.Z, l.Radius,
                    l.ColorR, l.ColorG, l.ColorB, l.Intensity,
                    d.X, d.Y, d.Z, outer,
                    inner, MathF.Max(l.Falloff, 0.1f), MathF.Max(0f, l.SourceSize), flags,
                });
            }
        _gLampCount = lamps.Count / 16;
        Destroy(ref _gLamps);
        _gLamps = CreateHostStorage(Math.Max(64, lamps.Count * 4), false);
        if (lamps.Count > 0) fixed (float* src = lamps.ToArray()) System.Buffer.MemoryCopy(src, _gLamps.Mapped, (long)_gLamps.Size, lamps.Count * 4L);
        _gDescriptorsStale = true;
    }

    private void EnsureGatherCapacity(int n)
    {
        if (n <= _gCap) return;
        _vk.DeviceWaitIdle(_device);
        Destroy(ref _gIn); Destroy(ref _gOut); Destroy(ref _gSoft); Destroy(ref _gInDev); Destroy(ref _gOutDev);
        int cap = Math.Max(n, 4096);
        _gIn = CreateHostStorage((long)cap * SampleBytes, false);
        _gOut = CreateHostStorage((long)cap * SampleBytes, true);
        const BufferUsageFlags dev = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
        _gInDev = CreateBuffer((long)cap * SampleBytes, dev, MemoryPropertyFlags.DeviceLocalBit);
        _gOutDev = CreateBuffer((long)cap * SampleBytes, dev, MemoryPropertyFlags.DeviceLocalBit);
        _gSoft = CreateHostStorage((long)cap * 4, false);
        _gCap = cap;
        _gDescriptorsStale = true;
    }

    private void WriteGatherDescriptors()
    {
        var writes = stackalloc WriteDescriptorSet[10];
        var tlas = _tlas;
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR
        {
            SType = StructureType.WriteDescriptorSetAccelerationStructureKhr, AccelerationStructureCount = 1, PAccelerationStructures = &tlas,
        };
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, PNext = &asWrite, DstSet = _gSet, DstBinding = 0, DescriptorCount = 1,
            DescriptorType = DescriptorType.AccelerationStructureKhr,
        };
        var bufs = stackalloc DescriptorBufferInfo[9];
        bufs[0] = new DescriptorBufferInfo { Buffer = _tris.Buffer, Range = Vk.WholeSize };
        bufs[1] = new DescriptorBufferInfo { Buffer = _map.Buffer, Range = Vk.WholeSize };
        bufs[2] = new DescriptorBufferInfo { Buffer = _cuts.Buffer, Range = Vk.WholeSize };
        bufs[3] = new DescriptorBufferInfo { Buffer = _mask.Buffer, Range = Vk.WholeSize };
        bufs[4] = new DescriptorBufferInfo { Buffer = _gInDev.Buffer, Range = Vk.WholeSize };
        bufs[5] = new DescriptorBufferInfo { Buffer = _gOutDev.Buffer, Range = Vk.WholeSize };
        bufs[6] = new DescriptorBufferInfo { Buffer = _gLamps.Buffer, Range = Vk.WholeSize };
        bufs[7] = new DescriptorBufferInfo { Buffer = _gUbo.Buffer, Range = GatherUboBytes };
        bufs[8] = new DescriptorBufferInfo { Buffer = _gSoft.Buffer, Range = Vk.WholeSize };
        for (int i = 0; i < 7; i++)
            writes[1 + i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = _gSet, DstBinding = (uint)(1 + i), DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bufs[i],
            };
        writes[8] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _gSet, DstBinding = 8, DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &bufs[7],
        };
        writes[9] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = _gSet, DstBinding = 9, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &bufs[8],
        };
        _vk.UpdateDescriptorSets(_device, 10, writes, 0, null);
        _gDescriptorsStale = false;
    }

    /// <summary>
    /// Trace <paramref name="count"/> sample points (see <see cref="IBakeGatherer.Gather"/>). Not thread-safe: one
    /// caller at a time (<see cref="VulkanBakeGatherer"/> takes the lock).
    /// </summary>
    public void Gather(int count, Vector3[] pos, Vector3[] nrm, uint[] seed, uint[] soft, LightTracer.Budget budget, int lampSamples,
                       float[] sun, Vector3[] sky, Vector3[] indirect, Vector3[] lampLinear)
    {
        if (!Available || !_sceneSet || _gPipeline.Handle == 0) throw new InvalidOperationException("the bake has no scene or light on the card");
        if (count <= 0) return;
        EnsureGatherCapacity(count);
        if (_gDescriptorsStale) WriteGatherDescriptors();

        // In: the points, as the shader's SampleIn.
        int* softList = (int*)_gSoft.Mapped;
        int softCount = 0;
        if (budget.HemiSamples > 0)
            for (int i = 0; i < count; i++) if (soft[i] != 0) softList[softCount++] = i;
        float* fin = (float*)_gIn.Mapped; uint* uin = (uint*)_gIn.Mapped;
        for (int i = 0; i < count; i++)
        {
            int o = i * 12;
            fin[o] = pos[i].X; fin[o + 1] = pos[i].Y; fin[o + 2] = pos[i].Z; fin[o + 3] = 0f;
            fin[o + 4] = nrm[i].X; fin[o + 5] = nrm[i].Y; fin[o + 6] = nrm[i].Z; fin[o + 7] = 0f;
            uin[o + 8] = seed[i]; uin[o + 9] = soft[i]; uin[o + 10] = 0; uin[o + 11] = 0;
        }
        int* ic = (int*)_gUbo.Mapped;
        ic[24] = _opaque; ic[25] = _gLampCount;
        ic[28] = Math.Max(0, budget.SunSamples); ic[29] = Math.Max(0, budget.HemiSamples);
        ic[30] = Math.Max(0, budget.Bounces); ic[31] = Math.Max(0, lampSamples);

        long t0 = Stopwatch.GetTimestamp();
        // Soft points a workgroup of 64: one when it has 64 directions or more, four at Draft's 16 (as the shader packs them).
        int softPerGroup = Math.Max(1, 64 / Math.Clamp(budget.HemiSamples, 1, 64));
        int slices = 0; double longest = 0;
        // Pass 0: one invocation a point - the sun and the point's own lamps. Pass 1: one workgroup a soft point, its
        // hemisphere paths spread over the group's 64 invocations. Each pass goes over in slices of about 30 ms.
        void Pass(int mode, int items, int groupsPerItem, ref int slice)
        {
            ic[32] = mode;
            for (int first = 0; first < items;)
            {
                int n = Math.Min(Math.Clamp(slice, 1, items), items - first);
                ic[26] = first; ic[27] = n;
                long ts = Stopwatch.GetTimestamp();
                Begin();
                _vk.CmdBindPipeline(_cmd, PipelineBindPoint.Compute, _gPipeline);
                var set = _gSet;
                _vk.CmdBindDescriptorSets(_cmd, PipelineBindPoint.Compute, _gPipeLayout, 0, 1, &set, 0, null);
                _vk.CmdDispatch(_cmd, (uint)(mode == 0 ? (n + 63) / 64 : (n + softPerGroup - 1) / softPerGroup), 1, 1);
                var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.HostReadBit | AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit };
                _vk.CmdPipelineBarrier(_cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.HostBit | PipelineStageFlags.ComputeShaderBit, 0, 1, &barrier, 0, null, 0, null);
                Submit();
                double ms = Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
                slices++; longest = Math.Max(longest, ms);
                if (mode == 0) PassMs0 += ms; else PassMs1 += ms;
                first += n;
                // Aim at about 30 ms; grow at most fourfold at a time, shrink at once.
                double per = ms / n;
                int want = per <= 1e-7 ? items : (int)(30.0 / per);
                slice = Math.Clamp(Math.Min(want, slice * 4), mode == 0 ? 256 : 8, 1 << 20);
            }
        }
        ulong bytesUsed = (ulong)count * SampleBytes;
        {
            Begin();
            var up = new BufferCopy { Size = bytesUsed };
            _vk.CmdCopyBuffer(_cmd, _gIn.Buffer, _gInDev.Buffer, 1, &up);
            var toShader = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.ShaderReadBit };
            _vk.CmdPipelineBarrier(_cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.ComputeShaderBit, 0, 1, &toShader, 0, null, 0, null);
            Submit();
        }
        Pass(0, count, 1, ref _gSlice);
        if (softCount > 0) Pass(1, softCount, 1, ref _gSoftSlice);
        {
            Begin();
            var fromShader = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.ShaderWriteBit, DstAccessMask = AccessFlags.TransferReadBit };
            _vk.CmdPipelineBarrier(_cmd, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.TransferBit, 0, 1, &fromShader, 0, null, 0, null);
            var down = new BufferCopy { Size = bytesUsed };
            _vk.CmdCopyBuffer(_cmd, _gOutDev.Buffer, _gOut.Buffer, 1, &down);
            var toHost = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = AccessFlags.TransferWriteBit, DstAccessMask = AccessFlags.HostReadBit };
            _vk.CmdPipelineBarrier(_cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.HostBit, 0, 1, &toHost, 0, null, 0, null);
            Submit();
        }
        LastGatherSlices = slices; LastGatherMaxSliceMs = longest;
        LastGpuMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;

        // Out: (sun, sky), (indirect, -), (lamps, -).
        float* fo = (float*)_gOut.Mapped;
        for (int i = 0; i < count; i++)
        {
            int o = i * 12;
            sun[i] = fo[o];
            sky[i] = new Vector3(fo[o + 1], fo[o + 2], fo[o + 3]);
            indirect[i] = new Vector3(fo[o + 4], fo[o + 5], fo[o + 6]);
            lampLinear[i] = new Vector3(fo[o + 8], fo[o + 9], fo[o + 10]);
        }
    }
}

/// <summary>
/// The graphics card as the traced bake's <see cref="IBakeGatherer"/>: its own Vulkan device holding the bake's scene
/// (not the traced view's - the two can run at once), one batch on the card at a time. Any failure turns it off for
/// the rest of the bake and hands that batch back to the CPU, so a driver hiccup costs speed, never the bake.
/// </summary>
public sealed class VulkanBakeGatherer : IBakeGatherer, IDisposable
{
    private readonly VulkanTracer _vk;
    private readonly object _lock = new();
    private bool _failed;

    /// <summary>Why it was turned off, when it was.</summary>
    public string? Failure { get; private set; }
    public string DeviceName => _vk.DeviceName;
    /// <summary>Points traced on the card, and the milliseconds the card took over them.</summary>
    public long Points { get; private set; }
    public double GpuMs { get; private set; }
    /// <summary>The card's milliseconds by pass: the sun and lamps, and the hemisphere.</summary>
    public (double Sun, double Hemi) PassMs => (_vk.PassMs0, _vk.PassMs1);

    private VulkanBakeGatherer(VulkanTracer vk) { _vk = vk; }

    /// <summary>Put the bake's scene and light on the card. Null, with the reason, when there is no card for it.</summary>
    public static VulkanBakeGatherer? Create(RayScene scene, DaylightModel day, LightRig? rig, out string status)
    {
        VulkanTracer? vk = null;
        try
        {
            vk = new VulkanTracer();
            if (!vk.Available) { status = vk.Status; vk.Dispose(); return null; }
            vk.SetScene(LiveTraceScene.From(scene), null);
            vk.SetBakeLight(day, rig);
            status = vk.DeviceName;
            return new VulkanBakeGatherer(vk);
        }
        catch (Exception ex)
        {
            status = "the graphics card could not take the bake: " + ex.Message;
            vk?.Dispose();
            return null;
        }
    }

    public bool Gather(int count, Vector3[] pos, Vector3[] nrm, uint[] seed, uint[] soft, LightTracer.Budget budget, int lampSamples,
                       float[] sun, Vector3[] sky, Vector3[] indirect, Vector3[] lampLinear)
    {
        lock (_lock)
        {
            if (_failed) return false;
            try
            {
                _vk.Gather(count, pos, nrm, seed, soft, budget, lampSamples, sun, sky, indirect, lampLinear);
                Points += count; GpuMs += _vk.LastGpuMs;
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                Failure = ex.Message;
                return false;
            }
        }
    }

    /// <summary>Stop using the card for this bake (it disagreed with the CPU, or the bake is over).</summary>
    public void Disable(string why) { lock (_lock) { _failed = true; Failure ??= why; } }

    public void Dispose() { lock (_lock) { _failed = true; _vk.Dispose(); } }
}
