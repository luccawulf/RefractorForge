using System.Text;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Mesh;
using RefractorForge.Formats.Rfa;

namespace RefractorForge.Formats.Con;

/// <summary>
/// A picture you can place: a flat mesh carrying a texture of your own, registered as a level-local object so
/// it ships inside the map and needs nothing from the mod.
///
/// Refractor has no decal primitive; posters, signs and scorch marks in retail maps are ordinary SimpleObjects
/// with a quad mesh. This builds one the way Easter Island's Sign_Credits is built - which is the shape the
/// engine is known to load:
///
///   Objects/&lt;Name&gt;/Objects.con      ObjectTemplate.create SimpleObject + geometry + no collision
///   Objects/&lt;Name&gt;/Geometries.con   GeometryTemplate StandardMesh -> ../bf1942/levels/&lt;Level&gt;/StandardMesh/&lt;Name&gt;
///   Objects/objects.con              run &lt;Name&gt;/&lt;Name&gt;   (one line per object; created if absent)
///   Objects/&lt;Name&gt;/&lt;Name&gt;.con        run Objects / run Geometries
///   StandardMesh/&lt;Name&gt;.sm + .rs      the quad and the shader binding its material to the texture
///   Texture/&lt;texture&gt;.dds            the picture, found via textureManager.alternativePath in Init.con
///
/// The quad stands upright facing -Z with its origin at the bottom centre, so it drops onto the ground like a
/// sign and rotates about its base.
/// </summary>
public static class DecalObject
{
    public sealed record Built(string Template, List<(string RelPath, byte[] Bytes)> Files, string RunLine, ObjMesh Mesh);

    /// <param name="levelName">The level folder name, as it appears under &lt;baseSub&gt;/levels/.</param>
    /// <param name="name">Template name (letters, digits, underscore).</param>
    /// <param name="widthMeters">Quad width.</param>
    /// <param name="heightMeters">Quad height.</param>
    /// <param name="textureName">Texture file name without extension, written to Texture/.</param>
    /// <param name="ddsBytes">The texture, already encoded as DDS.</param>
    /// <param name="flat">Lay it flat on the ground (a scorch mark) instead of standing it up (a poster).</param>
    /// <param name="doubleSided">Emit a second, reversed quad so it is visible from behind.</param>
    /// <param name="baseSub">The game's archive mount root: "bf1942" or "BfVietnam". The two games share no
    /// namespace, so a BF1942 path resolves to nothing in Vietnam and the object silently gets no mesh.</param>
    /// <param name="selfIllum">Lift the decal out of the scene's shading so it stays readable where the sun does
    /// not reach. The engine shades a mesh as <c>saturate(2*(prelight*N.L + ambient)) * texture</c>, so a sign in a
    /// tunnel or an alley is multiplied down to its ambient; <c>selfillum</c> puts a floor under that. 0 = shaded
    /// like everything else, 1 = renders at the texture's own brightness everywhere.</param>
    /// <param name="textureRef">When set, the shader points at this reference VERBATIM instead of the level's
    /// <c>Texture/</c> folder, and no picture file is emitted. A Bink movie path (<c>Mods/&lt;mod&gt;/Movies/x.bik</c>)
    /// makes a video decal: the texture loader plays Bink paths, the trick the mod movie-screens use.</param>
    public static Built Build(string levelName, string name, float widthMeters, float heightMeters,
                              string textureName, byte[]? ddsBytes, bool flat = false, bool doubleSided = true,
                              string baseSub = "bf1942", string? textureRef = null,
                              string? soundScript = null, float soundRadius = 0f, bool soundAutoPlay = true,
                              float uMax = 1f, float vMax = 1f, float maxDrawDistance = 0f,
                              bool additive = false, float selfIllum = 0f)
    {
        name = Sanitize(name);
        textureName = Sanitize(textureName);
        // The engine binds a mesh section to a shader by the MATERIAL NAME stored in the .sm, looked up in one
        // global registry — so follow DICE's <Mesh>_MaterialN convention rather than naming it after the user's
        // picture, which could collide with a mod's material.
        string material = name + "_Material0";
        var mesh = Quad(widthMeters, heightMeters, material, flat, doubleSided, uMax, vMax);
        return Emit(levelName, name, mesh, textureName, ddsBytes, baseSub, textureRef, soundScript, soundAutoPlay,
                    maxDrawDistance, additive, selfIllum);
    }

