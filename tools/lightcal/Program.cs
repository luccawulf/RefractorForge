// lightcal build <base.rfa> <outDir> <name> [--safe | --unlit | --steer | --glow]  build a calibration level + <name>.calibration.json
// calibtool synth <manifest.json> <out.png> [w h fov pitch back] the picture the editor's model expects
// calibtool read  <screenshot> <manifest.json> [--out annotated.png] [--threshold n] [--mirror]
// calibtool check <level.rfa>                                    parse the level's new files back
using RefractorForge.Formats.Mesh;
using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using RefractorForge.Formats.Rfa;
using RefractorForge.Render;
using LC = RefractorForge.Render.LightCalibration;

static string Fwd(string s) => s.Replace((char)92, '/');
var json = new JsonSerializerOptions { WriteIndented = true };

static (byte[] Rgba, int W, int H) LoadImage(string path)
{
    if (path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase))
    {
        var t = TgaTexture.Decode(File.ReadAllBytes(path)) ?? throw new InvalidDataException("Unreadable TGA.");
        return (t.Rgba, t.Width, t.Height);
    }
    using var bmp = new Bitmap(path);
    var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
    using var conv = bmp.Clone(rect, PixelFormat.Format32bppArgb);
    var data = conv.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var raw = new byte[data.Stride * data.Height];
    Marshal.Copy(data.Scan0, raw, 0, raw.Length);
    conv.UnlockBits(data);
    var rgba = new byte[bmp.Width * bmp.Height * 4];
    for (int y = 0; y < bmp.Height; y++)
        for (int x = 0; x < bmp.Width; x++)
        {
            int s = y * data.Stride + x * 4, d = (y * bmp.Width + x) * 4;
            rgba[d] = raw[s + 2]; rgba[d + 1] = raw[s + 1]; rgba[d + 2] = raw[s]; rgba[d + 3] = 255;
        }
    return (rgba, bmp.Width, bmp.Height);
}

static void SavePng(string path, byte[] rgba, int w, int h)
{
    using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
    var rect = new Rectangle(0, 0, w, h);
    var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    var raw = new byte[data.Stride * h];
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int s = (y * w + x) * 4, d = y * data.Stride + x * 4;
            raw[d] = rgba[s + 2]; raw[d + 1] = rgba[s + 1]; raw[d + 2] = rgba[s]; raw[d + 3] = 255;
        }
    Marshal.Copy(raw, 0, data.Scan0, raw.Length);
    bmp.UnlockBits(data);
    bmp.Save(path, ImageFormat.Png);
}

string cmd = args[0];
if (cmd == "build")
{
    string baseRfa = args[1], outDir = args[2], name = args[3];
    bool safe = args.Contains("--safe");
    bool unlit = args.Contains("--unlit");
    Directory.CreateDirectory(outDir);
    var dest = Path.Combine(outDir, name + ".rfa");
    if (File.Exists(dest)) File.Delete(dest);
    bool glow = args.Contains("--glow") || args.Contains("--dds");
    bool fog = args.Contains("--fog");
    bool steer = args.Contains("--steer") || glow || fog;
    LC.Options opts;
    if (args.Contains("--bf1942"))
    {
        // Battlefield 1942: the sun red, ambientColor green, globalAmbientColor blue, each low enough that nothing
        // clips even if the game doubles its lights as BfVietnam does.
        opts = new LC.Options(baseRfa, name, outDir, Full: false, LC.Site.ElAlamein)
        {
            Bf1942 = true, BaseSub = "bf1942",
            Sun = new Vector3(0.5f, 0f, 0f), Back = Vector3.Zero, LmAmbient = Vector3.Zero,
            Ambient = new Vector3(0f, 0.25f, 0f), GlobalAmbient = new Vector3(0f, 0f, 0.25f),
        };
        // --trees: three stock swaying trees with different lightmap files, under plain grey light so a tree that
        // took its lightmap (black, or red) stands out from one that did not.
        if (args.Contains("--trees"))
            opts = opts with { Trees = true, Sun = new Vector3(0.4f), Ambient = new Vector3(0.15f), GlobalAmbient = new Vector3(0.15f) };
    }
    else if (glow)
    {
        // The fourth level: shader levers under WEAK lights (a night's worth), ordinary normals everywhere.
        string archives = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(baseRfa))!, "..", ".."));
        var sm = new RefractorFlatArchive(Path.Combine(archives, "standardMesh.rfa"));
        byte[] Mesh(string leaf) => sm.Read(sm.Entries.First(e => Fwd(e.Name).EndsWith("/" + leaf + ".sm", StringComparison.OrdinalIgnoreCase)));
        var bunker = Mesh("O_Sbunker04_m1"); var bush = Mesh("F_bush11_M1");
        opts = new LC.Options(baseRfa, name, outDir, Full: false, LC.Site.HueUnlit)
        {
            Steer = true, Glow = true, LightmapFiles = args.Contains("--dds"),
            Sun = new Vector3(0.3f, 0.2f, 0.2f), Back = new Vector3(0.1f, 0.2f, 0.2f),
            Ambient = new Vector3(0.15f, 0.15f, 0.3f), LmAmbient = new Vector3(0.1f, 0.1f, 0.1f),
            RealMeshes = args.Contains("--dds") ? Array.Empty<LC.RealMesh>() : new[]
            {
                new LC.RealMesh("rfcal_bunk_k_m1", bunker, null, LC.ShaderStyle.Glow, false, "a retail 64-byte bunker AS SHIPPED, selfillum 1, flat white", Keep: true),
                new LC.RealMesh("rfcal_bunk_g_m1", bunker, null, LC.ShaderStyle.Glow, false, "the same bunker rewritten to 40 bytes, its own normals, selfillum 1: one even grey?"),
                new LC.RealMesh("rfcal_bush_g_m1", bush, "C06F_Tree", LC.ShaderStyle.VegetationGlow, false, "a retail bush made lightmap-ready, its own normals, selfillum 1: evenly lit?"),
                new LC.RealMesh("rfcal_bush_n_m1", bush, "C06F_Tree", LC.ShaderStyle.Vegetation, false, "the same bush without selfillum: ordinary shading under the weak lights, for contrast"),
            },
        };
    }
    else if (steer)
    {
        // The third level. Its retail meshes come from standardMesh.rfa, three folders up from the base level
        // (<mod>/Archives/BfVietnam/levels/<level>.rfa).
        string archives = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(baseRfa))!, "..", ".."));
        var sm = new RefractorFlatArchive(Path.Combine(archives, "standardMesh.rfa"));
        byte[] Mesh(string leaf) => sm.Read(sm.Entries.First(e => Fwd(e.Name).EndsWith("/" + leaf + ".sm", StringComparison.OrdinalIgnoreCase)));
        var bunker = Mesh("O_Sbunker04_m1"); var bush = Mesh("F_bush11_M1");
        opts = new LC.Options(baseRfa, name, outDir, Full: false, LC.Site.HueUnlit)
        {
            Steer = true, Fog = fog, FogShaped = args.Contains("--shaped"),
            // Both lights reach 1 on a normal that points straight up (Hue's sun stands 36 degrees high: each light
            // gives 0.59 of itself there), in every channel; the red channel still tells the sun from the back light.
            Sun = new Vector3(1.25f, 0.9f, 0.9f), Back = new Vector3(0.5f, 0.9f, 0.9f),
            Ambient = new Vector3(0.15f, 0.15f, 0.3f), LmAmbient = new Vector3(0.1f, 0.1f, 0.1f),
            RealMeshes = new[]
            {
                new LC.RealMesh("rfcal_bunk_s_m1", bunker, null, LC.ShaderStyle.Plain, true, "a retail 64-byte bunker rewritten to 40 bytes, normals up, flat white: one even grey on every face?"),
                new LC.RealMesh("rfcal_bunk_n_m1", bunker, null, LC.ShaderStyle.Plain, false, "the same bunker at 40 bytes with its own normals: ordinary shading, for contrast"),
                new LC.RealMesh("rfcal_bush_w_m1", bush, null, LC.ShaderStyle.Vegetation, true, "a retail bush (six LODs) made lightmap-ready, normals up, flat white: one even grey?"),
                new LC.RealMesh("rfcal_bush_t_m1", bush, "C06F_Tree", LC.ShaderStyle.Vegetation, true, "the same bush with its own leaf texture: cut out correctly and evenly lit?"),
            },
        };
    }
    else opts = new LC.Options(baseRfa, name, outDir, Full: !safe && !unlit, unlit ? LC.Site.HueUnlit : LC.Site.Hue) { Unlit = unlit };
    var m = LC.BuildLevel(opts);
    File.WriteAllText(Path.Combine(outDir, name + ".calibration.json"), JsonSerializer.Serialize(m, json));
    Console.WriteLine($"{dest}  {new FileInfo(dest).Length:N0} bytes");
    Console.WriteLine($"to sun {m.ToSun[0]:0.###}/{m.ToSun[1]:0.###}/{m.ToSun[2]:0.###}; viewer {m.Viewer[0]:0.#}/{m.Viewer[1]:0.#}/{m.Viewer[2]:0.#}");
    foreach (var b in m.Boards) Console.WriteLine($"  {b.Id}  {b.Mesh,-14} {b.Lightmap,-13} at {b.X}/{b.Y}/{b.Z}  {b.What}");
    foreach (var ro in m.Objects) Console.WriteLine($"  {ro.Id}  {ro.Mesh,-16} at {ro.X}/{ro.Y}/{ro.Z}  {ro.What}");
    foreach (var v in m.Volumes) Console.WriteLine($"  fog {v.Id}  {v.Mesh,-14} at {v.X}/{v.Y}/{v.Z}  {v.PlanesThrough} planes through, expect x{v.Transmission:0.00}  {v.What}");
    foreach (var n in m.Notes) Console.WriteLine("  note: " + n);
    return;
}
if (cmd == "buildanim")
{
    // buildanim <base level.rfa> <outDir> <name> [--bf1942] : the animation test level (LightCalibration.Animation).
    bool b42 = args.Contains("--bf1942");
    var ao = b42
        ? new LC.AnimOptions(args[1], args[3], args[2], LC.Site.ElAlamein, true, "eu_cart_M1", "Eubarrel_M1", 0.35f)
        : new LC.AnimOptions(args[1], args[3], args[2], LC.Site.Hue, false, "o_Bench_M1", "o_NVARadio_M1", 0.35f);
    Directory.CreateDirectory(args[2]);
    var dest = Path.Combine(args[2], args[3] + ".rfa");
    if (File.Exists(dest)) File.Delete(dest);
    var am = LC.BuildAnimationLevel(ao);
    File.WriteAllText(Path.Combine(args[2], args[3] + ".animation.json"), JsonSerializer.Serialize(am, json));
    Console.WriteLine($"{dest}  {new FileInfo(dest).Length:N0} bytes; spawn at {am.Viewer[0]:0}/{am.Viewer[1]:0.#}/{am.Viewer[2]:0}, facing north");
    foreach (var a in am.Objects) Console.WriteLine($"  {a.Id}  {a.Template,-16} at {a.X}/{a.Y}/{a.Z}  {a.Expect}");
    foreach (var n in am.Notes) Console.WriteLine("  note: " + n);
    return;
}
if (cmd == "flyby")
{
    // flyby <objects.rfa> <vehicle> ["thrust=1 lift=0.125 turn=0 nose=0"] [--bf1942] : print the flyby copy of a vehicle.
    bool b42 = args.Contains("--bf1942");
    var rest = args.Skip(1).Where(a => a != "--bf1942").ToArray();
    var idx = LC.IndexArchive(rest[0]);
    var parts = RefractorForge.Formats.Con.Flyby.Inspect(idx, rest[1]);
    if (parts is null) { Console.WriteLine($"{rest[1]}: not a plane or helicopter."); return; }
    var s = rest.Length > 2 ? RefractorForge.Formats.Con.FlybySettings.Parse(rest[2]) : RefractorForge.Formats.Con.FlybySettings.For(parts.Kind);
    Console.WriteLine($"{parts.Vehicle}: {parts.Kind}, mass {parts.Mass}, engines {string.Join(", ", parts.Engines.Select(e => $"{e.Name} (max {e.Max})"))}, "
        + $"main wings {string.Join(", ", parts.MainWings.Select(w => $"{w.Name} ({w.Lift})"))}, rudders {string.Join(", ", parts.Rudders.Select(r => $"{r.Name} ({r.Throw})"))}, "
        + $"pitch {parts.PitchEngine?.Name ?? "-"}, tail {parts.TailEngine?.Name ?? "-"}");
    var r = RefractorForge.Formats.Con.Flyby.Build(idx, rest[1], s, b42)!;
    foreach (var n in r.Notes) Console.WriteLine("note: " + n);
    Console.WriteLine(r.Marker);
    Console.Write(r.Text);
    return;
}
if (cmd == "flytrace")
{
    // flytrace <level.flyby.json> <seconds> <out.csv> [process] : follow the flybys in a running dedicated server (FlyTrace).
    using var doc = JsonDocument.Parse(File.ReadAllText(args[1]));
    var sp = doc.RootElement.GetProperty("Flybys").EnumerateArray()
        .Select(e => new FlyTrace.Spawn(e.GetProperty("Id").GetString()!, e.GetProperty("X").GetSingle(), e.GetProperty("Y").GetSingle(),
                                        e.GetProperty("Z").GetSingle(), e.GetProperty("Heading").GetSingle())).ToList();
    Environment.ExitCode = FlyTrace.Run(args.Length > 4 ? args[4] : "bfvietnam_w32ded", sp, double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args[3], 1500f);
    return;
}
if (cmd == "showcopy")
{
    // showcopy <objects.rfa> <vehicle> [--bf1942] : print the display copy (what the vehicle looks like, nothing else).
    var t = RefractorForge.Formats.Con.Flyby.DisplayCopy(LC.IndexArchive(args[1]), args[2], args.Contains("--bf1942"));
    Console.Write(t ?? "(nothing to show)\n");
    return;
}
if (cmd == "flybylist")
{
    // flybylist <objects.rfa> : every vehicle that can fly a flyby.
    foreach (var (v, k) in RefractorForge.Formats.Con.Flyby.FlyableVehicles(LC.IndexArchive(args[1]))) Console.WriteLine($"{k,-10} {v}");
    return;
}
if (cmd == "buildflyby")
{
    // buildflyby <base level.rfa> <outDir> <name> <objects.rfa> [--bf1942] : the flyby test level (LightCalibration.Flyby).
    bool b42 = args.Contains("--bf1942");
    var (planes, helis) = args.Contains("--heliturn") ? (new List<LC.FlybyTest>(), LC.HelicopterTurnFlybys())
                        : args.Contains("--helitest") ? (new List<LC.FlybyTest>(), LC.HelicopterRocketFlybys())
                        : args.Contains("--boundstest") ? LC.InBoundsFlybys()
                        : args.Contains("--starttest") ? (LC.StartEnginesFlybys(), new List<LC.FlybyTest>())
                        : args.Contains("--spooltest") ? (LC.SpoolFlybys(), new List<LC.FlybyTest>())
                        : args.Contains("--spawntest") ? (LC.SpawnConditionFlybys(), new List<LC.FlybyTest>())
                        : args.Contains("--copytest") ? (LC.CopyOrderFlybys(), new List<LC.FlybyTest>())
                        : b42 ? (LC.Bf1942Flybys(), new List<LC.FlybyTest>()) : LC.BfVietnamFlybys();
    // --site x,z puts the viewing spot elsewhere (any level); --keep-statics leaves the level's objects in.
    var site = b42 ? LC.Site.ElAlamein : LC.Site.Hue;
    if (Array.IndexOf(args, "--site") is int si && si >= 0 && si + 1 < args.Length)
    {
        var xz = args[si + 1].Split(',');
        site = new LC.Site(int.Parse(xz[0]), int.Parse(xz[1]), int.Parse(xz[1]));
    }
    // --cal <list> builds a calibration level: each flyby of the list in a lane of its own, 90 m apart, 150 m up.
    bool cal = Array.IndexOf(args, "--cal") is int ci && ci >= 0 && ci + 1 < args.Length;
    if (cal) { planes = LC.ReadCalibrationList(args[Array.IndexOf(args, "--cal") + 1]); helis = new List<LC.FlybyTest>(); }
    var fo = new LC.FlybyOptions(args[1], args[3], args[2], site, b42, args[4], planes, helis, args.Contains("--keep-statics"),
                                 cal ? 90f : 45f, cal ? 150f : 60f, cal);
    Directory.CreateDirectory(args[2]);
    var dest = Path.Combine(args[2], args[3] + ".rfa");
    if (File.Exists(dest)) File.Delete(dest);
    var fm = LC.BuildFlybyLevel(fo);
    File.WriteAllText(Path.Combine(args[2], args[3] + ".flyby.json"), JsonSerializer.Serialize(fm, json));
    Console.WriteLine($"{dest}  {new FileInfo(dest).Length:N0} bytes; spawn at {fm.Viewer[0]:0}/{fm.Viewer[1]:0.#}/{fm.Viewer[2]:0}");
    foreach (var a in fm.Flybys) Console.WriteLine($"  {a.Id,-4} {a.Copy,-34} at {a.X}/{a.Y}/{a.Z} heading {a.Heading:0}  {a.Expect}");
    foreach (var n in fm.Notes) Console.WriteLine("  note: " + n);
    return;
}
if (cmd == "check")
{
    var arc = new RefractorFlatArchive(args[1]);
    Console.WriteLine($"{arc.Entries.Count} entries, compressed {arc.IsCompressed}");
    foreach (var e in arc.Entries)
    {
        var n = Fwd(e.Name);
        if (n.Contains("/rfcal") || n.Contains("/Objects/") || n.EndsWith("StaticObjects.con") || n.Contains("rfcal_"))
        {
            var b = arc.Read(e);
            string extra = "";
            if (n.EndsWith(".sm"))
            {
                var sm = StandardMesh.Parse(b);
                extra = $"  v{sm.Version} qflag {sm.QFlag} consumed {sm.Consumed}/{sm.Total} " + string.Join(" | ", sm.Lods[0].Select(x => $"{x.Name} vf{x.VertexFormat}/{x.VertexByteSize} nv{x.NumVertices} nf{x.NumFaceValues} lm{x.HasLightmapUv}"));
            }
            else if (n.EndsWith(".tga")) extra = $"  type {b[2]} cmap {b[1]} {BitConverter.ToUInt16(b, 12)}x{BitConverter.ToUInt16(b, 14)} bpp {b[16]} desc {b[17]}";
            else if (n.EndsWith(".dds")) extra = $"  {BitConverter.ToUInt32(b, 16)}x{BitConverter.ToUInt32(b, 12)} mips {BitConverter.ToUInt32(b, 28)} pf 0x{BitConverter.ToUInt32(b, 80):X}";
            Console.WriteLine($"{e.UncompressedSize,9}  {n}{extra}");
        }
    }
    foreach (var rel in new[] { "Init.con", "StaticObjects.con", "Objects/objects.con", "Conquest/SoldierSpawns.con", "Objects/rfcal_pv_m1/Geometries.con", "StandardMesh/rfcal_pv_m1.rs" })
    {
        var e = arc.Entries.FirstOrDefault(x => Fwd(x.Name).EndsWith("/" + rel, StringComparison.OrdinalIgnoreCase));
        if (e is null) { Console.WriteLine($"--- {rel}: MISSING"); continue; }
        var text = Encoding.Latin1.GetString(arc.Read(e));
        Console.WriteLine($"--- {rel} ({text.Length} chars)");
        var lines = text.Replace("\r\n", "\n").Split('\n');
        IEnumerable<string> show = rel == "Init.con" ? lines.Where(l => l.StartsWith("renderer.", StringComparison.OrdinalIgnoreCase) || l.Contains("Objects") || l.Contains("alternativePath") || l.StartsWith("rem Refractor"))
                                 : rel.Contains("SoldierSpawns") ? lines.Where(l => l.StartsWith("Object.")).Take(12)
                                 : lines.Take(14);
        foreach (var l in show) Console.WriteLine("    " + l);
    }
    return;
}

if (cmd == "ls")
{
    // ls <archive.rfa> [substring] : every entry, with its size; with a substring, only the matching ones.
    var arc = new RefractorFlatArchive(args[1]);
    foreach (var e in arc.Entries)
        if (args.Length < 3 || Fwd(e.Name).Contains(args[2], StringComparison.OrdinalIgnoreCase))
            Console.WriteLine($"{arc.Read(e).Length,10:N0}  {Fwd(e.Name)}");
    return;
}

