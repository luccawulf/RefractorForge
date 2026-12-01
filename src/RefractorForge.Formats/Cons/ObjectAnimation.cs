using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RefractorForge.Formats.Con;

/// <summary>How an animated object moves.</summary>
public enum AnimPreset { None, Spin, Bounce, Wobble, Orbit }

/// <summary>Which way a <see cref="AnimPreset.Spin"/> turns: about the vertical (a turntable), end over end about the
/// object's east-west axis (a tumble), or about its north-south axis (a roll).</summary>
public enum SpinAxis { Turntable, Tumble, Roll }

/// <param name="Speed">Spin: degrees a second (negative turns the other way).</param>
/// <param name="Height">Bounce: how far the object travels, bottom to top, in metres.</param>
/// <param name="Period">Bounce and wobble: seconds for one bounce, or one turn of the lean.</param>
/// <param name="Lean">Wobble: the lean in degrees.</param>
/// <param name="PivotY">Spin: how high above the object's origin it turns (its middle, for a tumble or a roll).</param>
/// <param name="Collision">The moving bundles collide. Off, nothing of the object collides (as on the test levels);
/// on, they carry collision - not yet tried in game on a moving object.</param>
/// <param name="Radius">Orbit: the circle's radius in metres. An orbit also uses Period (seconds a lap), Height (metres
/// above the placement, where it flies), Lean (its bank, degrees) and the sign of Speed (below zero: anticlockwise).</param>
public sealed record AnimSettings(AnimPreset Preset, SpinAxis Axis = SpinAxis.Turntable, float Speed = 45f, float Height = 0.6f,
                                  float Period = 2f, float Lean = 15f, float PivotY = 0f, bool Collision = false, float Radius = 600f)
{
    /// <summary>The settings as the manifest line writes them - and what the wrapper's name is hashed from.</summary>
    public string Key => Preset switch
    {
        AnimPreset.Spin => $"spin axis={Axis.ToString().ToLowerInvariant()} speed={F(Speed)} pivot={F(PivotY)}",
        AnimPreset.Bounce => $"bounce height={F(Height)} period={F(Period)}",
        AnimPreset.Wobble => $"wobble lean={F(Lean)} period={F(Period)}",
        AnimPreset.Orbit => $"orbit radius={F(Radius)} period={F(Period)} height={F(Height)} bank={F(Lean)} dir={(Speed < 0 ? -1 : 1)}",
        _ => "none",
    } + (Collision && Preset != AnimPreset.None ? " collision=1" : "");

    /// <summary>One line a person reads: "Bounce 0.6 m every 2 s".</summary>
    public string Describe => Preset switch
    {
        AnimPreset.Spin => $"Spin ({Axis.ToString().ToLowerInvariant()}) {F(Speed)} deg/s",
        AnimPreset.Bounce => $"Bounce {F(Height)} m every {F(Period)} s",
        AnimPreset.Wobble => $"Wobble {F(Lean)} deg every {F(Period)} s",
        AnimPreset.Orbit => $"Orbit {F(Radius)} m round, {F(Period)} s a lap, {F(Height)} m up",
        _ => "None",
    } + (Collision && Preset != AnimPreset.None ? ", with collision" : "");

    internal static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// Animation presets for placed objects, built only from what both games' engines already have: a
/// <c>RotationalBundle</c> turning at a constant <c>continousRotationSpeed</c> (x = yaw, y = pitch, z = roll, degrees a
/// second - BF1942's windmill and radar). Measured in both games on the rf_anim / rf_anim42 test levels (2026-12-01):
/// a bundle inside a bundle turns in its parent's frame, so spins stack:
/// <list type="bullet">
/// <item><b>Spin</b> - one bundle.</item>
/// <item><b>Bounce</b> - a Tusi couple: arms of r turning +w and -2w put the end on a straight line, 2r cos wt; a third
/// bundle at +w cancels the turning, so the object bobs straight up and down.</item>
/// <item><b>Wobble</b> - a spin about the vertical, a plain bundle tilted by the lean, the opposite spin inside it: the
/// lean goes round while the object keeps facing one way.</item>
/// </list>
/// An animated placement points at a level-local WRAPPER template (<see cref="Prefix"/>...) holding the original object
/// as its innermost child. Every wrapper the level has is written to <c>Objects/RF_Animation/Objects.con</c>, each with a
/// manifest line (<c>rem rf-anim &lt;wrapper&gt; &lt;object&gt; &lt;settings&gt;</c>) the editor reads back. The objects
/// inside have no collision in game (the test levels), and nothing animated can keep a baked lightmap.
/// </summary>
public static class ObjectAnimation
{
    public const string Prefix = "rfanim_";
    public const string Folder = "RF_Animation";
    public const string RunLine = "run " + Folder + "/" + Folder;
    private const string Tag = "rem rf-anim";

    public static bool IsWrapper(string? template) => template is not null && template.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The wrapper for an object and settings: the same pair always gives the same name, so every placement
    /// of one object animated one way shares one wrapper.</summary>
    public static string WrapperName(string child, AnimSettings s)
    {
        var stem = new string(child.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        if (stem.Length > 40) stem = stem[..40];
        uint h = 2166136261;
        foreach (char c in child.ToLowerInvariant() + "|" + s.Key) { h ^= c; h *= 16777619; }
        return $"{Prefix}{stem}_{s.Preset.ToString().ToLowerInvariant()}_{h & 0xFFFFFF:x6}";
    }

    /// <summary>The templates of one wrapper. <paramref name="bf1942"/>: BF1942's retail scripts write setMaxSpeed and
    /// setHasCollisionPhysics; BfVietnam's own write maxSpeed and hasCollisionPhysics - the only spellings its exe knows.
    /// setPosition and setRotation keep their "set" in both.</summary>
    public static string Script(string wrapper, string child, AnimSettings s, bool bf1942)
    {
        var sb = new StringBuilder();
        string Cmd(string name) => "ObjectTemplate." + (bf1942 ? "set" + char.ToUpperInvariant(name[0]) + name[1..] : name);
        void L(string line) => sb.Append(line).Append("\r\n");
        string col = s.Collision ? "1" : "0";
        void Bundle(string name) { L($"ObjectTemplate.create Bundle {name}"); L($"{Cmd("hasCollisionPhysics")} {col}"); }
        // As BF1942's windmill writes one: no stops, pivot at its origin, a top speed above the spin, and an acceleration
        // that reaches the spin in a second - proportional on every bundle, so stacked spins keep their ratio winding up.
        void Spin(string name, double x, double y, double z)
        {
            L($"ObjectTemplate.create RotationalBundle {name}");
            L($"{Cmd("hasCollisionPhysics")} {col}");
            L($"{Cmd("minRotation")} 0/0/0");
            L($"{Cmd("maxRotation")} 0/0/0");
            L($"{Cmd("pivotPosition")} 0/0/0");
            L($"{Cmd("maxSpeed")} {AnimSettings.F(2 * x)}/{AnimSettings.F(2 * y)}/{AnimSettings.F(2 * z)}");
            L($"{Cmd("acceleration")} {AnimSettings.F(Math.Abs(x))}/{AnimSettings.F(Math.Abs(y))}/{AnimSettings.F(Math.Abs(z))}");
            L($"{Cmd("continousRotationSpeed")} {AnimSettings.F(x)}/{AnimSettings.F(y)}/{AnimSettings.F(z)}");
        }
        void Child(string template, double y = 0, string? rot = null)
        {
            L($"ObjectTemplate.addTemplate {template}");
            L($"ObjectTemplate.setPosition 0/{AnimSettings.F(y)}/0");
            if (rot is not null) L($"ObjectTemplate.setRotation {rot}");
        }

        L($"{Tag} {wrapper} {child} {s.Key}");
        switch (s.Preset)
        {
            case AnimPreset.Spin:
            {
                double v = s.Speed;
                Bundle(wrapper); Child(wrapper + "_a", s.PivotY); L("");
                Spin(wrapper + "_a", s.Axis == SpinAxis.Turntable ? v : 0, s.Axis == SpinAxis.Tumble ? v : 0, s.Axis == SpinAxis.Roll ? v : 0);
                Child(child, -s.PivotY); L("");
                break;
            }
            case AnimPreset.Bounce:
            {
                // Travel 4r bottom to top; the arms' centre stands 2r up, so the object's lowest point is where it was placed.
                double r = Math.Max(0.005, s.Height / 4.0), w = 360.0 / Math.Max(0.1, s.Period);
                Bundle(wrapper); Child(wrapper + "_a", 2 * r); L("");
                Spin(wrapper + "_a", 0, w, 0); Child(wrapper + "_b", r); L("");
                Spin(wrapper + "_b", 0, -2 * w, 0); Child(wrapper + "_c", r); L("");
                Spin(wrapper + "_c", 0, w, 0); Child(child); L("");
                break;
            }
            case AnimPreset.Wobble:
            {
                double w = 360.0 / Math.Max(0.1, s.Period);
                Bundle(wrapper); Child(wrapper + "_a"); L("");
                Spin(wrapper + "_a", w, 0, 0); Child(wrapper + "_t", 0, $"0/{AnimSettings.F(s.Lean)}/0"); L("");
                Bundle(wrapper + "_t"); Child(wrapper + "_b"); L("");
                Spin(wrapper + "_b", -w, 0, 0); Child(child); L("");
                break;
            }
            case AnimPreset.Orbit:
            {
                // An arm Radius long turning about the vertical at Height above the placement, the object at its end,
                // nose along the circle and banked into it. Turning clockwise seen from above (a positive yaw speed, as
                // the spin tests measured), the end of an arm along +X moves toward -Z: the object faces 180 and its
                // right wing - toward the middle - goes down.
                double w = (s.Speed < 0 ? -1 : 1) * 360.0 / Math.Max(1.0, s.Period);
                bool cw = w > 0;
                Bundle(wrapper); Child(wrapper + "_a", s.Height); L("");
                Spin(wrapper + "_a", w, 0, 0);
                L($"ObjectTemplate.addTemplate {wrapper}_t");
                L($"ObjectTemplate.setPosition {AnimSettings.F(Math.Max(1f, s.Radius))}/0/0");
                L($"ObjectTemplate.setRotation {(cw ? 180 : 0)}/0/{AnimSettings.F(cw ? -s.Lean : s.Lean)}");
                L("");
                Bundle(wrapper + "_t"); Child(child); L("");
                break;
            }
            default: throw new ArgumentException("No script for an object that is not animated.", nameof(s));
        }
        return sb.ToString();
    }

    /// <summary>The whole <c>Objects/RF_Animation/Objects.con</c>: every wrapper, sorted, so the same set gives the same file.</summary>
    /// <param name="extra">More templates for the same file - the display copies an orbit carries (Flyby.DisplayCopy).</param>
    public static string ScriptFile(IReadOnlyDictionary<string, (string Child, AnimSettings Settings)> wrappers, bool bf1942, string? extra = null)
    {
        var sb = new StringBuilder("rem RefractorForge: animated objects - each a level-local wrapper of spinning bundles round the original object.\r\n\r\n");
        if (!string.IsNullOrEmpty(extra)) sb.Append(extra).Append("\r\n");
        foreach (var kv in wrappers.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            sb.Append(Script(kv.Key, kv.Value.Child, kv.Value.Settings, bf1942));
        return sb.ToString();
    }

    /// <summary>The level files for these wrappers: the folder's script and its run file.</summary>
    public static List<(string RelPath, byte[] Bytes)> Files(IReadOnlyDictionary<string, (string Child, AnimSettings Settings)> wrappers, bool bf1942, string? extra = null)
    {
        var enc = Encoding.Latin1;
        return new List<(string, byte[])>
        {
            ($"Objects/{Folder}/{Folder}.con", enc.GetBytes("run Objects\r\n")),
            ($"Objects/{Folder}/Objects.con", enc.GetBytes(ScriptFile(wrappers, bf1942, extra))),
        };
    }

    /// <summary>The wrappers a script defines, read back from their manifest lines. Unknown or foreign lines are skipped.</summary>
    public static Dictionary<string, (string Child, AnimSettings Settings)> ReadManifest(string? text)
    {
        var res = new Dictionary<string, (string, AnimSettings)>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(Tag + " ", StringComparison.OrdinalIgnoreCase)) continue;
            var t = line[(Tag.Length + 1)..].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length < 3) continue;
            var kv = t.Skip(3).Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                      .ToDictionary(p => p[0].ToLowerInvariant(), p => p[1], StringComparer.OrdinalIgnoreCase);
            float Num(string k, float d) => kv.TryGetValue(k, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : d;
            AnimSettings? s = t[2].ToLowerInvariant() switch
            {
                "spin" => new AnimSettings(AnimPreset.Spin, kv.TryGetValue("axis", out var a) && Enum.TryParse<SpinAxis>(a, true, out var ax) ? ax : SpinAxis.Turntable,
                                           Speed: Num("speed", 45f), PivotY: Num("pivot", 0f)),
                "bounce" => new AnimSettings(AnimPreset.Bounce, Height: Num("height", 0.6f), Period: Num("period", 2f)),
                "wobble" => new AnimSettings(AnimPreset.Wobble, Lean: Num("lean", 15f), Period: Num("period", 2f)),
                "orbit" => new AnimSettings(AnimPreset.Orbit, Speed: Num("dir", 1f) < 0 ? -1f : 1f, Height: Num("height", 150f),
                                            Period: Num("period", 60f), Lean: Num("bank", 20f), Radius: Num("radius", 600f)),
                _ => null,
            };
            if (s is not null) res[t[0]] = (t[1], s with { Collision = Num("collision", 0f) >= 0.5f });
        }
        return res;
    }
}