    /// <summary>
    /// The six-file level-local object recipe for ANY single-material mesh whose material is named
    /// <c>&lt;name&gt;_Material0</c> - the decal's quad, a lamp's glow cross, whatever the caller built. Split out
    /// of <see cref="Build"/> so every level-local object goes to disk by the one path that has been proven to
    /// load in both games, rather than each recipe growing its own copy of it.
    /// </summary>
    public static Built Emit(string levelName, string name, ObjMesh mesh, string textureName, byte[]? ddsBytes,
                             string baseSub = "bf1942", string? textureRef = null, string? soundScript = null,
                             bool soundAutoPlay = true, float maxDrawDistance = 0f, bool additive = false,
                             float selfIllum = 0f, bool glowTwoSided = true)
    {
        name = Sanitize(name);
        textureName = Sanitize(textureName);
        string material = name + "_Material0";

        var files = new List<(string, byte[])>();
        var crlf = new UTF8Encoding(false);

        files.Add(($"StandardMesh/{name}.sm", StandardMeshWriter.Write(mesh)));

        // The .rs binds the material to the texture. The grammar's two hard rules — a semicolon on every statement,
        // a folder-qualified texture — live in RsWriter now, so this recipe and the model importer's cannot drift
        // apart. `transparent false` + alphaTestRef is retail's cut-out recipe (blending would also need
        // `depthWrite false`, and a photo is opaque anyway); twosided because a decal is a flat sheet.
        string texLine = textureRef is not null ? textureRef : "texture/" + textureName;
        // `additive` swaps the cut-out recipe for the engine's own glow recipe, so the same six files can carry a
        // pool of lamplight instead of a picture. See RsWriter.Glow.
        string rs = Mesh.RsWriter.Write(new[] {
            additive
                ? Mesh.RsWriter.Glow(material, texLine, glowTwoSided)
                : new Mesh.RsWriter.Material(material, texLine, new Vec3(1, 1, 1), AlphaTestRef: 0.5f, TwoSided: true,
                                             SelfIllum: selfIllum > 0f ? new Vec3(selfIllum, selfIllum, selfIllum) : null) });
        files.Add(($"StandardMesh/{name}.rs", crlf.GetBytes(rs)));
        if (textureRef is null && ddsBytes is not null) files.Add(($"Texture/{textureName}.dds", ddsBytes));

        // The full 0..5 LOD ramp every shipped Geometries.con writes; the last entry is the far distance, so a
        // truncated ramp makes the decal stop drawing long before the level's view distance.
        //
        // That last number matters for more than drawing when the object carries a look-at sound: with no
        // autoPlaySound the engine plays the sound while the object is DRAWN, so the far LOD distance is also how far
        // away it can be heard. Left at 1000 a screen is audible from across the map the moment you glance at it.
        float far = maxDrawDistance > 0f ? maxDrawDistance : 1000f;
        string F1(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string geom =
            $"GeometryTemplate.create StandardMesh {name}\r\n" +
            $"GeometryTemplate.file ../{baseSub}/levels/{levelName}/StandardMesh/{name}\r\n" +
            "GeometryTemplate.setLodDistance 0 0\r\n" +
            $"GeometryTemplate.setLodDistance 1 {F1(far * 0.1f)}\r\n" +
            $"GeometryTemplate.setLodDistance 2 {F1(far * 0.2f)}\r\n" +
            $"GeometryTemplate.setLodDistance 3 {F1(far * 0.4f)}\r\n" +
            $"GeometryTemplate.setLodDistance 4 {F1(far * 0.6f)}\r\n" +
            $"GeometryTemplate.setLodDistance 5 {F1(far)}\r\n\r\n";
        files.Add(($"Objects/{name}/Geometries.con", crlf.GetBytes(geom)));

        // A sound script on the object itself is how the engine gives a thing a voice, and it puts the sound exactly
        // where the object is - the middle of a video screen. No triggerRadius: that belongs to AreaObject, and on a
        // SimpleObject the engine rejects it ("unknown function triggerRadius"). How far the sound carries comes from
        // the script's minDistance and its Distance->Volume ramp instead.
        //
        // autoPlaySound is what makes it an AMBIENT: started with the level and heard by distance. Every retail object
        // that hums, broadcasts or plays music has it (o_gen_sound_m1, the Hue speakers, the PA system). WITHOUT it the
        // sound rides the object's visibility - it starts when the object is drawn and stops when you look away, at
        // full volume either way. That is a real effect and worth keeping as a choice, so it is a parameter.
        string sound = soundScript is { Length: > 0 }
            ? (soundAutoPlay ? "ObjectTemplate.autoPlaySound 1\r\n" : "") + $"ObjectTemplate.loadSoundScript {soundScript}\r\n"
            : "";
        string obj =
            $"ObjectTemplate.create SimpleObject {name}\r\n" +
            $"ObjectTemplate.geometry {name}\r\n" +
            // hasCollisionPhysics - the only spelling in BfVietnam.exe's command table. "setHasCollisionPhysics", which
            // this wrote before, is not a command at all: the engine skipped the line and the decal kept its default.
            "ObjectTemplate.hasCollisionPhysics 0\r\n" +
            sound + "\r\n";
        files.Add(($"Objects/{name}/Objects.con", crlf.GetBytes(obj)));

        files.Add(($"Objects/{name}/{name}.con", crlf.GetBytes("run Objects\r\nrun Geometries\r\n")));

        return new Built(name, files, $"run {name}/{name}", mesh);
    }

    /// <summary>Add the object's run line to Objects/objects.con, creating the file if the level has none.</summary>
    public static string PatchObjectsCon(string? existing, string runLine)
    {
        var lines = (existing ?? "").Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Any(l => l.Trim().Equals(runLine, StringComparison.OrdinalIgnoreCase))) return string.Join("\r\n", lines);
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        lines.Add(runLine);
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>
    /// Make sure Init.con runs the level's Objects folder and looks in its Texture folder. Both lines are what
    /// retail levels with local objects carry; adding them when absent is what makes a decal appear at all.
    /// </summary>
    public static string PatchInitCon(string existing, string levelName, string baseSub = "bf1942")
    {
        var lines = existing.Replace("\r\n", "\n").Split('\n').ToList();
        bool hasRun = lines.Any(l => l.Trim().Equals("run Objects/Objects", StringComparison.OrdinalIgnoreCase)
                                  || l.Trim().Equals("run Objects/objects", StringComparison.OrdinalIgnoreCase));
        string texLine = $"textureManager.alternativePath {baseSub}/levels/{levelName}/Texture";
        bool hasTex = lines.Any(l => l.Trim().Equals(texLine, StringComparison.OrdinalIgnoreCase));
        if (hasRun && hasTex) return existing;

        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        lines.Add("");
        lines.Add("rem RefractorForge level-local objects");
        if (!hasTex) lines.Add(texLine);
        if (!hasRun) lines.Add("run Objects/Objects");
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <param name="uMax">How much of the texture's width the picture actually fills. A still image is resized to a
    /// power of two so it fills all of it (1.0); a VIDEO is not - the engine decodes Bink frames into a power-of-two
    /// texture and leaves the rest black, so a 1920x800 movie fills 1920/2048 across and 800/1024 down. Mapping the
    /// quad 0..1 over that showed the padding as black bands along two edges.</param>
    private static ObjMesh Quad(float w, float h, string material, bool flat, bool doubleSided,
                                float uMax = 1f, float vMax = 1f)
    {
        var mesh = new ObjMesh();
        var sub = new ObjSubMesh { Material = material };
        float hw = w * 0.5f;

        Vec3[] pos; Vec3 n;
        if (flat)
        {
            // On the ground, facing up, origin at its centre.
            float hh = h * 0.5f;
            pos = new[] { new Vec3(-hw, 0.02f, -hh), new Vec3(hw, 0.02f, -hh), new Vec3(hw, 0.02f, hh), new Vec3(-hw, 0.02f, hh) };
            n = new Vec3(0, 1, 0);
        }
        else
        {
            // Upright, facing -Z, origin at bottom centre.
            pos = new[] { new Vec3(-hw, 0f, 0f), new Vec3(hw, 0f, 0f), new Vec3(hw, h, 0f), new Vec3(-hw, h, 0f) };
            n = new Vec3(0, 0, -1);
        }
        float um = uMax > 0f ? uMax : 1f, vm = vMax > 0f ? vMax : 1f;
        (float, float)[] uv = { (0f, vm), (um, vm), (um, 0f), (0f, 0f) };

        void AddQuad(bool reverse)
        {
            int b = sub.Positions.Count;
            for (int i = 0; i < 4; i++)
            {
                sub.Positions.Add(pos[i]);
                sub.Normals.Add(reverse ? new Vec3(-n.X, -n.Y, -n.Z) : n);
                sub.Uvs.Add(uv[i]);
            }
            if (!reverse) { sub.Faces.Add((b, b + 1, b + 2)); sub.Faces.Add((b, b + 2, b + 3)); }
            else { sub.Faces.Add((b, b + 2, b + 1)); sub.Faces.Add((b, b + 3, b + 2)); }
        }
        AddQuad(false);
        if (doubleSided) AddQuad(true);

        mesh.SubMeshes.Add(sub);
        float minX = pos.Min(p => p.X), maxX = pos.Max(p => p.X);
        float minY = pos.Min(p => p.Y), maxY = pos.Max(p => p.Y);
        float minZ = pos.Min(p => p.Z), maxZ = pos.Max(p => p.Z);
        // A quad is flat, so one axis of its box has zero thickness. Retail sign meshes carry a centimetre or so
        // there (Easter Island's Sign_Credits: z from -0.01 to 0.01); a degenerate box is the kind of thing a
        // culling or bounding-sphere routine divides by, so give it the same small thickness.
        const float pad = 0.02f;
        if (maxX - minX < pad) { minX -= pad; maxX += pad; }
        if (maxY - minY < pad) { minY -= pad; maxY += pad; }
        if (maxZ - minZ < pad) { minZ -= pad; maxZ += pad; }
        mesh.BoundingBox[0] = minX; mesh.BoundingBox[1] = minY; mesh.BoundingBox[2] = minZ;
        mesh.BoundingBox[3] = maxX; mesh.BoundingBox[4] = maxY; mesh.BoundingBox[5] = maxZ;
        return mesh;
    }

    public static string Sanitize(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in raw) sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        var s = sb.ToString().Trim('_');
        if (s.Length == 0) s = "decal";
        if (char.IsDigit(s[0])) s = "d_" + s;
        return s;
    }
}
