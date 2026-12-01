using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RefractorForge.Formats.Con;

/// <summary>What flies a flyby: a plane (thrust engines and wings) or a helicopter (rotor engines that lift, pitch and
/// turn it).</summary>
public enum FlybyKind { Plane, Helicopter }

/// <summary>How a flyby vehicle's controls are locked. Each control is held where a pilot would hold it - there is no
/// pilot, so nothing ever moves it again. The path is therefore a straight line, or a steady turn when
/// <see cref="Turn"/> is set; it cannot follow waypoints.</summary>
/// <param name="Thrust">Plane: a multiple of Ia Drang Lake's MiG21 rocket thrust, which is scaled by the plane's mass.</param>
/// <param name="Lift">Plane: the main wing's lift as a share of the stock lift (Ia Drang Lake: 8 to 1, 0.125).
/// Helicopter: how much of its weight the rotor holds up, 1 keeping its height (measured: level, it hovers).</param>
/// <param name="Turn">-1 (hard left) to 1 (hard right): the rudder held over (a plane); a helicopter's tail rocket,
/// which did not turn it on the first try.</param>
/// <param name="NoseDown">Helicopter: degrees it flies nose down - the spawner's pitch. Nothing levels it with nobody
/// aboard, so the tilt stays and carries it along; the rotor pushes 1/cos(tilt) harder so it keeps its height.</param>
public sealed record FlybySettings(float Thrust = 1f, float Lift = 0.125f, float Turn = 0f, float NoseDown = 0f, bool AllWings = false)
{
    /// <summary>Ia Drang Lake's recipe for a plane; a gentle forward tilt for a helicopter.</summary>
    public static FlybySettings For(FlybyKind kind) => kind == FlybyKind.Helicopter ? new(1f, 1f, 0f, 15f) : new();

    /// <summary>The settings as the manifest writes them - and what the copy's name is hashed from.</summary>
    public string Key => $"thrust={F(Thrust)} lift={F(Lift)} turn={F(Turn)} nose={F(NoseDown)}" + (AllWings ? " allwings=1" : "");

