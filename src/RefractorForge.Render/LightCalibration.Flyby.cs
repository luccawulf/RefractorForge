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
/// The FLYBY test level: which of the game's planes and helicopters fly a sensible flyby with their controls held
/// (<see cref="Flyby"/>), and what the settings do. Only Ia Drang Lake's MiG21 is known to work - this level is how
/// the rest are found out. Every flyby launches at the same moment and again every minute, so they can be compared
/// side by side: the planes in a row on one side of the spawn, the helicopters on the other, all flying the same way
/// past it. The level is written through the editor's own gameplay writer and team-copy appender, so it also proves
/// what a save from the editor writes.
/// </summary>
public static partial class LightCalibration
{
    /// <param name="ObjectsRfa">The game's objects archive the vehicles are read from.</param>
    /// <param name="Planes">Each plane flyby, in row order from the spawn outwards.</param>
    /// <param name="Helicopters">Each helicopter flyby, likewise on the other side (BfVietnam only).</param>
    public sealed record FlybyOptions(string BaseRfa, string Name, string OutputDir, Site Site, bool Bf1942, string ObjectsRfa,
                                      IReadOnlyList<FlybyTest> Planes, IReadOnlyList<FlybyTest> Helicopters, bool KeepStatics = false,
                                      float Spacing = 45f, float Height = 40f, bool Calibration = false);

