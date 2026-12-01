using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RefractorForge.Formats.Con;

/// <summary>
/// Makes placed objects lightmap-able by giving the level its own COPY of each one, on a mesh that carries a
/// lightmap unwrap.
///
/// <para><b>A copy, not a rebuild.</b> An object's definition is whatever its scripts say, and a static prop is
/// often more than a mesh: BfVietnam's <c>USAmmobox</c> is a Bundle carrying <c>AmmoboxSupplyDepot</c> and
/// <c>AmmoboxVehicleSupplyDepot</c>, the medic box carries <c>mediclockerRepairpoint</c>, the rope bridge is a
/// Bundle with a LOD selector and an AI template. Rebuilding those as a plain SimpleObject - which is what the
/// first single-object tool did - silently switches off resupply and healing. So every template on the path from a
/// placed object down to a patched mesh is copied LINE FOR LINE under a new name, and the only lines that change
/// are the ones naming a mesh or a copied child. Everything else - children at an offset, gameplay children,
/// collision, cull radius, AI - is referenced or carried over untouched.</para>
///
/// <para><b>Why not redirect the mesh instead.</b> <c>GeometryTemplate.active X</c> + <c>.file</c> would be one line
/// per mesh, but nothing in 551 installed BFV archives does it, and if the engine keeps templates between maps a
/// redirect made by one level could break the next one in a server rotation. New names are referenced only by this
/// level's own placements, so they cannot leak.</para>
///
/// <para><b>Measured.</b> BfVietnam 1.21's dedicated server loads a level carrying such copies - a 64-byte mesh with
/// its slot filled in place, a 32-byte mesh widened to 40, and the ammo Bundle - and dies within two seconds when a
/// copy's mesh file is missing, so the pass is real.</para>
/// </summary>
public static class LightmapReady
{
    public const string Folder = "RF_LightmapReady";
    public const string RunLine = "run " + Folder + "/" + Folder;
    private const string Tag = "rem rf-lightmap-ready";

    /// <summary>One patched mesh: the original geometry template, the copy's name, and its files.</summary>
    public sealed record PatchedMesh(string Geometry, string Copy, byte[] Sm, string Rs);

    /// <summary>
    /// Make the copies take ALL of their light from their lightmap, so the game draws
    /// <c>texture x (lightmap + LMambient)</c> on every face whichever way it looks - which is the only way a wall
    /// square to the sun's compass bearing, a ceiling, or anything a placed lamp lights can show what was baked.
    ///
    /// <para>Measured on the third calibration level (2026-11-28). The engine draws a mesh WITHOUT a tangent frame
    /// through the fixed-function pipeline: the vertex colour is the two lights times <c>materialDiffuse</c> plus
    /// <c>selfillum</c>, from the vertex's STORED normal, clamped to 1, and the lightmap multiplies that per colour
    /// channel. So every LOD of a copy goes on the 40-byte vertex (a 64-byte one gives up its tangent frame and
    /// keeps its unwrap), and then one of two things makes that vertex colour 1 everywhere:</para>
    /// <list type="bullet">
    /// <item><see cref="SteerUp"/>: every normal straight up - the second light is the sun mirrored in azimuth, so
    /// "up" is the one direction both reach equally whatever the object's yaw - with <c>materialDiffuse 1</c>, on a
    /// level whose two lights add up to 1 on that normal. Proven in game: a bunker and a bush read exactly
    /// lightmap + LMambient on every pixel from three sides.</item>
    /// <item><see cref="SelfIllum"/>: <c>selfillum 1 1 1</c> in the copy's shader, which is inside the same clamp
    /// (a palm's .3 showed as (lights + .3) x lightmap) and so needs neither the normals nor the lights.</item>
    /// </list>
    /// </summary>
    public sealed record LightOnly(bool SteerUp, bool SelfIllum)
    {
        /// <summary>What the copies' manifest records. The number is the shader recipe's version: copies made by an
        /// older one are offered for rebuilding (2 = specular and normal map off).</summary>
        public string Tag => (SteerUp ? "steer" : "") + (SteerUp && SelfIllum ? "+" : "") + (SelfIllum ? "selfillum-v2" : "");
        public static LightOnly? FromTag(string? tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return null;
            bool steer = tag.Contains("steer", StringComparison.OrdinalIgnoreCase);
            bool glow = tag.Contains("selfillum", StringComparison.OrdinalIgnoreCase);
            return steer || glow ? new LightOnly(steer, glow) : null;
        }
    }

