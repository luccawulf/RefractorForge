using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RefractorForge.Formats;
using RefractorForge.Formats.Con;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Rfa;
using RefractorForge.Formats.Terrain;

namespace RefractorForge.Render;

/// <summary>
/// The ANIMATION test level: can a static object move on its own, in each game, built only from what the engine
/// already has? Both exes carry <c>RotationalBundle</c> with a continuous rotation speed (BF1942's Bocage windmill turns
/// with it; no stock BfVietnam object uses it). A spin is one such bundle. Everything else is spins stacked:
/// <list type="bullet">
/// <item><b>Bounce</b> - a Tusi couple: an arm of length r turning at +w, carrying an arm of length r turning at -2w
/// relative to it, puts its end on a STRAIGHT line, moving 2r cos(wt). A third bundle turning +w cancels the object's
/// own turning, so it bobs up and down without rotating. That only works if a child bundle turns in its parent's
/// frame - which is half of what the level is for.</item>
/// <item><b>Wobble</b> - a spin about the vertical, a fixed tilt, and the opposite spin about the tilted vertical: the
/// object leans and its lean goes round, while it keeps facing the same way.</item>
/// </list>
/// Six objects in a row in front of the spawn, west to east (left to right): spins on the X, Y and Z components of
/// the speed (which axis each turns about pins down the convention), two bounces (built on the Y and on the Z
/// component) and a wobble. The moving props are the games' own objects, added as children.
/// </summary>
public static partial class LightCalibration
{
    /// <param name="SpinProp">A long stock object (a bench, a cart): it shows which way it turns.</param>
    /// <param name="BobProp">A small stock object for the bounce and the wobble (BfVietnam's radio plays a sound).</param>
    public sealed record AnimOptions(string BaseRfa, string Name, string OutputDir, Site Site, bool Bf1942,
                                     string SpinProp, string BobProp, float BobLift);

    public sealed record AnimObject(string Id, string Template, int X, int Y, int Z, string Expect);

    public sealed record AnimManifest(string Level, string BaseLevel, string Game, float[] Viewer, List<AnimObject> Objects, List<string> Notes);

    public static AnimManifest BuildAnimationLevel(AnimOptions o)
    {
        var copy = LevelCopy.CopyArchive(o.BaseRfa, o.Name, o.OutputDir);
        try { return BuildAnimationInto(o, copy); }
        catch { try { File.Delete(copy.Destination); } catch { } throw; }
    }