    /// <summary>A calibration list: one flyby per line, "id vehicle settings-key [climb]" (# comments).</summary>
    public static List<FlybyTest> ReadCalibrationList(string path)
    {
        var list = new List<FlybyTest>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 3) continue;
            float climb = p.Length > 3 && float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 0f;
            // Anything after the climb is "property=value" each: an extra engine line (torque=700), a line on the root
            // (root.damageForBeingOutSideWorld=0), the spawner's start delay (start=30) or a fixed spot (at=1800,1700,
            // in bounds or not) - raw overrides for tests.
            var kvs = p.Skip(4).Select(kv => kv.Split('=', 2)).Where(kv => kv.Length == 2).ToList();
            string Lines(IEnumerable<string[]> s) => string.Join(";", s.Select(kv => $"ObjectTemplate.{kv[0]} {kv[1]}"));
            string extra = Lines(kvs.Where(kv => kv[0] is not ("start" or "at") && !kv[0].StartsWith("root.")));
            string root = Lines(kvs.Where(kv => kv[0].StartsWith("root.")).Select(kv => new[] { kv[0]["root.".Length..], kv[1] }));
            int start = kvs.FirstOrDefault(kv => kv[0] == "start") is { } st ? int.Parse(st[1], CultureInfo.InvariantCulture) : 0;
            (float X, float Z)? at = kvs.FirstOrDefault(kv => kv[0] == "at") is { } a && a[1].Split(',') is { Length: 2 } xz
                ? (float.Parse(xz[0], CultureInfo.InvariantCulture), float.Parse(xz[1], CultureInfo.InvariantCulture)) : null;
            // A row with overrides needs a copy of its own: the copy's name is hashed from the settings, so it gets its
            // thrust nudged by a step the key keeps (FlybySettings.F writes 3 decimals). A smaller nudge (0.0001, before
            // 2026-12-01) rounded away, and runs K and R flew one shared copy for every override row.
            var s = FlybySettings.Parse(p[2].Replace(',', ' '));
            if (extra.Length > 0 || root.Length > 0) s = s with { Thrust = s.Thrust + 0.001f * (list.Count + 1) };
            list.Add(new FlybyTest(p[0], p[1], s, climb, string.Join(" ", p.Skip(2)), StartDelay: start, RootExtra: root, EngineExtra: extra, At: at));
        }
        return list;
    }

    /// <param name="Climb">Degrees the nose starts above the horizon (Ia Drang Lake: 17.33).</param>
    public sealed record FlybyTest(string Id, string Vehicle, FlybySettings Settings, float Climb = 0f, string What = "",
                                   bool ChildrenFirst = false, bool Retail = false, int StartDelay = 30, bool SlowSpool = false,
                                   string RootExtra = "", string EngineExtra = "", (float X, float Z)? At = null);

    /// <summary>Ia Drang Lake's own lines, which change the stock MiG21 itself (the control for a test of the copies).</summary>
    public const string IaDrangRetailLines =
        "rem EndOfFile\r\n\r\nObjectTemplate.active MiG21_BodyWing\r\nObjectTemplate.wingLift 1\r\n\r\n"
        + "ObjectTemplate.active MiG21_Engine\r\nObjectTemplate.minRotation 0/0/5000\r\nObjectTemplate.maxRotation 0/0/5000\r\n"
        + "ObjectTemplate.maxSpeed 0/0/1000\r\nObjectTemplate.acceleration 0/0/1500\r\nObjectTemplate.engineType c_ETRocket\r\n"
        + "ObjectTemplate.torque 500\r\nObjectTemplate.differential 58\r\n";

    /// <summary>The spawn test: Ia Drang Lake's recipe as retail spawns it (at round start, nose 17 deg up) and with one
    /// of those changed, and the copies spawned the retail way.</summary>
    public static List<FlybyTest> SpawnConditionFlybys()
    {
        var plane = FlybySettings.For(FlybyKind.Plane);
        return new List<FlybyTest>
        {
            new("D1", "MiG21", plane, 17.33f, "retail lines, round start, nose up (Ia Drang Lake exactly)", Retail: true, StartDelay: 0),
            new("D2", "MiG21", plane, 0f, "retail lines, round start, level", Retail: true, StartDelay: 0),
            new("D3", "MiG21", plane, 17.33f, "retail lines, 30 s in, nose up", Retail: true, StartDelay: 30),
            new("D4", "MiG21", plane, 17.33f, "copy (root first), round start, nose up", StartDelay: 0),
            new("D5", "MiG21", plane with { Thrust = 1.001f }, 17.33f, "copy (children first), round start, nose up", ChildrenFirst: true, StartDelay: 0),
        };
    }

    /// <summary>The spool test: copies spawned during the round, their engine wound up at once or as slowly as Ia Drang
    /// Lake's, high enough that nothing crashes while it is watched.</summary>
    public static List<FlybyTest> SpoolFlybys()
    {
        var plane = FlybySettings.For(FlybyKind.Plane);
        return new List<FlybyTest>
        {
            new("E1", "MiG21", plane, 0f, "instant spool, first spawn 30 s in", StartDelay: 30),
            new("E2", "MiG21", plane, 0f, "instant spool, round start", StartDelay: 0),
            new("E3", "MiG21", plane with { Thrust = 1.002f }, 0f, "Ia Drang spool, first spawn 30 s in", StartDelay: 30, SlowSpool: true),
            new("E4", "MiG21", plane with { Thrust = 1.002f }, 0f, "Ia Drang spool, round start", StartDelay: 0, SlowSpool: true),
        };
    }

    /// <summary>The engine-start test: copies spawned during the round with startEngines on the root or on the engine.</summary>
    public static List<FlybyTest> StartEnginesFlybys()
    {
        var plane = FlybySettings.For(FlybyKind.Plane);
        return new List<FlybyTest>
        {
            new("F1", "MiG21", plane with { Thrust = 1.003f }, 17.33f, "startEngines 1 on the root, 30 s in", StartDelay: 30, RootExtra: "ObjectTemplate.startEngines 1"),
            new("F2", "MiG21", plane with { Thrust = 1.004f }, 17.33f, "startEngines 1 on the engine, 30 s in", StartDelay: 30, EngineExtra: "ObjectTemplate.startEngines 1"),
            new("F3", "MiG21", plane, 17.33f, "neither, 30 s in", StartDelay: 30),
            new("F4", "MiG21", plane with { Thrust = 1.003f }, 17.33f, "startEngines 1 on the root, round start", StartDelay: 0, RootExtra: "ObjectTemplate.startEngines 1"),
        };
    }

    /// <summary>The in-bounds test: planes and helicopters spawned during the round and at its start, all in bounds.</summary>
    public static (List<FlybyTest> Planes, List<FlybyTest> Helicopters) InBoundsFlybys()
    {
        var plane = FlybySettings.For(FlybyKind.Plane);
        var heli = FlybySettings.For(FlybyKind.Helicopter);
        return (new List<FlybyTest>
        {
            new("G1", "MiG21", plane, 17.33f, "copy, 30 s in", StartDelay: 30),
            new("G2", "MiG21", plane, 17.33f, "copy, round start", StartDelay: 0),
            new("G3", "F4Phantom", plane, 17.33f, "copy, 30 s in", StartDelay: 30),
        }, new List<FlybyTest>
        {
            new("G4", "UH1Transport", heli, 0f, "30 s in", StartDelay: 30),
            new("G5", "UH1Transport", heli, 0f, "round start", StartDelay: 0),
            new("G6", "Cobra", heli, 0f, "30 s in", StartDelay: 30),
        });
    }

    /// <summary>The helicopter test: the rotor engine a rocket pointing up - level (it should hover), tilted nose down
    /// (it should fly along), a Cobra, and a turn each way from the tail rocket.</summary>
    public static List<FlybyTest> HelicopterRocketFlybys()
    {
        var h = FlybySettings.For(FlybyKind.Helicopter);
        return new List<FlybyTest>
        {
            new("H1", "UH1Transport", h, 0f, "lift 1.0, level - should hover", StartDelay: 0),
            new("H2", "UH1Transport", h, -10f, "lift 1.0, nose 10 deg down", StartDelay: 0),
            new("H3", "UH1Transport", h with { Lift = 1.05f }, -15f, "lift 1.05, nose 15 deg down, 30 s in", StartDelay: 30),
            new("H4", "Cobra", h, -10f, "lift 1.0, nose 10 deg down, 30 s in", StartDelay: 30),
            new("H5", "UH1Transport", h with { Turn = 0.5f }, -10f, "tail rocket +0.5", StartDelay: 0),
            new("H6", "UH1Transport", h with { Turn = -0.5f }, -10f, "tail rocket -0.5", StartDelay: 0),
        };
    }

    /// <summary>The helicopter turn test: the default tilt, the tail rocket pushing each way, and other helicopters.</summary>
    public static List<FlybyTest> HelicopterTurnFlybys()
    {
        var h = FlybySettings.For(FlybyKind.Helicopter);
        return new List<FlybyTest>
        {
            new("T1", "UH1Transport", h, 0f, "default: lift 1, nose 15 deg down", StartDelay: 0),
            new("T2", "UH1Transport", h with { Turn = 0.5f }, 0f, "tail rocket +0.5", StartDelay: 0),
            new("T3", "UH1Transport", h with { Turn = -0.5f }, 0f, "tail rocket -0.5", StartDelay: 0),
            new("T4", "UH1Transport", h with { Turn = 1f }, 0f, "tail rocket +1", StartDelay: 0),
            new("T5", "Cobra", h, 0f, "default", StartDelay: 0),
            new("T6", "Chinook", h, 0f, "default", StartDelay: 0),
        };
    }

    /// <summary>The copy test: the same MiG21 flyby three ways, side by side.</summary>
    public static List<FlybyTest> CopyOrderFlybys()
    {
        var plane = FlybySettings.For(FlybyKind.Plane);
        return new List<FlybyTest>
        {
            new("A", "MiG21", plane, 0f, "copy, root first"),
            new("B", "MiG21", plane with { Thrust = 1.001f }, 0f, "copy, children first", ChildrenFirst: true),
            new("C", "MiG21", plane, 0f, "Ia Drang Lake's own lines on the stock MiG21", Retail: true),
        };
    }

    public sealed record FlybyObject(string Id, string Vehicle, string Copy, int X, int Y, int Z, float Heading, string Expect);

    public sealed record FlybyManifest(string Level, string BaseLevel, string Game, float[] Viewer, List<FlybyObject> Flybys, List<string> Notes);

    /// <summary>The BfVietnam set: every plane and helicopter with its MEASURED preset (FlybyPresets) - what the editor
    /// gives it - and a MiG21 turning right, so the game can be checked against the editor's blue lines.</summary>
    public static (List<FlybyTest> Planes, List<FlybyTest> Helicopters) BfVietnamFlybys()
    {
        FlybyTest T(string id, string vehicle, FlybyKind kind, float turn = 0f, string what = "")
        {
            var p = FlybyPresets.For(vehicle, kind);
            return new FlybyTest(id, vehicle, p.Settings with { Turn = turn }, p.StartPitch == 0 ? 0f : -p.StartPitch, what.Length > 0 ? what : p.Note);
        }
        var planes = new List<FlybyTest>
        {
            T("P1", "MiG21", FlybyKind.Plane), T("P2", "Mig17", FlybyKind.Plane), T("P3", "F4Phantom", FlybyKind.Plane),
            T("P4", "A1Skyraider", FlybyKind.Plane), T("P5", "Corsair", FlybyKind.Plane), T("P6", "AC-47", FlybyKind.Plane),
            T("P7", "MiG21", FlybyKind.Plane, 0.3f, "turning right, rudder 0.3 (about 7 deg a second)"),
        };
        var helis = new List<FlybyTest>
        {
            T("H1", "UH1Transport", FlybyKind.Helicopter), T("H2", "Cobra", FlybyKind.Helicopter), T("H3", "OH-6", FlybyKind.Helicopter),
            T("H4", "Mi8", FlybyKind.Helicopter), T("H5", "KA-25", FlybyKind.Helicopter), T("H6", "Chinook", FlybyKind.Helicopter),
        };
        return (planes, helis);
    }

    /// <summary>The BF1942 set: every stock plane with the MiG21's recipe, and a turn.</summary>
    public static List<FlybyTest> Bf1942Flybys()
    {
        var plane = FlybySettings.For(FlybyKind.Plane);
        var list = new List<FlybyTest>();
        int i = 1;
        foreach (var v in new[] { "Spitfire", "BF109", "Yak9", "Zero", "Mustang", "Corsair", "Stuka", "SBD", "AichiVal", "Ilyushin", "B17" })
            list.Add(new FlybyTest("P" + i++, v, plane));
        // The MiG21's rocket on a WWII fighter may be far too strong: a third of it, and a turn, at the end of the row.
        list.Add(new FlybyTest("P" + i++, "Spitfire", plane with { Thrust = 0.3f }, 0f, "a third of the thrust"));
        list.Add(new FlybyTest("P" + i, "Spitfire", plane with { Turn = 0.3f }, 0f, "rudder 30 % right"));
        return list;
    }

    /// <summary>Every object template the archive's scripts define, for <see cref="Flyby.Build"/>.</summary>
    public static ObjectTemplateIndex IndexArchive(string rfa)
    {
        var arc = new RefractorFlatArchive(rfa);
        return ObjectTemplateIndex.Build(arc.Entries
            .Where(e => e.Name.EndsWith(".con", StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => (e.Name, Encoding.Latin1.GetString(arc.Read(e)))));
    }

    public static FlybyManifest BuildFlybyLevel(FlybyOptions o)
    {
        var copy = LevelCopy.CopyArchive(o.BaseRfa, o.Name, o.OutputDir);
        try { return BuildFlybyInto(o, copy); }
        catch { try { File.Delete(copy.Destination); } catch { } throw; }
    }

    private static FlybyManifest BuildFlybyInto(FlybyOptions o, LevelCopy.Result copy)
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
        float ws = cfg.WorldSize;

        // Every flyby spawns IN BOUNDS: inside the combat area and not over deathMaterial (material 7). Measured on the
        // dedicated server: a plane spawned out of bounds only gets its engine at round start - every later pass falls
        // out of the sky (Ia Drang Lake's MiG21 spawns over playable ground). So the spawners take the in-bounds points of
        // a 45 m lattice nearest the viewing spot, all flying the same way, toward the middle of the map.
        var site = o.Site;
        int dir = site.ViewerZ < ws / 2 ? 1 : -1;
        float heading = dir > 0 ? 0f : 180f;
        var matBytes = Read("MaterialMap.raw");
        var mat = matBytes is not null && matBytes.Length == cfg.MaterialSize * cfg.MaterialSize
            ? MaterialMap.FromBytes(matBytes, cfg.MaterialSize, cfg.MaterialSize) : null;
        var area = RefractorForge.Formats.Validation.CombatArea.FromInitCon(Lines("Init.con"))
                   ?? RefractorForge.Formats.Validation.CombatArea.Whole(ws);
        bool InBounds(float x, float z) => area.Contains(x, z) && (mat is null || !DeathMaterial.IsDeath(mat, cfg, x, z));
        var free = new List<(float X, float Z)>();
        for (float z = 60; z < ws - 60; z += o.Spacing)
            for (float x = 60; x < ws - 60; x += o.Spacing)
            {
                if (!InBounds(x, z) || !InBounds(x + 25, z) || !InBounds(x - 25, z) || !InBounds(x, z + 25) || !InBounds(x, z - 25)) continue;
                if (MathF.Abs(x - site.CentreX) < 40 && MathF.Abs(z - site.ViewerZ) < 40) continue;   // not on top of the viewer
                free.Add((x, z));
            }
        free.Sort((a, b) => ((a.X - site.CentreX) * (a.X - site.CentreX) + (a.Z - site.ViewerZ) * (a.Z - site.ViewerZ))
                             .CompareTo((b.X - site.CentreX) * (b.X - site.CentreX) + (b.Z - site.ViewerZ) * (b.Z - site.ViewerZ)));
        // Calibration: each flyby in a lane of its own, the lanes taken from the end the flights start from, so each has
        // the in-bounds ground ahead of it and nothing in front.
        if (o.Calibration)
        {
            var lanes = free.GroupBy(f => f.X).Select(g => dir < 0 ? g.MaxBy(f => f.Z) : g.MinBy(f => f.Z)).ToList();
            lanes.Sort((a, b) => a.X.CompareTo(b.X));
            free = lanes;
        }

        var index = IndexArchive(o.ObjectsRfa);
        var spawns = new List<VehicleSpawnDef>();
        var additions = new List<GameplayAddition>();
        bool retail = false;
        var made = new List<FlybyObject>();
        void Row(IReadOnlyList<FlybyTest> tests, float startBack, float height, int side)
        {
            if (tests.Count == 0) return;
            for (int i = 0; i < tests.Count; i++)
            {
                var t = tests[i];
                var r = Flyby.Build(index, t.Vehicle, t.Settings, o.Bf1942, t.ChildrenFirst, t.SlowSpool,
                                    t.RootExtra.Length > 0 ? t.RootExtra.Split(';') : null, t.EngineExtra.Length > 0 ? t.EngineExtra.Split(';') : null);
                if (r is null) { notes.Add($"{t.Id}: {t.Vehicle} is not in {Path.GetFileName(o.ObjectsRfa)} as a plane or helicopter - left out."); continue; }
                if (t.Retail) { r = r with { CopyName = t.Vehicle }; retail = true; }
                foreach (var n in r.Notes) notes.Add($"{t.Id}: {n}");
                // Planes take the spots east of the viewer, helicopters west: their lanes (all flying the same way) never
                // cross, so a fast plane never runs into a slow helicopter ahead of it.
                float x, z;
                if (t.At is { } at) (x, z) = at;   // a fixed spot, in bounds or not (the out-of-bounds tests)
                else
                {
                    int k = o.Calibration ? (free.Count > 0 ? 0 : -1)
                          : free.FindIndex(f => Math.Sign(f.X - site.CentreX) == side && MathF.Abs(f.X - site.CentreX) >= 20f);
                    if (k < 0) throw new InvalidDataException($"Not enough in-bounds ground {(side > 0 ? "east" : "west")} of the viewer for {t.Id}.");
                    (x, z) = free[k];
                    free.RemoveAt(k);
                }
                float y = MathF.Round(Math.Max(Ground(x, z), cfg.WaterLevel) + height);
                string name = $"rfflyby_{t.Id.ToLowerInvariant()}";
                var v = Flyby.AsFlyby(new VehicleSpawnDef(name, new Vec3(x, y, z), new Vec3(heading, Flyby.SpawnPitch(r.Kind, t.Settings) ?? (t.Climb == 0 ? 0f : -t.Climb), 0), r.CopyName, 0, Team: 1), r.CopyName)
                        with { SpawnDelayAtStart = t.StartDelay };   // otherwise Ia Drang Lake's timing (AsFlyby)
                spawns.Add(v);
                if (!t.Retail && !additions.Any(a => a.Marker == r.Marker)) additions.Add(r.Addition);
                made.Add(new FlybyObject(t.Id, r.Vehicle, r.CopyName, (int)x, (int)y, (int)z, heading,
                    $"{r.Vehicle} {r.Kind.ToString().ToLowerInvariant()}, {t.Settings.Key}{(t.Climb != 0 ? $", nose {t.Climb:0.#} deg up" : "")}"
                    + (t.What.Length > 0 ? " - " + t.What : "")));
            }
        }
        Row(o.Planes, 250f, o.Height, +1);
        Row(o.Helicopters, 80f, o.Height, -1);

        // Through the editor's own writers: the spawns appended to the base level's, a template for each new spawner
        // with its own timing, and each copy once behind its marker.
        const string mode = "Conquest";
        var gp = GameplayObjects.Parse(null, null, Lines($"{mode}/ObjectSpawns.con"), Lines($"{mode}/ObjectSpawnTemplates.con"), null);
        var all = gp.VehicleSpawns.Concat(spawns).ToList();
        string spawnText = latin.GetString(Need($"{mode}/ObjectSpawns.con")).TrimEnd() + ConLines.NewLine + ConLines.NewLine
                           + GameplayWriter.BuildObjectSpawns(spawns);
        Put($"{mode}/ObjectSpawns.con", latin.GetBytes(spawnText));
        var tmpl = GameplayWriter.AppendMissingSpawnerTemplates(Lines($"{mode}/ObjectSpawnTemplates.con"), all);
        var tmplText = TeamVehicleCopy.AppendAdditions(tmpl, additions, "ObjectSpawnTemplates.con");
        if (retail) tmplText = tmplText.TrimEnd() + ConLines.NewLine + ConLines.NewLine + IaDrangRetailLines;
        Put($"{mode}/ObjectSpawnTemplates.con", latin.GetBytes(tmplText));
        notes.Add($"{mode}: {spawns.Count} flyby spawners, {additions.Count} vehicle copies; all in bounds; each launches at round start (or its StartDelay) and again 50-60 s after it is gone (45 s after it leaves).");

        // A clear sky: every retail static object out.
        if (!o.KeepStatics)
        {
            Put("StaticObjects.con", LevelSaver.SerializeStaticObjects(new StaticObjectsFile()));
            notes.Add("Every retail static object was taken out so nothing stands in the flight paths.");
        }
        var initText = DecalObject.PatchInitCon(string.Join("\r\n", Lines("Init.con")), o.Name, o.Bf1942 ? "bf1942" : "BfVietnam");
        Put("Init.con", latin.GetBytes(initText));

        // Both teams' main-base spawns at the viewing spot, facing the way the flybys go.
        float[] viewer = { site.CentreX, Ground(site.CentreX, site.ViewerZ), site.ViewerZ };
        if (Read($"{mode}/SoldierSpawns.con") is not null)
        {
            var groups = MainBaseGroups(Lines($"{mode}/ControlPointTemplates.con"));
            var names = SpawnNames(Lines($"{mode}/SoldierSpawnTemplates.con"));
            var soldier = Lines($"{mode}/SoldierSpawns.con").ToList();
            int moved = 0;
            foreach (var (team, group) in groups)
            {
                var mine = names.Where(kv => kv.Value == group).Select(kv => kv.Key).ToList();
                for (int i = 0; i < mine.Count; i++)
                {
                    float x = site.CentreX + (i - (mine.Count - 1) * 0.5f) * 2.5f;
                    float z = site.ViewerZ - dir * (team == 1 ? 3f : 0f);
                    if (MoveObject(soldier, mine[i], $"{F(x)}/{F(Ground(x, z) + 0.1f)}/{F(z)}", $"{F(heading)}/0/0")) moved++;
                }
            }
            PutText($"{mode}/SoldierSpawns.con", soldier);
            notes.Add($"{mode}: moved {moved} main-base spawn points to the viewing spot, facing {(dir > 0 ? "north" : "south")}.");
        }

        RefractorFlatArchive.RepackToFile(copy.Destination, arc, repl, (Func<string, bool>?)null);
        return new FlybyManifest(o.Name, Path.GetFileNameWithoutExtension(o.BaseRfa), o.Bf1942 ? "bf1942" : "BfVietnam", viewer, made, notes);
    }
}
