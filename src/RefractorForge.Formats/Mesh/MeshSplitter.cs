using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using RefractorForge.Formats.Geometry;
using RefractorForge.Formats.Rfa;

namespace RefractorForge.Formats.Mesh;

/// <summary>
/// Cut one big static mesh into pieces, each with its own lightmap unwrap, so each can carry its own lightmap.
///
/// <para>Why: the game reads one lightmap per mesh and 1024 x 1024 is its ceiling (2048 crashes). A 300 m sewer with
/// 58,653 m2 of surface (o_sewers_A_lm_M1) gets about 2.7 texels a metre from that - a 0.44 m stair tread gets ONE row
/// of texels, shared with whatever the unwrap packed beside it, and the stairs came out in random stripes. Cut into
/// N pieces, each piece gets its own 1024 map: sqrt(N) times the detail along each axis.</para>
///
/// <para>The cut: recursive halving of the triangles, across the longer side of their floor plan, at the point that
/// splits the SURFACE AREA in two - so every piece holds about the same area and so gets the same texel density,
/// whatever the layout (a corridor is cut along its length, a hall into blocks). Triangles are assigned whole by their
/// centre: nothing is re-cut, every vertex keeps its position, normal and texture uv exactly, so the pieces together
/// draw exactly the original. Only the lightmap uvs are new - each piece is unwrapped by
/// <see cref="LightmapUnwrapper"/>, which leaves gutters between its charts so no texel is shared by two surfaces.</para>
///
/// <para>Collision is not split. Piece 0 carries ALL the original's collision sections byte for byte and the others carry
/// none: the physics sees exactly the mesh it always did, and the piece-0 object keeps the original's template, so
/// anything bound to it by name (an underground map, a spawner) still finds it.</para>
/// </summary>
public static class MeshSplitter
{
    public sealed record Piece(int Index, byte[] Sm, int Triangles, float AreaSqM, Vector3 Min, Vector3 Max,
                               LightmapUnwrapper.UnwrapDiagnostics Unwrap);

    public sealed record Result(IReadOnlyList<Piece> Pieces, string? Error)
    {
        public bool Ok => Error is null;
    }

    /// <summary>The triangles of LOD0, in their materials, assigned to <paramref name="pieces"/> groups by area-balanced
    /// halving of the floor plan. Returns, per triangle (material, face index), its piece. Exposed for tests.</summary>
    public static int[][] Partition(StandardMesh mesh, int pieces)
    {
        var lod = mesh.Lods[0];
        var refs = new List<(int Mat, int Face, Vector3 C, float Area)>();
        for (int mi = 0; mi < lod.Count; mi++)
        {
            var m = lod[mi];
            for (int fi = 0; fi < m.Faces.Length; fi++)
            {
                var (a, b, c) = m.Faces[fi];
                var pa = V(m.Vertices[a]); var pb = V(m.Vertices[b]); var pc = V(m.Vertices[c]);
                refs.Add((mi, fi, (pa + pb + pc) / 3f, Vector3.Cross(pb - pa, pc - pa).Length() / 2f));
            }
        }
        var assign = lod.Select(m => new int[m.Faces.Length]).ToArray();
        int next = 0;
        void Cut(List<int> idx, int n)
        {
            if (n <= 1 || idx.Count < 2)
            {
                int id = next++;
                foreach (int i in idx) assign[refs[i].Mat][refs[i].Face] = id;
                return;
            }
            var lo = new Vector2(float.MaxValue); var hi = new Vector2(float.MinValue);
            foreach (int i in idx) { var p = new Vector2(refs[i].C.X, refs[i].C.Z); lo = Vector2.Min(lo, p); hi = Vector2.Max(hi, p); }
            bool alongX = hi.X - lo.X >= hi.Y - lo.Y;
            idx.Sort((x, y) => (alongX ? refs[x].C.X : refs[x].C.Z).CompareTo(alongX ? refs[y].C.X : refs[y].C.Z));
            // An uneven count of pieces splits its area unevenly too, so each piece still gets the same share.
            int nLeft = n / 2;
            double total = 0; foreach (int i in idx) total += refs[i].Area;
            double want = total * nLeft / n, run = 0; int at = 0;
            while (at < idx.Count - 1 && run + refs[idx[at]].Area <= want) run += refs[idx[at++]].Area;
            at = Math.Clamp(at, 1, idx.Count - 1);
            Cut(idx.GetRange(0, at), nLeft);
            Cut(idx.GetRange(at, idx.Count - at), n - nLeft);
        }
        Cut(Enumerable.Range(0, refs.Count).ToList(), Math.Max(1, pieces));
        return assign;
    }

