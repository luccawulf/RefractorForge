using System.Numerics;

namespace RefractorForge.Render;

/// <summary>
/// The light fittings modelled INTO an object - every bulb of a building's light mesh, not one bulb per lamp object.
///
/// <para>BfVietnam's sewers are the case that asked for it: <c>o_sewers_a</c> is a Bundle whose child
/// <c>O_sewer_lights_m1</c> is one mesh holding 48 ceiling and wall lamps spread over 300 m of tunnel (44 of them
/// identical, 36 x 36 x 47 cm). The game draws them but gives them no light; a mapper wants a placed light in each.</para>
///
/// <para>Which parts are fittings: a material whose TEXTURE names it as a light (<c>light</c>, <c>lamp</c>,
/// <c>bulb</c>, <c>lantern</c> - the sewer's is <c>texture/saigon_sewer_lights</c>). That part is split into its
/// separate pieces (triangles that share a vertex position); each piece no larger than <see cref="MaxFittingSize"/>
/// is one fitting, and its light goes at the middle of its box. A part that is one piece - an ordinary lamp object -
/// yields nothing here: the measured single-bulb lamps keep their own rule.</para>
/// </summary>
public static class LightFixtures
{
    /// <summary>The biggest a single fitting may be, in metres along its longest side.</summary>
    public const float MaxFittingSize = 2.5f;

    /// <summary>Does this texture name a light fitting?</summary>
    public static bool IsFittingTexture(string? texture)
    {
        if (string.IsNullOrEmpty(texture)) return false;
        var leaf = texture.Replace('\\', '/');
        leaf = leaf[(leaf.LastIndexOf('/') + 1)..].ToLowerInvariant();
        return leaf.Contains("light") || leaf.Contains("lamp") || leaf.Contains("bulb") || leaf.Contains("lantern");
    }

    /// <summary>How far a fitting's light sits out from the fitting, away from the wall or ceiling it hangs on (half a
    /// foot). At the fitting's own middle most of the light was inside the wall: the sewer's lamps are 47 cm deep boxes
    /// set against the concrete, so their middle is only ~23 cm from it.</summary>
    public const float OutwardOffset = 0.15f;

    /// <summary>One fitting: the middle of its piece and the way out of the wall it is mounted on (unit length; zero
    /// when nothing else of the object is near, and then the light stays at the middle).</summary>
    public readonly record struct Fitting(Vector3 Centre, Vector3 Outward)
    {
        public Vector3 LightAt => Centre + Outward * OutwardOffset;
    }

    /// <summary>How far from a fitting the wall it hangs on is looked for.</summary>
    const float WallSearch = 2f;

    /// <summary>Every fitting of a placed template, in the object's own space (before its placement): the template's
    /// assembled parts when it is a Bundle or LodObject, else its own mesh. Empty when it has fewer than two.</summary>
    public static List<Fitting> Find(MeshLibrary lib, string template)
    {
        var parts = new List<(MeshLibrary.Mesh Mesh, Matrix4x4 Local)>();
        if (lib.TryAssembleStatic(template, out var assembled)) parts.AddRange(assembled.Select(p => (p.Mesh, p.Local)));
        else if (lib.TryGet(lib.PrimaryGeometryName(template), out var m) || lib.TryGet(template, out m)) parts.Add((m, Matrix4x4.Identity));
        var centres = new List<Vector3>();
        var walls = new List<(Vector3 A, Vector3 B, Vector3 C)>();   // everything that is NOT a fitting, in object space
        foreach (var (mesh, local) in parts)
            foreach (var part in mesh.Parts)
            {
                if (IsFittingTexture(part.TextureName))
                {
                    foreach (var c in Pieces(mesh.Positions, part.Indices)) centres.Add(Vector3.Transform(c, local));
                    continue;
                }
                var idx = part.Indices; var pos = mesh.Positions;
                for (int t = 0; t + 2 < idx.Length; t += 3)
                {
                    int a = idx[t], b = idx[t + 1], c = idx[t + 2];
                    if ((uint)a >= (uint)pos.Length || (uint)b >= (uint)pos.Length || (uint)c >= (uint)pos.Length) continue;
                    walls.Add((Vector3.Transform(pos[a], local), Vector3.Transform(pos[b], local), Vector3.Transform(pos[c], local)));
                }
            }
        if (centres.Count < 2) return new List<Fitting>();
        return centres.Select(c => new Fitting(c, OutwardFrom(c, walls))).ToList();
    }