    /// <summary>
    /// A copy's shader for <paramref name="mode"/>: every lit subshader gets <c>materialDiffuse 1 1 1</c> (so the
    /// two lights reach the clamp on an up normal as the level's colours were set to) and, for
    /// <see cref="LightOnly.SelfIllum"/>, <c>selfillum 1 1 1</c>. A subshader that says <c>lighting false</c> - a
    /// glow, a glass pane - is left exactly as it is. Everything else in the file is kept byte for byte.
    /// </summary>
    public static string LightOnlyShader(string rs, LightOnly mode)
    {
        var sb = new StringBuilder();
        int at = 0;
        while (true)
        {
            int sub = rs.IndexOf("subshader", at, StringComparison.OrdinalIgnoreCase);
            int open = sub < 0 ? -1 : rs.IndexOf('{', sub), close = open < 0 ? -1 : rs.IndexOf('}', open);
            if (close < 0) { sb.Append(rs, at, rs.Length - at); break; }
            sb.Append(rs, at, open + 1 - at);
            string body = rs[(open + 1)..close];
            if (!System.Text.RegularExpressions.Regex.IsMatch(body, @"(?im)^[ \t]*lighting\s+false\b"))
            {
                body = SetStatement(body, "materialDiffuse", "1 1 1");
                if (mode.SelfIllum)
                {
                    body = SetStatement(body, "selfillum", "1 1 1");
                    // Specular off and no normal map. With them on, the game drew every copy NEAR the camera at full
                    // white and only the distant ones from their lightmaps (Operation_Flaming_Dart, 2026-11-28): close
                    // up it takes a path where the self-illumination is added after the lightmap instead of under
                    // it. The fourth calibration level's bunker, whose shader had neither, read its lightmap from
                    // twelve metres as it did from fifty.
                    body = SetStatement(body, "lightingSpecular", "false");
                    body = DropStatement(body, "normalmap");
                    body = DropStatement(body, "highEndPerPixel");
                }
            }
            sb.Append(body);
            at = close;
        }
        return sb.ToString();
    }

    /// <summary>Comment a statement out wherever it stands in a subshader's body.</summary>
    private static string DropStatement(string body, string key)
        => new System.Text.RegularExpressions.Regex(@"(?im)^([ \t]*)(" + key + @"\b[^\r\n]*)").Replace(body, "$1// $2");

    /// <summary>Set one statement in a subshader's body: its first uncommented occurrence is rewritten (and any
    /// later one dropped), or the statement is added as the body's first line.</summary>
    private static string SetStatement(string body, string key, string value)
    {
        var rx = new System.Text.RegularExpressions.Regex(@"(?im)^([ \t]*)" + key + @"\b[^;\r\n]*;?");
        bool done = false;
        string res = rx.Replace(body, m =>
        {
            if (done) return m.Groups[1].Value + "// " + m.Value.TrimStart();
            done = true;
            return m.Groups[1].Value + key + " " + value + ";";
        });
        if (done) return res;
        string nl = body.Contains("\r\n") ? "\r\n" : "\n";
        int firstBreak = body.IndexOf('\n');
        string line = "\t" + key + " " + value + ";";
        return firstBreak < 0 ? nl + line + nl + body.TrimStart() : body[..(firstBreak + 1)] + line + nl + body[(firstBreak + 1)..];
    }

    public sealed record Output(
        List<(string RelPath, byte[] Bytes)> Files,
        IReadOnlyDictionary<string, string> Placed,          // placed template -> the copy to point it at
        IReadOnlyList<string> Skipped);                      // "template: why"