    /// <summary>The level-local objects script: every test template. Exposed for the tests.</summary>
    public static string AnimationTemplates(bool bf1942, string spinProp, string bobProp, float bobLift)
    {
        var sb = new StringBuilder();
        // BF1942's retail scripts say setMaxSpeed, setHasCollisionPhysics; BfVietnam's own say maxSpeed and
        // hasCollisionPhysics, the only spellings in its exe's command table.
        string Cmd(string name) => "ObjectTemplate." + (bf1942 ? "set" + char.ToUpperInvariant(name[0]) + name[1..] : name);
        void L(string s) => sb.Append(s).Append("\r\n");
        void Bundle(string name)
        {
            L($"ObjectTemplate.create Bundle {name}");
            L($"{Cmd("hasCollisionPhysics")} 0");
        }
        // One RotationalBundle, as the windmill writes them: no stops, the pivot at its origin, a top speed above the
        // spin, and an acceleration that reaches the spin in a second - proportional on every bundle, so stacked spins
        // keep their ratio while they wind up.
        void Spin(string name, double x, double y, double z)
        {
            L($"ObjectTemplate.create RotationalBundle {name}");
            L($"{Cmd("hasCollisionPhysics")} 0");
            L($"{Cmd("minRotation")} 0/0/0");
            L($"{Cmd("maxRotation")} 0/0/0");
            L($"{Cmd("pivotPosition")} 0/0/0");
            L($"{Cmd("maxSpeed")} {F(2 * x)}/{F(2 * y)}/{F(2 * z)}");
            L($"{Cmd("acceleration")} {F(Math.Abs(x))}/{F(Math.Abs(y))}/{F(Math.Abs(z))}");
            L($"{Cmd("continousRotationSpeed")} {F(x)}/{F(y)}/{F(z)}");
        }
        void Child(string template, string pos = "0/0/0", string? rot = null)
        {
            L($"ObjectTemplate.addTemplate {template}");
            L($"ObjectTemplate.setPosition {pos}");
            if (rot is not null) L($"ObjectTemplate.setRotation {rot}");
        }

        L("rem RefractorForge animation test: spins, and spins stacked into a bounce and a wobble.");
        L("");
        // A-C: one spin each, on the X, Y and Z component, turning about a point 1.5 m up so it clears the ground.
        string[] axis = { "x", "y", "z" };
        for (int i = 0; i < 3; i++)
        {
            string root = $"rfanim_spin{axis[i]}", rb = root + "_rb";
            Bundle(root); Child(rb, "0/1.5/0"); L("");
            Spin(rb, i == 0 ? 45 : 0, i == 1 ? 45 : 0, i == 2 ? 45 : 0); Child(spinProp, "0/-0.4/0"); L("");
        }
        // D, E: the bounce, on the Y (pitch) and on the Z (roll) component. Arms of 0.15 m: 0.3 m up and down, every
        // 2 seconds. The centre stands bobLift up, so the prop's lowest point stays above the ground.
        const double w = 180, r = 0.15;
        foreach (var c in new[] { "y", "z" })
        {
            string root = $"rfanim_bounce{c}";
            (double, double, double) V(double s) => c == "y" ? (0, s, 0) : (0, 0, s);
            Bundle(root); Child(root + "_a", $"0/{F(bobLift)}/0"); L("");
            var a = V(w); Spin(root + "_a", a.Item1, a.Item2, a.Item3); Child(root + "_b", $"0/{F(r)}/0"); L("");
            var b = V(-2 * w); Spin(root + "_b", b.Item1, b.Item2, b.Item3); Child(root + "_c", $"0/{F(r)}/0"); L("");
            var cc = V(w); Spin(root + "_c", cc.Item1, cc.Item2, cc.Item3); Child(bobProp); L("");
        }
        // F: the wobble - spin about the vertical, a plain bundle tilted 15 degrees, the opposite spin inside it.
        Bundle("rfanim_wobble"); Child("rfanim_wobble_a"); L("");
        Spin("rfanim_wobble_a", 120, 0, 0); Child("rfanim_wobble_t", "0/0/0", "0/15/0"); L("");
        Bundle("rfanim_wobble_t"); Child("rfanim_wobble_b"); L("");
        Spin("rfanim_wobble_b", -120, 0, 0); Child(bobProp, $"0/{F(bobLift * 0.3f)}/0"); L("");
        return sb.ToString();
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static AnimManifest BuildAnimationInto(AnimOptions o, LevelCopy.Result copy)
    {
        var arc = new RefractorFlatArchive(copy.Destination);
        string prefix = LevelSaver.ArchivePrefix(arc);
        var repl = new Dictionary<string, byte[]>(RefractorFlatArchive.NameComparer);
        var notes = new List<string>(copy.Notes);
        var latin = Encoding.Latin1;
        byte[]? Read(string rel) => arc.TryGetEntry(prefix + rel, out var e) ? arc.Read(e) : null;
        byte[] Need(string rel) => Read(rel) ?? throw new InvalidDataException($"{Path.GetFileName(o.BaseRfa)} has no {rel}.");
        string[] Lines(string rel) => latin.GetString(Need(rel)).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        void Put(string rel, byte[] bytes) => repl[prefix + rel] = bytes;
        void PutText(string rel, IEnumerable<string> lines) => Put(rel, latin.GetBytes(string.Join("\r\n", lines) + "\r\n"));

        var cfg = TerrainConfig.Parse(Lines("Init/Terrain.con"));
        var hm = Heightmap.FromBytes(Need("Heightmap.raw"), cfg.MaterialSize, cfg.MaterialSize);
        float spacing = cfg.HorizontalSpacing;
        float Ground(float wx, float wz)
        {
            float fx = Math.Clamp(wx / spacing, 0, hm.Width - 1.001f), fz = Math.Clamp(wz / spacing, 0, hm.Height - 1.001f);
            int ix = (int)fx, iz = (int)fz; float tx = fx - ix, tz = fz - iz;
            float h00 = cfg.HeightToMeters(hm[ix, iz]), h10 = cfg.HeightToMeters(hm[ix + 1, iz]);
            float h01 = cfg.HeightToMeters(hm[ix, iz + 1]), h11 = cfg.HeightToMeters(hm[ix + 1, iz + 1]);
            return (h00 * (1 - tx) + h10 * tx) * (1 - tz) + (h01 * (1 - tx) + h11 * tx) * tz;
        }

        // The row: six objects 5 m apart, 12 m north of the spawn, on the calibration levels' proven flat dry ground.
        var site = o.Site;
        int rowZ = site.ViewerZ + 12;
        int[] xs = { site.CentreX - 13, site.CentreX - 8, site.CentreX - 3, site.CentreX + 3, site.CentreX + 8, site.CentreX + 13 };
        float lo = float.MaxValue, hi = float.MinValue;
        for (float z = site.ViewerZ - 4; z <= rowZ + 4; z += 1f)
            for (float x = xs[0] - 4; x <= xs[^1] + 4; x += 1f) { float g = Ground(x, z); lo = Math.Min(lo, g); hi = Math.Max(hi, g); }
        if (lo < cfg.WaterLevel + 0.5f) throw new InvalidDataException($"The site is under water ({lo:0.0} m).");
        if (hi - lo > 2.5f) throw new InvalidDataException($"The site is not level: {lo:0.0} to {hi:0.0} m.");
        int y0 = (int)MathF.Ceiling(hi);

        if (Read("Objects/objects.con") is not null)
            throw new InvalidDataException("The base level already has its own Objects/objects.con - pick a base without level-local objects.");
        string templates = AnimationTemplates(o.Bf1942, o.SpinProp, o.BobProp, o.BobLift);
        Put("Objects/rf_anim/Objects.con", latin.GetBytes(templates));
        Put("Objects/rf_anim/rf_anim.con", latin.GetBytes("run Objects\r\n"));
        Put("Objects/objects.con", latin.GetBytes("run rf_anim/rf_anim\r\n"));

        var objects = new List<AnimObject>
        {
            new("A", "rfanim_spinx", xs[0], y0, rowZ, $"{o.SpinProp} turning on the X component of the speed (45 deg/s) - expected: about the VERTICAL (yaw), like a turntable"),
            new("B", "rfanim_spiny", xs[1], y0, rowZ, $"{o.SpinProp} on the Y component - expected: tumbling end over end (pitch, about the east-west axis)"),
            new("C", "rfanim_spinz", xs[2], y0, rowZ, $"{o.SpinProp} on the Z component - expected: rolling (about the north-south axis, the one you look along)"),
            new("D", "rfanim_bouncey", xs[3], y0, rowZ, $"{o.BobProp} BOUNCE built on the Y component - expected: straight up and down, 0.6 m in all, every 2 s, never turning"),
            new("E", "rfanim_bouncez", xs[4], y0, rowZ, $"{o.BobProp} BOUNCE built on the Z component - expected: the same as D"),
            new("F", "rfanim_wobble", xs[5], y0, rowZ, $"{o.BobProp} WOBBLE - expected: leaning 15 deg, the lean going round every 3 s, while it keeps facing one way"),
        };
        var so = new StaticObjectsFile();
        foreach (var a in objects) so.Objects.Add(new StaticObject(a.Template) { Position = new Vec3(a.X, a.Y, a.Z), Rotation = new Vec3(0, 0, 0) });
        Put("StaticObjects.con", LevelSaver.SerializeStaticObjects(so));
        notes.Add("Every retail static object was taken out so nothing stands between the spawn and the row.");

        var initText = DecalObject.PatchInitCon(string.Join("\r\n", Lines("Init.con")), o.Name, o.Bf1942 ? "bf1942" : "BfVietnam");
        Put("Init.con", latin.GetBytes(initText));

        // Both teams' main-base spawns on a line in front of the row, facing it (north).
        float[] viewer = { site.CentreX, Ground(site.CentreX, site.ViewerZ), site.ViewerZ };
        foreach (var mode in new[] { "Conquest" })
        {
            if (Read($"{mode}/SoldierSpawns.con") is null) continue;
            var groups = MainBaseGroups(Lines($"{mode}/ControlPointTemplates.con"));
            var names = SpawnNames(Lines($"{mode}/SoldierSpawnTemplates.con"));
            var spawns = Lines($"{mode}/SoldierSpawns.con").ToList();
            int moved = 0;
            foreach (var (team, group) in groups)
            {
                var mine = names.Where(kv => kv.Value == group).Select(kv => kv.Key).ToList();
                for (int i = 0; i < mine.Count; i++)
                {
                    float x = site.CentreX + (i - (mine.Count - 1) * 0.5f) * 2.5f;
                    float z = site.ViewerZ - (team == 1 ? 3f : 0f);
                    if (MoveObject(spawns, mine[i], $"{F(x)}/{F(Ground(x, z) + 0.1f)}/{F(z)}", "0/0/0")) moved++;
                }
            }
            PutText($"{mode}/SoldierSpawns.con", spawns);
            notes.Add($"{mode}: moved {moved} main-base spawn points in front of the row.");
        }

        // No grass in front of the row.
        if (Read("growth/UnderGrowthMap.raw") is { } under && Read("growth/underGrowth.wst") is { } wst)
        {
            int side = (int)Math.Round(Math.Sqrt(under.Length));
            var palette = FoliagePalette.Parse(latin.GetString(wst).TrimStart());
            int bare = -1;
            foreach (int cand in new[] { 15, 7, 0, 14, 13, 12 })
                if ((palette.SlotForIndex(cand)?.Types.Count ?? 0) == 0) { bare = cand; break; }
            if (side * side == under.Length && bare >= 0)
            {
                var map = (byte[])under.Clone();
                float perM = side / (float)cfg.WorldSize;
                for (int z = (int)((site.ViewerZ - 6) * perM); z <= (int)((rowZ + 6) * perM); z++)
                    for (int x = (int)((xs[0] - 6) * perM); x <= (int)((xs[^1] + 6) * perM); x++)
                        if (x >= 0 && z >= 0 && x < side && z < side) map[z * side + x] = (byte)bare;
                Put("growth/UnderGrowthMap.raw", map);
                notes.Add($"Undergrowth cleared round the row (index {bare}).");
            }
        }

        RefractorFlatArchive.RepackToFile(copy.Destination, arc, repl, (Func<string, bool>?)null);
        return new AnimManifest(o.Name, Path.GetFileNameWithoutExtension(o.BaseRfa), o.Bf1942 ? "bf1942" : "BfVietnam", viewer, objects, notes);
    }
}