    public static FlybySettings Parse(string key)
    {
        float thrust = 1f, lift = 0.125f, turn = 0f, nose = 0f; bool all = false;
        foreach (var tok in key.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = tok.IndexOf('=');
            if (eq <= 0 || !float.TryParse(tok[(eq + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
            switch (tok[..eq].ToLowerInvariant())
            {
                case "thrust": thrust = v; break;
                case "lift": lift = v; break;
                case "turn": turn = v; break;
                case "nose": nose = v; break;
                case "allwings": all = v != 0; break;
            }
        }
        return new FlybySettings(thrust, lift, turn, nose, all);
    }

    internal static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>The parts of a vehicle a flyby locks, found by what they do rather than by name.</summary>
/// <param name="Engines">Plane: the engines on the throttle. Helicopter: the rotor engines on the collective. With
/// each, the top of its range (the z of maxRotation).</param>
/// <param name="MainWings">Plane: the wings that carry it, with their lift. A BfVietnam plane has one fixed (not hinged)
/// horizontal body wing, the one Ia Drang Lake cuts. BF1942's fighters have none - their lift is in the aileron pair -
/// so then it is the hinged horizontal wings with the most lift, never a rudder.</param>
/// <param name="Rudders">Plane: the wings on the yaw input, with their throw (the y of maxRotation).</param>
/// <param name="PitchEngine">Helicopter: the engine on the pitch input, with its throw.</param>
/// <param name="TailEngine">Helicopter: the engine on the yaw input (the tail rotor), with its throw.</param>
public sealed record FlybyParts(FlybyKind Kind, string Vehicle, float Mass,
    IReadOnlyList<(string Name, float Max)> Engines,
    IReadOnlyList<(string Name, float Lift)> MainWings,
    IReadOnlyList<(string Name, float Throw)> Rudders,
    (string Name, float Throw)? PitchEngine,
    (string Name, float Throw)? TailEngine,
    IReadOnlyList<(string Name, float Lift)>? LiftWings = null);

/// <summary>
/// A flyby: a vehicle spawner whose vehicle flies itself across the map and is taken away again, every few minutes.
/// This is how retail BfVietnam's Ia Drang Lake sends a MiG21 over the lake. There is no scripted path in the engine;
/// the trick is that a control held at one value (<c>minRotation</c> = <c>maxRotation</c>) stays there with nobody in
/// the seat. Ia Drang Lake holds the MiG21's throttle at full, makes the engine a rocket (raw thrust), multiplies its
/// torque and differential, cuts the main wing's lift from 8 to 1 so it does not climb away, and spawns it in the air
/// with nobody able to reach it; <c>TimeToLive</c> takes it away and the spawn delay brings the next one. BfVietnam's
/// own BRDM missile holds its engine the same way.
///
/// Ia Drang Lake writes its changes onto the MiG21 itself, which makes every MiG21 on that map a pilotless rocket. A
/// flyby here is a level-local COPY instead (<see cref="Prefix"/>...): its root and every template on the way to the
/// parts it changes, under new names, with everything else shared with the original by name - as the team copy of a
/// ship does (<see cref="TeamVehicleCopy"/>). The copy goes into every game mode's ObjectSpawnTemplates.con once,
/// behind a marker and a manifest line (<c>rem rf-flyby &lt;copy&gt; &lt;vehicle&gt; &lt;settings&gt;</c>) the editor
/// reads back.
/// </summary>
public static class Flyby
{
    public const string Prefix = "rf_flyby_";
    private const string Tag = "rem rf-flyby";

    /// <summary>Ia Drang Lake's MiG21 engine, which every plane's copy takes, its thrust scaled by mass from the MiG21's
    /// 2500.</summary>
    /// <summary>How fast a held control reaches where it is held: at once. Ia Drang Lake's 1000 / 1500 takes about five
    /// seconds to wind the engine up, which a plane spawned in the round does not survive with a cut wing.</summary>
    public const float InstantMaxSpeed = 100000f, InstantAcceleration = 1000000f;

    /// <summary>Newtons of rocket thrust per unit of torque x differential, the rotation held at 5000: Ia Drang Lake's
    /// MiG21 (2500 kg, 500 x 58) goes from 24 to 85 m/s in its first second nose 17 deg up - about 160 kN.</summary>
    public const float RocketNewtonsPerUnit = 5.4f;

    /// <summary>A helicopter's tail rocket at full turn pushes with this share of its weight.</summary>
    public const float TailShare = 0.1f;

    public const float RocketRotation = 5000f, RocketMaxSpeed = 1000f, RocketAcceleration = 1500f, RocketTorque = 500f,
                       RocketDifferential = 58f, ReferenceMass = 2500f;

    /// <summary>Ia Drang Lake's spawner: a pass every 50 to 60 s, gone 45 s after it leaves, one at a time.</summary>
    public const int MinSpawnDelay = 50, MaxSpawnDelay = 60, TimeToLive = 45, Distance = 40;

    public static bool IsFlyby(string? template) => template is not null && template.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The pitch the spawner takes: a helicopter flies tilted nose down by its setting (pitch is positive nose
    /// down); a plane keeps whatever climb its spawner has.</summary>
    public static float? SpawnPitch(FlybyKind kind, FlybySettings s) => kind == FlybyKind.Helicopter ? s.NoseDown : null;

    /// <summary>The copy for a vehicle and settings: the same pair always gives the same name, so spawners flying one
    /// vehicle one way share one copy.</summary>
    public static string CopyName(string vehicle, FlybySettings s)
    {
        var stem = new string(vehicle.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        if (stem.Length > 24) stem = stem[..24];
        return $"{Prefix}{stem}_{Hash(vehicle, s)}";
    }

    private static string Hash(string vehicle, FlybySettings s)
    {
        uint h = 2166136261;
        foreach (char c in vehicle.ToLowerInvariant() + "|" + s.Key) { h ^= c; h *= 16777619; }
        return (h & 0xFFFFFF).ToString("x6", CultureInfo.InvariantCulture);
    }

    public static string MarkerFor(string copy) => $"rem RefractorForge flyby: {copy}";

    /// <summary>The vehicle's parts a flyby locks, or null when it is neither a plane nor a helicopter.</summary>
    public static FlybyParts? Inspect(ObjectTemplateIndex index, string vehicle)
    {
        var root = index.Get(vehicle);
        if (root is null || IsFlyby(root.Name)) return null;
        float mass = Num(Prop(root, "mass")) ?? ReferenceMass;
        var planeEngines = new List<(string, float)>();
        var rotorEngines = new List<(string, float)>();
        var rudders = new List<(string, float)>();
        (string, float)? pitch = null, tail = null, wing = null;
        var hingedLift = new List<(string, float)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (t, _) in index.Walk(vehicle))
        {
            if (!seen.Add(t.Name)) continue;
            if (t.Type.Equals("Engine", StringComparison.OrdinalIgnoreCase))
            {
                var type = Prop(t, "engineType") ?? "";
                var input = Prop(t, "inputToRoll") ?? "";
                float max = Vec(Prop(t, "maxRotation"))?[2] ?? 0f;
                float min = Vec(Prop(t, "minRotation"))?[2] ?? 0f;
                if (type.Equals("c_ETPlane", StringComparison.OrdinalIgnoreCase) && input.Equals("c_PIThrottle", StringComparison.OrdinalIgnoreCase))
                    planeEngines.Add((t.Name, max));
                else if (type.Equals("c_ETHelicopter", StringComparison.OrdinalIgnoreCase))
                {
                    // A dummy rotor (Chinook, KA-25: torque 0) is held with the rest; it pushes nothing either way.
                    // A dummy rotor (the Chinook's second, KA-25's: torque 0 or nearly) is left alone; it pushes nothing.
                    if (input.Equals("c_PIThrottle", StringComparison.OrdinalIgnoreCase) && (Num(Prop(t, "torque")) ?? 0f) >= 1f) rotorEngines.Add((t.Name, max));
                    else if (input.Equals("c_PIPitch", StringComparison.OrdinalIgnoreCase)) pitch ??= (t.Name, Math.Max(Math.Abs(min), Math.Abs(max)));
                    else if (input.Equals("c_PIYaw", StringComparison.OrdinalIgnoreCase)) tail ??= (t.Name, Math.Max(Math.Abs(min), Math.Abs(max)));
                }
            }
            else if (t.Type.Equals("Wing", StringComparison.OrdinalIgnoreCase))
            {
                // A control surface turns on its own pitch axis by the input it answers to (inputToPitch c_PIYaw is a
                // rudder), and its throw is the y of its rotation range.
                var input = Prop(t, "inputToPitch") ?? "";
                if (input.Equals("c_PIYaw", StringComparison.OrdinalIgnoreCase))
                {
                    var mx = Vec(Prop(t, "maxRotation")); var mn = Vec(Prop(t, "minRotation"));
                    rudders.Add((t.Name, Math.Max(Math.Abs(mx?[1] ?? 0f), Math.Abs(mn?[1] ?? 0f))));
                }
                bool hinged = Prop(t, "minRotation") is not null || Prop(t, "maxRotation") is not null;
                float lift = Num(Prop(t, "wingLift")) ?? 0f;
                bool vertical = t.Name.Contains("vertical", StringComparison.OrdinalIgnoreCase)
                                || input.Equals("c_PIYaw", StringComparison.OrdinalIgnoreCase);
                if (lift > 0 && !vertical)
                {
                    if (!hinged) { if (wing is null || lift > wing.Value.Item2) wing = (t.Name, lift); }
                    else hingedLift.Add((t.Name, lift));
                }
            }
        }
        if (rotorEngines.Count > 0)
            return new FlybyParts(FlybyKind.Helicopter, root.Name, mass, rotorEngines, Array.Empty<(string, float)>(), Array.Empty<(string, float)>(), pitch, tail);
        if (planeEngines.Count > 0)
        {
            var wings = new List<(string, float)>();
            if (wing is { } w) wings.Add(w);
            else if (hingedLift.Count > 0)
            {
                float top = hingedLift.Max(h => h.Item2);
                wings.AddRange(hingedLift.Where(h => h.Item2 >= top - 1e-3f));
            }
            var all = new List<(string, float)>(hingedLift);
            if (wing is { } fixedW) all.Insert(0, fixedW);
            return new FlybyParts(FlybyKind.Plane, root.Name, mass, planeEngines, wings, rudders, null, null, all);
        }
        return null;
    }

    /// <summary>Every vehicle the index knows that can fly a flyby, by name.</summary>
    public static List<(string Vehicle, FlybyKind Kind)> FlyableVehicles(ObjectTemplateIndex index)
    {
        var res = new List<(string, FlybyKind)>();
        foreach (var t in index.Templates.Values)
        {
            if (!t.Type.Equals("PlayerControlObject", StringComparison.OrdinalIgnoreCase) || IsFlyby(t.Name)) continue;
            if (Inspect(index, t.Name) is { } p) res.Add((t.Name, p.Kind));
        }
        res.Sort((a, b) => a.Item2 != b.Item2 ? a.Item2.CompareTo(b.Item2) : string.Compare(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase));
        return res;
    }

    public sealed record Result(string CopyName, string Vehicle, FlybyKind Kind, FlybySettings Settings, string Text, IReadOnlyList<string> Notes)
    {
        public string Marker => MarkerFor(CopyName);
        public GameplayAddition Addition => new("ObjectSpawnTemplates.con", Marker, Text, Prepend: true);
    }

    /// <summary>The copy of <paramref name="vehicle"/> with its controls locked, or null when it cannot fly a flyby.
    /// <paramref name="bf1942"/>: BF1942 spells the properties setMinRotation, setTorque, setWingLift...; BfVietnam
    /// minRotation, torque, wingLift.</summary>
    public static Result? Build(ObjectTemplateIndex index, string vehicle, FlybySettings s, bool bf1942, bool childrenFirst = false, bool slowSpool = false,
                                IReadOnlyList<string>? rootExtra = null, IReadOnlyList<string>? engineExtra = null)
    {
        var parts = Inspect(index, vehicle);
        if (parts is null) return null;
        string copy = CopyName(parts.Vehicle, s);
        string suffix = "_fb" + copy[^6..];
        string Cmd(string name) => "ObjectTemplate." + (bf1942 ? "set" + char.ToUpperInvariant(name[0]) + name[1..] : name);
        string F(double v) => FlybySettings.F(v);
        var notes = new List<string>();

        // What each changed part gets, appended after its own lines (the later line wins).
        var over = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Over(string name, params string[] lines)
        {
            if (!over.TryGetValue(name, out var l)) over[name] = l = new List<string>();
            l.AddRange(lines);
        }
        string Hold(string axisValues) => $"{Cmd("minRotation")} {axisValues}\r\n{Cmd("maxRotation")} {axisValues}";

        if (parts.Kind == FlybyKind.Plane)
        {
            float diff = RocketDifferential * (parts.Mass / ReferenceMass) * Math.Max(0f, s.Thrust) / parts.Engines.Count;
            foreach (var (name, _) in parts.Engines)
                Over(name,
                    "rem flyby: the throttle held at full on a rocket engine (Ia Drang Lake's MiG21)",
                    Hold($"0/0/{F(RocketRotation)}"),
                    $"{Cmd("maxSpeed")} 0/0/{F(slowSpool ? RocketMaxSpeed : InstantMaxSpeed)}",
                    $"{Cmd("acceleration")} 0/0/{F(slowSpool ? RocketAcceleration : InstantAcceleration)}",
                    $"{Cmd("engineType")} c_ETRocket",
                    $"{Cmd("torque")} {F(RocketTorque)}",
                    $"{Cmd("differential")} {F(diff)}");
            // AllWings: every horizontal surface (main wing, elevator, ailerons) scaled alike, which keeps the plane's own
            // pitch balance - cutting only the main wing leaves the tail lifting and pitches some planes straight up.
            foreach (var (name, lift) in s.AllWings ? (IReadOnlyList<(string Name, float Lift)>)(parts.LiftWings ?? parts.MainWings) : parts.MainWings)
                Over(name, "rem flyby: the main wing's lift cut so it does not climb away",
                     $"{Cmd("wingLift")} {F(lift * Math.Max(0f, s.Lift))}");
            if (parts.MainWings.Count == 0) notes.Add($"{parts.Vehicle} has no wing with lift; its lift is left as it is.");
            if (s.Turn != 0)
            {
                if (parts.Rudders.Count == 0) notes.Add($"{parts.Vehicle} has no rudder on the yaw input; it flies straight.");
                foreach (var (name, thr) in parts.Rudders)
                    // Measured: a positive rudder rotation turns it LEFT, so Turn (positive right) is held the other way.
                    Over(name, "rem flyby: the rudder held over", Hold($"0/{F(-Math.Clamp(s.Turn, -1f, 1f) * thr)}/0"));
            }
        }
        else
        {
            // A helicopter's rotor engines do not run with nobody aboard - measured on the dedicated server, it drops like a
            // stone even at round start, whatever the collective is held at. A rocket does run. The main rotor engine is
            // mounted pointing straight up, so as a rocket it holds the helicopter up (Lift: its thrust over the weight, 1
            // hovers when level) and the rotor, its child, still turns with it. Nothing levels it any more either, so the
            // tilt it is spawned with stays and carries it along.
            float tilt = Math.Clamp(s.NoseDown, 0f, 60f) * MathF.PI / 180f;
            float perEngine = Math.Max(0f, s.Lift) * parts.Mass * 9.81f / MathF.Cos(tilt) / (RocketNewtonsPerUnit * RocketTorque) / parts.Engines.Count;
            foreach (var (name, _) in parts.Engines)
                Over(name, "rem flyby: the rotor engine a rocket pointing up, held at full (it runs with nobody aboard)",
                    Hold($"0/0/{F(RocketRotation)}"),
                    $"{Cmd("maxSpeed")} 0/0/{F(InstantMaxSpeed)}",
                    $"{Cmd("acceleration")} 0/0/{F(InstantAcceleration)}",
                    $"{Cmd("engineType")} c_ETRocket",
                    $"{Cmd("torque")} {F(RocketTorque)}",
                    $"{Cmd("differential")} {F(perEngine)}");
            if (s.Turn != 0)
            {
                // The tail rotor engine points sideways at the tail: as a small rocket it pushes the tail round.
                if (parts.TailEngine is { } t)
                    Over(t.Name, "rem flyby: the tail rotor engine a small rocket, pushing the tail round",
                        Hold($"0/0/{F(Math.Sign(s.Turn) * RocketRotation)}"),
                        $"{Cmd("maxSpeed")} 0/0/{F(InstantMaxSpeed)}",
                        $"{Cmd("acceleration")} 0/0/{F(InstantAcceleration)}",
                        $"{Cmd("engineType")} c_ETRocket",
                        $"{Cmd("torque")} {F(RocketTorque)}",
                        $"{Cmd("differential")} {F(Math.Min(1f, Math.Abs(s.Turn)) * TailShare * parts.Mass * 9.81f / (RocketNewtonsPerUnit * RocketTorque))}",
                        // The stock tail engine only twists the airframe about its own (sideways) axis; a push at the
                        // tail is what swings the nose round.
                        $"{Cmd("pureRotational")} 0");
                else notes.Add($"{parts.Vehicle} has no tail rotor engine; it does not turn.");
            }
        }

        // Every PlayerControlObject template defaults to 999999 damage for being empty outside the world - past the combat
        // area or over deathMaterial (Game::isOutsideWorld; BfVietnam.exe applies it at 0x0069729F). Measured on the
        // dedicated server: the copy died the moment it left the playable ground, and one spawned outside never flew at
        // all (the "out-of-bounds spawns fall" of the first tests). With 0 it flies on, off the map and out of the
        // world, until its spawner's TimeToLive runs out and DamageWhenLost brings it down. Both games spell it alike.
        Over(parts.Vehicle, "rem flyby: not destroyed for leaving the map - only its spawner's time to live ends it",
             "ObjectTemplate.damageForBeingOutSideWorld 0");
        if (rootExtra is { Count: > 0 }) Over(parts.Vehicle, rootExtra.ToArray());
        if (engineExtra is { Count: > 0 }) foreach (var (name, _) in parts.Engines) Over(name, engineExtra.ToArray());

        // Which templates to copy: the changed parts, and every template on the way to them.
        var copySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parts.Vehicle };
        foreach (var (t, path) in index.Walk(parts.Vehicle))
            if (over.ContainsKey(t.Name)) foreach (var n in path) copySet.Add(n);
        var order = new List<string> { parts.Vehicle };
        foreach (var (t, _) in index.Walk(parts.Vehicle))
            if (copySet.Contains(t.Name) && !order.Contains(t.Name, StringComparer.OrdinalIgnoreCase)) order.Add(t.Name);
        if (childrenFirst) order.Reverse();
        string NewName(string n) => n.Equals(parts.Vehicle, StringComparison.OrdinalIgnoreCase) ? copy : n + suffix;

        var sb = new StringBuilder();
        const string nl = ConLines.NewLine;
        sb.Append($"{Tag} {copy} {parts.Vehicle} {s.Key}").Append(nl);
        sb.Append($"rem {parts.Vehicle} flying itself: a {parts.Kind.ToString().ToLowerInvariant()} with its controls held, made by RefractorForge's flyby tool.").Append(nl);
        foreach (var name in order)
        {
            var t = index.Get(name)!;
            sb.Append("rem *** ").Append(NewName(name)).Append(" ***").Append(nl);
            int end = t.Lines.Count;
            while (end > 1 && (t.Lines[end - 1].Trim().Length == 0 || t.Lines[end - 1].TrimStart().StartsWith("rem", StringComparison.OrdinalIgnoreCase))) end--;
            for (int li = 0; li < end; li++)
            {
                var tt = t.Lines[li].Trim();
                if (tt.Length == 0) { sb.Append(nl); continue; }
                var p = tt.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                var k = p[0].ToLowerInvariant();
                string outLine = tt;
                if (k == "objecttemplate.create" && p.Length >= 3) outLine = $"{p[0]} {p[1]} {NewName(p[2])}";
                else if (k == "objecttemplate.active" || k == "objecttemplate.activesafe") continue;   // the create made it active
                else if (k == "objecttemplate.addtemplate" && p.Length >= 2 && copySet.Contains(p[1])) outLine = $"{p[0]} {NewName(p[1])}";
                else if (k == "objecttemplate.loadsoundscript" && p.Length >= 2)
                {
                    if (SoundScriptFromCopy(t.SourceOf(li), p[1]) is { } snd) outLine = $"{p[0]} {snd}";
                    else
                    {
                        outLine = $"rem RefractorForge: {p[1]} left out - where the original reads it from is not known, and a sound the copy cannot find crashes the level";
                        notes.Add($"{name}: its sound script {p[1]} could not be traced to its file, so the flyby is silent.");
                    }
                }
                sb.Append(outLine).Append(nl);
            }
            if (over.TryGetValue(name, out var extra))
                foreach (var l in extra) sb.Append(l).Append(nl);
            sb.Append(nl);
        }
        return new Result(copy, parts.Vehicle, parts.Kind, s, sb.ToString(), notes);
    }

    /// <summary>Where a flyby copy's script sits: &lt;game&gt;/levels/&lt;level&gt;/&lt;Mode&gt;/ObjectSpawnTemplates.con
    /// (BfVietnam/levels/al_vietnas/Conquest/), so four steps up is the root the archives' own paths start from.</summary>
    private const string FromCopyToRoot = "../../../../";

    /// <summary>
    /// A loadSoundScript argument as the copy must write it. The engine reads the file from beside the .con that runs
    /// the line - the original's folder for the original, the level's mode folder for the copy - and a sound it cannot
    /// find leaves a null in the template's sound list that the game CLIENT dies on while the level loads (al_vietnas,
    /// BfVietnam.exe+0x294c73; the dedicated server loads no sounds and never notices). So it is resolved against the
    /// original's script and written from the root, as community maps reach the mod's objects from their Conquest folder
    /// (Crossroads, Dragon_Mountain: ../../../../objects/...); the sound script's own #includes then resolve from its
    /// real folder as they always did. An absolute (@ROOT) path stays as it is; null when the script is not known.
    /// </summary>
    public static string? SoundScriptFromCopy(string? source, string arg)
    {
        var a = arg.Trim().Trim('"');
        if (a.StartsWith('@') || a.Contains(':')) return arg.Trim();
        var path = LightmapReady.ResolveFromScript(source, a);
        if (path is null) return null;
        // A level opened as a folder names its files levels/<level>/... with no game folder in front; that level is the
        // one the copy is written into, so its own root is two steps up from the mode folder.
        var seg = path.Split('/');
        if (seg.Length > 2 && seg[0].Equals("levels", StringComparison.OrdinalIgnoreCase)) return "../../" + string.Join("/", seg.Skip(2));
        return FromCopyToRoot + path;
    }

    // ---- Display copies: a vehicle that only looks like itself ------------------------------------------------------

    public const string DisplayPrefix = "rfshow_";

    public static string DisplayName(string vehicle)
        => DisplayPrefix + new string(vehicle.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());

    public static bool IsDisplay(string? template) => template is not null && template.StartsWith(DisplayPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Parts a display copy leaves out: what a flying aircraft does not show (landing gear, the cockpit seat and
    /// camera, entry points, the music player) and what is not a thing to see at all.</summary>
    private static readonly HashSet<string> NotShown = new(StringComparer.OrdinalIgnoreCase)
    {
        "Camera", "EntryPoint", "SeatObject", "MusicPlayer", "LandingGear", "Spring", "Float", "SoundObject",
        "ObjectSpawner", "SpawnPoint", "ControlPoint", "GenericProjectile", "Projectile", "EmitterSpawner",
    };

    /// <summary>
    /// The vehicle as a plain object: every part of its first (nearest) look that carries a mesh, rebuilt as Bundles and
    /// SimpleObjects in the same places, with nothing that moves, collides, spawns or can be entered - so a static
    /// animation can carry it (an aircraft circling the map). Named <see cref="DisplayName"/>, its parts
    /// <c>&lt;part&gt;_rfs</c>; null when nothing of it can be seen.
    /// </summary>
    public static string? DisplayCopy(ObjectTemplateIndex index, string vehicle, bool bf1942)
    {
        var root = index.Get(vehicle);
        if (root is null) return null;
        string Cmd(string name) => "ObjectTemplate." + (bf1942 ? "set" + char.ToUpperInvariant(name[0]) + name[1..] : name);
        string Name(string n) => n.Equals(root.Name, StringComparison.OrdinalIgnoreCase) ? DisplayName(root.Name) : n + "_rfs";
        var blocks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var shown = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        const string nl = ConLines.NewLine;

        bool Emit(ObjectTemplateIndex.Template t, int depth)
        {
            if (shown.TryGetValue(t.Name, out var known)) return known;
            shown[t.Name] = false;   // a cycle reads as "nothing"
            if (depth > 24 || NotShown.Contains(t.Type)) return false;
            // Its children with the lines that place them (setPosition / setRotation follow their addTemplate).
            var kids = new List<(string Child, List<string> Place)>();
            foreach (var raw in t.Lines)
            {
                var tt = raw.Trim();
                var p = tt.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length == 0) continue;
                var k = p[0].ToLowerInvariant();
                if (k == "objecttemplate.addtemplate" && p.Length > 1) kids.Add((p[1].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[0], new List<string>()));
                else if ((k == "objecttemplate.setposition" || k == "objecttemplate.setrotation") && kids.Count > 0) kids[^1].Place.Add(tt);
            }
            // A LodObject shows its first look only (the rest are the far ones and the wreck).
            if (t.Type.Equals("LodObject", StringComparison.OrdinalIgnoreCase) && kids.Count > 1) kids = kids.Take(1).ToList();
            var keep = kids.Where(c => index.Get(c.Child) is { } ct && Emit(ct, depth + 1)).ToList();
            string? geometry = Prop(t, "geometry");
            if (geometry is null && keep.Count == 0) return false;
            var sb = new StringBuilder();
            sb.Append("ObjectTemplate.create ").Append(keep.Count == 0 ? "SimpleObject " : "Bundle ").Append(Name(t.Name)).Append(nl);
            if (geometry is not null) sb.Append("ObjectTemplate.geometry ").Append(geometry).Append(nl);
            sb.Append(Cmd("hasCollisionPhysics")).Append(" 0").Append(nl);
            foreach (var (child, place) in keep)
            {
                sb.Append("ObjectTemplate.addTemplate ").Append(Name(child)).Append(nl);
                foreach (var l in place) sb.Append(l).Append(nl);
            }
            blocks[t.Name] = sb.ToString();
            return shown[t.Name] = true;
        }

        if (!Emit(root, 0)) return null;
        var outp = new StringBuilder();
        outp.Append("rem ").Append(DisplayName(root.Name)).Append(": what ").Append(root.Name)
            .Append(" looks like, nothing else - made by RefractorForge to be carried by an animation.").Append(nl);
        foreach (var b in blocks.Values) outp.Append(b).Append(nl);
        return outp.ToString();
    }

    /// <summary>Every flyby copy a script declares: copy name -> (vehicle, settings).</summary>
    public static Dictionary<string, (string Vehicle, FlybySettings Settings)> ReadManifest(string? text)
    {
        var map = new Dictionary<string, (string, FlybySettings)>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return map;
        foreach (var raw in ConLines.Split(text))
        {
            var t = raw.Trim();
            if (!t.StartsWith(Tag + " ", StringComparison.OrdinalIgnoreCase)) continue;
            var p = t[(Tag.Length + 1)..].Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2) map[p[0]] = (p[1], FlybySettings.Parse(p.Length >= 3 ? p[2] : ""));
        }
        return map;
    }

    /// <summary>A spawner set up as Ia Drang Lake's: both teams get the copy, a pass every 50 to 60 s, gone 45 s after
    /// it leaves the spawn.</summary>
    public static VehicleSpawnDef AsFlyby(VehicleSpawnDef v, string copy) => v with
    {
        Vehicle = copy, Vehicle1 = copy, Vehicle2 = copy,
        MinSpawnDelay = MinSpawnDelay, MaxSpawnDelay = MaxSpawnDelay, SpawnDelayAtStart = 0,
        TimeToLive = TimeToLive, Distance = Distance, DamageWhenLost = 10, MaxNrOfObjectSpawned = 1,
    };

    /// <summary>The last value of a property on a template, either spelling (wingLift / setWingLift).</summary>
    /// <summary>A property of the vehicle AS THE MOD DEFINES IT: the first value, from its own definition. A level may
    /// rewrite the stock vehicle afterwards (Ia Drang Lake makes the MiG21's engine a rocket and cuts its wing), and the
    /// index carries those lines too - read last, a MiG21 there stopped being a plane and its cut wing was cut again.
    /// The presets are measured against the stock vehicle, so that is what a copy is worked out from.</summary>
    private static string? Prop(ObjectTemplateIndex.Template t, string name)
    {
        string a = "objecttemplate." + name.ToLowerInvariant(), b = "objecttemplate.set" + name.ToLowerInvariant();
        foreach (var line in t.Lines)
        {
            var tt = line.Trim();
            int sp = tt.IndexOfAny(new[] { ' ', '\t' });
            if (sp <= 0) continue;
            var k = tt[..sp].ToLowerInvariant();
            if (k == a || k == b) return tt[(sp + 1)..].Trim();
        }
        return null;
    }

    private static float? Num(string? s)
        => s is not null && float.TryParse(s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "",
                                           NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static float[]? Vec(string? s)
    {
        if (s is null) return null;
        var p = s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Split('/');
        if (p is null || p.Length != 3) return null;
        var r = new float[3];
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out r[i])) return null;
        return r;
    }
}
