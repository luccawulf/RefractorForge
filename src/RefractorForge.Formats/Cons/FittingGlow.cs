using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Mesh;
using RefractorForge.Formats.Rfa;

namespace RefractorForge.Formats.Con;

/// <summary>
/// A glow made to FIT a lamp: its own glass, lit up. <see cref="LampGlow"/> stands a soft ball of crossed quads at a
/// light, which reads as "a light is here" but not as this lamp's glass - and its flat quads cut visibly into the wall
/// a wall lamp hangs on. This takes the lamp mesh's glass faces themselves (the street lamp's lens, the sewer fitting's
/// caged globe) and builds an additive object out of them, placed exactly where the lamp is:
/// <list type="bullet">
/// <item>an INNER shell - the glass faces nudged a few millimetres out along their normals, on the lamp's own texture
/// layout, with a glow texture made from the lamp's texture: bright where the original shows glass, dark where it shows
/// anything else, so the bars painted across the sewer globe stay dark;</item>
/// <item>an OUTER shell - the same faces grown about their fitting's centre and softened, a faint halo that hugs the
/// shape instead of a sprite cutting through the wall.</item>
/// </list>
/// Both in the light's colour, drawn with the engine's own additive glow material (<see cref="RsWriter.Glow"/>), so the
/// glass shines whatever the lighting around it, which a lightmap cannot do.
/// </summary>
public static class FittingGlow
{
    /// <summary>Every fitted glow starts with this - not <see cref="LampGlow.Prefix"/>, whose objects the editor sweeps
    /// and re-places from the lights on every rebuild.</summary>
    public const string Prefix = "rf_fitglow_";

    /// <summary>How far the inner shell sits out from the glass, so it never fights the glass for depth.</summary>
    public const float InnerOffset = 0.004f;

    /// <summary>How much larger the outer shell is than the glass, about each fitting's centre.</summary>
    public const float OuterScale = 1.3f;

    /// <summary>One glass triangle in the lamp mesh's space, with its normals and texture coordinates.</summary>
    public readonly record struct GlassTri(Vector3 A, Vector3 B, Vector3 C, Vector3 NA, Vector3 NB, Vector3 NC,
                                           Vector2 UA, Vector2 UB, Vector2 UC);

    /// <summary>Does a texture name a lamp's glass (or a light fitting whose glass is painted into it)?</summary>
    public static bool IsGlassTexture(string? texture)
    {
        if (string.IsNullOrEmpty(texture)) return false;
        var leaf = texture.Replace('\\', '/');
        leaf = leaf[(leaf.LastIndexOf('/') + 1)..].ToLowerInvariant();
        return leaf.Contains("glass") || leaf.Contains("light") || leaf.Contains("lamp") || leaf.Contains("bulb") || leaf.Contains("lantern");
    }

    /// <summary>A texel is glass when it is bright: the lamps' glass is painted pale (the sewer globe's cream, the
    /// street lamp's frosted white), their metal dark.</summary>
    public static bool IsGlassTexel(byte r, byte g, byte b) => (0.299f * r + 0.587f * g + 0.114f * b) / 255f >= 0.6f;

