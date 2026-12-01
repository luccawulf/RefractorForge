using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Where the flybys actually go: reads the running dedicated server's memory and follows every object transform that
/// moves through the air near the test level's spawners. A Refractor object keeps its world transform as a 3x3 rotation
/// followed by its position (rows of 3 or of 4 floats), so a scan for an orthonormal 3x3 immediately in front of a
/// position inside the test area finds every placed thing there; the ones whose position changes between two scans are
/// the flybys (and their parts). Those addresses are then read 20 times a second. Read-only: nothing is written to the
/// game.
/// </summary>
static class FlyTrace
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, nint size, out nint read);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern nint VirtualQueryEx(IntPtr h, IntPtr addr, out MBI info, nint len);

    [StructLayout(LayoutKind.Sequential)]
    struct MBI
    {
        public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId;
        public nint RegionSize; public uint State, Protect, Type;
    }
    const uint MEM_COMMIT = 0x1000, MEM_PRIVATE = 0x20000, PAGE_READWRITE = 0x04, PAGE_EXECUTE_READWRITE = 0x40;

    public sealed record Spawn(string Id, float X, float Y, float Z, float Heading);
    public sealed record Sample(double T, float X, float Y, float Z, float Fx, float Fy, float Fz);

    /// <summary>Follow the flybys of <paramref name="spawns"/> in <paramref name="processName"/> for
    /// <paramref name="seconds"/>; one CSV row per sample to <paramref name="csvPath"/>.</summary>
    public static int Run(string processName, IReadOnlyList<Spawn> spawns, double seconds, string csvPath, float radius)
    {
        Process? p = null;
        var wait = Stopwatch.StartNew();
        while (p is null && wait.Elapsed.TotalSeconds < 120)
        {
            p = Process.GetProcessesByName(processName).FirstOrDefault();
            if (p is null) Thread.Sleep(500);
        }
        if (p is null) { Console.WriteLine($"no {processName} process"); return 1; }
        IntPtr h = OpenProcess(0x0010 | 0x0400, false, p.Id);   // VM_READ | QUERY_INFORMATION
        if (h == IntPtr.Zero) { Console.WriteLine("OpenProcess failed: " + Marshal.GetLastWin32Error()); return 1; }
        Console.WriteLine($"tracing {processName} pid {p.Id} for {seconds:0} s");

        float minX = spawns.Min(s => s.X) - radius, maxX = spawns.Max(s => s.X) + radius;
        float minZ = spawns.Min(s => s.Z) - radius, maxZ = spawns.Max(s => s.Z) + radius;
        float minY = spawns.Min(s => s.Y) - 60f, maxY = spawns.Max(s => s.Y) + 800f;

        var clock = Stopwatch.StartNew();
        var last = new Dictionary<long, (float X, float Y, float Z)>();
        var tracked = new Dictionary<long, (int Rows, List<Sample> S)>();
        var buf = new byte[64];
        double nextScan = 0, lastScanAt = 0;
        int scans = 0;
        try
        {
            while (clock.Elapsed.TotalSeconds < seconds && !p.HasExited)
            {
                double t = clock.Elapsed.TotalSeconds;
                if (t >= nextScan && tracked.Count < 4000)
                {
                    var sw = Stopwatch.StartNew();
                    var found = Scan(h, minX, maxX, minY, maxY, minZ, maxZ);
                    double scanAt = clock.Elapsed.TotalSeconds;
                    scans++;
                    int fresh = 0;
                    foreach (var (addr, (pos, rows)) in found)
                    {
                        if (tracked.ContainsKey(addr)) continue;
                        if (last.TryGetValue(addr, out var was))
                        {
                            float d = MathF.Sqrt((pos.X - was.X) * (pos.X - was.X) + (pos.Y - was.Y) * (pos.Y - was.Y) + (pos.Z - was.Z) * (pos.Z - was.Z));
                            // The scan before and this one are its first two samples: it is caught moving up to a scan late.
                            if (d > 0.5f)
                            {
                                tracked[addr] = (rows, new List<Sample> { new(lastScanAt, was.X, was.Y, was.Z, 0, 0, 0), new(scanAt, pos.X, pos.Y, pos.Z, 0, 0, 0) });
                                fresh++;
                            }
                        }
                    }
                    last = found.ToDictionary(kv => kv.Key, kv => kv.Value.Pos);
                    lastScanAt = scanAt;
                    if (scans <= 3 || fresh > 0)
                        Console.WriteLine($"  t={t,6:0.0}s scan {scans} ({sw.ElapsedMilliseconds} ms): {found.Count} transforms in the area, {fresh} newly moving, {tracked.Count} followed");
                    nextScan = clock.Elapsed.TotalSeconds + 0.5;
                }
                foreach (var (addr, tr) in tracked)
                {
                    int n = tr.Rows == 4 ? 16 : 12;
                    long start = addr - (tr.Rows == 4 ? 12 * 4 : 9 * 4);
                    if (!ReadProcessMemory(h, (IntPtr)start, buf, n * 4, out var got) || got != n * 4) continue;
                    float F(int i) => BitConverter.ToSingle(buf, i * 4);
                    var (px, py, pz) = tr.Rows == 4 ? (F(12), F(13), F(14)) : (F(9), F(10), F(11));
                    var (fx, fy, fz) = tr.Rows == 4 ? (F(8), F(9), F(10)) : (F(6), F(7), F(8));   // the third row: the object's +Z, its nose
                    if (!float.IsFinite(px) || !float.IsFinite(pz)) continue;
                    var s = tr.S;
                    if (s.Count == 0 || s[^1].X != px || s[^1].Y != py || s[^1].Z != pz)
                        s.Add(new Sample(clock.Elapsed.TotalSeconds, px, py, pz, fx, fy, fz));
                }
                Thread.Sleep(50);
            }
        }
        finally { CloseHandle(h); }

        // Each followed address to the spawn its first sample is nearest to (on the ground plane), if near enough.
        var csv = new StringBuilder("spawn,addr,t,x,y,z,fx,fy,fz\n");
        var ic = CultureInfo.InvariantCulture;
        var bySpawn = new Dictionary<string, List<(long Addr, List<Sample> S)>>();
        foreach (var (addr, tr) in tracked)
        {
            if (tr.S.Count < 10) continue;
            var f = tr.S[0];
            var best = spawns.OrderBy(sp => (sp.X - f.X) * (sp.X - f.X) + (sp.Z - f.Z) * (sp.Z - f.Z)).First();
            float dist = MathF.Sqrt((best.X - f.X) * (best.X - f.X) + (best.Z - f.Z) * (best.Z - f.Z));
            string id = dist < 150f ? best.Id : "?";
            if (!bySpawn.TryGetValue(id, out var l)) bySpawn[id] = l = new();
            l.Add((addr, tr.S));
            foreach (var s in tr.S)
                csv.Append(string.Format(ic, "{0},{1:X},{2:0.000},{3:0.00},{4:0.00},{5:0.00},{6:0.000},{7:0.000},{8:0.000}\n", id, addr, s.T, s.X, s.Y, s.Z, s.Fx, s.Fy, s.Fz));
        }
        File.WriteAllText(csvPath, csv.ToString());
        Console.WriteLine($"{tracked.Count} moving transforms followed, {bySpawn.Values.Sum(l => l.Count)} with a path; {csvPath}");
        foreach (var sp in spawns)
        {
            if (!bySpawn.TryGetValue(sp.Id, out var l)) { Console.WriteLine($"  {sp.Id,-4} nothing moved"); continue; }
            // The part that started nearest the spawner stands for the vehicle.
            var (addr, s) = l.OrderBy(x => Dist(x.S[0], sp)).First();
            Console.WriteLine($"  {sp.Id,-4} {l.Count,3} part(s); {Describe(s, sp)}");
        }
        return 0;
    }

    static float Dist(Sample s, Spawn sp) => MathF.Sqrt((s.X - sp.X) * (s.X - sp.X) + (s.Y - sp.Y) * (s.Y - sp.Y) + (s.Z - sp.Z) * (s.Z - sp.Z));

    /// <summary>Speed, heading and height over the first seconds of a path.</summary>
    static string Describe(List<Sample> s, Spawn sp)
    {
        var ic = CultureInfo.InvariantCulture;
        double t0 = s[0].T;
        string At(double dt)
        {
            int i = s.FindIndex(x => x.T - t0 >= dt);
            if (i < 1) return "";
            var a = s[i];
            var b = s[Math.Max(0, s.FindIndex(x => x.T >= a.T - 0.5))];
            double dtt = a.T - b.T;
            double v = dtt > 0 ? Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z)) / dtt : 0;
            double hdg = (Math.Atan2(a.X - b.X, a.Z - b.Z) * 180 / Math.PI + 360) % 360;
            return string.Format(ic, " | {0,2:0}s: {1,5:0} m/s hdg {2,3:0} y {3,4:0}", dt, v, hdg, a.Y);
        }
        var e = s[^1];
        return string.Format(ic, "from {0:0}/{1:0}/{2:0} ({3:0.0} m off the spawner)", s[0].X, s[0].Y, s[0].Z, Dist(s[0], sp))
               + At(2) + At(5) + At(10) + At(20) + At(30)
               + string.Format(ic, " | last {0:0.0}s at {1:0}/{2:0}/{3:0}", e.T - t0, e.X, e.Y, e.Z);
    }

    /// <summary>Every transform in committed private memory whose position lies in the box and whose rotation rows in
    /// front of it are orthonormal - rows of 3 floats (a 4x3) or of 4 (a 4x4).</summary>
    static Dictionary<long, ((float X, float Y, float Z) Pos, int Rows)> Scan(IntPtr h, float minX, float maxX, float minY, float maxY, float minZ, float maxZ)
    {
        var res = new Dictionary<long, ((float, float, float), int)>();
        long addr = 0x10000;
        var chunk = new byte[1 << 20];
        while (addr < 0x7FFF0000L)
        {
            if (VirtualQueryEx(h, (IntPtr)addr, out var mbi, Marshal.SizeOf<MBI>()) == 0) break;
            long baseA = (long)mbi.BaseAddress, size = (long)mbi.RegionSize;
            if (size <= 0) break;
            if (mbi.State == MEM_COMMIT && mbi.Type == MEM_PRIVATE && (mbi.Protect == PAGE_READWRITE || mbi.Protect == PAGE_EXECUTE_READWRITE))
            {
                for (long off = 0; off < size; off += chunk.Length - 64)
                {
                    int want = (int)Math.Min(chunk.Length, size - off);
                    if (!ReadProcessMemory(h, (IntPtr)(baseA + off), chunk, want, out var got) || got < 64) continue;
                    int n = (int)got;
                    var f = MemoryMarshal.Cast<byte, float>(chunk.AsSpan(0, n - n % 4));
                    for (int i = 12; i + 2 < f.Length; i++)
                    {
                        float x = f[i];
                        if (x < minX || x > maxX) continue;
                        float y = f[i + 1], z = f[i + 2];
                        if (y < minY || y > maxY || z < minZ || z > maxZ) continue;
                        int rows = Ortho(f, i - 12, 4) && f[i + 3] is > 0.999f and < 1.001f ? 4 : Ortho(f, i - 9, 3) ? 3 : 0;
                        if (rows == 0) continue;
                        res[baseA + off + i * 4L] = ((x, y, z), rows);
                    }
                }
            }
            addr = baseA + size;
        }
        return res;
    }

    /// <summary>Three rows of three floats, <paramref name="stride"/> apart from <paramref name="at"/>: unit length and
    /// at right angles - a rotation.</summary>
    static bool Ortho(ReadOnlySpan<float> f, int at, int stride)
    {
        if (at < 0) return false;
        var r = new float[9];
        for (int k = 0; k < 3; k++)
            for (int j = 0; j < 3; j++) { float v = f[at + k * stride + j]; if (!float.IsFinite(v) || v < -1.001f || v > 1.001f) return false; r[k * 3 + j] = v; }
        for (int k = 0; k < 3; k++)
        {
            float len = r[k * 3] * r[k * 3] + r[k * 3 + 1] * r[k * 3 + 1] + r[k * 3 + 2] * r[k * 3 + 2];
            if (len < 0.998f || len > 1.002f) return false;
        }
        float D(int a, int b) => r[a * 3] * r[b * 3] + r[a * 3 + 1] * r[b * 3 + 1] + r[a * 3 + 2] * r[b * 3 + 2];
        if (MathF.Abs(D(0, 1)) > 0.002f || MathF.Abs(D(0, 2)) > 0.002f || MathF.Abs(D(1, 2)) > 0.002f) return false;
        // An identity rotation is everywhere (terrain, markers) and says nothing; a flyby is never exactly level.
        return !(r[0] > 0.9999f && r[4] > 0.9999f && r[8] > 0.9999f);
    }
}