if (cmd == "unlight")
{
    // unlight <level.rfa> <ground-from.rfa> [--write] : put another archive's ground tiles (Textures/tx*.dds) into the
    // level and take out every baked object lightmap (the palette stays). Nothing else is touched. A dated backup is
    // made beside the level first, and the result is read back.
    var path = args[1];
    var lvl = new RefractorFlatArchive(path);
    var from = new RefractorFlatArchive(args[2]);
    static bool IsTile(string n) { var leaf = n.Split('/').Last().ToLowerInvariant(); return n.Contains("/Textures/", StringComparison.OrdinalIgnoreCase) && leaf.StartsWith("tx") && leaf.EndsWith(".dds"); }
    var src = from.Entries.Where(e => IsTile(Fwd(e.Name))).ToDictionary(e => Fwd(e.Name).Split('/').Last().ToLowerInvariant(), e => e);
    var repl = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    int same = 0;
    foreach (var e in lvl.Entries.Where(e => IsTile(Fwd(e.Name))))
    {
        string leaf = Fwd(e.Name).Split('/').Last().ToLowerInvariant();
        if (!src.TryGetValue(leaf, out var se)) { Console.WriteLine($"NO SOURCE for {leaf} - stopping."); return; }
        var b = from.Read(se);
        if (lvl.Read(e).AsSpan().SequenceEqual(b)) { same++; continue; }
        repl[Fwd(e.Name)] = b;
    }
    if (src.Count != lvl.Entries.Count(e => IsTile(Fwd(e.Name)))) { Console.WriteLine($"Tile counts differ ({src.Count} in the source) - stopping."); return; }
    // --records: the ground's own records go with it, so they describe the ground they sit beside - the editor's
    // shadow-merge record and the game's shadow bits.
    if (args.Contains("--records"))
        foreach (var leaf in new[] { "RF_GroundShadowMerge.tga", "LightmapShadowBits.lsb" })
        {
            var se = from.Entries.FirstOrDefault(e => Fwd(e.Name).EndsWith("/Textures/" + leaf, StringComparison.OrdinalIgnoreCase));
            var le = lvl.Entries.FirstOrDefault(e => Fwd(e.Name).EndsWith("/Textures/" + leaf, StringComparison.OrdinalIgnoreCase));
            if (se is null || le is null) { Console.WriteLine($"   {leaf}: not in both archives - left as it is."); continue; }
            var b2 = from.Read(se);
            if (lvl.Read(le).AsSpan().SequenceEqual(b2)) { Console.WriteLine($"   {leaf}: already identical."); continue; }
            repl[Fwd(le.Name)] = b2;
            Console.WriteLine($"   {leaf}: taken from the source ({b2.Length:N0} bytes).");
        }
    var gone = lvl.Entries.Select(e => Fwd(e.Name))
        .Where(n => n.Contains("/objectlightmaps/", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)).ToList();
    Console.WriteLine($"{repl.Count} ground tile(s) to replace ({same} already identical), {gone.Count} object lightmap(s) to remove ({gone.Sum(n => (long)lvl.Read(lvl.Entries.First(e => Fwd(e.Name) == n)).Length) / 1048576} MB).");
    if (!args.Contains("--write")) { Console.WriteLine("dry run - add --write"); return; }
    string bak = path + ".before_unlight_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
    File.Copy(path, bak);
    Console.WriteLine("backup: " + bak);
    RefractorFlatArchive.RepackToFile(path, lvl, repl, gone);
    var check = new RefractorFlatArchive(path);
    int bad = repl.Count(kv => !check.Read(check.Entries.First(x => RefractorFlatArchive.NameComparer.Equals(Fwd(x.Name), kv.Key))).AsSpan().SequenceEqual(kv.Value));
    int left = check.Entries.Count(e => Fwd(e.Name).Contains("/objectlightmaps/", StringComparison.OrdinalIgnoreCase) && Fwd(e.Name).EndsWith(".tga", StringComparison.OrdinalIgnoreCase));
    Console.WriteLine($"repacked: {check.Entries.Count} entries (was {lvl.Entries.Count}); {repl.Count - bad} of {repl.Count} tiles read back identical; {left} object lightmaps left; {new FileInfo(path).Length / 1048576} MB.");
    return;
}