    /// <summary>Split <paramref name="mesh"/> (single LOD, triangle lists) into <paramref name="pieces"/> meshes, each
    /// a 40-byte-vertex mesh with its own unwrap and the original's material names, in the original's material order
    /// (a material with no triangles in a piece is left out of that piece).</summary>
    public static Result Split(StandardMesh mesh, int pieces, LightmapUnwrapper.UnwrapOptions? unwrap = null)
    {
        if (mesh.Lods.Count == 0 || mesh.Lods[0].Count == 0) return new(Array.Empty<Piece>(), "the mesh has no LOD0");
        if (mesh.Lods.Count > 1) return new(Array.Empty<Piece>(), $"the mesh has {mesh.Lods.Count} LODs; only single-LOD meshes are split");
        foreach (var m in mesh.Lods[0])
            if (m.RenderType != 4) return new(Array.Empty<Piece>(), $"material '{m.Name}' is not a triangle list");
        var lod = mesh.Lods[0];
        var assign = Partition(mesh, pieces);
        var opts = unwrap ?? new LightmapUnwrapper.UnwrapOptions { DesiredTexelsPerMetre = 40f, PreferredMaxBakeSize = 1024, MinTexelsPerMetre = 0.5f };
        var outList = new List<Piece>();
        int count = assign.SelectMany(a => a).DefaultIfEmpty(-1).Max() + 1;
        for (int p = 0; p < count; p++)
        {
            var sections = new List<StandardMeshWriter.LitSection>();
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            int tris = 0; float area = 0;
            for (int mi = 0; mi < lod.Count; mi++)
            {
                var m = lod[mi];
                var map = new Dictionary<int, int>();
                var pos = new List<Vec3>(); var nrm = new List<Vec3>(); var uv = new List<(float, float)>();
                var faces = new List<(int, int, int)>();
                int Take(int v)
                {
                    if (map.TryGetValue(v, out int k)) return k;
                    k = pos.Count; map[v] = k;
                    pos.Add(m.Vertices[v]); nrm.Add(v < m.Normals.Length ? m.Normals[v] : new Vec3(0, 1, 0));
                    uv.Add(v < m.Uvs.Length ? m.Uvs[v] : (0f, 0f));
                    var q = V(m.Vertices[v]); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q);
                    return k;
                }
                for (int fi = 0; fi < m.Faces.Length; fi++)
                {
                    if (assign[mi][fi] != p) continue;
                    var (a, b, c) = m.Faces[fi];
                    faces.Add((Take(a), Take(b), Take(c)));
                    var pa = V(m.Vertices[a]); var pb = V(m.Vertices[b]); var pc = V(m.Vertices[c]);
                    area += Vector3.Cross(pb - pa, pc - pa).Length() / 2f; tris++;
                }
                if (faces.Count > 0) sections.Add(new(m.Name, pos, nrm, uv, Array.Empty<(float, float)>(), faces));
            }
            if (sections.Count == 0) continue;
            var bounds = new[] { lo.X, lo.Y, lo.Z, hi.X, hi.Y, hi.Z };
            // Piece 0 carries the whole collision. The bounds of the file then have to hold it too, or the engine's
            // broad phase would skip collision outside piece 0's own box.
            IReadOnlyList<byte[]>? col = p == 0 && mesh.CollisionSections.Count > 0 ? mesh.CollisionSections : null;
            if (col is not null) bounds = (float[])mesh.BoundingBox.Clone();
            var plain = StandardMeshWriter.WriteLit(sections, StandardMeshWriter.LitLayout.Lightmap40, false, bounds, null, col);
            var sm = StandardMesh.Parse(plain);
            var r = LightmapUnwrapper.Unwrap(sm, opts);
            if (r.Status != LightmapUnwrapper.UnwrapStatus.Ok || r.Lod0Plan is null)
                return new(outList, $"piece {p}: unwrap failed ({r.Status}: {r.Diagnostics.Reason})");
            var bytes = StandardMeshRewriter.Write(plain, sm, LightmapUnwrapper.AllLodPlans(sm, r.Lod0Plan),
                                                   new StandardMeshRewriter.Options(SetQFlag: true));
            outList.Add(new Piece(p, bytes, tris, area, lo, hi, r.Diagnostics));
        }
        return new(outList, null);
    }

    private static Vector3 V(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>A name with its LOD tag (<c>_M1</c>) taken off, so the piece number can go in front of it.</summary>
    public static string Stem(string name)
        => System.Text.RegularExpressions.Regex.Replace(name, "_[mM]1$", "");

    /// <summary>Piece <paramref name="i"/>'s geometry: <c>o_sewers_A_lm_M1</c> -> <c>o_sewers_A_lm_p03_M1</c>. The number
    /// goes before the LOD tag, as in retail names, so nothing reads it as a LOD.</summary>
    public static string PieceMesh(string geometry, int i) => $"{Stem(geometry)}_p{i:00}_M1";

    /// <summary>Piece <paramref name="i"/>'s child template under <paramref name="owner"/>: <c>o_sewers_a_lm_m1</c> ->
    /// <c>o_sewers_a_lm_p03_m1</c>. Piece 0 has none - it is the owner's own geometry.</summary>
    public static string PieceTemplate(string owner, int i) => $"{Stem(owner)}_p{i:00}_m1";
}