    /// <summary>What an earlier run left in the level. <see cref="Placed"/> is what placements were pointed at;
    /// <see cref="Copies"/> is EVERY copied template, including the LodObjects and children inside a copy, so a
    /// second run reuses their names instead of mistaking its own earlier work for somebody else's template.</summary>
    public sealed record Manifest(IReadOnlyDictionary<string, string> Placed, IReadOnlyDictionary<string, string> Copies,
                                  IReadOnlyDictionary<string, string> Geometries)
    {
        public static readonly Manifest Empty = new(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                                                     new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                                                     new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        /// <summary>The original a placed copy was made from, when <paramref name="template"/> is one of ours.</summary>
        public string? OriginalOf(string template)
            => Placed.FirstOrDefault(kv => kv.Value.Equals(template, StringComparison.OrdinalIgnoreCase)).Key;
        public bool IsOurs(string template)
            => Copies.Values.Contains(template, StringComparer.OrdinalIgnoreCase)
               || Geometries.Values.Contains(template, StringComparer.OrdinalIgnoreCase);
        /// <summary>How the copies were made to take their light from the lightmap alone, or null for copies that
        /// only gained an unwrap.</summary>
        public LightOnly? Only { get; init; }
        /// <summary>Copied geometries cut into pieces by <see cref="Mesh.MeshSplitter"/>, each with its own lightmap:
        /// geometry -> number of pieces. Every run draws such a geometry as its pieces again (see <see cref="Emit"/>).</summary>
        public IReadOnlyDictionary<string, int> Splits { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The manifest lines at the top of the copies' <c>Objects.con</c>. Missing or foreign text reads as empty.</summary>
    public static Manifest ReadManifest(string? objectsCon)
    {
        var placed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var geoms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        LightOnly? only = null;
        var splits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in (objectsCon ?? "").Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith(Tag, StringComparison.OrdinalIgnoreCase)) continue;
            var t = line[Tag.Length..].Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length != 3) continue;
            if (t[0].Equals("option", StringComparison.OrdinalIgnoreCase) && t[1].Equals("lightonly", StringComparison.OrdinalIgnoreCase))
                only = LightOnly.FromTag(t[2]);
            else if (t[0].Equals("placed", StringComparison.OrdinalIgnoreCase)) placed[t[1]] = t[2];
            else if (t[0].Equals("copy", StringComparison.OrdinalIgnoreCase)) copies[t[1]] = t[2];
            else if (t[0].Equals("geometry", StringComparison.OrdinalIgnoreCase)) geoms[t[1]] = t[2];
            else if (t[0].Equals("split", StringComparison.OrdinalIgnoreCase)
                     && int.TryParse(t[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && n >= 2) splits[t[1]] = n;
        }
        foreach (var kv in placed) copies.TryAdd(kv.Key, kv.Value);
        return new Manifest(placed, copies, geoms) { Only = only, Splits = splits };
    }

    /// <summary>The name a patched copy of <paramref name="geometry"/> gets: the earlier run's name if there was one,
    /// else <c>foo_lm_m1</c>, numbered past any geometry the mod already defines under that name.</summary>
    public static string GeometryCopyName(TemplateScripts ts, string geometry, Manifest? previous = null,
                                          ISet<string>? taken = null)
    {
        if (previous is not null && previous.Geometries.TryGetValue(geometry, out var had)) return had;
        // The number goes with the marker, BEFORE the LOD tag: "crate_lm2_m1", never "crate_lm_m12", which the
        // lightmap matcher would read as LOD twelve.
        string cand = LightmapMeshPatch.PatchedName(geometry);
        for (int i = 2; (taken?.Contains(cand) ?? false) || (ts.Geometry(cand) is not null && !(previous?.IsOurs(cand) ?? false)); i++)
            cand = LightmapMeshPatch.PatchedName(geometry, "_lm" + i.ToString(CultureInfo.InvariantCulture));
        taken?.Add(cand);
        return cand;
    }

    /// <summary>A geometry template's mesh file as written in its script (a bare name or a path), or the name itself
    /// when no script defines it.</summary>
    public static string GeometryFile(TemplateScripts ts, string geometry)
    {
        var d = ts.Geometry(geometry);
        if (d is not null)
            foreach (var l in d.Lines)
            {
                var (cmd, arg) = TemplateScripts.Command(l);
                if (cmd.Equals("file", StringComparison.OrdinalIgnoreCase) && arg.Length > 0) return arg;
            }
        return geometry;
    }

    private sealed record Child(string Name, int LineIndex, bool AtOrigin);

    /// <summary>A template's <c>addTemplate</c> children with where each sits. A child followed by a non-zero
    /// <c>setPosition</c>/<c>setRotation</c> is a part placed at an offset, not an alternative of its parent.</summary>
    private static List<Child> Children(TemplateScripts.Def d)
    {
        var list = new List<Child>();
        for (int i = 0; i < d.Lines.Count; i++)
        {
            var (cmd, arg) = TemplateScripts.Command(d.Lines[i]);
            if (cmd.Equals("addTemplate", StringComparison.OrdinalIgnoreCase))
                list.Add(new Child(TemplateScripts.FirstToken(arg), i, true));
            else if (list.Count > 0 && (cmd.Equals("setPosition", StringComparison.OrdinalIgnoreCase)
                                        || cmd.Equals("setRotation", StringComparison.OrdinalIgnoreCase)) && !IsZero(arg))
                list[^1] = list[^1] with { AtOrigin = false };
        }
        return list;
    }

    private static bool IsZero(string vec)
    {
        foreach (var part in vec.Split('/'))
            if (!float.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || MathF.Abs(f) > 1e-6f)
                return false;
        return true;
    }

    private static IEnumerable<string> GeometriesOf(TemplateScripts.Def d)
    {
        foreach (var l in d.Lines)
        {
            var (cmd, arg) = TemplateScripts.Command(l);
            if (cmd.Equals("geometry", StringComparison.OrdinalIgnoreCase) && arg.Length > 0) yield return TemplateScripts.FirstToken(arg);
        }
    }

    /// <summary>
    /// Every mesh a placed template is DRAWN with, by geometry template name - the same set the bake lights and the
    /// game files lightmaps under: the template's own geometry, every alternative of a LodObject, and children that
    /// sit at the origin. Parts placed at an offset are the engine's to name by their own position; they are left
    /// alone here exactly as the bake leaves them.
    /// </summary>
    public static List<string> LodGeometries(TemplateScripts ts, string template)
    {
        var res = new List<string>();
        void Walk(string t, HashSet<string> seen, int depth)
        {
            if (depth > 24 || !seen.Add(t)) return;
            var d = ts.Object(t);
            if (d is null) return;
            foreach (var g in GeometriesOf(d))
                if (!res.Contains(g, StringComparer.OrdinalIgnoreCase)) res.Add(g);
            bool lod = d.Type.Equals("LodObject", StringComparison.OrdinalIgnoreCase);
            foreach (var c in Children(d))
                if (lod || c.AtOrigin) Walk(c.Name, seen, depth + 1);
        }
        Walk(template, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
        return res;
    }

    /// <summary>
    /// The level-local files that give each of <paramref name="placedTemplates"/> a copy on its patched meshes.
    /// Templates that cannot be copied faithfully are returned in <see cref="Output.Skipped"/> with the reason,
    /// and nothing is written for them.
    /// </summary>
    /// <param name="patches">Patched meshes, keyed by the ORIGINAL geometry template name.</param>
    /// <param name="previous">An earlier run's manifest, so copies keep their names across runs.</param>
    /// <summary>
    /// The archive path a script's relative file argument names: <paramref name="arg"/> taken from the folder of
    /// <paramref name="source"/> (the .con the line came from), with <c>..</c> resolved and forward slashes. Null for
    /// an argument that is not relative to its script (<c>@ROOT/...</c>, a drive path).
    /// </summary>
    public static string? ResolveFromScript(string? source, string arg)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(arg)) return null;
        arg = arg.Trim().Trim('"').Replace('\\', '/');
        if (arg.StartsWith("@") || arg.Contains(':')) return null;
        var parts = new List<string>(source.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries));
        if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);            // the script's own file name
        foreach (var seg in arg.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (seg == ".") continue;
            if (seg == "..") { if (parts.Count == 0) return null; parts.RemoveAt(parts.Count - 1); }
            else parts.Add(seg);
        }
        return string.Join("/", parts);
    }

    /// <summary>The sound scripts the given definitions load, as archive paths (see <see cref="ResolveFromScript"/>),
    /// so a caller can read them on the thread that owns the archives before <see cref="Emit"/> runs elsewhere.</summary>
    public static IEnumerable<string> SoundScriptPaths(TemplateScripts ts)
    {
        foreach (var d in ts.All)
            foreach (var l in d.Lines)
            {
                var (cmd, arg) = TemplateScripts.Command(l);
                if (cmd.Equals("loadSoundScript", StringComparison.OrdinalIgnoreCase)
                    && ResolveFromScript(d.Source, TemplateScripts.FirstToken(arg)) is { } p) yield return p;
            }
    }

    /// <param name="readFile">Reads an archive path (see <see cref="ResolveFromScript"/>), or returns null. A copy
    /// lives in the level's own folder, so a file its original loads relative to ITS folder - a sound script - is
    /// copied in beside the copy; without this the game client finds an empty sound in the object's list and dies
    /// while the level loads (the dedicated server loads no sounds and never notices).</param>
    public static Output Emit(TemplateScripts ts, IEnumerable<string> placedTemplates,
                              IReadOnlyDictionary<string, PatchedMesh> patches, string levelName, string baseSub,
                              Manifest? previous = null, Func<string, byte[]?>? readFile = null, LightOnly? only = null)
    {
        var extraFiles = new List<(string, byte[])>();
        previous ??= Manifest.Empty;
        var patch = new Dictionary<string, PatchedMesh>(patches, StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        var need = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // Does this template (or anything drawn as part of it) use a patched mesh? A template that is defined more
        // than once with different bodies is not copied: which body the engine keeps is not established.
        bool Needs(string t, int depth)
        {
            if (need.TryGetValue(t, out var known)) return known;
            need[t] = false;                                   // cycle guard
            var d = ts.Object(t);
            if (d is null || depth > 24) return false;
            bool n = GeometriesOf(d).Any(g => patch.ContainsKey(g));
            bool lod = d.Type.Equals("LodObject", StringComparison.OrdinalIgnoreCase);
            foreach (var c in Children(d))
                if ((lod || c.AtOrigin) && Needs(c.Name, depth + 1)) n = true;
            if (n && (d.ConflictingCreates || d.Type.Length == 0)) n = false;
            need[t] = n;
            return n;
        }

        var placed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);     // template -> copy
        foreach (var kv in previous.Copies) names[kv.Key] = kv.Value;
        var taken = new HashSet<string>(names.Values, StringComparer.OrdinalIgnoreCase);

        string CopyName(string t)
        {
            if (names.TryGetValue(t, out var n)) return n;
            string cand = LightmapMeshPatch.PatchedName(t);
            for (int i = 2; taken.Contains(cand) || (ts.Object(cand) is not null && !previous.IsOurs(cand)); i++)
                cand = LightmapMeshPatch.PatchedName(t, "_lm" + i.ToString(CultureInfo.InvariantCulture));
            taken.Add(cand);
            return names[t] = cand;
        }

        foreach (var t in placedTemplates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ObjectAnimation.IsWrapper(t)) { skipped.Add($"{t}: animated - it moves, so it cannot keep a lightmap"); continue; }
            var d = ts.Object(t);
            if (d is null) { skipped.Add($"{t}: no definition found in the level or its mod"); continue; }
            if (d.ConflictingCreates) { skipped.Add($"{t}: defined more than once with different contents"); continue; }
            if (!Needs(t, 0)) { skipped.Add($"{t}: none of its meshes was patched"); continue; }
            placed[t] = CopyName(t);
        }

        // Every template reachable from a placed one that needs copying, children first so the order reads naturally.
        var order = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Collect(string t, int depth)
        {
            if (depth > 24 || !visited.Add(t) || !Needs(t, 0)) return;
            var d = ts.Object(t)!;
            bool lod = d.Type.Equals("LodObject", StringComparison.OrdinalIgnoreCase);
            foreach (var c in Children(d)) if (lod || c.AtOrigin) Collect(c.Name, depth + 1);
            order.Add(t);
        }
        foreach (var t in placed.Keys) Collect(t, 0);

        // Copies an EARLIER run made that this run cannot make again - its original's definition or mesh did not
        // resolve this time - are carried over exactly as they were. The copies' scripts are written whole on every
        // run, and leaving one out while the map's placements still point at it deletes those objects from the game:
        // al_vietnas lost its DC street lamps, walls and towers, crates, barrels and ladders - 19 types - that way
        // (2026-11-29). Their meshes are already in the level; only the scripts are carried.
        var emittedObjs = new HashSet<string>(order.Select(CopyName), StringComparer.OrdinalIgnoreCase);
        var emittedGeos = new HashSet<string>(patch.Values.Select(p => p.Copy), StringComparer.OrdinalIgnoreCase);
        var keptObjs = new List<TemplateScripts.Def>();
        var keptGeos = new List<TemplateScripts.Def>();
        var keptManifest = new List<string>();
        var keptPlaced = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        bool Keep(string copy, int depth)
        {
            if (depth > 24) return false;
            if (emittedObjs.Contains(copy)) return true;
            var d = ts.Object(copy);
            if (d is null || !previous.IsOurs(copy)) return false;
            emittedObjs.Add(copy);
            keptObjs.Add(d);
            foreach (var line in d.Lines)
            {
                var (cmd, arg) = TemplateScripts.Command(line);
                string name = TemplateScripts.FirstToken(arg);
                if (cmd.Equals("geometry", StringComparison.OrdinalIgnoreCase) && !emittedGeos.Contains(name)
                    && previous.Geometries.FirstOrDefault(kv => kv.Value.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } g
                    && ts.Geometry(name) is { } gd)
                {
                    emittedGeos.Add(name);
                    keptGeos.Add(gd);
                    keptManifest.Add($"{Tag} geometry {g.Key} {g.Value}");
                }
                else if (cmd.Equals("addTemplate", StringComparison.OrdinalIgnoreCase)
                         && previous.Copies.FirstOrDefault(kv => kv.Value.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } c
                         && !previous.Placed.ContainsKey(c.Key) && Keep(name, depth + 1))
                    keptManifest.Add($"{Tag} copy {c.Key} {c.Value}");
            }
            return true;
        }
        foreach (var kv in previous.Placed.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (placed.ContainsKey(kv.Key)) continue;
            if (!Keep(kv.Value, 0)) continue;
            keptPlaced[kv.Key] = kv.Value;
            keptManifest.Add($"{Tag} placed {kv.Key} {kv.Value}");
            skipped.Add($"{kv.Key}: could not be made again, so its earlier copy {kv.Value} is kept as it was");
        }

        var crlf = "\r\n";

        // SPLIT geometries (Mesh.MeshSplitter): drawn as their pieces, each with its own lightmap. The template that
        // used the whole mesh takes piece 0 - it keeps its name, its collision (piece 0 carries all of it) and so
        // anything bound to it by name - and the other pieces become children at its origin. This is written from the
        // manifest on every run, so making more objects lightmap-ready never quietly puts the whole mesh back.
        var splits = previous.Splits;
        var splitOwners = new List<(string Owner, string Geometry)>();
        List<string> SplitBody(string owner, IEnumerable<string> lines)
        {
            var res = SplitTemplateBody(owner, lines, splits, out var g);
            if (g is not null && !splitOwners.Any(o => o.Owner.Equals(owner, StringComparison.OrdinalIgnoreCase))) splitOwners.Add((owner, g));
            return res;
        }

        var objs = new StringBuilder();
        objs.Append("rem RefractorForge: lightmap-ready copies of objects whose meshes had no lightmap unwrap.").Append(crlf);
        objs.Append("rem Each is its original definition line for line; only the names of patched meshes and copied children differ.").Append(crlf);
        if (only is not null) objs.Append($"{Tag} option lightonly {only.Tag}").Append(crlf);
        foreach (var kv in placed.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            objs.Append($"{Tag} placed {kv.Key} {kv.Value}").Append(crlf);
        foreach (var t in order.Where(t => !placed.ContainsKey(t)).OrderBy(t => t, StringComparer.OrdinalIgnoreCase))
            objs.Append($"{Tag} copy {t} {CopyName(t)}").Append(crlf);
        foreach (var p in patch.Values.OrderBy(p => p.Geometry, StringComparer.OrdinalIgnoreCase))
            objs.Append($"{Tag} geometry {p.Geometry} {p.Copy}").Append(crlf);
        foreach (var l in keptManifest) objs.Append(l).Append(crlf);
        var body = new StringBuilder();

        foreach (var t in order)
        {
            var d = ts.Object(t)!;
            bool lod = d.Type.Equals("LodObject", StringComparison.OrdinalIgnoreCase);
            var copyChild = new HashSet<int>();
            foreach (var c in Children(d))
                if ((lod || c.AtOrigin) && need.TryGetValue(c.Name, out var cn) && cn) copyChild.Add(c.LineIndex);

            body.Append($"ObjectTemplate.create {d.Type} {CopyName(t)}").Append(crlf);
            var written = new List<string>();
            for (int i = 0; i < d.Lines.Count; i++)
            {
                string line = d.Lines[i];
                var (cmd, arg) = TemplateScripts.Command(line);
                string prefix = line[..line.IndexOf('.')];          // keep the file's own spelling of the family
                if (cmd.Equals("geometry", StringComparison.OrdinalIgnoreCase) && patch.TryGetValue(TemplateScripts.FirstToken(arg), out var pm))
                    line = $"{prefix}.geometry {pm.Copy}";
                else if (copyChild.Contains(i))
                    line = $"{prefix}.addTemplate {CopyName(TemplateScripts.FirstToken(arg))}";
                else if (cmd.Equals("loadSoundScript", StringComparison.OrdinalIgnoreCase)
                         && ResolveFromScript(d.Source, TemplateScripts.FirstToken(arg)) is { } snd)
                {
                    // The original loads this from beside ITS script; the copy's script is in the level, so the file
                    // goes there too, in a folder of its own so two originals' same-named scripts cannot collide.
                    var bytes = readFile?.Invoke(snd);
                    string leaf = snd[(snd.LastIndexOf('/') + 1)..];
                    if (bytes is not null)
                    {
                        string rel = $"Sounds/{t}/{leaf}";
                        if (!extraFiles.Any(f => f.Item1.Equals($"Objects/{Folder}/{rel}", StringComparison.OrdinalIgnoreCase)))
                            extraFiles.Add(($"Objects/{Folder}/{rel}", bytes));
                        line = $"{prefix}.loadSoundScript {rel}";
                    }
                    else
                    {
                        // Left pointing at a file that is not there, the game client crashes loading the level.
                        line = $"rem RefractorForge: the original's sound script {snd} was not found, so this copy has no sound";
                        skipped.Add($"{t}: copied without its sound - {snd} was not found");
                    }
                }
                written.Add(line);
            }
            foreach (var l in SplitBody(CopyName(t), written)) body.Append(l).Append(crlf);
            body.Append(crlf);
        }

        foreach (var d in keptObjs)
        {
            body.Append($"ObjectTemplate.create {d.Type} {d.Name}").Append(crlf);
            foreach (var l in SplitBody(d.Name, d.Lines)) body.Append(l).Append(crlf);
            body.Append(crlf);
        }

        // The pieces' own templates, and the split lines of the manifest - only for splits something still draws.
        var pieceDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (owner, g) in splitOwners)
        {
            if (!pieceDefs.Add(g)) continue;
            objs.Append($"{Tag} split {g} {splits[g].ToString(CultureInfo.InvariantCulture)}").Append(crlf);
            AppendPieceTemplates(body, owner, g, splits[g]);
        }
        objs.Append(crlf).Append(body);

        var geo = new StringBuilder();
        foreach (var p in patch.Values.OrderBy(p => p.Geometry, StringComparer.OrdinalIgnoreCase))
        {
            var d = ts.Geometry(p.Geometry);
            geo.Append($"GeometryTemplate.create {(d is { Type.Length: > 0 } ? d.Type : "StandardMesh")} {p.Copy}").Append(crlf);
            geo.Append($"GeometryTemplate.file ../{baseSub}/levels/{levelName}/StandardMesh/{p.Copy}").Append(crlf);
            if (d is not null)
                foreach (var l in d.Lines)
                    if (!TemplateScripts.Command(l).Cmd.Equals("file", StringComparison.OrdinalIgnoreCase))
                        geo.Append(l).Append(crlf);
            geo.Append(crlf);
        }

        foreach (var d in keptGeos)
        {
            geo.Append($"GeometryTemplate.create {(d.Type.Length > 0 ? d.Type : "StandardMesh")} {d.Name}").Append(crlf);
            foreach (var l in d.Lines) geo.Append(l).Append(crlf);
            geo.Append(crlf);
        }

        foreach (var g in pieceDefs) AppendPieceGeometries(geo, g, splits[g], levelName, baseSub);

        var enc = Encoding.Latin1;
        var files = new List<(string, byte[])>();
        foreach (var p in patch.Values)
        {
            files.Add(($"StandardMesh/{p.Copy}.sm", p.Sm));
            var rsBytes = enc.GetBytes(p.Rs.Replace("\r\n", "\n").Replace("\n", crlf));
            files.Add(($"StandardMesh/{p.Copy}.rs", rsBytes));
            // A split mesh's pieces keep their cut meshes (the cut does not depend on the copy's unwrap) but take the
            // copy's shader, so a change of recipe reaches them too.
            if (pieceDefs.Contains(p.Copy))
                for (int k = 0; k < splits[p.Copy]; k++) files.Add(($"StandardMesh/{Mesh.MeshSplitter.PieceMesh(p.Copy, k)}.rs", rsBytes));
        }
        // Geometries first, as the level's own object folders do (al_vietnas: "run geometries / run objects").
        files.Add(($"Objects/{Folder}/{Folder}.con", enc.GetBytes($"run Geometries{crlf}run Objects{crlf}")));
        files.Add(($"Objects/{Folder}/Geometries.con", enc.GetBytes(geo.ToString())));
        files.Add(($"Objects/{Folder}/Objects.con", enc.GetBytes(objs.ToString())));
        files.AddRange(extraFiles);
        foreach (var kv in keptPlaced) placed.TryAdd(kv.Key, kv.Value);
        return new Output(files, placed, skipped);
    }

    /// <summary>The split geometry <paramref name="geometry"/> stands for - itself, or the split's piece 0 - or null.</summary>
    private static string? SplitOf(string geometry, IReadOnlyDictionary<string, int> splits)
    {
        foreach (var g in splits.Keys)
            if (geometry.Equals(g, StringComparison.OrdinalIgnoreCase)
                || geometry.Equals(Mesh.MeshSplitter.PieceMesh(g, 0), StringComparison.OrdinalIgnoreCase)) return g;
        return null;
    }

    /// <summary>
    /// One template's body with a split geometry drawn as its pieces: the geometry line points at piece 0 and the
    /// other pieces are added as children at the origin, unless the body has them already (a second run). A body
    /// using no split geometry comes back unchanged, with <paramref name="geometry"/> null.
    /// </summary>
    private static List<string> SplitTemplateBody(string owner, IEnumerable<string> body, IReadOnlyDictionary<string, int> splits,
                                                  out string? geometry)
    {
        geometry = null;
        var lines = body.ToList();
        for (int i = 0; i < lines.Count; i++)
        {
            var (cmd, arg) = TemplateScripts.Command(lines[i]);
            if (!cmd.Equals("geometry", StringComparison.OrdinalIgnoreCase) || SplitOf(TemplateScripts.FirstToken(arg), splits) is not { } g) continue;
            string prefix = lines[i][..lines[i].IndexOf('.')];
            lines[i] = $"{prefix}.geometry {Mesh.MeshSplitter.PieceMesh(g, 0)}";
            string first = Mesh.MeshSplitter.PieceTemplate(owner, 1);
            bool has = lines.Any(l => TemplateScripts.Command(l) is var c && c.Cmd.Equals("addTemplate", StringComparison.OrdinalIgnoreCase)
                                      && TemplateScripts.FirstToken(c.Arg).Equals(first, StringComparison.OrdinalIgnoreCase));
            if (!has)
                for (int k = 1; k < splits[g]; k++)
                {
                    lines.Add($"{prefix}.addTemplate {Mesh.MeshSplitter.PieceTemplate(owner, k)}");
                    lines.Add($"{prefix}.setPosition 0/0/0");
                }
            geometry = g;
            break;
        }
        return lines;
    }

    /// <summary>The child templates of a split's pieces 1..n-1: drawn only, no collision (piece 0 carries all of it).</summary>
    private static void AppendPieceTemplates(StringBuilder sb, string owner, string geometry, int pieces)
    {
        for (int k = 1; k < pieces; k++)
            sb.Append($"ObjectTemplate.create SimpleObject {Mesh.MeshSplitter.PieceTemplate(owner, k)}\r\n")
              .Append($"ObjectTemplate.geometry {Mesh.MeshSplitter.PieceMesh(geometry, k)}\r\n")
              .Append("ObjectTemplate.HasCollisionPhysics 0\r\n\r\n");
    }

    private static void AppendPieceGeometries(StringBuilder sb, string geometry, int pieces, string levelName, string baseSub)
    {
        for (int k = 0; k < pieces; k++)
        {
            string pm = Mesh.MeshSplitter.PieceMesh(geometry, k);
            sb.Append($"GeometryTemplate.create StandardMesh {pm}\r\n")
              .Append($"GeometryTemplate.file ../{baseSub}/levels/{levelName}/StandardMesh/{pm}\r\n\r\n");
        }
    }

    /// <summary>
    /// Record a NEW split in the copies' scripts as they stand: the manifest line (so every later run keeps it - see
    /// <see cref="Emit"/>), every template drawing <paramref name="geometry"/> pointed at its pieces, and the pieces'
    /// templates and geometries. The pieces' mesh files (<c>StandardMesh/&lt;PieceMesh&gt;.sm/.rs</c>) are the caller's
    /// to write. Returns the two scripts unchanged, with <paramref name="owners"/> 0, when nothing draws the geometry.
    /// </summary>
    public static (string Objects, string Geometries) ApplySplit(string objectsCon, string geometriesCon, string geometry, int pieces,
                                                                  string levelName, string baseSub, out int owners)
    {
        var splits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [geometry] = pieces };
        var lines = objectsCon.Replace("\r\n", "\n").Split('\n').ToList();
        var outLines = new List<string>();
        var found = new List<string>();
        int lastTag = -1;
        for (int i = 0; i < lines.Count;)
        {
            var (cmd, arg) = TemplateScripts.Command(lines[i]);
            if (lines[i].TrimStart().StartsWith(Tag, StringComparison.OrdinalIgnoreCase)) lastTag = outLines.Count;
            if (!cmd.Equals("create", StringComparison.OrdinalIgnoreCase) || !lines[i].TrimStart().StartsWith("ObjectTemplate.", StringComparison.OrdinalIgnoreCase))
            { outLines.Add(lines[i]); i++; continue; }
            var parts = arg.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string owner = parts.Length >= 2 ? parts[1] : "";
            outLines.Add(lines[i]); i++;
            var body = new List<string>();
            while (i < lines.Count && lines[i].Trim().Length > 0 && !(TemplateScripts.Command(lines[i]).Cmd.Equals("create", StringComparison.OrdinalIgnoreCase)))
                body.Add(lines[i++]);
            var res = SplitTemplateBody(owner, body, splits, out var g);
            if (g is not null) found.Add(owner);
            outLines.AddRange(res);
        }
        owners = found.Count;
        if (owners == 0) return (objectsCon, geometriesCon);
        outLines.Insert(lastTag + 1, $"{Tag} split {geometry} {pieces.ToString(CultureInfo.InvariantCulture)}");
        var text = string.Join("\r\n", outLines).TrimEnd() + "\r\n\r\n";
        var sb = new StringBuilder(text);
        foreach (var o in found) AppendPieceTemplates(sb, o, geometry, pieces);
        var geo = new StringBuilder(geometriesCon.Replace("\r\n", "\n").Replace("\n", "\r\n").TrimEnd()).Append("\r\n\r\n");
        AppendPieceGeometries(geo, geometry, pieces, levelName, baseSub);
        return (sb.ToString(), geo.ToString());
    }

    /// <summary>Make sure the level's <c>Objects/Objects.con</c> runs the copies. Idempotent.</summary>
    public static string PatchObjectsCon(string? existing)
        => DecalObject.PatchObjectsCon(existing, RunLine);

    /// <summary>
    /// Make sure <c>Init.con</c> runs the level's Objects folder. Only that line: unlike a decal, a lightmap-ready copy
    /// needs no texture path. Appended at the end, which is before the engine creates the static objects - it loads
    /// <c>StaticObjects.con</c> itself once Init.con has finished.
    /// </summary>
    public static string PatchInitCon(string existing)
    {
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Any(l => l.Trim().Equals("run Objects/Objects", StringComparison.OrdinalIgnoreCase))) return existing;
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        lines.Add("run Objects/Objects");
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>
    /// Point every underground map at the template that is actually PLACED. The engine binds a map to one template by
    /// name - <c>mapManager.addObjectMap o_sewers_A_M1 SewersAMap ...</c> - and making a tunnel lightmap-ready points its
    /// placements at a copy (<c>o_sewers_a_lm_m1</c>, whose lights child was patched). The map was then bound to a
    /// template nothing in the level used, and the underground map never came up (al_vietnas, 2026-09-11). Pointing
    /// the copies back at their originals needs the reverse. A map whose template is placed, or that no pairing in
    /// the manifest explains, is left exactly as it was.
    /// </summary>
    public static List<Terrain.EnvironmentSettings.ObjectMap> RebindObjectMaps(
        IEnumerable<Terrain.EnvironmentSettings.ObjectMap> maps, ISet<string> placedTemplates, Manifest manifest, out bool changed)
    {
        changed = false;
        var result = new List<Terrain.EnvironmentSettings.ObjectMap>();
        foreach (var m in maps)
        {
            string t = m.Template;
            if (!placedTemplates.Contains(t))
            {
                if (manifest.Placed.TryGetValue(t, out var copy) && placedTemplates.Contains(copy)) t = copy;
                else if (manifest.OriginalOf(t) is { } orig && placedTemplates.Contains(orig)) t = orig;
            }
            // One map per template: a level that bound both the original and its copy keeps the first.
            if (result.Any(r => r.Template.Equals(t, StringComparison.OrdinalIgnoreCase))) { changed = true; continue; }
            if (!t.Equals(m.Template, StringComparison.Ordinal)) { changed = true; result.Add(m with { Template = t }); }
            else result.Add(m);
        }
        return result;
    }
}