if (cmd == "drop")
{
    // drop <level.rfa> <regex on the entry path> [--write] : take entries out. A dated backup is made beside the level
    // first; the repack copies everything else as raw regions.
    var path = args[1];
    var lvl = new RefractorFlatArchive(path);
    // "@file": exact archive paths, one per line, instead of a pattern.
    var listed = args[2].StartsWith("@") ? new HashSet<string>(File.ReadAllLines(args[2][1..]).Select(l => l.Trim()).Where(l => l.Length > 0), StringComparer.OrdinalIgnoreCase) : null;
    var rx = new System.Text.RegularExpressions.Regex(listed is null ? args[2] : "^$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    var gone = lvl.Entries.Select(e => Fwd(e.Name)).Where(n => listed is not null ? listed.Contains(n) : rx.IsMatch(n)).ToList();
    if (listed is not null) Console.WriteLine($"{listed.Count} path(s) listed, {gone.Count} found in the archive");
    foreach (var n in gone.Take(40)) Console.WriteLine("   drop " + n);
    Console.WriteLine($"{gone.Count} entr(ies) to drop.");
    if (!args.Contains("--write") || gone.Count == 0) { Console.WriteLine("dry run - add --write"); return; }
    string bak = path + ".before_drop_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
    File.Copy(path, bak);
    Console.WriteLine("backup: " + bak);
    RefractorFlatArchive.RepackToFile(path, lvl, new Dictionary<string, byte[]>(), gone);
    var check = new RefractorFlatArchive(path);
    Console.WriteLine($"repacked: {check.Entries.Count} entries (was {lvl.Entries.Count}); {check.Entries.Count(e => listed is not null ? listed.Contains(Fwd(e.Name)) : rx.IsMatch(Fwd(e.Name)))} matching left.");
    return;
}

if (cmd == "put")
{
    // put <level.rfa> <entry path>=<file> [...] [--write] : replace (or add) entries by their archive path. A dated
    // backup is made beside the level first, and every entry is read back after the repack.
    var path = args[1];
    var lvl = new RefractorFlatArchive(path);
    var repl = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    foreach (var a in args.Skip(2).Where(a => a.Contains('=')))
    {
        int eq = a.IndexOf('=');
        string name = a[..eq], file = a[(eq + 1)..];
        var bytes = File.ReadAllBytes(file);
        bool has = lvl.Entries.Any(e => RefractorFlatArchive.NameComparer.Equals(Fwd(e.Name), name));
        Console.WriteLine($"{(has ? "replace" : "ADD")} {name}: {bytes.Length:N0} bytes from {file}");
        repl[name] = bytes;
    }
    if (!args.Contains("--write")) { Console.WriteLine("dry run - add --write"); return; }
    string bak = path + ".before_put_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
    File.Copy(path, bak);
    Console.WriteLine("backup: " + bak);
    RefractorFlatArchive.RepackToFile(path, lvl, repl);
    var check = new RefractorFlatArchive(path);
    int bad = repl.Count(kv => !check.Read(check.Entries.First(x => RefractorFlatArchive.NameComparer.Equals(Fwd(x.Name), kv.Key))).AsSpan().SequenceEqual(kv.Value));
    Console.WriteLine($"repacked: {check.Entries.Count} entries (was {lvl.Entries.Count}); {repl.Count - bad} of {repl.Count} read back identical.");
    return;
}

if (cmd == "extract")
{
    // extract <archive.rfa> <path substring> <outDir> : write every matching entry out by its leaf name.
    var arc = new RefractorFlatArchive(args[1]);
    Directory.CreateDirectory(args[3]);
    foreach (var e in arc.Entries.Where(x => Fwd(x.Name).Contains(args[2], StringComparison.OrdinalIgnoreCase)))
        File.WriteAllBytes(Path.Combine(args[3], Fwd(e.Name).Split('/').Last().ToLowerInvariant()), arc.Read(e));
    return;
}

if (cmd == "extracttree")
{
    // extracttree <archive.rfa> <path substring> <outDir> [ext,ext] : write every matching entry out at its full path.
    var arc = new RefractorFlatArchive(args[1]);
    var exts = args.Length > 4 ? args[4].Split(',') : null;
    int n = 0;
    foreach (var e in arc.Entries.Where(x => Fwd(x.Name).Contains(args[2], StringComparison.OrdinalIgnoreCase)))
    {
        var rel = Fwd(e.Name);
        if (exts is not null && !exts.Any(x => rel.EndsWith("." + x, StringComparison.OrdinalIgnoreCase))) continue;
        var dst = Path.Combine(args[3], rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.WriteAllBytes(dst, arc.Read(e)); n++;
    }
    Console.WriteLine($"{n} file(s) written under {args[3]}");
    return;
}

if (cmd == "hash")
{
    // hash <archive.rfa> <path substring> : size and SHA-1 of every matching entry, to compare archives.
    var arc = new RefractorFlatArchive(args[1]);
    foreach (var e in arc.Entries.Where(x => Fwd(x.Name).Contains(args[2], StringComparison.OrdinalIgnoreCase)).OrderBy(x => Fwd(x.Name).ToLowerInvariant()))
    {
        var b = arc.Read(e);
        Console.WriteLine($"{Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(b))[..12]} {b.Length,10} {Fwd(e.Name).Split('/').Last().ToLowerInvariant()}");
    }
    return;
}

if (cmd == "cat")
{
    // cat <archive.rfa> <path substring> : print the first matching text entry.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).Contains(args[2], StringComparison.OrdinalIgnoreCase));
    Console.WriteLine("== " + Fwd(e.Name));
    Console.WriteLine(Encoding.Latin1.GetString(arc.Read(e)));
    return;
}

if (cmd == "grep")
{
    // grep <folder> <regex> : every .con / .rs line matching, across every .rfa under the folder.
    var rx = new System.Text.RegularExpressions.Regex(args[2], System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    foreach (var file in File.Exists(args[1]) ? new[] { args[1] } : Directory.EnumerateFiles(args[1], "*.rfa", SearchOption.AllDirectories))
    {
        RefractorFlatArchive arc;
        try { arc = new RefractorFlatArchive(file); } catch { continue; }
        foreach (var e in arc.Entries)
        {
            var n = Fwd(e.Name);
            if (!n.EndsWith(".con", StringComparison.OrdinalIgnoreCase) && !n.EndsWith(".rs", StringComparison.OrdinalIgnoreCase)) continue;
            string text;
            try { text = Encoding.Latin1.GetString(arc.Read(e)); } catch { continue; }
            foreach (var line in text.Split('\n'))
                if (rx.IsMatch(line)) Console.WriteLine($"{Path.GetFileName(file)}: {n}: {line.Trim()}");
        }
    }
    return;
}

if (cmd == "smcheck")
{
    // smcheck <level.rfa> <archives folder> : every mesh the level carries against its .rs and against the original it
    // was copied from (name without "_lm"): LODs, materials, vertex layouts, the .rs subshader names, the textures.
    var lvl = new RefractorFlatArchive(args[1]);
    var globals = Directory.EnumerateFiles(args[2], "*.rfa", SearchOption.TopDirectoryOnly)
        .Where(f => Path.GetFileName(f).StartsWith("standardMesh", StringComparison.OrdinalIgnoreCase)
                 || Path.GetFileName(f).StartsWith("objects", StringComparison.OrdinalIgnoreCase)
                 || Path.GetFileName(f).StartsWith("texture", StringComparison.OrdinalIgnoreCase))
        .Select(f => new RefractorFlatArchive(f)).ToList();
    var all = globals.Append(lvl).ToList();
    RefractorFlatArchiveEntry? Find(string tail, out RefractorFlatArchive? owner)
    {
        owner = null;
        foreach (var a in Enumerable.Reverse(all))
            foreach (var e in a.Entries)
                if (Fwd(e.Name).EndsWith(tail, StringComparison.OrdinalIgnoreCase)) { owner = a; return e; }
        return null;
    }
    string Describe(StandardMesh m) => $"v{m.Version} q{m.QFlag} lods {m.NumLods}: " + string.Join(" | ", m.Lods.Select(l =>
        string.Join(",", l.Select(x => $"{x.Name}[vf{x.VertexFormat}/{x.VertexByteSize}B v{x.NumVertices} i{x.NumFaceValues} rt{x.RenderType}]"))));
    var rxSub = new System.Text.RegularExpressions.Regex("subshader\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    var rxTex = new System.Text.RegularExpressions.Regex("(texture|normalmap|glossmap|detailmap|envmap|lightmap)\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    foreach (var e in lvl.Entries.Where(x => Fwd(x.Name).EndsWith(".sm", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.Name))
    {
        string name = Path.GetFileNameWithoutExtension(Fwd(e.Name));
        var problems = new List<string>();
        StandardMesh m;
        try { m = StandardMesh.Parse(lvl.Read(e)); }
        catch (Exception ex) { Console.WriteLine($"{name}: DOES NOT PARSE: {ex.Message}"); continue; }
        if (m.Consumed != m.Total) problems.Add($"parser stopped at {m.Consumed} of {m.Total} bytes");
        var rsE = lvl.Entries.FirstOrDefault(x => Fwd(x.Name).EndsWith("/" + name + ".rs", StringComparison.OrdinalIgnoreCase));
        if (rsE is null) problems.Add("no .rs in the level");
        else
        {
            var rs = Encoding.Latin1.GetString(lvl.Read(rsE));
            var subs = rxSub.Matches(rs).Select(x => x.Groups[1].Value).ToList();
            var mats = m.Lods.SelectMany(l => l.Select(x => x.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var missing = mats.Where(x => !subs.Contains(x, StringComparer.OrdinalIgnoreCase)).ToList();
            if (missing.Count > 0) problems.Add("materials with no subshader: " + string.Join(",", missing));
            foreach (System.Text.RegularExpressions.Match t in rxTex.Matches(rs))
            {
                var tex = t.Groups[2].Value.Replace('\\', '/');
                if (Find("/" + tex.TrimStart('/') + ".dds", out _) is null && Find("/" + tex.TrimStart('/') + ".tga", out _) is null)
                    problems.Add("texture not found: " + tex);
            }
        }
        // The original it was copied from.
        string orig = System.Text.RegularExpressions.Regex.Replace(name, "_lm(?=_|$)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        string od = "";
        if (!string.Equals(orig, name, StringComparison.OrdinalIgnoreCase))
        {
            var oe = Find("/" + orig + ".sm", out var oa);
            if (oe is null) problems.Add("original " + orig + ".sm not found");
            else
            {
                var om = StandardMesh.Parse(oa!.Read(oe));
                od = Describe(om);
                if (om.NumLods != m.NumLods) problems.Add($"LODs {om.NumLods} -> {m.NumLods}");
                for (int l = 0; l < Math.Min(om.NumLods, m.NumLods); l++)
                {
                    if (om.Lods[l].Count != m.Lods[l].Count) problems.Add($"LOD{l} materials {om.Lods[l].Count} -> {m.Lods[l].Count}");
                    for (int k = 0; k < Math.Min(om.Lods[l].Count, m.Lods[l].Count); k++)
                    {
                        var a = om.Lods[l][k]; var b = m.Lods[l][k];
                        if (a.NumVertices != b.NumVertices || a.NumFaceValues != b.NumFaceValues || a.RenderType != b.RenderType)
                            problems.Add($"LOD{l}.{k} v{a.NumVertices}/i{a.NumFaceValues}/rt{a.RenderType} -> v{b.NumVertices}/i{b.NumFaceValues}/rt{b.RenderType}");
                        if (b.NumVertices > 65535) problems.Add($"LOD{l}.{k} has {b.NumVertices} vertices (16-bit indices)");
                    }
                }
                if (om.CollisionSections.Count != m.CollisionSections.Count) problems.Add($"collision {om.CollisionSections.Count} -> {m.CollisionSections.Count}");
            }
        }
        Console.WriteLine($"{(problems.Count == 0 ? "ok     " : "PROBLEM")} {name}: {Describe(m)}");
        if (od.Length > 0 && args.Length > 3) Console.WriteLine($"        original {orig}: {od}");
        foreach (var p in problems) Console.WriteLine("        - " + p);
    }
    return;
}

if (cmd == "relod")
{
    // relod <level.rfa> <archives folder> [--write] : rebuild the level's lightmap-ready mesh copies with a lightmap
    // channel in EVERY LOD (LightmapUnwrapper.AllLodPlans). LOD0 must come out exactly as it is, or the copy is left
    // alone - the baked lightmaps are keyed to it. --write backs the archive up beside itself, then repacks it.
    var path = args[1];
    var lvl = new RefractorFlatArchive(path);
    var globals = new[] { "objects.rfa", "standardMesh.rfa" }.Select(f => Path.Combine(args[2], f)).Where(File.Exists)
                                                              .Select(f => new RefractorFlatArchive(f)).ToList();
    var objE = lvl.Entries.First(e => Fwd(e.Name).EndsWith("RF_LightmapReady/Objects.con", StringComparison.OrdinalIgnoreCase));
    var pairs = Encoding.Latin1.GetString(lvl.Read(objE)).Split('\n')
        .Select(l => l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        .Where(t => t.Length == 5 && t[0] == "rem" && t[1] == "rf-lightmap-ready" && t[2] == "geometry")
        .Select(t => (Orig: t[3], Copy: t[4])).ToList();
    // Each original geometry's file, from the global archives' Geometries.con.
    var fileOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var a in globals)
        foreach (var e in a.Entries.Where(x => Fwd(x.Name).EndsWith(".con", StringComparison.OrdinalIgnoreCase)))
        {
            string? cur = null;
            foreach (var raw in Encoding.Latin1.GetString(a.Read(e)).Split('\n'))
            {
                var t = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (t.Length >= 3 && t[0].Equals("GeometryTemplate.create", StringComparison.OrdinalIgnoreCase)) cur = t[2];
                else if (t.Length >= 2 && cur is not null && t[0].Equals("GeometryTemplate.file", StringComparison.OrdinalIgnoreCase))
                    fileOf.TryAdd(cur, t[1].Replace('\\', '/'));
            }
        }
    var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    foreach (var (orig, copy) in pairs)
    {
        var copyE = lvl.Entries.FirstOrDefault(e => Fwd(e.Name).EndsWith("/StandardMesh/" + copy + ".sm", StringComparison.OrdinalIgnoreCase));
        if (copyE is null) { Console.WriteLine($"skip {copy}: no copy mesh in the level"); continue; }
        if (!fileOf.TryGetValue(orig, out var f)) { Console.WriteLine($"skip {copy}: original geometry {orig} not found"); continue; }
        string leaf = f.Split('/').Last();
        var oe = globals.SelectMany(a => a.Entries.Select(e => (a, e)))
                        .FirstOrDefault(x => Fwd(x.e.Name).EndsWith("/" + leaf + ".sm", StringComparison.OrdinalIgnoreCase));
        if (oe.e is null) { Console.WriteLine($"skip {copy}: original mesh {leaf}.sm not found"); continue; }
        var origBytes = oe.a.Read(oe.e);
        var sm = StandardMesh.Parse(origBytes);
        var cur = StandardMesh.Parse(lvl.Read(copyE));
        if (cur.Lods.All(l => l.All(m => m.HasLightmapUv)) ) { Console.WriteLine($"ok   {copy}: every LOD already has the channel"); continue; }
        var r = LightmapUnwrapper.Unwrap(sm);
        if (r.Status != LightmapUnwrapper.UnwrapStatus.Ok || r.Lod0Plan is null) { Console.WriteLine($"skip {copy}: unwrap {r.Status}"); continue; }
        var bytes = StandardMeshRewriter.Write(origBytes, sm, LightmapUnwrapper.AllLodPlans(sm, r.Lod0Plan), new StandardMeshRewriter.Options(SetQFlag: true));
        var outSm = StandardMesh.Parse(bytes);
        // LOD0 exactly as the lightmaps were baked against.
        bool same = outSm.Lods[0].Count == cur.Lods[0].Count;
        for (int m = 0; same && m < cur.Lods[0].Count; m++)
        {
            var a = cur.Lods[0][m]; var b = outSm.Lods[0][m];
            same = a.NumVertices == b.NumVertices && a.VertexByteSize == b.VertexByteSize && a.RawIndices.AsSpan().SequenceEqual(b.RawIndices)
                   && a.LightmapUvs.AsSpan().SequenceEqual(b.LightmapUvs) && a.Vertices.AsSpan().SequenceEqual(b.Vertices);
        }
        if (!same) { Console.WriteLine($"SKIP {copy}: LOD0 would change - left alone"); continue; }
        Console.WriteLine($"fix  {copy}: {cur.NumLods} LODs, " + string.Join(" ", outSm.Lods.Select(l => string.Join(",", l.Select(m => m.VertexByteSize)))));
        replacements[Fwd(copyE.Name)] = bytes;
    }
    Console.WriteLine($"{replacements.Count} mesh(es) to rebuild.");
    if (args.Contains("--write") && replacements.Count > 0)
    {
        string bak = path + ".before_relod_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        File.Copy(path, bak);
        Console.WriteLine("backup: " + bak);
        RefractorFlatArchive.RepackToFile(path, lvl, replacements);
        var check = new RefractorFlatArchive(path);
        int bad = 0;
        foreach (var (n, b) in replacements)
        {
            var e = check.Entries.First(x => RefractorFlatArchive.NameComparer.Equals(Fwd(x.Name), n));
            if (!check.Read(e).AsSpan().SequenceEqual(b)) bad++;
        }
        Console.WriteLine($"repacked: {check.Entries.Count} entries (was {lvl.Entries.Count}), {replacements.Count - bad} of {replacements.Count} rebuilt meshes read back identical.");
    }
    return;
}

if (cmd == "lmsound")
{
    // lmsound <level.rfa> <archives folder> [--write] : give the level's lightmap-ready copies the sound scripts their
    // originals load from beside their own .con (LightmapReady.Emit does this now; this mends a level made before).
    var path = args[1];
    var lvl = new RefractorFlatArchive(path);
    var objects = new RefractorFlatArchive(Path.Combine(args[2], "objects.rfa"));
    var objE = lvl.Entries.First(e => Fwd(e.Name).EndsWith("RF_LightmapReady/Objects.con", StringComparison.OrdinalIgnoreCase));
    string objPath = Fwd(objE.Name), folder = objPath[..objPath.LastIndexOf('/')];
    var text = Encoding.Latin1.GetString(lvl.Read(objE));
    // copy -> original, from the manifest lines.
    var origOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var l in text.Split('\n'))
    {
        var t = l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (t.Length == 5 && t[0] == "rem" && t[1] == "rf-lightmap-ready" && (t[2] == "placed" || t[2] == "copy")) origOf[t[4]] = t[3];
    }
    // original -> the .con that creates it.
    var srcOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var e in objects.Entries.Where(x => Fwd(x.Name).EndsWith(".con", StringComparison.OrdinalIgnoreCase)))
        foreach (var l in Encoding.Latin1.GetString(objects.Read(e)).Split('\n'))
        {
            var t = l.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (t.Length >= 3 && t[0].Equals("ObjectTemplate.create", StringComparison.OrdinalIgnoreCase)) srcOf.TryAdd(t[2], Fwd(e.Name));
        }
    var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
    var add = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    string? cur = null; int changed = 0;
    for (int i = 0; i < lines.Count; i++)
    {
        var t = lines[i].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (t.Length >= 3 && t[0].Equals("ObjectTemplate.create", StringComparison.OrdinalIgnoreCase)) { cur = t[2]; continue; }
        if (t.Length < 2 || !t[0].EndsWith(".loadSoundScript", StringComparison.OrdinalIgnoreCase) || cur is null) continue;
        if (!origOf.TryGetValue(cur, out var orig) || !srcOf.TryGetValue(orig, out var src)) { Console.WriteLine($"?? {cur}: original not found"); continue; }
        if (t[1].StartsWith("Sounds/" + orig + "/", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine($"ok {cur}: already mended"); continue; }
        var p = RefractorForge.Formats.Con.LightmapReady.ResolveFromScript(src, t[1]);
        var se = p is null ? null : objects.Entries.FirstOrDefault(x => Fwd(x.Name).Equals(p, StringComparison.OrdinalIgnoreCase));
        string prefix = t[0][..t[0].IndexOf('.')];
        if (se is null)
        {
            lines[i] = $"rem RefractorForge: the original's sound script {p} was not found, so this copy has no sound";
            Console.WriteLine($"drop {cur}: {p} not found - line commented out");
        }
        else
        {
            string leaf = p![(p.LastIndexOf('/') + 1)..], rel = $"Sounds/{orig}/{leaf}";
            add[$"{folder}/{rel}"] = objects.Read(se);
            lines[i] = $"{prefix}.loadSoundScript {rel}";
            Console.WriteLine($"fix {cur}: {t[1]} -> {rel} (copied {p}, {add[$"{folder}/{rel}"].Length} bytes)");
        }
        changed++;
    }
    Console.WriteLine($"{changed} line(s) to mend.");
    if (args.Contains("--write") && changed > 0)
    {
        add[objPath] = Encoding.Latin1.GetBytes(string.Join("\r\n", lines));
        string bak = path + ".before_lmsound_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        File.Copy(path, bak);
        Console.WriteLine("backup: " + bak);
        RefractorFlatArchive.RepackToFile(path, lvl, add);
        var check = new RefractorFlatArchive(path);
        int ok = add.Count(kv => check.Entries.FirstOrDefault(x => Fwd(x.Name).Equals(kv.Key, StringComparison.OrdinalIgnoreCase)) is { } e && check.Read(e).AsSpan().SequenceEqual(kv.Value));
        Console.WriteLine($"repacked: {check.Entries.Count} entries (was {lvl.Entries.Count}), {ok} of {add.Count} written entries read back identical.");
    }
    return;
}

if (cmd == "flybymend" || cmd == "flybysound")
{
    // flybymend <level.rfa> <objects.rfa> [<objects.rfa> ...] [--write] : bring the level's flyby copies up to what
    // Flyby.Build writes now (it mends a level saved before): their sound scripts pointed back at the originals' files,
    // and each copy's root given damageForBeingOutSideWorld 0 so leaving the map does not destroy it. The objects
    // archives go highest priority first (echo, then BfVietnam). Nothing outside the flyby copies changes.
    var path = args[1];
    var lvl = new RefractorFlatArchive(path);
    var objArcs = args.Skip(2).Where(a => !a.StartsWith("--")).Select(a => new RefractorFlatArchive(a)).ToList();
    var idx = RefractorForge.Formats.Con.ObjectTemplateIndex.Build(objArcs.SelectMany(arc => arc.Entries
        .Where(e => e.Name.EndsWith(".con", StringComparison.OrdinalIgnoreCase))
        .Select(e => (Fwd(e.Name), Encoding.Latin1.GetString(arc.Read(e))))).ToList());
    var have = new HashSet<string>(objArcs.SelectMany(a => a.Entries.Select(e => Fwd(e.Name))), StringComparer.OrdinalIgnoreCase);
    var add = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    int changed = 0, problems = 0;
    foreach (var e in lvl.Entries.Where(x => Fwd(x.Name).EndsWith("/ObjectSpawnTemplates.con", StringComparison.OrdinalIgnoreCase)))
    {
        var text = Encoding.Latin1.GetString(lvl.Read(e));
        var manifest = RefractorForge.Formats.Con.Flyby.ReadManifest(text);
        if (manifest.Count == 0) continue;
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        var hashes = manifest.Keys.ToDictionary(k => k[^6..], k => k, StringComparer.OrdinalIgnoreCase);
        // The copies whose root already has the line.
        var safe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? owner = null;
        foreach (var l in lines)
        {
            var q = l.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (q.Length >= 3 && q[0].Equals("ObjectTemplate.create", StringComparison.OrdinalIgnoreCase)) owner = q[2];
            else if (q.Length >= 2 && owner is not null && q[0].Equals("ObjectTemplate.damageForBeingOutSideWorld", StringComparison.OrdinalIgnoreCase)) safe.Add(owner);
        }
        string? cur = null, orig = null; int here = 0;
        Console.WriteLine($"== {Fwd(e.Name)}: {manifest.Count} flyby copies");
        for (int i = 0; i < lines.Count; i++)
        {
            var p = lines[i].Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 3 && p[0].Equals("ObjectTemplate.create", StringComparison.OrdinalIgnoreCase))
            {
                // A flyby copy's own templates: the root (the copy's name) and <original>_fb<hash>.
                cur = p[2]; orig = null;
                if (manifest.TryGetValue(cur, out var m))
                {
                    orig = m.Vehicle;
                    if (!safe.Contains(cur))
                    {
                        lines.Insert(i + 1, "rem flyby: not destroyed for leaving the map - only its spawner's time to live ends it");
                        lines.Insert(i + 2, "ObjectTemplate.damageForBeingOutSideWorld 0");
                        i += 2; here++;
                        Console.WriteLine($"add  {cur}: damageForBeingOutSideWorld 0");
                    }
                    else Console.WriteLine($"ok   {cur}: already safe outside the map");
                }
                else if (System.Text.RegularExpressions.Regex.Match(cur, "^(.+)_fb([0-9a-fA-F]{6})$") is { Success: true } mm && hashes.ContainsKey(mm.Groups[2].Value))
                    orig = mm.Groups[1].Value;
                continue;
            }
            if (orig is null || p.Length < 2 || !p[0].Equals("ObjectTemplate.loadSoundScript", StringComparison.OrdinalIgnoreCase)) continue;
            if (p[1].StartsWith("../../../../")) { Console.WriteLine($"ok   {cur}: already {p[1]}"); continue; }
            var ot = idx.Get(orig);
            int li = ot is null ? -1 : ot.Lines.FindIndex(l => l.Trim().Equals(lines[i].Trim(), StringComparison.OrdinalIgnoreCase));
            string? snd = li < 0 ? null : RefractorForge.Formats.Con.Flyby.SoundScriptFromCopy(ot!.SourceOf(li), p[1]);
            if (snd is null)
            {
                lines[i] = $"rem RefractorForge: {p[1]} left out - where the original reads it from is not known, and a sound the copy cannot find crashes the level";
                Console.WriteLine($"drop {cur}: {p[1]} - {orig} {(ot is null ? "not defined in these archives" : "has no such line")}; commented out");
                problems++;
            }
            else
            {
                string target = snd.StartsWith("../../../../") ? snd["../../../../".Length..] : snd;
                bool exists = have.Contains(target);
                if (!exists) problems++;
                lines[i] = $"{p[0]} {snd}";
                Console.WriteLine($"fix  {cur}: {p[1]} -> {snd}  [{(exists ? "file found" : "FILE NOT FOUND")}] (from {ot!.SourceOf(li)})");
            }
            here++;
        }
        if (here > 0) { add[Fwd(e.Name)] = Encoding.Latin1.GetBytes(string.Join(nl, lines)); changed += here; }
    }
    Console.WriteLine($"{changed} line(s) to mend, {problems} problem(s).");
    if (args.Contains("--write") && changed > 0)
    {
        if (problems > 0) { Console.WriteLine("Not written: fix the problems first."); return; }
        string bak = path + ".before_flybymend_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
        File.Copy(path, bak);
        Console.WriteLine("backup: " + bak);
        RefractorFlatArchive.RepackToFile(path, lvl, add);
        var check = new RefractorFlatArchive(path);
        int ok = add.Count(kv => check.Entries.FirstOrDefault(x => Fwd(x.Name).Equals(kv.Key, StringComparison.OrdinalIgnoreCase)) is { } ce && check.Read(ce).AsSpan().SequenceEqual(kv.Value));
        Console.WriteLine($"repacked: {check.Entries.Count} entries (was {lvl.Entries.Count}), {ok} of {add.Count} written entries read back identical.");
    }
    return;
}

if (cmd == "sminfo")
{
    // sminfo <archive.rfa> <mesh leaf> : bounding box and, per material, the box of its vertices and its normals' spread.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var m = StandardMesh.Parse(arc.Read(e));
    Console.WriteLine($"{Fwd(e.Name)}: box {string.Join(" ", m.BoundingBox.Select(f => f.ToString("0.0")))}, lods {m.NumLods}");
    foreach (var mat in m.Lods[0])
    {
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        int up = 0, down = 0, side = 0;
        for (int i = 0; i < mat.Vertices.Length; i++)
        {
            var v = new Vector3(mat.Vertices[i].X, mat.Vertices[i].Y, mat.Vertices[i].Z);
            lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v);
            float ny = i < mat.Normals.Length ? mat.Normals[i].Y : 0;
            if (ny > 0.5f) up++; else if (ny < -0.5f) down++; else side++;
        }
        Console.WriteLine($"  {mat.Name}: {mat.NumVertices} verts {mat.VertexByteSize}B, box ({lo.X:0.0},{lo.Y:0.0},{lo.Z:0.0})-({hi.X:0.0},{hi.Y:0.0},{hi.Z:0.0}), normals up {up} down {down} side {side}");
    }
    return;
}

if (cmd == "vegscan")
{
    // vegscan <standardMesh.rfa> [maxSize] : small meshes whose .rs is a vegetation material (alphatestref + selfillum).
    var arc = new RefractorFlatArchive(args[1]);
    float max = args.Length > 2 ? float.Parse(args[2]) : 5f;
    var rsOf = arc.Entries.Where(x => Fwd(x.Name).EndsWith(".rs", StringComparison.OrdinalIgnoreCase))
                          .ToDictionary(x => Path.GetFileNameWithoutExtension(Fwd(x.Name)), x => x, StringComparer.OrdinalIgnoreCase);
    foreach (var e in arc.Entries.Where(x => Fwd(x.Name).EndsWith(".sm", StringComparison.OrdinalIgnoreCase)))
    {
        string name = Path.GetFileNameWithoutExtension(Fwd(e.Name));
        if (!rsOf.TryGetValue(name, out var re)) continue;
        string rs = Encoding.Latin1.GetString(arc.Read(re));
        if (!rs.Contains("alphatestref", StringComparison.OrdinalIgnoreCase) || !rs.Contains("selfillum", StringComparison.OrdinalIgnoreCase)) continue;
        StandardMesh m;
        try { m = StandardMesh.Parse(arc.Read(e)); } catch { continue; }
        var b = m.BoundingBox;
        float sx = b[3] - b[0], sy = b[4] - b[1], sz = b[5] - b[2];
        if (MathF.Max(sx, MathF.Max(sy, sz)) > max || sy < 1.2f) continue;
        Console.WriteLine($"{name,-28} {sx:0.0} x {sy:0.0} x {sz:0.0}  lods {m.NumLods}  mats {m.Lods[0].Count}  {string.Join(",", m.Lods.Select(l => l.Count == 0 ? "-" : l[0].VertexByteSize.ToString()))}  verts {m.Lods[0].Sum(x => x.NumVertices)}");
    }
    return;
}

if (cmd == "smscan")
{
    // smscan <archive.rfa>... : how retail meshes combine vertex layouts across LODs.
    var tally = new Dictionary<string, (int N, string Example)>();
    foreach (var file in args.Skip(1))
    {
        var arc = new RefractorFlatArchive(file);
        foreach (var e in arc.Entries.Where(x => Fwd(x.Name).EndsWith(".sm", StringComparison.OrdinalIgnoreCase)))
        {
            StandardMesh m;
            try { m = StandardMesh.Parse(arc.Read(e)); } catch { continue; }
            if (m.NumLods < 2) continue;
            var key = string.Join(" | ", m.Lods.Select(l => string.Join(",", l.Select(x => x.VertexByteSize).Distinct())));
            bool lm0 = m.Lods[0].Any(x => x.VertexByteSize != 32), lmRest = m.Lods.Skip(1).Any(l => l.Any(x => x.VertexByteSize != 32));
            string cls = lm0 && !lmRest ? "LOD0 wide, rest 32" : lm0 && lmRest ? "several LODs wide" : !lm0 && lmRest ? "LOD0 32, a later LOD wide" : "all 32";
            tally[cls] = tally.TryGetValue(cls, out var t) ? (t.N + 1, t.Example) : (1, Path.GetFileName(Fwd(e.Name)) + " " + key);
        }
    }
    foreach (var (k, v) in tally.OrderByDescending(x => x.Value.N)) Console.WriteLine($"{v.N,6}  {k}   e.g. {v.Example}");
    return;
}

if (cmd == "onlyscan")
{
    // onlyscan <archive.rfa>... : run every mesh through the lightmap-only rewrite (every LOD to the 40-byte vertex,
    // normals up; unwrapped first when it has no lightmap UVs) and read the result back.
    int ok = 0, total = 0;
    var bad = new Dictionary<string, (int N, string Example)>();
    void Bad(string why, string name) => bad[why] = bad.TryGetValue(why, out var t) ? (t.N + 1, t.Example) : (1, name);
    foreach (var file in args.Skip(1))
    {
        var arc = new RefractorFlatArchive(file);
        foreach (var e in arc.Entries.Where(x => Fwd(x.Name).EndsWith(".sm", StringComparison.OrdinalIgnoreCase)))
        {
            string name = Path.GetFileName(Fwd(e.Name));
            byte[] raw; StandardMesh m;
            try { raw = arc.Read(e); m = StandardMesh.Parse(raw); } catch { continue; }
            if (m.Lods.Count == 0 || m.Lods[0].Count == 0) continue;
            total++;
            bool full = m.Lods[0].All(x => x.HasLightmapUv && x.LightmapUvs.Any(uv => MathF.Abs(uv.U) > 1e-6f || MathF.Abs(uv.V) > 1e-6f));
            IReadOnlyList<IReadOnlyList<StandardMeshRewriter.MaterialPlan?>>? plans = null;
            if (!full)
            {
                var r = LightmapUnwrapper.Unwrap(m);
                if (r.Status != LightmapUnwrapper.UnwrapStatus.Ok || r.Lod0Plan is null) { Bad("unwrap: " + r.Status, name); continue; }
                try { plans = LightmapUnwrapper.AllLodPlans(m, r.Lod0Plan); } catch (Exception ex) { Bad("all-LOD plans: " + ex.Message.Split('.')[0], name); continue; }
            }
            try
            {
                var only = LightmapUnwrapper.LightmapOnlyPlans(m, plans, (0f, 1f, 0f));
                var bytes = StandardMeshRewriter.Write(raw, m, only, new StandardMeshRewriter.Options(SetQFlag: true));
                var back = StandardMesh.Parse(bytes);
                if (back.Lods.Count != m.Lods.Count) { Bad("LOD count changed", name); continue; }
                bool all40 = back.Lods.All(l => l.All(x => x.VertexByteSize == 40));
                bool up = back.Lods.All(l => l.All(x => x.Normals.All(n => MathF.Abs(n.X) < 1e-6f && MathF.Abs(n.Y - 1f) < 1e-6f && MathF.Abs(n.Z) < 1e-6f)));
                bool tris = back.Lods.Zip(m.Lods).All(z => z.First.Zip(z.Second).All(y => y.First.Faces.Length == y.Second.Faces.Length));
                bool uvKept = !full || back.Lods[0].Zip(m.Lods[0]).All(y => y.First.LightmapUvs.Length == y.Second.LightmapUvs.Length
                              && y.First.LightmapUvs.Zip(y.Second.LightmapUvs).All(q => q.First.U == q.Second.U && q.First.V == q.Second.V));
                if (!all40) Bad("a LOD is not 40-byte after the rewrite (" + string.Join(",", back.Lods.SelectMany(l => l.Select(x => x.VertexByteSize)).Distinct()) + ")", name);
                else if (!up) Bad("a normal is not up", name);
                else if (!tris) Bad("triangle count changed", name);
                else if (!uvKept)
                {
                    Bad("an existing unwrap changed", name);
                    if (args.Contains("--why"))
                        for (int mi = 0; mi < m.Lods[0].Count; mi++)
                        {
                            var o = m.Lods[0][mi].LightmapUvs; var nn = back.Lods[0][mi].LightmapUvs;
                            int diff = 0, nan = 0; string first = "";
                            for (int q = 0; q < Math.Min(o.Length, nn.Length); q++)
                            {
                                if (float.IsNaN(o[q].U) || float.IsNaN(o[q].V)) { nan++; continue; }
                                if (o[q].U != nn[q].U || o[q].V != nn[q].V) { if (diff++ == 0) first = $"#{q} {o[q].U:0.####},{o[q].V:0.####} -> {nn[q].U:0.####},{nn[q].V:0.####}"; }
                            }
                            Console.WriteLine($"    {name} mat{mi} {m.Lods[0][mi].VertexByteSize}B rt{m.Lods[0][mi].RenderType}: {o.Length} -> {nn.Length} uvs, {diff} differ, {nan} NaN  {first}");
                        }
                }
                else ok++;
            }
            catch (Exception ex) { Bad("rewrite: " + ex.Message.Split('.')[0], name); }
        }
    }
    Console.WriteLine($"{ok} of {total} meshes rewrite to the lightmap-only form and read back");
    foreach (var (k, v) in bad.OrderByDescending(x => x.Value.N)) Console.WriteLine($"{v.N,6}  {k}   e.g. {v.Example}");
    return;
}

if (cmd == "lmstat")
{
    // lmstat <level.rfa> <lightmap name substring> [out.png] : decode an object lightmap as the game does (through the
    // level's Palette.pal, 5:6:5) and print its range; optionally write it as a picture.
    var arc = new RefractorFlatArchive(args[1]);
    var palE = arc.Entries.FirstOrDefault(x => Fwd(x.Name).EndsWith("/Palette.pal", StringComparison.OrdinalIgnoreCase)
                                             && Fwd(x.Name).Contains("lightmap", StringComparison.OrdinalIgnoreCase));
    var pal = palE is null ? null : LightmapPalette.Parse(arc.Read(palE));
    Console.WriteLine(palE is null ? "no Palette.pal in the archive" : $"palette {Fwd(palE.Name)}: linear {pal!.IsLinear}, usable {pal.Usable}");
    foreach (var e in arc.Entries.Where(x => Fwd(x.Name).Contains(args[2], StringComparison.OrdinalIgnoreCase)))
    {
        var raw = arc.Read(e);
        var t = pal?.Decode(raw) ?? TgaTexture.Decode(raw);
        if (t is null) { Console.WriteLine($"{Fwd(e.Name)}: not decodable"); continue; }
        int n = t.Width * t.Height; var hist = new int[8]; double sum = 0; int mx = 0;
        for (int i = 0; i < n; i++) { int b = t.Rgba[i * 4 + 2]; sum += b; mx = Math.Max(mx, b); hist[b / 32]++; }
        Console.WriteLine($"{Fwd(e.Name)}: {t.Width}x{t.Height}, type {raw[2]}, bpp {raw[16]}, blue mean {sum / n:0.0}, max {mx}, histogram by 32s: {string.Join(" ", hist)}");
        if (args.Length > 3) SavePng(args[3], t.Rgba, t.Width, t.Height);
    }
    return;
}

if (cmd == "shares")
{
    // shares <level.rfa> <minIntensity> <radius> <sunX> <sunY> <sunZ> x z [x z ...] : the share of the two lights the
    // engine's static rule (EngineLight.StaticShare) gives an unlightmapped object at each point, from the level's own
    // shadow bits and terrain tiles - each sample the mean of the 1 m texture block (4 x 4 texels) it falls in.
    var arc = new RefractorFlatArchive(args[1]);
    var lsb = RefractorForge.Formats.Terrain.LightmapShadowBits.Decode(arc.Read(arc.Entries.First(x => Fwd(x.Name).EndsWith("/LightmapShadowBits.lsb", StringComparison.OrdinalIgnoreCase))));
    var mask = lsb.ToShadowMask(out int side);
    var tiles = arc.Entries.Where(e => { var n = Fwd(e.Name); return n.Contains("/Textures/tx", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && n.Split('/').Length == 5; })
                           .Select(e => (e.Name, arc.Read(e))).ToList();
    var terrain = Encoding.Latin1.GetString(arc.Read(arc.Entries.First(e => Fwd(e.Name).EndsWith("/Init/Terrain.con", StringComparison.OrdinalIgnoreCase))));
    var cfg = RefractorForge.Formats.Terrain.TerrainConfig.Parse(terrain.Replace("\r\n", "\n").Split('\n'));
    var tt = TerrainTexture.FromTileBytes(tiles, cfg.WorldSize)!;
    float minI = float.Parse(args[2]), radius = float.Parse(args[3]);
    var sun = new Vector3(float.Parse(args[4]), float.Parse(args[5]), float.Parse(args[6]));
    bool InShadow(Vector3 p)
    {
        int px = (int)(p.X / cfg.WorldSize * side), pz = (int)(p.Z / cfg.WorldSize * side);
        return px >= 0 && pz >= 0 && px < side && pz < side && mask[pz * side + px] != 0;
    }
    Vector3 Ground(Vector3 p)
    {
        float bx = MathF.Floor(p.X), bz = MathF.Floor(p.Z); Vector3 sum = Vector3.Zero;
        for (int j = 0; j < 4; j++) for (int i = 0; i < 4; i++) { var c = tt.Sample(bx + (i + 0.5f) / 4f, bz + (j + 0.5f) / 4f) * 255f; sum += EngineLight.TileColour((byte)MathF.Round(c.X), (byte)MathF.Round(c.Y), (byte)MathF.Round(c.Z)); }
        return sum / 16f;
    }
    for (int i = 7; i + 1 < args.Length; i += 2)
    {
        var pos = new Vector3(float.Parse(args[i]), 0f, float.Parse(args[i + 1]));
        var sb = new StringBuilder();
        foreach (var q in EngineLight.StaticSamplePoints(pos, radius, sun))
            sb.Append(InShadow(q) ? $" {EngineLight.TerrainSample(true, Ground(q)) * 255f,5:0.0}" : "   lit");
        Console.WriteLine($"{pos.X,5:0},{pos.Z,5:0}  r {radius:0.###}  share {EngineLight.StaticShare(pos, radius, sun, minI, InShadow, Ground):0.0000}   samples{sb}");
    }
    return;
}

if (cmd == "dxtq")
{
    // dxtq <image.png|tga> [out.png] : how a lightmap survives DXT1 - mean / 99th-percentile / worst texel error, and the
    // colour (not brightness) error in the dark texels, where a 5:6:5 endpoint shows as a green or magenta tint.
    var (rgba, w, h) = LoadImage(args[1]);
    var src = new Texture2D(w, h, rgba);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var back = DdsTexture.Decode(args.Contains("--careful") ? DxtEncoder.EncodeDxt1MippedCareful(src) : DxtEncoder.EncodeDxt1Mipped(src))!;
    Console.Write($"({sw.Elapsed.TotalMilliseconds:0} ms) ");
    var errs = new List<int>(); double chromaDark = 0; int nDark = 0; int tinted = 0;
    for (int i = 0; i < w * h; i++)
    {
        int o = i * 4, e = 0;
        for (int c = 0; c < 3; c++) e = Math.Max(e, Math.Abs(back.Rgba[o + c] - rgba[o + c]));
        errs.Add(e);
        int lum = (rgba[o] + rgba[o + 1] + rgba[o + 2]) / 3;
        if (lum < 64)
        {
            // chroma: the deviation of each channel from the texel's own mean, before and after
            double m0 = (rgba[o] + rgba[o + 1] + rgba[o + 2]) / 3.0, m1 = (back.Rgba[o] + back.Rgba[o + 1] + back.Rgba[o + 2]) / 3.0;
            double ce = 0;
            for (int c = 0; c < 3; c++) ce = Math.Max(ce, Math.Abs((back.Rgba[o + c] - m1) - (rgba[o + c] - m0)));
            chromaDark += ce; nDark++; if (ce >= 4) tinted++;
        }
    }
    errs.Sort();
    Console.WriteLine($"{Path.GetFileName(args[1])} {w}x{h}: error mean {errs.Average():0.00}, 99% {errs[(int)(errs.Count * 0.99)]}, worst {errs[^1]} (of 255); dark texels {nDark}: colour shift mean {chromaDark / Math.Max(nDark, 1):0.00}, {tinted * 100.0 / Math.Max(nDark, 1):0.0}% visibly tinted (4+)");
    if (args.Length > 2) SavePng(args[2], back.Rgba, w, h);
    return;
}

if (cmd == "groundbase")
{
    // groundbase <level.rfa> <outDir> [size] : the level's ground as it is, and with the editor's merge records (sun
    // shadow, light pools) taken back out - the ground as painted - each as a DDS at the atlas size and a small PNG.
    var arc = new RefractorFlatArchive(args[1]);
    Directory.CreateDirectory(args[2]);
    var tiles = arc.Entries.Where(e => { var n = Fwd(e.Name); return n.Contains("/Textures/tx", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && n.Split('/').Length == 5; })
                           .Select(e => (e.Name, arc.Read(e))).ToList();
    var terrain = Encoding.Latin1.GetString(arc.Read(arc.Entries.First(e => Fwd(e.Name).EndsWith("/Init/Terrain.con", StringComparison.OrdinalIgnoreCase))));
    var cfg = RefractorForge.Formats.Terrain.TerrainConfig.Parse(terrain.Replace("\r\n", "\n").Split('\n'));
    var tt = TerrainTexture.FromTileBytes(tiles, cfg.WorldSize)!;
    int size = args.Length > 3 ? int.Parse(args[3]) : 4096;
    var atlas = tt.BakeAtlas(size);
    Texture2D? Rec(string leaf) { var e = arc.Entries.FirstOrDefault(x => Fwd(x.Name).EndsWith("/Textures/" + leaf, StringComparison.OrdinalIgnoreCase)); return e is null ? null : TgaTexture.Decode(arc.Read(e)); }
    var shadow = Rec("RF_GroundShadowMerge.tga"); var pool = Rec("RF_GroundLightMerge.tga");
    if (LightBake.IsNeutralFactor(shadow)) shadow = null;
    if (LightBake.IsNeutralFactor(pool)) pool = null;
    var painted = GroundLightBake.Unbaked(atlas, shadow, pool);
    double M(Texture2D t) { double sum = 0; long n = 0; for (long i = 0; i < (long)t.Width * t.Height; i += 61) { long o = i * 4; sum += 0.2126 * t.Rgba[o] + 0.7152 * t.Rgba[o + 1] + 0.0722 * t.Rgba[o + 2]; n++; } return sum / n; }
    Console.WriteLine($"ground {atlas.Width}x{atlas.Height}, mean {M(atlas):0.0}; shadow record {(shadow is null ? "none" : $"{shadow.Width}x{shadow.Height}")}, pool record {(pool is null ? "none" : $"{pool.Width}x{pool.Height}")}; with them taken out, mean {M(painted):0.0}");
    DdsTexture.Save(atlas, Path.Combine(args[2], "ground_as_is.dds"));
    DdsTexture.Save(painted, Path.Combine(args[2], "ground_painted.dds"));
    var small = GroundLightBake.ScaledTo(atlas, 1024, 1024); SavePng(Path.Combine(args[2], "ground_as_is.png"), small.Rgba, 1024, 1024);
    var smallP = GroundLightBake.ScaledTo(painted, 1024, 1024); SavePng(Path.Combine(args[2], "ground_painted.png"), smallP.Rgba, 1024, 1024);
    return;
}

if (cmd == "groundcmp")
{
    // groundcmp <original.dds> <level.rfa> [<level.rfa> ...] : each archive's ground against the copy kept before the
    // first bake, at the copy's size. A bake that starts from the copy leaves the same ratio every time; one that
    // starts from an already-baked ground multiplies its shadow in again, so the shade gets darker save after save.
    var orig = DdsTexture.Load(args[1]) ?? throw new InvalidDataException("original not decodable");
    int size = orig.Width;
    Console.WriteLine($"original {orig.Width}x{orig.Height}");
    for (int a = 2; a < args.Length; a++)
    {
        var arc = new RefractorFlatArchive(args[a]);
        var tiles = arc.Entries.Where(e => { var n = Fwd(e.Name); return n.Contains("/Textures/tx", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && n.Split('/').Length == 5; })
                               .Select(e => (e.Name, arc.Read(e))).ToList();
        var terrain = Encoding.Latin1.GetString(arc.Read(arc.Entries.First(e => Fwd(e.Name).EndsWith("/Init/Terrain.con", StringComparison.OrdinalIgnoreCase))));
        var cfg = RefractorForge.Formats.Terrain.TerrainConfig.Parse(terrain.Replace("\r\n", "\n").Split('\n'));
        var tt = TerrainTexture.FromTileBytes(tiles, cfg.WorldSize)!;
        var at = tt.BakeAtlas(size);
        int n = size * size; var ratios = new List<float>(n);
        double sumO = 0, sumC = 0;
        for (int i = 0; i < n; i++)
        {
            float lo = 0.2126f * orig.Rgba[i * 4] + 0.7152f * orig.Rgba[i * 4 + 1] + 0.0722f * orig.Rgba[i * 4 + 2];
            float lc = 0.2126f * at.Rgba[i * 4] + 0.7152f * at.Rgba[i * 4 + 1] + 0.0722f * at.Rgba[i * 4 + 2];
            sumO += lo; sumC += lc;
            if (lo > 20f) ratios.Add(lc / lo);
        }
        ratios.Sort();
        float Q(double q) => ratios[(int)Math.Clamp(q * (ratios.Count - 1), 0, ratios.Count - 1)];
        int sizeTile = tiles.Count > 0 ? (DdsTexture.Decode(tiles[0].Item2)?.Width ?? 0) : 0;
        Console.WriteLine($"{Path.GetFileName(args[a])}: {tiles.Count} tiles of {sizeTile}px; mean brightness {sumC / n:0.0} vs original {sumO / n:0.0}; "
                          + $"ratio to original: 5% {Q(0.05):0.00}, 25% {Q(0.25):0.00}, median {Q(0.5):0.00}, 75% {Q(0.75):0.00}, 95% {Q(0.95):0.00}");
    }
    return;
}

if (cmd == "ground")
{
    // ground <level.rfa> x z [x z ...] : the terrain tiles' colour under each point, over growing windows.
    var arc = new RefractorFlatArchive(args[1]);
    var tiles = arc.Entries.Where(e => { var n = Fwd(e.Name); return n.Contains("/Textures/tx", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && n.Split('/').Length == 5; })
                           .Select(e => (e.Name, arc.Read(e))).ToList();
    var terrain = Encoding.Latin1.GetString(arc.Read(arc.Entries.First(e => Fwd(e.Name).EndsWith("/Init/Terrain.con", StringComparison.OrdinalIgnoreCase))));
    var cfg = RefractorForge.Formats.Terrain.TerrainConfig.Parse(terrain.Replace("\r\n", "\n").Split('\n'));
    var tt = TerrainTexture.FromTileBytes(tiles, cfg.WorldSize)!;
    for (int i = 2; i + 1 < args.Length; i += 2)
    {
        float x = float.Parse(args[i]), z = float.Parse(args[i + 1]);
        Console.Write($"{x,5:0.#},{z,5:0.#}:");
        foreach (float half in new[] { 0f, 1f, 2f, 4f, 8f, 16f })
        {
            Vector3 sum = Vector3.Zero; int n = 0;
            for (float dz = -half; dz <= half; dz += 0.25f)
                for (float dx = -half; dx <= half; dx += 0.25f) { sum += tt.Sample(x + dx, z + dz); n++; }
            var c = sum / n * 255f;
            Console.Write($"   +-{half,2:0}m {c.X,5:0.0} {c.Y,5:0.0} {c.Z,5:0.0}");
        }
        Console.WriteLine();
    }
    return;
}

if (cmd == "lsb")
{
    // lsb <level.rfa> x z [x z ...] : the terrain shadow map's lit share overall and round each point.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/LightmapShadowBits.lsb", StringComparison.OrdinalIgnoreCase));
    var raw = arc.Read(e);
    var lsb = RefractorForge.Formats.Terrain.LightmapShadowBits.Decode(raw);
    var vis = lsb.ToShadowMask(out int side);
    long lit = 0; foreach (var b in vis) if (b != 0) lit++;
    Console.WriteLine($"{raw.Length:N0} bytes, grid {lsb.GridDim} x {lsb.TilePixels} px = {side}, lit {100.0 * lit / vis.Length:0.0}%, empty tiles {lsb.Tiles.Count(t => t.IsEmpty)}/{lsb.Tiles.Count}");
    float world = float.Parse(args[2]);
    for (int i = 3; i + 1 < args.Length; i += 2)
    {
        float x = float.Parse(args[i]), z = float.Parse(args[i + 1]);
        Console.WriteLine($"round {x},{z} (rows north to south, 1 m steps, # = lit):");
        foreach (bool flip in new[] { false, true })
        {
            Console.WriteLine(flip ? "  if row 0 is NORTH:" : "  if row 0 is SOUTH:");
            for (int dz = 6; dz >= -6; dz--)
            {
                var sb = new StringBuilder("    ");
                for (int dx = -8; dx <= 8; dx++)
                {
                    int px = (int)((x + dx) / world * side), pz = (int)((z + dz) / world * side);
                    if (flip) pz = side - 1 - pz;
                    sb.Append(vis[pz * side + px] != 0 ? '#' : '.');
                }
                Console.WriteLine(sb);
            }
        }
    }
    return;
}

if (cmd == "groundcrop")
{
    // groundcrop <level.rfa> x0 z0 x1 z1 <out.raw> : the terrain tiles over a rectangle at 4 samples a metre, RGB bytes, row 0 = south.
    var arc = new RefractorFlatArchive(args[1]);
    var tiles = arc.Entries.Where(e => { var n = Fwd(e.Name); return n.Contains("/Textures/tx", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && n.Split('/').Length == 5; })
                           .Select(e => (e.Name, arc.Read(e))).ToList();
    var terrain = Encoding.Latin1.GetString(arc.Read(arc.Entries.First(e => Fwd(e.Name).EndsWith("/Init/Terrain.con", StringComparison.OrdinalIgnoreCase))));
    var cfg = RefractorForge.Formats.Terrain.TerrainConfig.Parse(terrain.Replace("\r\n", "\n").Split('\n'));
    var tt = TerrainTexture.FromTileBytes(tiles, cfg.WorldSize)!;
    float x0 = float.Parse(args[2]), z0 = float.Parse(args[3]), x1 = float.Parse(args[4]), z1 = float.Parse(args[5]);
    int w = (int)((x1 - x0) * 4), h = (int)((z1 - z0) * 4);
    var raw = new byte[w * h * 3];
    for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = tt.Sample(x0 + (x + 0.5f) / 4f, z0 + (y + 0.5f) / 4f) * 255f;
            raw[(y * w + x) * 3] = (byte)c.X; raw[(y * w + x) * 3 + 1] = (byte)c.Y; raw[(y * w + x) * 3 + 2] = (byte)c.Z;
        }
    File.WriteAllBytes(args[6], raw);
    Console.WriteLine($"{w} x {h}");
    return;
}

if (cmd == "lsbtex")
{
    // lsbtex <level.rfa> : is ground under a SET shadow-map flag darker or brighter than ground under a clear one?
    // Retail ground textures have their shadows painted in, so the darker group is the one the level's makers
    // called shadow. Reported for each way the raster's rows could run.
    var arc = new RefractorFlatArchive(args[1]);
    var le = arc.Entries.FirstOrDefault(x => Fwd(x.Name).EndsWith("/LightmapShadowBits.lsb", StringComparison.OrdinalIgnoreCase));
    if (le is null) { Console.WriteLine("no shadow map"); return; }
    var lsb = RefractorForge.Formats.Terrain.LightmapShadowBits.Decode(arc.Read(le));
    int side = lsb.GridDim * lsb.TilePixels;
    // The raw flags, tile by tile, without going through the codec's idea of what a flag means.
    var flag = new bool[side * side];
    int empty = 0;
    for (int gy = 0; gy < lsb.GridDim; gy++)
        for (int gx = 0; gx < lsb.GridDim; gx++)
        {
            var tile = lsb.Tiles[gy * lsb.GridDim + gx];
            if (tile.IsEmpty) { empty++; continue; }
            for (int r = 0; r < tile.Rows.Length; r++)
            {
                int x = 0;
                foreach (ushort t in tile.Rows[r].Tokens)
                {
                    bool set = (t & 0x2000) != 0; int run = t & 0x1FFF;
                    for (int i = 0; i < run && x < lsb.TilePixels; i++, x++) flag[(gy * lsb.TilePixels + r) * side + gx * lsb.TilePixels + x] = set;
                }
            }
        }
    var tiles = arc.Entries.Where(e => { var n = Fwd(e.Name); return n.Contains("/Textures/tx", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) && n.Split('/').Length == 5; })
                           .Select(e => (e.Name, arc.Read(e))).ToList();
    var terrain = Encoding.Latin1.GetString(arc.Read(arc.Entries.First(e => Fwd(e.Name).EndsWith("/Init/Terrain.con", StringComparison.OrdinalIgnoreCase))));
    var cfg = RefractorForge.Formats.Terrain.TerrainConfig.Parse(terrain.Replace("\r\n", "\n").Split('\n'));
    var tt = TerrainTexture.FromTileBytes(tiles, cfg.WorldSize)!;
    var mat = arc.Entries.FirstOrDefault(e => Fwd(e.Name).EndsWith("/MaterialMap.raw", StringComparison.OrdinalIgnoreCase));
    var mm = mat is null ? null : arc.Read(mat);
    long setCount = flag.LongCount(f => f);
    Console.WriteLine($"{Path.GetFileName(args[1])}: grid {lsb.GridDim} x {lsb.TilePixels}, {empty} of {lsb.Tiles.Count} tiles empty, flag set on {100.0 * setCount / flag.Length:0.0}% of the map");
    foreach (bool flipX in new[] { false, true })
    foreach (bool flipZ in new[] { false, true })
    {
        double sSet = 0, sClear = 0; long nSet = 0, nClear = 0;
        const int step = 4;
        for (int pz = 0; pz < side; pz += step)
            for (int px = 0; px < side; px += step)
            {
                float wx = (px + 0.5f) / side * cfg.WorldSize, wz = (pz + 0.5f) / side * cfg.WorldSize;
                if (mm is not null && mm.Length == cfg.MaterialSize * cfg.MaterialSize
                    && mm[(int)(wz / cfg.WorldSize * cfg.MaterialSize) * cfg.MaterialSize + (int)(wx / cfg.WorldSize * cfg.MaterialSize)] == 7) continue;   // out of bounds: not lit by anyone
                var c = tt.Sample(wx, wz);
                float luma = 0.299f * c.X + 0.587f * c.Y + 0.114f * c.Z;
                bool f = flag[(flipZ ? side - 1 - pz : pz) * side + (flipX ? side - 1 - px : px)];
                if (f) { sSet += luma; nSet++; } else { sClear += luma; nClear++; }
            }
        Console.WriteLine($"   rows {(flipZ ? "north first" : "south first")}, columns {(flipX ? "east first" : "west first")}: in bounds {100.0 * nSet / Math.Max(1, nSet + nClear):0.0}% set; mean ground under SET {255 * sSet / Math.Max(1, nSet):0.0}, under CLEAR {255 * sClear / Math.Max(1, nClear):0.0}");
    }
    return;
}

LC.Manifest LoadManifest(string path) => JsonSerializer.Deserialize<LC.Manifest>(File.ReadAllText(path))!;

if (cmd == "variant")
{
    // variant <src.rfa> <newName> <destDir> [--drop <substring>]... [--take <entry suffix>=<other.rfa>]...
    // A renamed copy of a level for bisecting a load failure: entries whose path contains a --drop substring are left
    // out, and a --take entry is replaced by the one of that name from another archive of the SAME level (its paths
    // re-pointed to the new name). The source is never written to.
    string srcRfa = args[1], newName = args[2], destDir = args[3];
    Directory.CreateDirectory(destDir);
    var drops = new List<string>(); var takes = new List<(string Suffix, string From)>(); var strips = new List<(string Suffix, string Rx)>(); var prepends = new List<(string Suffix, string Line)>(); var crlfs = new List<string>(); var appends = new List<(string Suffix, string Line)>();   // --crlf <entry suffix> x: rewrite with CR LF line ends   // --strip <entry suffix>=<regex>: leave out the lines that match
    for (int i = 4; i + 1 < args.Length; i += 2)
    {
        if (args[i] == "--drop") drops.Add(args[i + 1]);
        else if (args[i] == "--prepend") { int eq = args[i + 1].IndexOf('='); prepends.Add((args[i + 1][..eq], args[i + 1][(eq + 1)..])); }
        else if (args[i] == "--append") { int eq = args[i + 1].IndexOf('='); appends.Add((args[i + 1][..eq], args[i + 1][(eq + 1)..])); }
        else if (args[i] == "--crlf") { crlfs.Add(args[i + 1]); }
        else if (args[i] == "--strip") { int eq = args[i + 1].IndexOf('='); strips.Add((args[i + 1][..eq], args[i + 1][(eq + 1)..])); }
        else if (args[i] == "--take") { int eq = args[i + 1].IndexOf('='); takes.Add((args[i + 1][..eq], args[i + 1][(eq + 1)..])); }
    }
    var res = RefractorForge.Formats.LevelCopy.CopyArchive(srcRfa, newName, destDir);
    var arc = new RefractorFlatArchive(res.Destination);
    var repl = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    foreach (var (suffix, from) in takes)
    {
        // "<other.rfa>::<suffix there>" takes a differently named entry (another level's file).
        string otherSuffix = suffix, fromPath = from;
        int sep = from.IndexOf("::", StringComparison.Ordinal);
        if (sep > 0) { fromPath = from[..sep]; otherSuffix = from[(sep + 2)..]; }
        var other = new RefractorFlatArchive(fromPath);
        var oe = other.Entries.First(e => Fwd(e.Name).EndsWith("/" + otherSuffix, StringComparison.OrdinalIgnoreCase));
        var mine = arc.Entries.First(e => Fwd(e.Name).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase));
        repl[Fwd(mine.Name)] = RefractorForge.Formats.LevelCopy.Retarget(other.Read(oe), new[] { res.OldName }, newName).Bytes;
    }
    foreach (var (suffix, rxs) in strips)
    {
        var mine = arc.Entries.First(e => Fwd(e.Name).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase));
        var rx = new System.Text.RegularExpressions.Regex(rxs, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var lines = Encoding.Latin1.GetString(arc.Read(mine)).Split((char)10);
        int before = lines.Length;
        lines = lines.Where(l => !rx.IsMatch(l)).ToArray();
        Console.WriteLine($"  {suffix}: {before - lines.Length} line(s) stripped");
        repl[Fwd(mine.Name)] = Encoding.Latin1.GetBytes(string.Join((char)10, lines));
    }
    foreach (var (suffix, line) in prepends)
    {
        var mine = arc.Entries.First(e => Fwd(e.Name).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase));
        var cur = repl.TryGetValue(Fwd(mine.Name), out var had) ? had : arc.Read(mine);
        repl[Fwd(mine.Name)] = Encoding.Latin1.GetBytes(line + "\r\n").Concat(cur).ToArray();
    }
    foreach (var (suffix, line) in appends)
    {
        var mine = arc.Entries.First(e => Fwd(e.Name).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase));
        var cur = repl.TryGetValue(Fwd(mine.Name), out var had) ? had : arc.Read(mine);
        repl[Fwd(mine.Name)] = cur.Concat(new byte[] { 13, 10 }).Concat(Encoding.Latin1.GetBytes(line)).Concat(new byte[] { 13, 10 }).ToArray();
    }
    foreach (var suffix in crlfs)
    {
        var mine = arc.Entries.First(e => Fwd(e.Name).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase));
        var cur = repl.TryGetValue(Fwd(mine.Name), out var had) ? had : arc.Read(mine);
        var text = Encoding.Latin1.GetString(cur).Replace("\r\n", "\n").Replace("\n", "\r\n");
        Console.WriteLine($"  {suffix}: {cur.Count(b => b == 10)} line(s), {cur.Count(b => b == 13)} had CR");
        repl[Fwd(mine.Name)] = Encoding.Latin1.GetBytes(text);
    }
    int dropped = 0;
    string tmp = res.Destination + ".tmp";
    File.Copy(res.Destination, tmp, true);
    var tmpArc = new RefractorFlatArchive(tmp);
    RefractorFlatArchive.RepackToFile(res.Destination, tmpArc, repl,
        n => { bool d = drops.Any(x => Fwd(n).Contains(x, StringComparison.OrdinalIgnoreCase)); if (d) dropped++; return d; });
    File.Delete(tmp);
    Console.WriteLine($"{newName}: {new RefractorFlatArchive(res.Destination).Entries.Count} entries ({dropped} dropped, {repl.Count} taken from elsewhere) -> {res.Destination}");
    return;
}

if (cmd == "meshnear")
{
    // meshnear <archive.rfa> <mesh leaf> <objX objY objZ yawDeg> <worldX worldY worldZ> <radius m> : the pieces of a
    // placed mesh within a radius of a WORLD point (e.g. the editor camera), split into connected pieces by vertex
    // POSITION, each with its triangle count, size, centre (mesh-local and world) and texture rectangle.
    var ic = System.Globalization.CultureInfo.InvariantCulture;
    float F(int i) => float.Parse(args[i], ic);
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    var opos = new Vector3(F(3), F(4), F(5)); float yaw = F(6) * MathF.PI / 180f;
    var world = Matrix4x4.CreateFromYawPitchRoll(yaw, 0, 0) * Matrix4x4.CreateTranslation(opos);
    Matrix4x4.Invert(world, out var inv);
    var wp = new Vector3(F(7), F(8), F(9)); float rad = F(10);
    var lp = Vector3.Transform(wp, inv);
    Console.WriteLine($"world ({wp.X:0.0}, {wp.Y:0.0}, {wp.Z:0.0}) is mesh-local ({lp.X:0.00}, {lp.Y:0.00}, {lp.Z:0.00})");
    foreach (var mat in sm.Lods[0])
    {
        var v = mat.Vertices; var f = mat.Faces;
        var near = new List<(int A, int B, int C)>();
        foreach (var t in f)
        {
            if (t.A >= v.Length || t.B >= v.Length || t.C >= v.Length) continue;
            var c = (V3(v[t.A]) + V3(v[t.B]) + V3(v[t.C])) / 3f;
            if ((c - lp).Length() <= rad) near.Add(t);
        }
        if (near.Count == 0) continue;
        var parent = new Dictionary<(int, int, int), (int, int, int)>();
        (int, int, int) K(int i) => ((int)MathF.Round(v[i].X * 1000), (int)MathF.Round(v[i].Y * 1000), (int)MathF.Round(v[i].Z * 1000));
        (int, int, int) Find((int, int, int) x) { while (parent.TryGetValue(x, out var p2) && p2 != x) x = p2; return x; }
        void Union((int, int, int) a, (int, int, int) b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
        foreach (var (a, b, c) in near) { foreach (var k in new[] { K(a), K(b), K(c) }) parent.TryAdd(k, k); Union(K(a), K(b)); Union(K(b), K(c)); }
        var pieces = near.GroupBy(t => Find(K(t.A))).Select(g =>
        {
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            float u0 = 9, v0 = 9, u1 = -9, v1 = -9;
            foreach (var (a, b, c) in g) foreach (int i in new[] { a, b, c })
            {
                lo = Vector3.Min(lo, V3(v[i])); hi = Vector3.Max(hi, V3(v[i]));
                if (i < mat.Uvs.Length) { u0 = MathF.Min(u0, mat.Uvs[i].U); v0 = MathF.Min(v0, mat.Uvs[i].V); u1 = MathF.Max(u1, mat.Uvs[i].U); v1 = MathF.Max(v1, mat.Uvs[i].V); }
            }
            return (Tris: g.Count(), Lo: lo, Hi: hi, U0: u0, V0: v0, U1: u1, V1: v1);
        }).OrderBy(x => ((x.Lo + x.Hi) / 2 - lp).Length()).ToList();
        Console.WriteLine($"{mat.Name}: {near.Count} triangles in {pieces.Count} piece(s)");
        foreach (var x in pieces.Take(14))
        {
            var c = (x.Lo + x.Hi) / 2; var d = x.Hi - x.Lo; var w = Vector3.Transform(c, world);
            Console.WriteLine($"   {x.Tris,4} tris {d.X:0.00}x{d.Y:0.00}x{d.Z:0.00} m at local ({c.X:0.00}, {c.Y:0.00}, {c.Z:0.00}) world ({w.X:0.0}, {w.Y:0.0}, {w.Z:0.0}), {(c - lp).Length():0.0} m away, uv ({x.U0:0.000},{x.V0:0.000})-({x.U1:0.000},{x.V1:0.000})");
        }
    }
    return;
}
static Vector3 V3(RefractorForge.Formats.Geometry.Vec3 a) => new(a.X, a.Y, a.Z);

if (cmd == "fitglow")
{
    // fitglow <level.rfa> <lamp template> <lamp mesh leaf> <lamp texture.png> <r> <g> <b> <outDir> [level] [baseSub]
    // [staticObjects.con objects.con init.con] : FittingGlow for one lamp type - the glow object's files plus
    // StaticObjects.con / Objects/Objects.con / Init.con with it placed on every lamp, all under outDir at their paths
    // inside the level folder. Pass the three .con files to chain a second lamp type on top of the first one's output.
    var ic = System.Globalization.CultureInfo.InvariantCulture;
    var arc = new RefractorFlatArchive(args[1]);
    string lampTpl = args[2], lampMesh = args[3], outDir = args[8];
    string level = args.Length > 9 ? args[9] : "al_vietnas", baseSub = args.Length > 10 ? args[10] : "BfVietnam";
    var colour = new Vector3(float.Parse(args[5], ic), float.Parse(args[6], ic), float.Parse(args[7], ic));
    var smE = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + lampMesh + ".sm", StringComparison.OrdinalIgnoreCase));
    var rsE = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + lampMesh + ".rs", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(smE));
    var shaders = RsShaderSet.Parse(Encoding.Latin1.GetString(arc.Read(rsE)));
    var (tex, tw, th) = LoadImage(args[4]);
    var glass = new List<RefractorForge.Formats.Con.FittingGlow.GlassTri>();
    foreach (var m in sm.Lods[0])
    {
        string? texName = shaders.Materials.TryGetValue(m.Name, out var sh) ? sh.Texture : null;
        bool cand = RefractorForge.Formats.Con.FittingGlow.IsGlassTexture(texName);
        var sel = cand ? RefractorForge.Formats.Con.FittingGlow.SelectGlass(m, tex, tw, th) : new();
        Console.WriteLine($"  {m.Name}: texture {texName ?? "?"} -> {(cand ? $"{sel.Count} of {m.Faces.Length} faces are glass" : "not glass")}");
        glass.AddRange(sel);
    }
    if (glass.Count == 0) { Console.WriteLine("no glass found"); return; }
    var fits = RefractorForge.Formats.Con.FittingGlow.Fittings(glass);
    var glowPx = RefractorForge.Formats.Con.FittingGlow.Texture(tex, tw, th, colour);
    var dds = DdsTexture.EncodeUncompressedMipped(new Texture2D(256, 256, glowPx));
    var built = RefractorForge.Formats.Con.FittingGlow.Build(level, baseSub, lampMesh, glass, dds);
    Directory.CreateDirectory(outDir);
    SavePng(Path.Combine(outDir, built.Template + "_preview.png"), glowPx, 256, 256);
    string Lvl(string rel) => Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar));
    foreach (var (rel, bytes) in built.Files) { Directory.CreateDirectory(Path.GetDirectoryName(Lvl(rel))!); File.WriteAllBytes(Lvl(rel), bytes); }
    string ReadCon(int argIdx, string suffix) => args.Length > argIdx
        ? File.ReadAllText(args[argIdx], Encoding.Latin1)
        : Encoding.Latin1.GetString(arc.Read(arc.Entries.First(x => Fwd(x.Name).EndsWith($"levels/{level}/{suffix}", StringComparison.OrdinalIgnoreCase))));
    var so = RefractorForge.Formats.Con.FittingGlow.PlaceOnLamps(ReadCon(11, "StaticObjects.con"), lampTpl, built.Template, out int placed);
    var oc = RefractorForge.Formats.Con.DecalObject.PatchObjectsCon(ReadCon(12, "Objects/Objects.con"), built.RunLine);
    var init = RefractorForge.Formats.Con.DecalObject.PatchInitCon(ReadCon(13, "Init.con"), level, baseSub);
    File.WriteAllText(Lvl("StaticObjects.con"), so, Encoding.Latin1);
    Directory.CreateDirectory(Lvl("Objects"));
    File.WriteAllText(Lvl("Objects/Objects.con"), oc, Encoding.Latin1);
    File.WriteAllText(Lvl("Init.con"), init, Encoding.Latin1);
    var shellTris = built.Mesh.SubMeshes.Sum(s => s.Faces.Count);
    Console.WriteLine($"{built.Template}: {glass.Count} glass faces in {fits.Count} fitting(s) -> {shellTris} triangles (inner + outer shell), placed on {placed} {lampTpl}; files in {outDir}");
    return;
}

if (cmd == "uvclass")
{
    // uvclass <archive.rfa> <mesh leaf> <texture.png> : for the first fitting-sized piece, every face with its UV
    // centroid (as stored, and wrapped) and the texture colour there - to tell glass from metal.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    var (rgba, w, h) = LoadImage(args[3]);
    var m = sm.Lods[0][0];
    float uLo = 9, uHi = -9, vLo = 9, vHi = -9;
    foreach (var uv in m.Uvs) { uLo = MathF.Min(uLo, uv.U); uHi = MathF.Max(uHi, uv.U); vLo = MathF.Min(vLo, uv.V); vHi = MathF.Max(vHi, uv.V); }
    Console.WriteLine($"uv range U {uLo:0.000}..{uHi:0.000}  V {vLo:0.000}..{vHi:0.000}");
    // faces of the piece nearest the first vertex
    var c0 = V3(m.Vertices[m.Faces[0].A]);
    foreach (var (a, b, c) in m.Faces.Where(f => (V3(m.Vertices[f.A]) - c0).Length() < 0.6f))
    {
        float u = (m.Uvs[a].U + m.Uvs[b].U + m.Uvs[c].U) / 3, v = (m.Uvs[a].V + m.Uvs[b].V + m.Uvs[c].V) / 3;
        float uw = u - MathF.Floor(u), vw = v - MathF.Floor(v);
        int px = Math.Clamp((int)(uw * w), 0, w - 1), py = Math.Clamp((int)(vw * h), 0, h - 1);
        int o = (py * w + px) * 4;
        var n = Vector3.Normalize(V3(m.Normals[a]) + V3(m.Normals[b]) + V3(m.Normals[c]));
        var cen = (V3(m.Vertices[a]) + V3(m.Vertices[b]) + V3(m.Vertices[c])) / 3 - c0;
        Console.WriteLine($"uv ({u:0.000},{v:0.000}) tex ({rgba[o]},{rgba[o + 1]},{rgba[o + 2]},{rgba[o + 3]})  n ({n.X:0.0},{n.Y:0.0},{n.Z:0.0})  at ({cen.X:0.00},{cen.Y:0.00},{cen.Z:0.00})");
    }
    return;
}

if (cmd == "lmreal")
{
    // lmreal <level.rfa> [top] : every object lightmap AS WRITTEN - its size, its mesh's surface, and the texels a metre
    // that surface really gets through the mesh's unwrap - worst first among the big ones. What decides how sharp a
    // baked shadow on that object is in the game.
    var arc = new RefractorFlatArchive(args[1]);
    int top = args.Length > 2 ? int.Parse(args[2]) : 40;
    var meshes = arc.Entries.Where(e => Fwd(e.Name).EndsWith(".sm", StringComparison.OrdinalIgnoreCase))
                            .ToDictionary(e => Path.GetFileNameWithoutExtension(Fwd(e.Name)), e => e, StringComparer.OrdinalIgnoreCase);
    var meshInfo = new Dictionary<string, (double Area, double Uv)?>(StringComparer.OrdinalIgnoreCase);
    var rows = new List<(string Name, int Size, double Area, double Tpm)>();
    long totalBytes = 0;
    foreach (var e in arc.Entries.Where(x => Fwd(x.Name).Contains("/ObjectLightMaps/", StringComparison.OrdinalIgnoreCase)
                                          && Fwd(x.Name).EndsWith(".tga", StringComparison.OrdinalIgnoreCase)))
    {
        var raw = arc.Read(e); totalBytes += raw.Length;
        int w = raw[12] | raw[13] << 8;
        string leaf = Path.GetFileNameWithoutExtension(Fwd(e.Name));
        var mm = System.Text.RegularExpressions.Regex.Match(leaf, @"^(.*)_(-?\d+)-(-?\d+)-(-?\d+)$");
        if (!mm.Success) continue;
        string mesh = mm.Groups[1].Value;
        if (!meshInfo.TryGetValue(mesh, out var mi))
        {
            mi = null;
            if (meshes.TryGetValue(mesh, out var me))
            {
                try
                {
                    var sm = StandardMesh.Parse(arc.Read(me)); double area = 0, uv = 0;
                    foreach (var m in sm.Lods[0])
                    {
                        if (m.LightmapUvs.Length == 0) continue;
                        foreach (var (a, b, c) in m.Faces)
                        {
                            area += Vector3.Cross(V3(m.Vertices[b]) - V3(m.Vertices[a]), V3(m.Vertices[c]) - V3(m.Vertices[a])).Length() / 2;
                            var (ua, va) = m.LightmapUvs[a]; var (ub, vb) = m.LightmapUvs[b]; var (uc, vc) = m.LightmapUvs[c];
                            uv += Math.Abs((ub - ua) * (vc - va) - (uc - ua) * (vb - va)) / 2;
                        }
                    }
                    if (area > 0) mi = (area, uv);
                }
                catch { }
            }
            meshInfo[mesh] = mi;
        }
        if (mi is not { } inf) continue;
        rows.Add((leaf, w, inf.Area, Math.Sqrt(inf.Uv * w * w / inf.Area)));
    }
    Console.WriteLine($"{rows.Count} object lightmaps with a mesh in the level, {totalBytes / 1048576.0:0} MB of lightmap files");
    Console.WriteLine("size histogram: " + string.Join("  ", rows.GroupBy(r => r.Size).OrderBy(g => g.Key).Select(g => $"{g.Key}px x{g.Count()}")));
    foreach (var r in rows.Where(r => r.Area > 60).OrderBy(r => r.Tpm).Take(top))
        Console.WriteLine($"{r.Tpm,6:0.0} texels/m  {r.Size,5}px  {r.Area,8:0} m2  {r.Name}");
    return;
}

if (cmd == "lampblock")
{
    // lampblock <archive.rfa> <mesh leaf> <x y z yawDeg> <lights.json> : how enclosed each placed lamp is by one placed
    // mesh (a lamp fitting) - the share of 512 directions from the lamp that hit the mesh within 1 m.
    var ic = System.Globalization.CultureInfo.InvariantCulture;
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    var world = Matrix4x4.CreateFromYawPitchRoll(float.Parse(args[6], ic) * MathF.PI / 180f, 0, 0)
              * Matrix4x4.CreateTranslation(float.Parse(args[3], ic), float.Parse(args[4], ic), float.Parse(args[5], ic));
    var tris = new List<(Vector3, Vector3, Vector3)>();
    foreach (var m in sm.Lods[0]) foreach (var (a, b, c) in m.Faces)
        tris.Add((Vector3.Transform(V3(m.Vertices[a]), world), Vector3.Transform(V3(m.Vertices[b]), world), Vector3.Transform(V3(m.Vertices[c]), world)));
    var scene = RayScene.Build(tris)!;
    using var doc = JsonDocument.Parse(File.ReadAllText(args[7]));
    int n = 512, idx = 0; var hist = new int[11];
    foreach (var l in doc.RootElement.GetProperty("Lights").EnumerateArray())
    {
        var p = l.GetProperty("Position");
        var lp = new Vector3(p.GetProperty("X").GetSingle(), p.GetProperty("Y").GetSingle(), p.GetProperty("Z").GetSingle());
        int hit = 0; float nearest = 99;
        for (int k = 0; k < n; k++)
        {
            // even directions over the sphere (golden spiral)
            float y = 1 - 2 * (k + 0.5f) / n, r = MathF.Sqrt(1 - y * y), ph = k * 2.399963f;
            var d = new Vector3(MathF.Cos(ph) * r, y, MathF.Sin(ph) * r);
            if (scene.Trace(lp, d, out var h, 1f, args.Length > 8 ? float.Parse(args[8], ic) : 0f)) { hit++; nearest = MathF.Min(nearest, h.Distance); }
        }
        float share = hit / (float)n; hist[(int)(share * 10)]++;
        if (share > 0.05f) Console.WriteLine($"lamp {idx,2} {l.GetProperty("Name").GetString(),-14} ({lp.X:0.0},{lp.Y:0.0},{lp.Z:0.0}): {share * 100,5:0.0}% of directions blocked within 1 m, nearest {nearest:0.00} m");
        idx++;
    }
    Console.WriteLine($"{idx} lamps; blocked-share histogram by 10%: {string.Join(" ", hist)}");
    return;
}

if (cmd == "applysplit")
{
    // applysplit <objects.con> <geometries.con> <geometry> <pieces> <level> <baseSub> <outDir> : record a split in the
    // lightmap-ready copies' scripts (LightmapReady.ApplySplit) - the same text every later lightmap-ready run writes.
    var (o, g) = RefractorForge.Formats.Con.LightmapReady.ApplySplit(File.ReadAllText(args[1], Encoding.Latin1), File.ReadAllText(args[2], Encoding.Latin1),
                                                                    args[3], int.Parse(args[4]), args[5], args[6], out int owners);
    Directory.CreateDirectory(args[7]);
    File.WriteAllBytes(Path.Combine(args[7], "Objects.con"), Encoding.Latin1.GetBytes(o));
    File.WriteAllBytes(Path.Combine(args[7], "Geometries.con"), Encoding.Latin1.GetBytes(g));
    Console.WriteLine($"{owners} template(s) now draw {args[3]} as {args[4]} pieces");
    return;
}

if (cmd == "lightonly")
{
    // lightonly <archive.rfa> <entry .rs path suffix> <out.rs> : the shader with LightmapReady's selfillum recipe
    // applied (materialDiffuse 1, selfillum 1 1 1, specular and normal map off) - the game then draws the lightmap itself.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith(args[2], StringComparison.OrdinalIgnoreCase));
    var rs = Encoding.Latin1.GetString(arc.Read(e));
    var outRs = RefractorForge.Formats.Con.LightmapReady.LightOnlyShader(rs, new RefractorForge.Formats.Con.LightmapReady.LightOnly(false, true));
    File.WriteAllBytes(args[3], Encoding.Latin1.GetBytes(outRs));
    Console.WriteLine(outRs);
    return;
}

if (cmd == "stairs")
{
    // stairs <archive.rfa> <mesh leaf> <lightmap.tga> : find flights of stairs in a mesh (runs of narrow flat treads
    // stepping up) and print each tread's lightmap rectangle in texels and what the map holds there.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    var t = TgaTexture.Decode(File.ReadAllBytes(args[3]))!;
    var treads = new List<(string Mat, Vector3 Lo, Vector3 Hi, float U0, float V0, float U1, float V1, int Tris, List<(Vector2, Vector2, Vector2)> UvTris)>();
    foreach (var mat in sm.Lods[0])
    {
        if (mat.LightmapUvs.Length == 0) continue;
        var v = mat.Vertices;
        var up = mat.Faces.Where(f =>
        {
            var n = Vector3.Cross(V3(v[f.B]) - V3(v[f.A]), V3(v[f.C]) - V3(v[f.A]));
            return n.Length() > 1e-6f && MathF.Abs(Vector3.Normalize(n).Y) > 0.95f;
        }).ToList();
        var parent = new Dictionary<(int, int, int), (int, int, int)>();
        (int, int, int) K(int i) => ((int)MathF.Round(v[i].X * 100), (int)MathF.Round(v[i].Y * 100), (int)MathF.Round(v[i].Z * 100));
        (int, int, int) Find((int, int, int) x) { while (parent.TryGetValue(x, out var p2) && p2 != x) x = p2; return x; }
        foreach (var f in up) { foreach (var k in new[] { K(f.A), K(f.B), K(f.C) }) parent.TryAdd(k, k); var a = Find(K(f.A)); var b = Find(K(f.B)); if (a != b) parent[a] = b; a = Find(K(f.B)); b = Find(K(f.C)); if (a != b) parent[a] = b; }
        foreach (var g in up.GroupBy(f => Find(K(f.A))))
        {
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            float u0 = 9, v0 = 9, u1 = -9, v1 = -9; var uvt = new List<(Vector2, Vector2, Vector2)>();
            foreach (var f in g)
            {
                foreach (int i in new[] { f.A, f.B, f.C })
                {
                    lo = Vector3.Min(lo, V3(v[i])); hi = Vector3.Max(hi, V3(v[i]));
                    var (lu, lv) = mat.LightmapUvs[i]; u0 = MathF.Min(u0, lu); v0 = MathF.Min(v0, lv); u1 = MathF.Max(u1, lu); v1 = MathF.Max(v1, lv);
                }
                Vector2 L(int i) => new(mat.LightmapUvs[i].U, mat.LightmapUvs[i].V);
                uvt.Add((L(f.A), L(f.B), L(f.C)));
            }
            var d = hi - lo; float narrow = MathF.Min(d.X, d.Z), wide = MathF.Max(d.X, d.Z);
            if (d.Y < 0.03f && narrow is > 0.12f and < 0.5f && wide > 0.5f && wide < 6f) treads.Add((mat.Name, lo, hi, u0, v0, u1, v1, g.Count(), uvt));
        }
    }
    // Flights: treads whose centres line up within a couple of metres and step up by a riser's height.
    var used = new bool[treads.Count]; int flight = 0;
    var order = Enumerable.Range(0, treads.Count).OrderBy(i => treads[i].Lo.Y).ToList();
    foreach (int s in order)
    {
        if (used[s]) continue;
        var run = new List<int> { s }; used[s] = true;
        while (true)
        {
            var last = treads[run[^1]]; var lc = (last.Lo + last.Hi) / 2;
            int next = order.FirstOrDefault(j => !used[j] && treads[j].Lo.Y - last.Lo.Y is > 0.08f and < 0.35f
                && new Vector2(((treads[j].Lo + treads[j].Hi) / 2).X - lc.X, ((treads[j].Lo + treads[j].Hi) / 2).Z - lc.Z).Length() < 0.6f, -1);
            if (next < 0) break;
            run.Add(next); used[next] = true;
        }
        if (run.Count < 5) continue;
        flight++;
        var c0 = (treads[run[0]].Lo + treads[run[0]].Hi) / 2;
        Console.WriteLine($"flight {flight}: {run.Count} treads from local ({c0.X:0.0}, {c0.Y:0.0}, {c0.Z:0.0})");
        foreach (int i in run)
        {
            var tr = treads[i];
            // mean / min / max of the texels whose centre lies inside the tread's UV triangles
            int x0 = (int)(tr.U0 * t.Width), x1 = (int)MathF.Ceiling(tr.U1 * t.Width), y0 = (int)(tr.V0 * t.Height), y1 = (int)MathF.Ceiling(tr.V1 * t.Height);
            int n = 0; Vector3 sum = Vector3.Zero, mn = new(999), mx = Vector3.Zero;
            for (int y = Math.Max(y0, 0); y < Math.Min(y1, t.Height); y++)
                for (int x = Math.Max(x0, 0); x < Math.Min(x1, t.Width); x++)
                {
                    var p = new Vector2((x + 0.5f) / t.Width, (y + 0.5f) / t.Height);
                    if (!tr.UvTris.Any(q => InTri(p, q.Item1, q.Item2, q.Item3))) continue;
                    int o = (y * t.Width + x) * 4; var col = new Vector3(t.Rgba[o], t.Rgba[o + 1], t.Rgba[o + 2]);
                    sum += col; mn = Vector3.Min(mn, col); mx = Vector3.Max(mx, col); n++;
                }
            var m = n > 0 ? sum / n : Vector3.Zero;
            Console.WriteLine($"   y {tr.Lo.Y,6:0.00} {tr.Hi.X - tr.Lo.X:0.00}x{tr.Hi.Z - tr.Lo.Z:0.00} m {tr.Mat[^9..]} uv {(tr.U1 - tr.U0) * t.Width,5:0.0}x{(tr.V1 - tr.V0) * t.Height,5:0.0} px at ({tr.U0 * t.Width:0},{tr.V0 * t.Height:0}), {n,4} texels inside, mean ({m.X:0},{m.Y:0},{m.Z:0}) min ({(n > 0 ? mn.X : 0):0},{(n > 0 ? mn.Y : 0):0}) max ({mx.X:0},{mx.Y:0})");
        }
    }
    Console.WriteLine($"{treads.Count} tread-like pieces, {flight} flight(s)");
    return;
}
static bool InTri(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
{
    float d1 = (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
    float d2 = (p.X - c.X) * (b.Y - c.Y) - (b.X - c.X) * (p.Y - c.Y);
    float d3 = (p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y);
    bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
    return !(neg && pos);
}

if (cmd == "unwrapcheck")
{
    // unwrapcheck <archive.rfa> <mesh leaf> [texels/m] : what the editor's own unwrapper would make of a mesh - charts,
    // gutters, and the texel density it reaches at the 1024 ceiling - next to the density of the unwrap it has now.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    double area = 0, uvArea = 0;
    foreach (var mat in sm.Lods[0])
        foreach (var f in mat.Faces)
        {
            var a = V3(mat.Vertices[f.A]); var b = V3(mat.Vertices[f.B]); var c = V3(mat.Vertices[f.C]);
            area += Vector3.Cross(b - a, c - a).Length() / 2;
            if (mat.LightmapUvs.Length > 0)
            {
                var (ua, va) = mat.LightmapUvs[f.A]; var (ub, vb) = mat.LightmapUvs[f.B]; var (uc, vc) = mat.LightmapUvs[f.C];
                uvArea += Math.Abs((ub - ua) * (vc - va) - (uc - ua) * (vb - va)) / 2;
            }
        }
    Console.WriteLine($"surface {area:0} m2; current unwrap covers {uvArea * 100:0.0}% of the map -> {Math.Sqrt(uvArea * 1024 * 1024 / area):0.00} texels/m mean at 1024");
    var opt = new RefractorForge.Formats.Mesh.LightmapUnwrapper.UnwrapOptions { DesiredTexelsPerMetre = args.Length > 3 ? float.Parse(args[3]) : 16f, PreferredMaxBakeSize = 1024, MinTexelsPerMetre = 0.5f };
    var r = RefractorForge.Formats.Mesh.LightmapUnwrapper.Unwrap(sm, opt);
    var d = r.Diagnostics;
    Console.WriteLine($"editor unwrap: {r.Status} ({d.Reason}); {d.Charts} charts ({d.ChartsMerged} merged), vertices {d.VerticesIn} -> {d.VerticesOut}, bake size {d.MinBakeSize}, " +
                      $"{d.MeanTexelsPerMetreAt(1024):0.00} texels/m at 1024, coverage {d.AtlasCoverage * 100:0.0}%");
    return;
}

if (cmd == "split")
{
    // split <archive.rfa> <mesh leaf> <pieces> <outDir> : cut a mesh into pieces with their own unwraps
    // (MeshSplitter), write <leaf without _M1>_pNN_M1.sm/.rs to outDir, and prove the pieces together hold every
    // triangle of the original with the same positions, normals and texture uvs.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var rsE = arc.Entries.FirstOrDefault(x => Fwd(x.Name).EndsWith("/" + args[2] + ".rs", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    int n = int.Parse(args[3]); string outDir = args[4]; Directory.CreateDirectory(outDir);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var res = RefractorForge.Formats.Mesh.MeshSplitter.Split(sm, n);
    if (!res.Ok) { Console.WriteLine("FAILED: " + res.Error); return; }
    string stem = System.Text.RegularExpressions.Regex.Replace(args[2], "_[mM]1$", "");
    string Key(RefractorForge.Formats.Rfa.SmMaterial m, int a, int b, int c)
    {
        string K(int i) => $"{m.Vertices[i].X:R},{m.Vertices[i].Y:R},{m.Vertices[i].Z:R}/{m.Normals[i].X:R},{m.Normals[i].Y:R},{m.Normals[i].Z:R}/{m.Uvs[i].U:R},{m.Uvs[i].V:R}";
        var ks = new[] { K(a), K(b), K(c) };
        // a triangle is the same triangle from any of its three corners, in the same winding
        int s0 = Array.IndexOf(ks, ks.Min()); return m.Name + "|" + ks[s0] + "|" + ks[(s0 + 1) % 3] + "|" + ks[(s0 + 2) % 3];
    }
    var want = new Dictionary<string, int>();
    foreach (var m in sm.Lods[0]) foreach (var (a, b, c) in m.Faces) { var k = Key(m, a, b, c); want[k] = want.GetValueOrDefault(k) + 1; }
    int colPieces = 0;
    foreach (var p in res.Pieces)
    {
        string name = $"{stem}_p{p.Index:00}_M1";
        File.WriteAllBytes(Path.Combine(outDir, name + ".sm"), p.Sm);
        if (rsE is not null) File.WriteAllBytes(Path.Combine(outDir, name + ".rs"), arc.Read(rsE));
        var back = StandardMesh.Parse(p.Sm);
        if (back.CollisionSections.Count > 0) colPieces++;
        foreach (var m in back.Lods[0]) foreach (var (a, b, c) in m.Faces) { var k = Key(m, a, b, c); want[k] = want.GetValueOrDefault(k) - 1; }
        var d = p.Unwrap;
        Console.WriteLine($"{name}: {p.Triangles,6} tris {p.AreaSqM,7:0} m2, box ({p.Min.X:0},{p.Min.Y:0},{p.Min.Z:0})-({p.Max.X:0},{p.Max.Y:0},{p.Max.Z:0}), " +
                          $"{d.Charts} charts, {d.MeanTexelsPerMetreAt(1024):0.0} texels/m at 1024, {p.Sm.Length / 1024} KB{(back.CollisionSections.Count > 0 ? ", COLLISION" : "")}");
    }
    int missing = want.Values.Where(v => v > 0).Sum(), extra = -want.Values.Where(v => v < 0).Sum();
    Console.WriteLine($"{res.Pieces.Count} pieces in {sw.Elapsed.TotalSeconds:0.0} s; triangles missing {missing}, extra {extra}; collision on {colPieces} piece(s) " +
                      (missing == 0 && extra == 0 && colPieces == (sm.CollisionSections.Count > 0 ? 1 : 0) && res.Pieces[0].Sm is { } p0 && StandardMesh.Parse(p0).CollisionSections.Count == sm.CollisionSections.Count ? "- SPLIT CHECK PASSED" : "- SPLIT CHECK FAILED"));
    return;
}

if (cmd == "lmfaces")
{
    // lmfaces <archive.rfa> <mesh leaf> <lightmap.tga> : what a lightmap holds on the mesh's ceilings, floors and walls
    // (by face normal), per material - mean colour and the share of faces that got (nearly) nothing.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    var t = TgaTexture.Decode(File.ReadAllBytes(args[3]))!;
    Vector3 At(float u, float v)
    {
        int x = Math.Clamp((int)(u * t.Width), 0, t.Width - 1), y = Math.Clamp((int)(v * t.Height), 0, t.Height - 1);
        int o = (y * t.Width + x) * 4; return new Vector3(t.Rgba[o], t.Rgba[o + 1], t.Rgba[o + 2]);
    }
    foreach (var mat in sm.Lods[0])
    {
        if (mat.LightmapUvs.Length == 0) continue;
        var groups = new Dictionary<string, (int N, int Dark, Vector3 Sum, float Area)>();
        foreach (var f in mat.Faces)
        {
            var a = V3(mat.Vertices[f.A]); var b = V3(mat.Vertices[f.B]); var c = V3(mat.Vertices[f.C]);
            var cr = Vector3.Cross(b - a, c - a); float area = cr.Length() / 2; if (area < 1e-6f) continue;
            var n = V3(mat.Normals[f.A]) + V3(mat.Normals[f.B]) + V3(mat.Normals[f.C]); n = Vector3.Normalize(n);
            string k = n.Y < -0.7f ? "ceiling" : n.Y > 0.7f ? "floor" : "wall";
            var (ua, va) = mat.LightmapUvs[f.A]; var (ub, vb) = mat.LightmapUvs[f.B]; var (uc, vc) = mat.LightmapUvs[f.C];
            var col = At((ua + ub + uc) / 3, (va + vb + vc) / 3);
            var g = groups.GetValueOrDefault(k);
            groups[k] = (g.N + 1, g.Dark + (col.X + col.Y + col.Z < 9 ? 1 : 0), g.Sum + col * area, g.Area + area);
        }
        foreach (var (k, g) in groups.OrderBy(x => x.Key))
        {
            var m = g.Sum / g.Area;
            Console.WriteLine($"{mat.Name,-36} {k,-8} {g.N,6} faces {g.Area,8:0} m2  mean ({m.X:0},{m.Y:0},{m.Z:0})  black {g.Dark * 100.0 / g.N:0}%");
        }
    }
    return;
}

if (cmd == "meshclusters")
{
    // meshclusters <archive.rfa> <mesh leaf> [maxSize m] : split each material of a mesh's first LOD into connected
    // pieces (triangles sharing a vertex POSITION), keep the small ones, and group the alike (same triangle count and
    // size to 2 cm). A fitting repeated many times - a bulb, a bracket - shows up as one group with many copies.
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith("/" + args[2] + ".sm", StringComparison.OrdinalIgnoreCase));
    var sm = StandardMesh.Parse(arc.Read(e));
    float maxSize = args.Length > 3 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 1.5f;
    foreach (var mat in sm.Lods[0])
    {
        var v = mat.Vertices; var f = mat.Faces;
        // Union vertices that sit at the same position (a mesh splits them along UV seams).
        var parent = new int[v.Length];
        for (int i = 0; i < v.Length; i++) parent[i] = i;
        int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
        var byPos = new Dictionary<(int, int, int), int>();
        for (int i = 0; i < v.Length; i++)
        {
            var k = ((int)MathF.Round(v[i].X * 1000), (int)MathF.Round(v[i].Y * 1000), (int)MathF.Round(v[i].Z * 1000));
            if (byPos.TryGetValue(k, out int j)) { if (!args.Contains("--by-index")) Union(i, j); } else byPos[k] = i;
        }
        foreach (var (a, b, c) in f) { if (a < v.Length && b < v.Length && c < v.Length) { Union(a, b); Union(b, c); } }
        var comps = new Dictionary<int, (Vector3 Lo, Vector3 Hi, int Tris, float U0, float V0, float U1, float V1)>();
        foreach (var (a, b, c) in f)
        {
            if (a >= v.Length || b >= v.Length || c >= v.Length) continue;
            int r = Find(a);
            (Vector3 Lo, Vector3 Hi, int Tris, float U0, float V0, float U1, float V1) cur = comps.TryGetValue(r, out var x) ? x : (new Vector3(float.MaxValue), new Vector3(float.MinValue), 0, 9f, 9f, -9f, -9f);
            foreach (int i in new[] { a, b, c })
            {
                var q = new Vector3(v[i].X, v[i].Y, v[i].Z);
                cur.Lo = Vector3.Min(cur.Lo, q); cur.Hi = Vector3.Max(cur.Hi, q);
                if (i < mat.Uvs.Length) { var (u, w) = mat.Uvs[i]; cur.U0 = MathF.Min(cur.U0, u); cur.V0 = MathF.Min(cur.V0, w); cur.U1 = MathF.Max(cur.U1, u); cur.V1 = MathF.Max(cur.V1, w); }
            }
            cur.Tris++;
            comps[r] = cur;
        }
        var small = comps.Values.Where(c => { var d = c.Hi - c.Lo; return MathF.Max(d.X, MathF.Max(d.Y, d.Z)) <= maxSize; }).ToList();
        Console.WriteLine($"{mat.Name}: {comps.Count} pieces, {small.Count} no larger than {maxSize} m");
        var groups = small.GroupBy(c =>
        {
            var d = c.Hi - c.Lo;
            var dims = new[] { d.X, d.Y, d.Z }.OrderBy(t => t).Select(t => (int)MathF.Round(t * 50)).ToArray();   // 2 cm, any orientation
            return (c.Tris, dims[0], dims[1], dims[2]);
        }).Where(g => g.Count() >= 3).OrderByDescending(g => g.Count()).Take(12);
        foreach (var g in groups)
        {
            var c0 = g.First(); var d = c0.Hi - c0.Lo;
            Console.WriteLine($"   x{g.Count(),-4} {g.Key.Tris,4} tris, {d.X:0.00} x {d.Y:0.00} x {d.Z:0.00} m, uv ({c0.U0:0.000},{c0.V0:0.000})-({c0.U1:0.000},{c0.V1:0.000}), first at ({(c0.Lo.X + c0.Hi.X) / 2:0.0}, {(c0.Lo.Y + c0.Hi.Y) / 2:0.0}, {(c0.Lo.Z + c0.Hi.Z) / 2:0.0})");
        }
    }
    return;
}

if (cmd == "ddspng")
{
    // ddspng <archive.rfa> <entry suffix> <out.png> : a texture from an archive, as a picture (alpha shown as is).
    var arc = new RefractorFlatArchive(args[1]);
    var e = arc.Entries.First(x => Fwd(x.Name).EndsWith(args[2], StringComparison.OrdinalIgnoreCase));
    var t = DdsTexture.Decode(arc.Read(e)) ?? throw new InvalidDataException("not a texture this reader decodes");
    SavePng(args[3], t.Rgba, t.Width, t.Height);
    Console.WriteLine($"{Fwd(e.Name)}: {t.Width} x {t.Height} -> {args[3]}");
    return;
}

if (cmd == "groundtime")
{
    // groundtime <ArchivesDir> <levelName> <size...> : how long the traced bake's ground stage takes at each size
    // (texels across the world for the sun's shadow), with the High budget, and how sharp a shadow edge comes out.
    string arcDir = args[1], lvl = args[2];
    bool Is(string f, string stem) { var n = Path.GetFileNameWithoutExtension(f); return n.Equals(stem, StringComparison.OrdinalIgnoreCase) || (n.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && n[(stem.Length + 1)..].All(char.IsDigit)); }
    string game = Directory.Exists(Path.Combine(arcDir, "bf1942", "levels")) ? "bf1942" : "BfVietnam";
    var levelRfas = Directory.GetFiles(Path.Combine(arcDir, game, "levels"), "*.rfa").Where(f => Is(f, lvl)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var top = Directory.GetFiles(arcDir, "*.rfa").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var meshA = top.Where(f => Is(f, "standardMesh") || Is(f, "Objects") || Is(f, "treeMesh")).Concat(levelRfas).ToArray();
    var loaded = LevelArchive.FromRfa(levelRfas);
    var lib = MeshLibrary.Open(meshA);
    var envS = loaded.Environment;
    var toSun = envS is null ? Vector3.Normalize(new Vector3(-0.5f, 0.8f, -0.35f)) : Vector3.Normalize(new Vector3(envS.SunDirection.X, envS.SunDirection.Y, envS.SunDirection.Z));
    var day = new Daylight { ToSun = toSun }.Build();
    var built = LightScene.Build(loaded.Heightmap, loaded.Config, null, loaded.StaticObjects, lib);
    Console.WriteLine($"{lvl}: world {loaded.Config.WorldSize} m, {Environment.ProcessorCount} threads");
    foreach (var a in args.Skip(3))
    {
        int size = int.Parse(a);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = GroundLightBake.Bake(built.Scene!, day, loaded.Heightmap, loaded.Config, built.TerrainStride, size,
                                       new LightTracer.Budget(8, 48, 2), 2, 2);
        Console.WriteLine($"  {size}: {sw.Elapsed.TotalSeconds:0.0} s, {loaded.Config.WorldSize * 100.0 / size:0.0} cm a texel, {res!.ShadowShare:P1} in shadow, {res.Sun.Length / 1048576.0:0} MB");
    }
    return;
}

if (cmd == "lmdensity")
{
    // lmdensity <ArchivesDir> <levelName> [texelsPerMetre maxSize] : for every lightmapped object, the map size the
    // bake picks (by the mesh's longest side, as the editor does) and how many texels a metre of its SURFACE really
    // gets through its unwrap - which is what decides how sharp a shadow on it can be.
    string arcDir = args[1], lvl = args[2];
    float tpm = args.Length > 3 ? float.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture) : 40f;
    int maxSize = args.Length > 4 ? int.Parse(args[4]) : 1024;
    bool Is(string f, string stem) { var n = Path.GetFileNameWithoutExtension(f); return n.Equals(stem, StringComparison.OrdinalIgnoreCase) || (n.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && n[(stem.Length + 1)..].All(char.IsDigit)); }
    string game = Directory.Exists(Path.Combine(arcDir, "bf1942", "levels")) ? "bf1942" : "BfVietnam";
    var levelRfas = Directory.GetFiles(Path.Combine(arcDir, game, "levels"), "*.rfa").Where(f => Is(f, lvl)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var top = Directory.GetFiles(arcDir, "*.rfa").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var meshA = top.Where(f => Is(f, "standardMesh") || Is(f, "Objects") || Is(f, "treeMesh")).Concat(levelRfas).ToArray();
    var loaded = LevelArchive.FromRfa(levelRfas);
    var lib = MeshLibrary.Open(meshA);
    var rows = new List<(string Mesh, float Extent, int Size, double Area, double UvShare, double Tpm)>();
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var o in loaded.StaticObjects.Objects)
        foreach (var mn in lib.LodGeometryNames(o.Template).Take(1))
        {
            if (!seen.Add(mn) || !lib.TryGet(mn, out var m) || m.LightmapUvs is not { Length: > 0 } uv) continue;
            var pos = m.Positions;
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            foreach (var q in pos) { lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
            float extent = MathF.Max(hi.X - lo.X, MathF.Max(hi.Y - lo.Y, hi.Z - lo.Z));
            int want = (int)MathF.Round(extent * tpm), p2 = 64;
            while (p2 < want && p2 < maxSize) p2 <<= 1;
            int size = Math.Clamp(p2, 64, maxSize);
            int si = Array.IndexOf(args, "--surface");
            if (si > 0) {
                float target = float.Parse(args[si + 1], System.Globalization.CultureInfo.InvariantCulture);
                double ar = 0, ua = 0;
                foreach (var part in m.Parts) for (int t = 0; t + 2 < part.Indices.Length; t += 3) { int a0 = part.Indices[t], b0 = part.Indices[t + 1], c0 = part.Indices[t + 2]; if (a0 >= pos.Length || b0 >= pos.Length || c0 >= pos.Length || a0 >= uv.Length || b0 >= uv.Length || c0 >= uv.Length) continue; ar += Vector3.Cross(pos[b0] - pos[a0], pos[c0] - pos[a0]).Length() * 0.5; var f1 = uv[b0] - uv[a0]; var f2 = uv[c0] - uv[a0]; ua += MathF.Abs(f1.X * f2.Y - f1.Y * f2.X) * 0.5; }
                if (ar > 0 && ua > 1e-6) { double side = Math.Sqrt(ar / ua) * target; int q2 = 64; while (q2 < side && q2 < maxSize) q2 <<= 1; size = Math.Max(size, Math.Min(q2, maxSize)); }
            }
            double area = 0, uvArea = 0;
            foreach (var part in m.Parts)
                for (int t = 0; t + 2 < part.Indices.Length; t += 3)
                {
                    int a = part.Indices[t], b = part.Indices[t + 1], c = part.Indices[t + 2];
                    if (a >= pos.Length || b >= pos.Length || c >= pos.Length || a >= uv.Length || b >= uv.Length || c >= uv.Length) continue;
                    area += Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]).Length() * 0.5;
                    var e1 = uv[b] - uv[a]; var e2 = uv[c] - uv[a];
                    uvArea += MathF.Abs(e1.X * e2.Y - e1.Y * e2.X) * 0.5;
                }
            if (area <= 0 || uvArea <= 0) continue;
            double texels = uvArea * size * (double)size;
            rows.Add((mn, extent, size, area, uvArea, Math.Sqrt(texels / area)));
        }
    Console.WriteLine($"{lvl}: {rows.Count} lightmapped meshes at {tpm} texels/m by longest side, max {maxSize}");
    Console.WriteLine($"{"mesh",-34} {"side m",7} {"map",5} {"surface m2",11} {"uv used",8} {"texels/m on surface",20}");
    foreach (var r in rows.OrderBy(r => r.Tpm))
        Console.WriteLine($"{r.Mesh,-34} {r.Extent,7:0.0} {r.Size,5} {r.Area,11:0} {r.UvShare,8:P0} {r.Tpm,12:0.0}  ({100.0 / r.Tpm:0.0} cm a texel)");
    var sorted = rows.Select(r => r.Tpm).OrderBy(v => v).ToArray();
    if (sorted.Length > 0)
        Console.WriteLine($"median {sorted[sorted.Length / 2]:0.0} texels/m; at the 1024 cap: {rows.Count(r => r.Size >= maxSize)} of {rows.Count}");
    return;
}

if (cmd == "vktrace")
{
    // vktrace <ArchivesDir> <levelName> <outDir> [eyeX eyeY eyeZ targetX targetY targetZ] : the Vulkan traced view on a
    // real level, headless. Checks the card's kernel against the C# reference on a small view, times frames at
    // several sizes, and writes the picture. Runs only on a discrete card with hardware ray tracing.
    string arcDir = args[1], lvl = args[2], outD = args[3];
    Directory.CreateDirectory(outD);
    bool Is(string f, string stem) { var n = Path.GetFileNameWithoutExtension(f); return n.Equals(stem, StringComparison.OrdinalIgnoreCase) || (n.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && n[(stem.Length + 1)..].All(char.IsDigit)); }
    string game = Directory.Exists(Path.Combine(arcDir, "bf1942", "levels")) ? "bf1942" : "BfVietnam";
    var levelRfas = Directory.GetFiles(Path.Combine(arcDir, game, "levels"), "*.rfa").Where(f => Is(f, lvl)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var top = Directory.GetFiles(arcDir, "*.rfa").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var meshA = top.Where(f => Is(f, "standardMesh") || Is(f, "Objects") || Is(f, "treeMesh")).Concat(levelRfas).ToArray();
    var texA = top.Where(f => Is(f, "texture")).Concat(levelRfas).ToArray();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var loaded = LevelArchive.FromRfa(levelRfas);
    var lib = MeshLibrary.Open(meshA);
    lib.AttachTextures(TextureLibrary.Open(texA));
    var envS = loaded.Environment;
    var toSun = envS is null ? Vector3.Normalize(new Vector3(-0.5f, 0.8f, -0.35f)) : Vector3.Normalize(new Vector3(envS.SunDirection.X, envS.SunDirection.Y, envS.SunDirection.Z));
    var day = new Daylight { ToSun = toSun }.Build();
    var built = LightScene.Build(loaded.Heightmap, loaded.Config, null, loaded.StaticObjects, lib);
    var scene = LiveTraceScene.From(built) ?? throw new InvalidOperationException("no geometry");
    Console.WriteLine($"{lvl}: {scene.TriCount:N0} triangles ({scene.TerrainTris:N0} terrain), scene built in {sw.Elapsed.TotalSeconds:0.0} s");

    float F(int i, float d) => args.Length > i ? float.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture) : d;
    float ws = loaded.Config.WorldSize;
    var eye = new Vector3(F(4, ws * 0.5f), F(5, 0f), F(6, ws * 0.5f - 60f));
    var target = new Vector3(F(7, ws * 0.5f), F(8, 0f), F(9, ws * 0.5f));
    if (args.Length <= 5)
    {
        // No view given: stand 25 m above the ground near the first object and look at it.
        var o0 = loaded.StaticObjects.Objects.Count > 0 ? loaded.StaticObjects.Objects[loaded.StaticObjects.Objects.Count / 2].Position : new RefractorForge.Formats.Geometry.Vec3(ws / 2, 40, ws / 2);
        target = new Vector3(o0.X, o0.Y + 3f, o0.Z);
        eye = target + new Vector3(-45f, 22f, -45f);
    }
    Matrix4x4 ViewProj(int w, int h)
    {
        var view = Matrix4x4.CreateLookAt(eye, target, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(60f * MathF.PI / 180f, w / (float)h, 0.3f, ws * 3f);
        return view * proj;
    }
    LiveTraceKernel.Params P(int w, int h) => LiveTraceKernel.Params.From(day, null, ViewProj(w, h), eye, w, h, null, ws, bounces: 2);

    using var vk = new RefractorForge.VkTrace.VulkanTracer();
    if (!vk.Available) { Console.WriteLine("NOT AVAILABLE: " + vk.Status); return; }
    Console.WriteLine("card: " + vk.DeviceName);
    sw.Restart();
    vk.SetScene(scene, null);
    Console.WriteLine($"scene on the card (acceleration structure built) in {sw.Elapsed.TotalMilliseconds:0} ms");

    // ---- 1. the card against the C# kernel ----
    {
        int w = 96, h = 64;
        var p = P(w, h);
        vk.Reset();
        vk.Trace(p, 1);
        var acc = vk.ReadAccum();
        int surface = 0, hitMismatch = 0, over = 0; double sum = 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var refS = LiveTraceKernel.Shade(scene, p, x, y, 0u, null);
                int o = (y * w + x) * 4;
                var gpu = new Vector3(acc[o], acc[o + 1], acc[o + 2]);
                bool refHit = refS.Distance >= 0f;
                if (!refHit) { if (gpu.LengthSquared() > 1e-6f) hitMismatch++; continue; }
                surface++;
                var a = LiveTraceKernel.ToDisplay(p, refS.Light); var b = LiveTraceKernel.ToDisplay(p, gpu);
                float d = MathF.Max(MathF.Abs(a.X - b.X), MathF.Max(MathF.Abs(a.Y - b.Y), MathF.Abs(a.Z - b.Z))) * 255f;
                sum += d; if (d > 24f) over++;
            }
        Console.WriteLine($"self-test {w}x{h}: {surface} surface pixels, {hitMismatch} sky/surface mismatches, mean difference {sum / Math.Max(surface, 1):0.00} of 255, {over * 100.0 / Math.Max(surface, 1):0.0}% over 24");
    }

    // ---- 2. timings ----
    foreach (var (w, h) in new[] { (960, 556), (1920, 1112), (3840, 2224) })
    {
        var p = P(w, h);
        vk.Reset();
        vk.Trace(p, 1);                                    // the first frame pays for the new targets
        double total = 0; const int frames = 20;
        for (int i = 0; i < frames; i++) { vk.Trace(p, 1); total += vk.LastGpuMs; }
        double four = 0;
        for (int i = 0; i < 5; i++) { vk.Trace(p, 4); four += vk.LastGpuMs; }
        Console.WriteLine($"{w} x {h}: {total / frames:0.0} ms a frame at 1 sample ({1000.0 / (total / frames):0} fps), {four / 5:0.0} ms at 4 samples");
    }

    // ---- 3. the picture ----
    unsafe
    {
        int w = 1920, h = 1112;
        var p = P(w, h);
        vk.Reset();
        RefractorForge.VkTrace.VulkanTracer.Frame fr = default;
        for (int i = 0; i < 16; i++) fr = vk.Trace(p, 4);
        var rgba = new byte[w * h * 4];
        Half* light = (Half*)fr.Light; byte* alb = (byte*)fr.Albedo;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int s = (y * w + x) * 4, d = ((h - 1 - y) * w + x) * 4;      // row 0 is the bottom row
                float dist = (float)light[s + 3];
                for (int c = 0; c < 3; c++)
                {
                    float v = dist < 0f ? new[] { 0.55f, 0.68f, 0.9f }[c] : (alb[s + c] / 255f) * (float)light[s + c];
                    rgba[d + c] = (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
                }
                rgba[d + 3] = 255;
            }
        string png = Path.Combine(outD, lvl + "_vktrace.png");
        SavePng(png, rgba, w, h);
        Console.WriteLine($"picture ({vk.Samples} samples) -> {png}");
    }
    return;
}

if (cmd == "gpubake")
{
    // gpubake <level.rfa> <baseArchivesDir> <lights.json | -> [maxMaps] [templateSubstring] [size] : the traced
    // bake's light gathering on the graphics card against the CPU, on a real level. 1: the same sample points traced
    // both ways. 2: whole object lightmaps baked both ways (High tier: 3x3 sub-samples, 16 sun / 64 hemisphere rays,
    // 2 bounces, 2 shadow rays a lamp), compared texel for texel and timed.
    string levelRfa = args[1], baseDir = args[2];
    int maxMaps = args.Length > 4 ? int.Parse(args[4]) : 4;
    string filter = args.Length > 5 ? args[5] : "";
    int size = args.Length > 6 ? int.Parse(args[6]) : 512;
    bool Is(string f, string stem) { var n = Path.GetFileNameWithoutExtension(f); return n.Equals(stem, StringComparison.OrdinalIgnoreCase) || (n.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && n[(stem.Length + 1)..].All(char.IsDigit)); }
    var top = Directory.GetFiles(baseDir, "*.rfa").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var modTop = Directory.GetFiles(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(levelRfa))!)!)!, "*.rfa");
    var levelRfas = new[] { levelRfa };
    var meshA = top.Where(f => Is(f, "standardMesh") || Is(f, "Objects") || Is(f, "treeMesh")).Concat(modTop.Where(f => Is(f, "Objects") || Is(f, "standardMesh"))).Concat(levelRfas).ToArray();
    var texA = top.Where(f => Is(f, "texture")).Concat(levelRfas).ToArray();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var loaded = LevelArchive.FromRfa(levelRfas);
    var lib = MeshLibrary.Open(meshA);
    lib.AttachTextures(TextureLibrary.Open(texA));
    var rig = args[3] == "-" ? null : RefractorForge.Formats.Terrain.LightRig.FromJson(File.ReadAllText(args[3]));
    var envS = loaded.Environment;
    var toSun = envS is null ? Vector3.Normalize(new Vector3(-0.5f, 0.8f, -0.35f)) : Vector3.Normalize(new Vector3(envS.SunDirection.X, envS.SunDirection.Y, envS.SunDirection.Z));
    var day = new Daylight { ToSun = toSun }.Build();
    var built = LightScene.Build(loaded.Heightmap, loaded.Config, null, loaded.StaticObjects, lib);
    var scene = built.Scene ?? throw new InvalidOperationException("no geometry");
    Console.WriteLine($"{Path.GetFileName(levelRfa)}: {built.Stats.TerrainTriangles:N0} terrain + {built.Stats.ObjectTriangles:N0} object triangles, "
                      + $"{built.Stats.CutoutTriangles:N0} cut-out; {rig?.Lights.Count ?? 0} lamp(s); built in {sw.Elapsed.TotalSeconds:0.0} s");
    sw.Restart();
    using var gpu = RefractorForge.VkTrace.VulkanBakeGatherer.Create(scene, day, rig, out var status);
    if (gpu is null) { Console.WriteLine("NO CARD: " + status); return; }
    Console.WriteLine($"card: {status}, scene and light on it in {sw.Elapsed.TotalMilliseconds:0} ms");
    var budget = new LightTracer.Budget(16, 64, 2);

    // ---- 1. the same points both ways ----
    {
        var f = scene.ExportFlat();
        var rnd = new Random(7);
        int n = 8192;
        var pos = new Vector3[n]; var nrm = new Vector3[n];
        for (int i = 0; i < n; i++)
        {
            // Half on objects, half anywhere; a point a hair off the side the mesh faces.
            int t = i % 2 == 0 && f.A.Length > built.Stats.TerrainTriangles
                ? built.Stats.TerrainTriangles + rnd.Next(f.A.Length - built.Stats.TerrainTriangles) : rnd.Next(f.A.Length);
            float u = (float)rnd.NextDouble(), v = (float)rnd.NextDouble();
            if (u + v > 1f) { u = 1f - u; v = 1f - v; }
            var nn = Vector3.Cross(f.E1[t], f.E2[t]);
            nn = nn.LengthSquared() > 1e-12f ? -Vector3.Normalize(nn) : Vector3.UnitY;
            nrm[i] = nn;
            pos[i] = f.A[t] + f.E1[t] * u + f.E2[t] * v + nn * 0.01f;
        }
        var cmp = BakeGatherCheck.Compare(gpu, scene, day, rig, pos, nrm, budget, 2);
        if (cmp is not { } c) { Console.WriteLine("points: the card FAILED: " + gpu.Failure); return; }
        Console.WriteLine($"points ({n}, a third with the hemisphere): sun differs on {c.SunMismatch:P2}, sky + bounce + lamps differ by {c.SoftError:P2} -> {(c.Ok ? "AGREE" : "DISAGREE")}; "
                          + $"CPU {c.CpuMs:0} ms, card {c.GpuMs:0} ms ({c.CpuMs / Math.Max(c.GpuMs, 0.01f):0.0}x)");
    }

    // ---- 2. whole lightmaps both ways ----
    var cpuPh = new ObjectLightmapBaker.Physical(scene, day, default, budget);
    var gpuPh = cpuPh with { Gpu = gpu };
    int done = 0; double cpuT = 0, gpuT = 0;
    foreach (var o in loaded.StaticObjects.Objects)
    {
        if (done >= maxMaps) break;
        if (filter.Length > 0 && !o.Template.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
        MeshLibrary.Mesh? mesh = null; string? meshName = null;
        foreach (var mn in lib.LodGeometryNames(o.Template))
            if (lib.TryGet(mn, out var m) && m.LightmapUvs is not null) { mesh = m; meshName = mn; break; }
        if (mesh is null) continue;
        var world = LevelScene.MeshWorld(o);
        var ph1 = cpuPh with { VertexLit = mesh.VertexLit }; var ph2 = gpuPh with { VertexLit = mesh.VertexLit };
        sw.Restart();
        var a = ObjectLightmapBaker.BakePhysical(mesh, world, size, 3, ph1, rig, 2);
        double ta = sw.Elapsed.TotalSeconds; sw.Restart();
        var b = ObjectLightmapBaker.BakePhysical(mesh, world, size, 3, ph2, rig, 2);
        double tb = sw.Elapsed.TotalSeconds;
        if (a is null || b is null) { Console.WriteLine($"  {meshName}: no unwrap"); continue; }
        int texels = a.Map.Width * a.Map.Height; double sum = 0; int over8 = 0, maxD = 0;
        for (int i = 0; i < texels; i++)
        {
            int d = 0;
            for (int ch = 0; ch < 3; ch++) d = Math.Max(d, Math.Abs(a.Map.Rgba[i * 4 + ch] - b.Map.Rgba[i * 4 + ch]));
            sum += d; maxD = Math.Max(maxD, d); if (d > 8) over8++;
        }
        cpuT += ta; gpuT += tb; done++;
        Console.WriteLine($"  {meshName} @ {(int)o.Position.X},{(int)o.Position.Y},{(int)o.Position.Z} ({size}px, colour {a.Colour}/{b.Colour}): "
                          + $"CPU {ta:0.0} s, card {tb:0.0} s ({ta / Math.Max(tb, 1e-3):0.0}x); texels differ by {sum / texels:0.00} of 255 on average, "
                          + $"{over8 * 100.0 / texels:0.00}% by more than 8, most {maxD}");
        if (done == 1)
        {
            SavePng(Path.Combine(Path.GetTempPath(), "gpubake_cpu.png"), a.Map.Rgba, a.Map.Width, a.Map.Height);
            SavePng(Path.Combine(Path.GetTempPath(), "gpubake_gpu.png"), b.Map.Rgba, b.Map.Width, b.Map.Height);
        }
    }
    if (done > 0) Console.WriteLine($"{done} map(s): CPU {cpuT:0.0} s, card {gpuT:0.0} s ({cpuT / Math.Max(gpuT, 1e-3):0.0}x); card failure: {gpu.Failure ?? "none"}");

    // ---- 2b. where a lamp-lit map's light comes from (lampshare): direct lamps, their bounce, and the rest ----
    if (Environment.GetEnvironmentVariable("RF_LAMPSHARE") == "1" && rig is not null)
    {
        foreach (var o in loaded.StaticObjects.Objects)
        {
            if (filter.Length > 0 && !o.Template.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            MeshLibrary.Mesh? mesh = null;
            foreach (var mn in lib.LodGeometryNames(o.Template))
                if (lib.TryGet(mn, out var m) && m.LightmapUvs is not null) { mesh = m; break; }
            if (mesh is null) continue;
            var world = LevelScene.MeshWorld(o);
            double Mean(Texture2D t, int ch) { double s2 = 0; int n2 = 0; for (int i = 0; i < t.Width * t.Height; i++) { int v = t.Rgba[i * 4 + ch]; if (t.Rgba[i * 4 + 3] == 0) continue; s2 += v; n2++; } return n2 == 0 ? 0 : s2 / n2; }
            string Row(string what, ObjectLightmapBaker.PhysicalMap? pm) => pm is null ? what + ": -" : $"{what}: mean R {Mean(pm.Map, 0):0.0} G {Mean(pm.Map, 1):0.0} B {Mean(pm.Map, 2):0.0}";
            var full = ObjectLightmapBaker.BakePhysical(mesh, world, size, 3, cpuPh with { VertexLit = mesh.VertexLit, Gpu = gpu }, rig, 2);
            using var g0 = RefractorForge.VkTrace.VulkanBakeGatherer.Create(scene, day, rig, out _);
            var noBounce = ObjectLightmapBaker.BakePhysical(mesh, world, size, 3, cpuPh with { VertexLit = mesh.VertexLit, Gpu = g0, Budget = budget with { Bounces = 0 } }, rig, 2);
            using var g1 = RefractorForge.VkTrace.VulkanBakeGatherer.Create(scene, day, null, out _);
            var noLamps = ObjectLightmapBaker.BakePhysical(mesh, world, size, 3, cpuPh with { VertexLit = mesh.VertexLit, Gpu = g1 }, null, 2);
            Console.WriteLine(Row("lamps + their bounce", full)); Console.WriteLine(Row("lamps, no bounce    ", noBounce)); Console.WriteLine(Row("no lamps           ", noLamps));
            break;
        }
        return;
    }

    // ---- 3. many maps at once, as the editor bakes them (one map a thread) ----
    int par = args.Length > 7 ? int.Parse(args[7]) : 0;
    if (par > 0)
    {
        var jobs = new List<(MeshLibrary.Mesh Mesh, Matrix4x4 World)>();
        foreach (var o in loaded.StaticObjects.Objects)
        {
            if (jobs.Count >= par) break;
            foreach (var mn in lib.LodGeometryNames(o.Template))
                if (lib.TryGet(mn, out var m) && m.LightmapUvs is not null) { jobs.Add((m, LevelScene.MeshWorld(o))); break; }
        }
        double Run(ObjectLightmapBaker.Physical ph)
        {
            var t = System.Diagnostics.Stopwatch.StartNew();
            Parallel.For(0, jobs.Count, i => ObjectLightmapBaker.BakePhysical(jobs[i].Mesh, jobs[i].World, size, 3, ph with { VertexLit = jobs[i].Mesh.VertexLit }, rig, 2));
            return t.Elapsed.TotalSeconds;
        }
        double g0 = gpu.GpuMs;
        double tg = Run(gpuPh);
        double tc = Run(cpuPh);
        Console.WriteLine($"{jobs.Count} maps in parallel at {size}px: CPU {tc:0.0} s, card {tg:0.0} s ({tc / Math.Max(tg, 1e-3):0.0}x); the card itself was busy {(gpu.GpuMs - g0) / 1000:0.0} s of that (sun + lamps {gpu.PassMs.Sun / 1000:0.0} s, hemisphere {gpu.PassMs.Hemi / 1000:0.0} s, all calls)");
    }
    return;
}

if (cmd == "bake42")
{
    // bake42 <ArchivesDir> <levelName> <outDir> [maxMaps] : the Battlefield 1942 traced bake on a real level, without
    // the editor. Bakes the first lightmap-carrying objects, writes each map as the game will SHOW it (x 2) beside
    // the retail map for the same object read the same way, and prints the colours the level would be given.
    string arcDir = args[1], lvl = args[2], outD = args[3];
    int max = args.Length > 4 ? int.Parse(args[4]) : 6;
    Directory.CreateDirectory(outD);
    bool Is(string f, string stem) { var n = Path.GetFileNameWithoutExtension(f); return n.Equals(stem, StringComparison.OrdinalIgnoreCase) || (n.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase) && n[(stem.Length + 1)..].All(char.IsDigit)); }
    var levelRfas = Directory.GetFiles(Path.Combine(arcDir, "bf1942", "levels"), "*.rfa").Where(f => Is(f, lvl)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var top = Directory.GetFiles(arcDir, "*.rfa").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    var meshA = top.Where(f => Is(f, "standardMesh") || Is(f, "Objects") || Is(f, "treeMesh")).Concat(levelRfas).ToArray();
    var texA = top.Where(f => Is(f, "texture")).Concat(levelRfas).ToArray();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var loaded = LevelArchive.FromRfa(levelRfas);
    var lib = MeshLibrary.Open(meshA);
    lib.AttachTextures(TextureLibrary.Open(texA));
    var envS = loaded.Environment;
    var toSun = envS is null ? Vector3.Normalize(new Vector3(-0.5f, 0.8f, -0.35f)) : Vector3.Normalize(new Vector3(envS.SunDirection.X, envS.SunDirection.Y, envS.SunDirection.Z));
    var day = new Daylight { ToSun = toSun }.Build();
    var built = LightScene.Build(loaded.Heightmap, loaded.Config, null, loaded.StaticObjects, lib);
    Console.WriteLine($"{lvl}: {levelRfas.Length} archive(s), {loaded.StaticObjects.Objects.Count} static object(s); scene of {built.Stats.TerrainTriangles:N0} terrain + {built.Stats.ObjectTriangles:N0} object triangle(s) in {sw.Elapsed.TotalSeconds:0.0} s; sun toward {toSun.X:0.00}/{toSun.Y:0.00}/{toSun.Z:0.00}");
    var (fd, fa) = day.FitBf1942();
    Console.WriteLine($"for objects with no lightmap: diffuse {fd.X:0.00}/{fd.Y:0.00}/{fd.Z:0.00}, ambient + global ambient {fa.X:0.00}/{fa.Y:0.00}/{fa.Z:0.00}"
                      + (envS is null ? "" : $"   (the level ships diffuse {envS.DiffuseColor.X:0.00}/{envS.DiffuseColor.Y:0.00}/{envS.DiffuseColor.Z:0.00}, ambient {envS.AmbientColor.X:0.00}/{envS.AmbientColor.Y:0.00}/{envS.AmbientColor.Z:0.00} + global {envS.GlobalAmbientColor.X:0.00}/{envS.GlobalAmbientColor.Y:0.00}/{envS.GlobalAmbientColor.Z:0.00})"));
    var retail = ObjectLightmaps.FromRfaPaths(levelRfas, throughLevelPalette: true);
    var ph = new ObjectLightmapBaker.Physical(built.Scene!, day, default, new LightTracer.Budget(8, 32, 2)) { Bf1942 = true };
    int withUv = 0, without = 0, done = 0;
    static (double R, double G, double B) Shown(Texture2D t)
    {
        double r = 0, g = 0, b = 0; int n = t.Width * t.Height;
        for (int i = 0; i < n; i++) { r += Math.Min(255, 2 * t.Rgba[i * 4]); g += Math.Min(255, 2 * t.Rgba[i * 4 + 1]); b += Math.Min(255, 2 * t.Rgba[i * 4 + 2]); }
        return (r / n, g / n, b / n);
    }
    static byte[] Doubled(Texture2D t)
    {
        var o = (byte[])t.Rgba.Clone();
        for (int i = 0; i < o.Length; i++) if (i % 4 != 3) o[i] = (byte)Math.Min(255, 2 * o[i]);
        return o;
    }
    foreach (var o in loaded.StaticObjects.Objects)
    {
        MeshLibrary.Mesh? mesh = null; string? meshName = null;
        foreach (var mn in lib.LodGeometryNames(o.Template))
            if (lib.TryGet(mn, out var m) && m.LightmapUvs is not null) { mesh = m; meshName = mn; break; }
        if (mesh is null) { without++; continue; }
        withUv++;
        if (done >= max) continue;
        sw.Restart();
        var pm = ObjectLightmapBaker.BakePhysical(mesh, LevelScene.MeshWorld(o), 128, 2, ph);
        if (pm is null) { Console.WriteLine($"  {meshName}: no unwrap in its lightmap channel"); continue; }
        string stem = $"{ObjectLightmaps.FileBase(meshName!)}_{(int)o.Position.X}-{(int)o.Position.Y}-{(int)o.Position.Z}";
        SavePng(Path.Combine(outD, stem + "_traced_x2.png"), Doubled(pm.Map), pm.Map.Width, pm.Map.Height);
        var s2 = Shown(pm.Map);
        string line = $"  {stem}: traced shows {s2.R:0}/{s2.G:0}/{s2.B:0} mean, {pm.AtCeiling:P0} clipped, {sw.Elapsed.TotalSeconds:0.0} s";
        if (retail.Match(o.Template, o.Position.X, o.Position.Y, o.Position.Z) is { } rt)
        {
            SavePng(Path.Combine(outD, stem + "_retail_x2.png"), Doubled(rt), rt.Width, rt.Height);
            var r2 = Shown(rt);
            line += $"; retail shows {r2.R:0}/{r2.G:0}/{r2.B:0}";
        }
        Console.WriteLine(line);
        done++;
    }
    Console.WriteLine($"{withUv} object(s) carry a lightmap unwrap, {without} do not (those are lit by the level's sun and ambient).");
    return;
}

if (cmd == "synth")
{
    var m = LoadManifest(args[1]);
    int w = args.Length > 3 ? int.Parse(args[3]) : 1920, h = args.Length > 4 ? int.Parse(args[4]) : 1080;
    float fov = args.Length > 5 ? float.Parse(args[5]) : 55f, pitch = args.Length > 6 ? float.Parse(args[6]) : 6f, back = args.Length > 7 ? float.Parse(args[7]) : 0f;
    SavePng(args[2], LC.RenderExpected(m, w, h, fov, pitch, back: back), w, h);
    Console.WriteLine($"wrote {args[2]}");
    return;
}

if (cmd == "read")
{
    var (rgba, w, h) = LoadImage(args[1]);
    var m = LoadManifest(args[2]);
    int thr = 28; string? outPng = null; bool mirror = args.Contains("--mirror");
    // --board A:x,y,x,y,x,y,x,y  gives a board's corners by hand (top-left, top-right, bottom-right, bottom-left)
    // for a plate the finder could not separate - one standing in front of black ground, say.
    var given = new Dictionary<string, Vector2[]>(StringComparer.OrdinalIgnoreCase);
    for (int i = 3; i < args.Length; i++)
    {
        if (args[i] == "--threshold") thr = int.Parse(args[++i]);
        else if (args[i] == "--out") outPng = args[++i];
        else if (args[i] == "--board")
        {
            var parts = args[++i].Split(':');
            var n = parts[1].Split(',').Select(float.Parse).ToArray();
            given[parts[0]] = new[] { new Vector2(n[0], n[1]), new Vector2(n[2], n[3]), new Vector2(n[4], n[5]), new Vector2(n[6], n[7]) };
        }
    }
    var quads = LC.FindBlackQuads(rgba, w, h, thr);
    Console.WriteLine($"{w} x {h}; {quads.Count} black plate(s) found");
    var cells = LC.Cells(m.ToSunVector);
    var toSun = m.ToSunVector; var predictedBack = LC.PredictedBack(toSun);

    // Tell the plates from anything else that is black in the picture (HUD frames, a gun barrel): a board is about
    // 1.8 times as wide as tall and has lit patches on it; the ground mat is a wide strip of five swatches with
    // black between them.
    static float Aspect(LC.Quad q) => (Vector2.Distance(q.Corners[0], q.Corners[1]) + Vector2.Distance(q.Corners[3], q.Corners[2]))
                                    / MathF.Max(1f, Vector2.Distance(q.Corners[0], q.Corners[3]) + Vector2.Distance(q.Corners[1], q.Corners[2]));
    static float Peak(Vector3 v) => float.IsNaN(v.X) ? 0f : MathF.Max(v.X, MathF.Max(v.Y, v.Z));
    LC.Quad? mat = null;
    var boardQuads = new List<LC.Quad>();
    foreach (var q in quads)
    {
        float aspect = Aspect(q);
        if (aspect is >= 1.3f and <= 2.6f && LC.IsBoard(rgba, w, h, q.Corners, mirror)) { boardQuads.Add(q); continue; }
        // The mat is whatever shape the camera's height and pitch make it: test it by what is on it, not by its outline.
        if (m.Swatches.Count > 0)
        {
            int lit = Enumerable.Range(0, m.Swatches.Count).Count(i => Peak(LC.SampleAt(rgba, w, h, q.Corners, LC.GroundSwatchCentre(i), 0.03f, 0.12f)) > 0.12f);
            int dark = Enumerable.Range(0, m.Swatches.Count - 1).Count(i => Peak(LC.SampleAt(rgba, w, h, q.Corners, LC.GroundGapCentre(i), 0.006f, 0.12f)) < 0.12f);
            if (lit >= m.Swatches.Count - 1 && dark >= m.Swatches.Count - 2 && (mat is null || q.Area > mat.Area)) { mat = q; continue; }
        }
        Console.WriteLine($"  ignoring a black shape at {q.Centre.X:0},{q.Centre.Y:0} (width/height {aspect:0.00})");
    }
    // Rows: split at the largest gap in centre height when there are two rows in the level.
    bool twoRows = m.Boards.Select(b => b.Y).Distinct().Count() > 1;
    var ordered = boardQuads.OrderBy(q => q.Centre.Y).ToList();
    var top = new List<LC.Quad>(); var bottom = new List<LC.Quad>(ordered);
    if (twoRows && ordered.Count > 1)
    {
        int cut = 1; float gap = -1;
        for (int i = 1; i < ordered.Count; i++) { float g = ordered[i].Centre.Y - ordered[i - 1].Centre.Y; if (g > gap) { gap = g; cut = i; } }
        top = ordered.Take(cut).ToList(); bottom = ordered.Skip(cut).ToList();
    }
    var lowRow = m.Boards.Where(b => b.Y == m.Boards.Min(x => x.Y)).OrderBy(b => b.X).ToList();
    var highRow = m.Boards.Where(b => b.Y != m.Boards.Min(x => x.Y)).OrderBy(b => b.X).ToList();
    var pairs = new List<(LC.Board Board, LC.Quad Quad)>();
    void Pair(List<LC.Board> row, List<LC.Quad> found, string which)
    {
        foreach (var b in row.Where(b => given.ContainsKey(b.Id))) pairs.Add((b, new LC.Quad(given[b.Id], 0)));
        row = row.Where(b => !given.ContainsKey(b.Id)).ToList();
        // A plate found by the finder that a hand-given board already covers is that board, not another one.
        found = found.Where(q => !given.Values.Any(c => Vector2.Distance((c[0] + c[1] + c[2] + c[3]) * 0.25f, q.Centre) < 40f)).ToList();
        var f = found.OrderBy(q => q.Centre.X).ToList();
        if (f.Count != row.Count) Console.WriteLine($"  WARNING: {which} row has {f.Count} plate(s) in the picture, the level has {row.Count} - pairing left to right");
        for (int i = 0; i < Math.Min(f.Count, row.Count); i++) pairs.Add((row[i], f[i]));
    }
    Pair(lowRow, bottom, "bottom"); Pair(highRow, top, "top");

    var overlay = (byte[])rgba.Clone();
    void Dot(Vector2 p, byte r, byte g, byte b, int rad = 2)
    {
        for (int dy = -rad; dy <= rad; dy++)
            for (int dx = -rad; dx <= rad; dx++)
            {
                int x = (int)p.X + dx, y = (int)p.Y + dy;
                if (x < 0 || y < 0 || x >= w || y >= h) continue;
                int o = (y * w + x) * 4; overlay[o] = r; overlay[o + 1] = g; overlay[o + 2] = b;
            }
    }
    void Line(Vector2 a, Vector2 b2, byte r, byte g, byte b)
    {
        int n = (int)Vector2.Distance(a, b2) + 1;
        for (int i = 0; i <= n; i++) Dot(Vector2.Lerp(a, b2, i / (float)n), r, g, b, 0);
    }
    string Rgb(Vector3 v) => float.IsNaN(v.X) ? "  -   -   -" : $"{v.X * 255,3:0} {v.Y * 255,3:0} {v.Z * 255,3:0}";
    float AngleDeg(Vector3 a, Vector3 b) => MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f)) * 180f / MathF.PI;
    string Vec(Vector3 v) => $"{v.X,6:0.000}/{v.Y,6:0.000}/{v.Z,6:0.000}";

    var dump = new Dictionary<string, object>();
    foreach (var (board, quad) in pairs.OrderBy(p => p.Board.Id))
    {
        bool flip = mirror ^ (board.Yaw == 180);          // a board turned half round shows its back: columns right to left
        var got = LC.SampleBoard(rgba, w, h, quad.Corners, flip);
        for (int i = 0; i < 4; i++) Line(quad.Corners[i], quad.Corners[(i + 1) % 4], 255, 255, 0);
        foreach (var c in cells) { var at = LC.CellCentre(c.Column, c.Row); if (flip) at.X = 1 - at.X; Dot(LC.Project(quad.Corners, at.X, at.Y), 255, 0, 255); }
        Console.WriteLine();
        Console.WriteLine($"=== Board {board.Id}: {board.What}  [{board.Layout}; lightmap {board.Lightmap}]");
        var mark = got[0];
        Console.WriteLine($"    corners {string.Join("  ", quad.Corners.Select(c => $"{c.X:0},{c.Y:0}"))}   mark cell {Rgb(mark)} {(MathF.Max(mark.X, MathF.Max(mark.Y, mark.Z)) < 0.16f ? "(dark: right way round)" : "(NOT dark - wrong way round, or not this board)")}");
        Console.WriteLine("    measured R G B per cell:");
        for (int r = 0; r < LC.Rows; r++)
            Console.WriteLine("      " + string.Join(" | ", Enumerable.Range(0, LC.Columns).Select(c => Rgb(got[r * LC.Columns + c]))));
        dump[board.Id] = got.Select(v => new[] { v.X, v.Y, v.Z }).ToArray();

        // The direction fan: everything at lightmap level 2 on the full material.
        var fan = cells.Where(c => !c.Empty && !c.HalfMaterial && c.Level == 2).ToList();
        Vector3 V(LC.Cell c) => got[c.Row * LC.Columns + c.Column];
        float rMin = fan.Min(c => V(c).X), gMin = fan.Min(c => V(c).Y);
        var (sunDir, sunStr, sunRms) = LC.SolveLight(fan.Select(c => (c.Normal, V(c).X - rMin)).ToList());
        var (backDir, backStr, backRms) = LC.SolveLight(fan.Select(c => (c.Normal, V(c).Y - gMin)).ToList());
        Console.WriteLine($"    RED   light: toward {Vec(sunDir)}  strength {sunStr:0.000}  (fit rms {sunRms:0.000}); level's sun vector {Vec(toSun)} -> {(sunStr > 0 ? AngleDeg(sunDir, toSun).ToString("0.0") + " deg off" : "none seen")}");
        Console.WriteLine($"    GREEN light: toward {Vec(backDir)}  strength {backStr:0.000}  (fit rms {backRms:0.000}); predicted back    {Vec(predictedBack)} -> {(backStr > 0 ? AngleDeg(backDir, predictedBack).ToString("0.0") + " deg off" : "none seen")}");
        Console.WriteLine($"    unlit floor over the fan: R {rMin * 255:0}  G {gMin * 255:0};  BLUE over the fan: min {fan.Min(c => V(c).Z) * 255:0} max {fan.Max(c => V(c).Z) * 255:0} mean {fan.Average(c => V(c).Z) * 255:0.0}");

        LC.Cell At(string label) => cells.First(c => c.Label == label);
        Console.WriteLine("    ramps (lightmap 0, 64, 128, 191, 255):");
        Console.WriteLine("      facing the sun       R G B: " + string.Join(" | ", Enumerable.Range(0, 5).Select(k => Rgb(V(At($"to sun P{k}"))))));
        Console.WriteLine("      facing the back dir  R G B: " + string.Join(" | ", Enumerable.Range(0, 5).Select(k => Rgb(V(At($"to back P{k}"))))));
        Console.WriteLine("      facing down (0,128,255)   : " + string.Join(" | ", new[] { "down P0", "down P2", "down P4" }.Select(l => Rgb(V(At(l))))));
        Console.WriteLine("      facing up   (0,255)       : " + string.Join(" | ", new[] { "up P0", "up P4" }.Select(l => Rgb(V(At(l))))));
        Console.WriteLine($"    half-diffuse material (full -> half): to sun R {V(At("to sun P4")).X * 255:0} -> {V(At("half to sun P4")).X * 255:0};  to back G {V(At("to back P4")).Y * 255:0} -> {V(At("half to back P4")).Y * 255:0};  down B {V(At("down P4")).Z * 255:0} -> {V(At("half down P4")).Z * 255:0}");

        // Against the editor's model.
        double sq = 0; int n = 0; var worst = new List<(float Err, string Text)>();
        foreach (var c in cells)
        {
            if (c.Empty) continue;
            var want = LC.Predict(m, board, c); var have = V(c);
            if (float.IsNaN(have.X)) continue;
            var d = have - want; float e = MathF.Sqrt(Vector3.Dot(d, d) / 3f);
            sq += Vector3.Dot(d, d) / 3f; n++;
            worst.Add((e, $"{c.Label,-16} got {Rgb(have)}  model {Rgb(want)}"));
        }
        Console.WriteLine($"    editor's model: rms error {Math.Sqrt(sq / Math.Max(1, n)) * 255:0.0} of 255 over {n} cells; furthest:");
        foreach (var x in worst.OrderByDescending(x => x.Err).Take(5)) Console.WriteLine($"      {x.Text}");
    }

    if (mat is not null)
    {
        Console.WriteLine();
        Console.WriteLine("=== Ground chart (terrain tiles; the terrain shader has no live light)");
        for (int i = 0; i < 4; i++) Line(mat.Corners[i], mat.Corners[(i + 1) % 4], 0, 255, 255);
        var sw = new List<float[]>();
        for (int i = 0; i < m.Swatches.Count; i++)
        {
            var at = LC.GroundSwatchCentre(i);
            Dot(LC.Project(mat.Corners, at.X, at.Y), 255, 0, 255);
            var v = LC.SampleAt(rgba, w, h, mat.Corners, at, 0.03f, 0.12f);
            var s = m.Swatches[i];
            Console.WriteLine($"    tile {s.Tile[0] * 255,3:0} {s.Tile[1] * 255,3:0} {s.Tile[2] * 255,3:0}   on screen {Rgb(v)}   expected (tile x detail x 2) {s.Expected[0] * 255,3:0} {s.Expected[1] * 255,3:0} {s.Expected[2] * 255,3:0}");
            sw.Add(new[] { v.X, v.Y, v.Z });
        }
        dump["ground"] = sw;
    }
    else Console.WriteLine("\n(no ground chart found in the picture)");

    if (outPng is not null)
    {
        SavePng(outPng, overlay, w, h);
        File.WriteAllText(Path.ChangeExtension(outPng, ".json"), JsonSerializer.Serialize(dump, json));
        Console.WriteLine($"\nannotated picture: {outPng}");
    }
    return;
}
Console.WriteLine("unknown command");