    /// <summary>
    /// The glass faces of one material: those where at least <paramref name="minShare"/> of the texture under the face is
    /// glass (<see cref="IsGlassTexel"/>), sampled on a small grid across the triangle. A face of the sewer globe is
    /// mostly cream with bars across it; a face of its metal base has no cream at all.
    /// </summary>
    public static List<GlassTri> SelectGlass(SmMaterial m, byte[] texRgba, int texW, int texH, float minShare = 0.25f)
    {
        var res = new List<GlassTri>();
        if (m.Uvs.Length < m.Vertices.Length) return res;
        foreach (var (a, b, c) in m.Faces)
        {
            var ua = Uv(m, a); var ub = Uv(m, b); var uc = Uv(m, c);
            int n = 0, glass = 0;
            const int S = 6;
            for (int i = 0; i <= S; i++)
                for (int j = 0; i + j <= S; j++)
                {
                    float wa = (S - i - j) / (float)S, wb = i / (float)S, wc = j / (float)S;
                    var uv = ua * wa + ub * wb + uc * wc;
                    int px = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * texW), 0, texW - 1);
                    int py = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * texH), 0, texH - 1);
                    int o = (py * texW + px) * 4;
                    n++; if (IsGlassTexel(texRgba[o], texRgba[o + 1], texRgba[o + 2])) glass++;
                }
            if (glass < minShare * n) continue;
            res.Add(new GlassTri(V(m.Vertices[a]), V(m.Vertices[b]), V(m.Vertices[c]),
                                 N(m, a), N(m, b), N(m, c), ua, ub, uc));
        }
        return res;
    }

    /// <summary>
    /// The glow texture: the top half is the inner shell's (the lamp's texture turned to light - glass texels in the lamp
    /// colour, hotter toward white where the glass is brightest, everything else transparent), the bottom half the outer
    /// shell's (the same mask blurred, faint). One texture for both, so the object is one material.
    /// </summary>
    public static byte[] Texture(byte[] srcRgba, int srcW, int srcH, Vector3 colour, int size = 256, float brightness = 1f)
    {
        var mask = new float[srcW * srcH];
        var lum = new float[srcW * srcH];
        for (int i = 0; i < mask.Length; i++)
        {
            int o = i * 4;
            float l = (0.299f * srcRgba[o] + 0.587f * srcRgba[o + 1] + 0.114f * srcRgba[o + 2]) / 255f;
            lum[i] = l;
            mask[i] = Math.Clamp((l - 0.5f) / 0.2f, 0f, 1f);                 // a soft edge between glass and frame
        }
        var blur = Blur(mask, srcW, srcH, Math.Max(2, srcW / 32));
        var px = new byte[size * size * 4];
        int half = size / 2;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool outer = y >= half;
                float v = ((outer ? y - half : y) + 0.5f) / half, u = (x + 0.5f) / size;
                int sx = Math.Clamp((int)(u * srcW), 0, srcW - 1), sy = Math.Clamp((int)(v * srcH), 0, srcH - 1);
                int si = sy * srcW + sx;
                Vector3 rgb; float a;
                if (!outer)
                {
                    float hot = MathF.Max(0f, lum[si] - 0.75f) * 2f;                 // the brightest glass leans white
                    rgb = Vector3.Min(Vector3.One, colour * brightness * (0.75f + 0.25f * lum[si]) + new Vector3(hot * 0.5f));
                    a = Math.Clamp(mask[si] * 0.95f, 0f, 1f);
                }
                else
                {
                    rgb = Vector3.Min(Vector3.One, colour * brightness);
                    a = Math.Clamp(blur[si] * 0.35f, 0f, 1f);
                }
                int o = (y * size + x) * 4;
                px[o] = (byte)(rgb.X * 255f + 0.5f); px[o + 1] = (byte)(rgb.Y * 255f + 0.5f); px[o + 2] = (byte)(rgb.Z * 255f + 0.5f);
                px[o + 3] = (byte)(a * 255f + 0.5f);
            }
        return px;
    }

    /// <summary>
    /// The two shells. Each separate fitting (glass faces joined by shared corners) grows about its own centre, so a
    /// mesh holding 48 sewer lamps gets 48 halos, each around its own globe.
    /// </summary>
    public static ObjMesh Shells(IReadOnlyList<GlassTri> tris, string material)
    {
        var mesh = new ObjMesh();
        var sub = new ObjSubMesh { Material = material };
        var groups = Fittings(tris);
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        void Add(Vector3 p, Vector3 n, Vector2 uv, bool outer)
        {
            sub.Positions.Add(new Vec3(p.X, p.Y, p.Z));
            sub.Normals.Add(new Vec3(n.X, n.Y, n.Z));
            float u = uv.X - MathF.Floor(uv.X), v = uv.Y - MathF.Floor(uv.Y);
            // A coordinate of exactly 1 wraps to 0 above; keep it on its own edge instead.
            if (uv.X > 0f && u == 0f) u = 1f;
            if (uv.Y > 0f && v == 0f) v = 1f;
            sub.Uvs.Add((u, outer ? 0.5f + v * 0.5f : v * 0.5f));
            lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
        }
        foreach (var g in groups)
        {
            var centre = Vector3.Zero; int k = 0;
            foreach (int i in g) { centre += tris[i].A + tris[i].B + tris[i].C; k += 3; }
            centre /= k;
            for (int pass = 0; pass < 2; pass++)
            {
                bool outer = pass == 1;
                foreach (int i in g)
                {
                    var t = tris[i];
                    int b0 = sub.Positions.Count;
                    Vector3 P(Vector3 p, Vector3 n) => outer ? centre + (p - centre) * OuterScale + n * InnerOffset : p + n * InnerOffset;
                    Add(P(t.A, t.NA), t.NA, t.UA, outer); Add(P(t.B, t.NB), t.NB, t.UB, outer); Add(P(t.C, t.NC), t.NC, t.UC, outer);
                    sub.Faces.Add((b0, b0 + 1, b0 + 2));
                }
            }
        }
        mesh.SubMeshes.Add(sub);
        mesh.BoundingBox[0] = lo.X; mesh.BoundingBox[1] = lo.Y; mesh.BoundingBox[2] = lo.Z;
        mesh.BoundingBox[3] = hi.X; mesh.BoundingBox[4] = hi.Y; mesh.BoundingBox[5] = hi.Z;
        return mesh;
    }

    /// <summary>Glass triangles grouped into fittings by shared corner POSITION (to the millimetre).</summary>
    public static List<List<int>> Fittings(IReadOnlyList<GlassTri> tris)
    {
        var parent = new Dictionary<(int, int, int), (int, int, int)>();
        (int, int, int) K(Vector3 p) => ((int)MathF.Round(p.X * 1000f), (int)MathF.Round(p.Y * 1000f), (int)MathF.Round(p.Z * 1000f));
        (int, int, int) Find((int, int, int) x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
        void Union((int, int, int) a, (int, int, int) b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
        foreach (var t in tris) { foreach (var k in new[] { K(t.A), K(t.B), K(t.C) }) parent.TryAdd(k, k); Union(K(t.A), K(t.B)); Union(K(t.B), K(t.C)); }
        return Enumerable.Range(0, tris.Count).GroupBy(i => Find(K(tris[i].A))).Select(g => g.ToList()).ToList();
    }

    /// <summary>The template name for a lamp mesh's glow.</summary>
    public static string TemplateName(string lampMesh) => Prefix + MeshSplitter.Stem(lampMesh).ToLowerInvariant();

    /// <summary>
    /// The glow as a level-local object (the six files <see cref="DecalObject.Emit"/> writes, additive), ready to be
    /// placed with each lamp's own position and rotation.
    /// </summary>
    public static DecalObject.Built Build(string levelName, string baseSub, string lampMesh, IReadOnlyList<GlassTri> glass,
                                          byte[] textureDds)
    {
        string name = TemplateName(lampMesh);
        var mesh = Shells(glass, name + "_Material0");
        // One-sided, wound like the lamp's own glass: a street lamp's lens faces down, and seen from above it is the
        // housing you see - drawn two-sided, the halo showed as an orange ring round the top of the lamp head.
        return DecalObject.Emit(levelName, name, mesh, name + "_tex", textureDds, baseSub: baseSub, additive: true, glowTwoSided: false);
    }

    /// <summary>
    /// <c>StaticObjects.con</c> with a glow placed on every placement of <paramref name="lampTemplate"/> - same position,
    /// same rotation - after removing any this recipe placed before for <paramref name="glowTemplate"/>.
    /// </summary>
    public static string PlaceOnLamps(string staticObjectsCon, string lampTemplate, string glowTemplate, out int placed)
    {
        var lines = staticObjectsCon.Replace("\r\n", "\n").Split('\n').ToList();
        // Remove an earlier run's glows: the create line and the transform lines that follow it.
        for (int i = 0; i < lines.Count; i++)
        {
            if (!IsCreate(lines[i], glowTemplate)) continue;
            int j = i + 1;
            while (j < lines.Count && lines[j].TrimStart().StartsWith("object.", StringComparison.OrdinalIgnoreCase)
                   && !lines[j].TrimStart().StartsWith("object.create", StringComparison.OrdinalIgnoreCase)) j++;
            lines.RemoveRange(i, j - i);
            i--;
        }
        var add = new List<string>();
        for (int i = 0; i < lines.Count; i++)
        {
            if (!IsCreate(lines[i], lampTemplate)) continue;
            add.Add($"object.create {glowTemplate}");
            for (int j = i + 1; j < lines.Count; j++)
            {
                var t = lines[j].Trim();
                if (!t.StartsWith("object.", StringComparison.OrdinalIgnoreCase) || t.StartsWith("object.create", StringComparison.OrdinalIgnoreCase)) break;
                if (t.StartsWith("object.absolutePosition", StringComparison.OrdinalIgnoreCase) || t.StartsWith("object.rotation", StringComparison.OrdinalIgnoreCase))
                    add.Add(t);
            }
        }
        placed = add.Count(l => l.StartsWith("object.create", StringComparison.OrdinalIgnoreCase));
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        if (add.Count > 0) { lines.Add("rem *** RefractorForge: the glass of each " + lampTemplate + " lit up (" + glowTemplate + ") ***"); lines.AddRange(add); }
        return string.Join("\r\n", lines) + "\r\n";
    }

    private static bool IsCreate(string line, string template)
    {
        var t = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        return t.Length >= 2 && t[0].Equals("object.create", StringComparison.OrdinalIgnoreCase) && t[1].Equals(template, StringComparison.OrdinalIgnoreCase);
    }

    private static float[] Blur(float[] src, int w, int h, int r)
    {
        var tmp = new float[src.Length]; var dst = new float[src.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float s = 0; int n = 0;
                for (int k = -r; k <= r; k++) { int xx = x + k; if (xx < 0 || xx >= w) continue; s += src[y * w + xx]; n++; }
                tmp[y * w + x] = s / n;
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float s = 0; int n = 0;
                for (int k = -r; k <= r; k++) { int yy = y + k; if (yy < 0 || yy >= h) continue; s += tmp[yy * w + x]; n++; }
                dst[y * w + x] = s / n;
            }
        return dst;
    }

    private static Vector2 Uv(SmMaterial m, int i) => new(m.Uvs[i].U, m.Uvs[i].V);
    private static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 N(SmMaterial m, int i) => i < m.Normals.Length ? Vector3.Normalize(V(m.Normals[i])) : Vector3.UnitY;
}