    /// <summary>The way out of the wall a fitting hangs on: from the nearest point of the object's other surfaces to
    /// the fitting's middle - down from a ceiling lamp, out of the wall for a wall lamp. When that point is (nearly)
    /// the middle itself, the face's own normal, turned to the fitting's side of it.</summary>
    public static Vector3 OutwardFrom(Vector3 centre, IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> walls)
    {
        float best = WallSearch * WallSearch; Vector3 bestP = default; int bestT = -1;
        for (int i = 0; i < walls.Count; i++)
        {
            var (a, b, c) = walls[i];
            // A cheap reject first: a triangle whose box is farther away than the best so far cannot hold a nearer point.
            var lo = Vector3.Min(a, Vector3.Min(b, c)); var hi = Vector3.Max(a, Vector3.Max(b, c));
            var q = Vector3.Clamp(centre, lo, hi);
            if (Vector3.DistanceSquared(q, centre) >= best) continue;
            var p = ClosestOnTriangle(centre, a, b, c);
            float d = Vector3.DistanceSquared(p, centre);
            if (d < best) { best = d; bestP = p; bestT = i; }
        }
        if (bestT < 0) return Vector3.Zero;
        var dir = centre - bestP;
        if (dir.LengthSquared() > 1e-4f) return Vector3.Normalize(dir);
        var (ta, tb, tc) = walls[bestT];
        var n = Vector3.Cross(tb - ta, tc - ta);
        return n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.Zero;
    }

    /// <summary>The nearest point of a triangle to p (Ericson, Real-Time Collision Detection 5.1.5).</summary>
    public static Vector3 ClosestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
        float denom = 1f / (va + vb + vc);
        return a + ab * (vb * denom) + ac * (vc * denom);
    }

    /// <summary>The middle of each separate piece of a part (no larger than <see cref="MaxFittingSize"/>), in the
    /// mesh's space. Pieces are joined by shared vertex POSITION, so a seam in the UVs does not split a fitting.</summary>
    public static List<Vector3> Pieces(Vector3[] pos, int[] idx)
    {
        var parent = new Dictionary<(int, int, int), (int, int, int)>();
        (int, int, int) K(int i) => ((int)MathF.Round(pos[i].X * 1000f), (int)MathF.Round(pos[i].Y * 1000f), (int)MathF.Round(pos[i].Z * 1000f));
        (int, int, int) Find((int, int, int) x)
        {
            var r = x;
            while (parent[r] != r) r = parent[r];
            while (parent[x] != r) { var n = parent[x]; parent[x] = r; x = n; }   // path compression
            return r;
        }
        void Union((int, int, int) a, (int, int, int) b) { a = Find(a); b = Find(b); if (a != b) parent[a] = b; }
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if ((uint)a >= (uint)pos.Length || (uint)b >= (uint)pos.Length || (uint)c >= (uint)pos.Length) continue;
            var ka = K(a); var kb = K(b); var kc = K(c);
            parent.TryAdd(ka, ka); parent.TryAdd(kb, kb); parent.TryAdd(kc, kc);
            Union(ka, kb); Union(kb, kc);
        }
        var boxes = new Dictionary<(int, int, int), (Vector3 Lo, Vector3 Hi)>();
        for (int t = 0; t + 2 < idx.Length; t += 3)
        {
            int a = idx[t], b = idx[t + 1], c = idx[t + 2];
            if ((uint)a >= (uint)pos.Length || (uint)b >= (uint)pos.Length || (uint)c >= (uint)pos.Length) continue;
            var r = Find(K(a));
            (Vector3 Lo, Vector3 Hi) box = boxes.TryGetValue(r, out var bx) ? bx : (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            foreach (int i in new[] { a, b, c }) { box.Lo = Vector3.Min(box.Lo, pos[i]); box.Hi = Vector3.Max(box.Hi, pos[i]); }
            boxes[r] = box;
        }
        var res = new List<Vector3>();
        foreach (var (lo, hi) in boxes.Values)
        {
            var d = hi - lo;
            if (MathF.Max(d.X, MathF.Max(d.Y, d.Z)) <= MaxFittingSize) res.Add((lo + hi) * 0.5f);
        }
        // A stable order (by position), so the lights are numbered the same way every time.
        res.Sort((p, q) => p.X != q.X ? p.X.CompareTo(q.X) : p.Z != q.Z ? p.Z.CompareTo(q.Z) : p.Y.CompareTo(q.Y));
        return res;
    }
}
