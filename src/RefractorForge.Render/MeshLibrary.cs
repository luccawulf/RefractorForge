using System.Numerics;
using RefractorForge.Formats.Rfa;

namespace RefractorForge.Render;

/// <summary>
/// Resolves StaticObjects.con object templates to real StandardMesh geometry pulled from the game's
/// RFA archives (objects.rfa / standardMesh.rfa), and caches the flattened result per template.
///
/// <para>Object templates name a logical object (e.g. <c>C01F_Trees_M1</c>, <c>O_NVAmedicbox</c>);
/// the geometry lives in a <c>.sm</c> file whose name usually matches the template, sometimes with an
/// <c>_m1</c>/<c>_m2</c> LOD suffix. Several templates are deliberately mesh-less (sound/effect
/// emitters like <c>Flies1</c>, logical supply/repair points); for those <see cref="TryGet"/> returns
/// <c>false</c> and the caller falls back to a proxy box.</para>
/// </summary>
public sealed class MeshLibrary
{
    private readonly List<RefractorFlatArchive> _archives = new();
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _byName = new(StringComparer.OrdinalIgnoreCase);
    // "parentFolder/name.sm" -> entry. Per-vehicle level folders reuse the same LEAF names (Akina_Mountain ships
    // nine cars, each with its own BodyWhite.sm / Lwheel.sm / Taillights.sm under standardmesh/<CAR>/), so the
    // leaf-only _byName index is first-wins-wrong there; a path-bearing GeometryTemplate.file resolves through
    // this two-segment index first and only falls back to the bare leaf.
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _byTail2 = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _rsByTail2 = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _treeByName = new(StringComparer.OrdinalIgnoreCase);   // BF1942 .tm tree meshes (basename, no ext)
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _rsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _aiByName = new(StringComparer.OrdinalIgnoreCase);   // aiMeshes/<name>.sm
    // animations.rfa: the skin that binds a mesh's vertices to bones, and the skeletons those bones live in. A
    // skinned mesh's .sm holds the BIND pose, which is not the shape the engine draws - see RestPosed.
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _sknByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RefractorFlatArchiveEntry> _skeByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mesh?> _restCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _rsOverrideFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mesh?> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RefractorFlatArchiveEntry> _vehicleCons = new();                  // .con files under .../Vehicles/
    private readonly List<RefractorFlatArchiveEntry> _conEntries = new();                   // ALL .con files (for object-template geometry)
    private Dictionary<string, string>? _objGeom;                          // ObjectTemplate name -> geometry name (lazy)
    private Dictionary<string, string>? _geomFile;                         // GeometryTemplate alias -> .sm file (lazy)
    private Dictionary<string, ConTemplate>? _allTemplates;               // ALL ObjectTemplates by name, across archives (lazy)
    private Dictionary<string, string>? _pcoFolder;                       // PlayerControlObject name -> its vehicle folder (lazy, mod-first)
    private readonly Dictionary<string, VehiclePart[]?> _vehCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _categoryOf = new(StringComparer.OrdinalIgnoreCase);  // object stem -> category label
    private TextureLibrary? _textures;

    /// <summary>One material's triangles, its shader-derived color (fallback/tint), and its decoded
    /// texture if the texture archive is available. <paramref name="TextureName"/> is the .rs shader's texture
    /// reference (e.g. <c>texture/sky/kursk/kursksky</c>) when known — tools that rewrite material bindings
    /// (the skybox face editor) key on it.</summary>
    /// <summary><paramref name="AlphaRef"/> is set only for a HARD-SURFACE cutout - one the .rs asked for by name
    /// with an <c>alphaTestRef</c> (grilles, decals, painted markings). It carries the engine's own discard
    /// threshold, and its presence also says "shade this like solid geometry", unlike the foliage cutouts that
    /// <paramref name="AlphaTest"/> alone implies and that are deliberately lit flat.</summary>
    /// <summary><paramref name="Foliage"/> marks vegetation, which is lit FLAT (leaf cards have arbitrary normals, so
    /// diffuse shading turns a canopy near-black). It is tracked separately from <paramref name="AlphaRef"/> because
    /// foliage now carries a threshold of its own, worked out from the texture; before that, "has a ref" was used as
    /// a stand-in for "is a hard surface", and reusing it here would have made every tree dark.</summary>
    /// <param name="TwoSided">Drawn from both sides (its shader says <c>twosided true</c>); the engine culls a face seen
    /// from behind otherwise.</param>
    /// <param name="Unlit">Full bright (<c>lighting false</c>).</param>
    /// <param name="Additive">Added onto what is behind it (<c>blendDest one</c>): a glow.</param>
    public sealed record MaterialPart(int[] Indices, Vector3 Color, Texture2D? Texture, bool AlphaTest, bool Blend = false, string? TextureName = null, float? AlphaRef = null, bool Foliage = false, float? Opacity = null, bool DepthWrite = true,
                                      bool TwoSided = false, bool Unlit = false, bool Additive = false)
    {
        /// <summary>The shader's <c>materialDiffuse</c> (1 when unstated) - what scales the two lights.</summary>
        public Vector3 Diffuse { get; init; } = Vector3.One;
        /// <summary>The shader's <c>selfillum</c>. At 1 on a mesh without a tangent frame the game draws the part as
        /// texture x (lightmap + LMambient) - a lightmap-only copy.</summary>
        public Vector3 SelfIllum { get; init; }
        /// <summary>The shader's <c>materialAmbient</c> (1 when unstated) - what scales the level's ambient.</summary>
        public Vector3 Ambient { get; init; } = Vector3.One;
        /// <summary>In an assembled object, the mesh this part came from when that mesh sits at the object's origin -
        /// the name the game files ITS lightmap under (<c>&lt;mesh&gt;_&lt;x&gt;-&lt;y&gt;-&lt;z&gt;.tga</c>). Each child mesh of a
        /// Bundle has its own unwrap and its own map, so the viewport must not hand one map to all of them (a sewer
        /// split into 32 pieces drew in square blocks that way). Null: use the object's own map.</summary>
        public string? LightmapKey { get; init; }
    }

    /// <summary>A flattened, render-ready mesh: engine-space positions, per-vertex UVs, and per-material parts.</summary>
    public sealed record Mesh(Vector3[] Positions, System.Numerics.Vector2[] Uvs, MaterialPart[] Parts)
    {
        /// <summary>Per-vertex 2nd UV (baked-object-lightmap UV), parallel to <see cref="Positions"/>; null when the
        /// mesh carries no lightmap channel. The editor samples the level's ObjectLightMaps/*.tga with these.</summary>
        public System.Numerics.Vector2[]? LightmapUvs { get; init; }
        /// <summary>The mesh's vertices carry no tangent frame (32- or 40-byte, not the 64-byte planar layout), so
        /// BfVietnam draws it through its fixed-function shaders and not the per-pixel ones. The two light it
        /// differently - see <see cref="EngineLight.Material.VertexLit"/>.</summary>
        public bool VertexLit { get; init; }
        public int Triangles { get { int n = 0; foreach (var p in Parts) n += p.Indices.Length / 3; return n; } }
    }

    /// <summary>Attach a texture library so materials resolve to real bitmaps (sampled via the mesh UVs).</summary>
    public void AttachTextures(TextureLibrary? textures) => _textures = textures;

    /// <summary>The attached object-texture library (for resolving extra textures like skybox cubemap faces).</summary>
    public TextureLibrary? Textures => _textures;

    /// <summary>Inject a runtime-built mesh under a template name (e.g. an imported .obj) so <see cref="TryGet"/>
    /// resolves it exactly like an archive mesh — the editor can then render + place it without repacking.</summary>
    public void AddMesh(string template, Mesh mesh) => _cache[template] = mesh;

    // Meshes and scripts this session produced that are in no archive yet - a level's lightmap-ready copies, queued
    // for the next save. They are consulted BEFORE the archives, so the viewport, the LOD resolver and the bake all see
    // new content immediately, exactly as they will after a save and reopen.
    private readonly Dictionary<string, (byte[] Sm, string? Rs)> _memMeshes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Source, string Text)> _memScripts = new();

    private static string Leaf(string name)
    {
        name = (name ?? "").Replace('\\', '/');
        int s = name.LastIndexOf('/'); if (s >= 0) name = name[(s + 1)..];
        if (name.EndsWith(".sm", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rs", StringComparison.OrdinalIgnoreCase)) name = name[..^3];
        return name;
    }

    /// <summary>Make an unsaved <c>.sm</c> (and its <c>.rs</c>) resolvable by its file name, as if it were in an archive.</summary>
    public void AddMeshFile(string name, byte[] sm, string? rs)
    {
        string leaf = Leaf(name);
        _memMeshes[leaf] = (sm, rs);
        foreach (var k in _cache.Keys.Where(k => Leaf(k).Equals(leaf, StringComparison.OrdinalIgnoreCase)).ToList()) _cache.Remove(k);
    }

    /// <summary>Layer an unsaved script's templates and geometries over the archives' (replacing one of the same
    /// name). Re-adding a script from the same source replaces the earlier text.</summary>
    public void AddScripts(string source, string text)
    {
        EnsureObjectGeometry();
        EnsureAllTemplates();
        _memScripts.RemoveAll(s => s.Source.Equals(source, StringComparison.OrdinalIgnoreCase));
        _memScripts.Add((source, text));
        _templatesByMeshStem = null;   // rebuilt from the geometry maps below on next use
        _chainCache.Clear(); _animCache.Clear(); _animRestCache.Clear();
        foreach (var t in ParseConTemplates(text))
        {
            if (t.Name.Length == 0) continue;
            t.LevelLocal = true;
            _allTemplates![t.Name] = t;
            if (t.Geometry is { Length: > 0 } g) _objGeom![t.Name] = g;
            _cache.Remove(t.Name);
        }
        foreach (var kv in ParseGeometryFiles(text)) _geomFile![kv.Key] = kv.Value;
    }

    /// <summary>A file by its path inside the archives (forward or back slashes, any case), the last archive opened
    /// winning as the engine's mount order does; null when none has it. Not thread-safe, like the rest.</summary>
    public byte[]? ReadFile(string path)
    {
        string want = path.Replace('\\', '/').TrimStart('/');
        for (int a = _archives.Count - 1; a >= 0; a--)
            foreach (var e in _archives[a].Entries)
                if (string.Equals(e.Name.Replace('\\', '/'), want, StringComparison.OrdinalIgnoreCase))
                {
                    try { return _archives[a].Read(e); } catch { return null; }
                }
        return null;
    }

    /// <summary>Every <c>.con</c> script the library can see, archives first in the order they were opened, then
    /// any added with <see cref="AddScripts"/>.</summary>
    public IEnumerable<(string Source, string Text)> ConScripts()
    {
        foreach (var e in _conEntries)
        {
            string text;
            try { text = System.Text.Encoding.Latin1.GetString(OwningArchive(e).Read(e)); } catch { continue; }
            yield return (e.Name, text);
        }
        foreach (var s in _memScripts.ToList()) yield return s;
    }

    private (byte[] Sm, string? Rs)? MemFor(string template)
    {
        if (_memMeshes.Count == 0 || string.IsNullOrEmpty(template)) return null;
        if (_memMeshes.TryGetValue(Leaf(template), out var m)) return m;
        EnsureObjectGeometry();
        if (_objGeom!.TryGetValue(template, out var g))
        {
            string file = _geomFile!.TryGetValue(g, out var f) ? f : g;
            if (_memMeshes.TryGetValue(Leaf(file), out m)) return m;
            if (_memMeshes.TryGetValue(Leaf(g), out m)) return m;
        }
        if (_geomFile!.TryGetValue(template, out var direct) && _memMeshes.TryGetValue(Leaf(direct), out m)) return m;
        return null;
    }

    /// <summary>Flatten an imported OBJ into a render-ready <see cref="Mesh"/>: one combined vertex array plus one
    /// material part per OBJ material. <paramref name="resolve"/> supplies each material's colour + optional texture
    /// (from its .mtl); without it, parts get a neutral tint so the mesh still reads against the terrain.</summary>
    public static Mesh MeshFromObj(RefractorForge.Formats.Mesh.ObjMesh obj, System.Func<string, (Vector3 Color, Texture2D? Tex)>? resolve = null)
    {
        var pos = new List<Vector3>();
        var uvs = new List<System.Numerics.Vector2>();
        var parts = new List<MaterialPart>();
        foreach (var s in obj.SubMeshes)
        {
            int b = pos.Count;
            for (int i = 0; i < s.Positions.Count; i++)
            {
                pos.Add(new Vector3(s.Positions[i].X, s.Positions[i].Y, s.Positions[i].Z));
                uvs.Add(new System.Numerics.Vector2(s.Uvs[i].U, s.Uvs[i].V));
            }
            var idx = new int[s.Faces.Count * 3];
            int k = 0;
            foreach (var (fa, fb, fc) in s.Faces) { idx[k++] = b + fa; idx[k++] = b + fb; idx[k++] = b + fc; }
            var (color, tex) = resolve?.Invoke(s.Material) ?? (new Vector3(0.72f, 0.74f, 0.78f), (Texture2D?)null);
            parts.Add(new MaterialPart(idx, color, tex, false));
        }
        return new Mesh(pos.ToArray(), uvs.ToArray(), parts.ToArray());
    }

    /// <summary>Flatten a Battlefield 1942 TreeMesh (.tm, from treeMesh.rfa) into a render-ready <see cref="Mesh"/>:
    /// one combined vertex array + one material part per group/material. Trunk (group 1) is opaque; leaf/sprite/extra
    /// groups render alpha-tested (cutout). <paramref name="resolve"/> supplies each material's colour + texture
    /// (its texname into texture.rfa); without it, parts get a foliage-green tint so the tree still reads.
    /// <paramref name="spriteView"/>, the direction from the tree to a camera, turns the sprites to face it at their own
    /// size as the engine draws them (a billboard's view); without it each sprite is a still cross.</summary>
    public static Mesh MeshFromTreeMesh(RefractorForge.Formats.Rfa.TreeMesh tm, System.Func<string, (Vector3 Color, Texture2D? Tex)>? resolve = null,
                                        Vector3? spriteView = null)
    {
        var pos = new List<Vector3>(tm.Vertices.Length);
        var uvs = new List<System.Numerics.Vector2>(tm.Vertices.Length);
        foreach (var v in tm.Vertices)
        {
            pos.Add(new Vector3(v.Px, v.Py, v.Pz));
            uvs.Add(new System.Numerics.Vector2(v.U, v.V));
        }
        var parts = new List<MaterialPart>();
        // Each material's range is [Start, next Start) (the four groups together partition the buffer). A leaf or sprite
        // block holds its Count triangles once per view, each copy sorted for its side (TreeMesh.ViewSorted); the engine
        // draws one copy, so this draws the first - every leaf once (the whole range drew each eight times over).
        var blocks = tm.Blocks();
        // A sprite's half size is its uv1 (the corner's offset in view space); a file without one gets a size from the
        // tree's footprint.
        float spriteH = Math.Clamp(MathF.Max(tm.Max.X - tm.Min.X, tm.Max.Z - tm.Min.Z) * 0.12f, 1.5f, 4f);
        Vector3 right = Vector3.Zero;
        if (spriteView is { } sv && new Vector3(sv.X, 0f, sv.Z) is var flat && flat.LengthSquared() > 1e-12f)
        {
            flat = Vector3.Normalize(flat);
            right = new Vector3(-flat.Z, 0f, flat.X);          // the camera's right, looking at the tree from there
        }
        foreach (var (group, m, end) in blocks)
        {
            int s = m.Start;
            int e = end;
            if ((group == 0 || group == 2) && m.Count > 0 && s + m.Count * 3 <= e) e = s + m.Count * 3;
            if (s < 0 || e > tm.Indices.Length || e <= s) continue;
            var (color, tex) = resolve?.Invoke(m.TexName) ?? (new Vector3(0.36f, 0.55f, 0.30f), (Texture2D?)null);
            if (group == 2)
            {
                // SPRITE group: each leaf cluster is a collapsed quad (4 coincident verts, uv1 the corners' offsets) that
                // the engine turns to the camera. Facing a given view, the quad is opened out along its right and up; else
                // a still cross of the cluster at its size, so the canopy reads from any angle.
                var sidx = new List<int>();
                for (int q = s; q + 5 < e; q += 6)   // one sprite per quad (2 collapsed triangles)
                {
                    int vi = tm.Indices[q];
                    if ((uint)vi >= (uint)tm.Vertices.Length) continue;
                    if (right != Vector3.Zero)
                    {
                        // Each corner moved out from the centre by its own offset: the quad the engine draws facing there.
                        bool whole = true;
                        for (int k = 0; k < 6; k++) whole &= tm.Indices[q + k] < tm.Vertices.Length;
                        if (!whole) continue;
                        var centre = pos[vi];
                        for (int k = 0; k < 6; k++)
                        {
                            var cv = tm.Vertices[tm.Indices[q + k]];
                            sidx.Add(pos.Count);
                            pos.Add(centre + right * cv.U1 + Vector3.UnitY * cv.V1);
                            uvs.Add(new System.Numerics.Vector2(cv.U, cv.V));
                        }
                        continue;
                    }
                    float size = RefractorForge.Formats.Rfa.TreeMesh.SpriteSize(tm.Vertices[vi]);
                    AppendSpriteCross(pos, uvs, sidx, pos[vi], size > 1e-4f ? size : spriteH);
                }
                if (sidx.Count > 0) parts.Add(new MaterialPart(sidx.ToArray(), color, tex, AlphaTest: true,
                                                               AlphaRef: ProfileAlpha(tex) is { Cutout: true } sp ? sp.Ref : null, Foliage: true));
                continue;
            }
            int cnt = (e - s) - ((e - s) % 3);   // whole triangles only
            if (cnt <= 0) continue;
            var idx = new int[cnt];
            for (int k = 0; k < cnt; k++) idx[k] = tm.Indices[s + k];
            // Cutout PER-MATERIAL by texture (name + real alpha), not by group index (.tm groups aren't class-pure):
            // a foliage name OR a texture that actually carries transparency renders alpha-tested; opaque bark stays solid.
            // Trees carry no .rs at all, so the alpha profile is the ONLY evidence for most of them - Pacific_Palm_A
            // binds `palmleaf_T` and was caught by name, while Pacific_Palm_1..4 bind `pahile_c` and were not.
            var prof = ProfileAlpha(tex);
            bool cutout = IsCutout(m.TexName) || prof.Cutout;
            parts.Add(new MaterialPart(idx, color, tex, AlphaTest: cutout,
                                       AlphaRef: cutout && prof.Cutout ? prof.Ref : null, Foliage: true));
        }
        return new Mesh(pos.ToArray(), uvs.ToArray(), parts.ToArray());
    }

    // Append a VERTICAL billboard "cross" — two perpendicular UPRIGHT quads (XY + ZY planes) — of a leaf-cluster sprite,
    // centred at c with half-size h, textured 0..1. A static stand-in for BF1942's runtime camera-facing tree sprites:
    // upright like the in-game billboards and visible from any horizontal/angled view (no flat horizontal quad, which
    // read wrong from above). The quads sit on the sprite centre and extend +/-h up and down so the cluster straddles it.
    private static void AppendSpriteCross(List<Vector3> pos, List<System.Numerics.Vector2> uvs, List<int> idx, Vector3 c, float h)
    {
        void Quad(Vector3 a, Vector3 b, Vector3 d, Vector3 e2)
        {
            int o = pos.Count;
            pos.Add(a); pos.Add(b); pos.Add(d); pos.Add(e2);
            uvs.Add(new(0, 0)); uvs.Add(new(1, 0)); uvs.Add(new(1, 1)); uvs.Add(new(0, 1));
            idx.Add(o); idx.Add(o + 1); idx.Add(o + 2);
            idx.Add(o); idx.Add(o + 2); idx.Add(o + 3);
        }
        Quad(c + new Vector3(-h, -h, 0), c + new Vector3(h, -h, 0), c + new Vector3(h, h, 0), c + new Vector3(-h, h, 0)); // vertical, faces Z
        Quad(c + new Vector3(0, -h, -h), c + new Vector3(0, -h, h), c + new Vector3(0, h, h), c + new Vector3(0, h, -h)); // vertical, faces X
    }

    /// <summary>A decoded collision mesh — engine-space vertices + triangle indices, for wireframe display.</summary>
    public sealed record CollisionMesh(Vector3[] Positions, int[] Indices);
    private readonly Dictionary<string, CollisionMesh?> _colCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Resolve a template to its first decodable collision mesh (verts + triangles), or <c>false</c> if the
    /// mesh has no collision / it doesn't decode. Cached; uses the same name resolution as <see cref="TryGet"/>.</summary>
    public bool TryGetCollision(string template, out CollisionMesh mesh)
    {
        if (!_colCache.TryGetValue(template, out var cached)) { cached = BuildCollision(template); _colCache[template] = cached; }
        mesh = cached!;
        return cached is not null;
    }

    private CollisionMesh? BuildCollision(string template)
    {
        var entry = Resolve(template) ?? (LodStem(template) is { } stem ? Resolve(stem) : null);
        if (entry is not null && BuildCollisionFromEntry(entry) is { } sm) return sm;
        // No .sm collision: trees and bushes are BF1942 .tm meshes, a separate format the .sm resolver never
        // finds. They are solid in-game, so without this branch the collision overlay drew nothing for every
        // tree on the map — the geometry was in the file all along, just skipped over by the parser. A tree has ONE
        // hull, so it answers for the first section only (shown with COL01, never twice).
        return _colSection <= 0 ? BuildTreeCollision(template) : null;
    }

    private CollisionMesh? BuildTreeCollision(string template)
    {
        var e = ResolveTree(template);
        if (e is null) return null;
        try
        {
            if (!RefractorForge.Formats.Rfa.TreeMesh.TryParse(OwningArchive(e).Read(e), out var tm) || tm is null) return null;
            if (!tm.HasCollision || tm.CollisionIndices.Length == 0 || tm.CollisionVertices.Length == 0) return null;
            var pos = new Vector3[tm.CollisionVertices.Length];
            for (int i = 0; i < pos.Length; i++)
                pos[i] = new Vector3(tm.CollisionVertices[i].X, tm.CollisionVertices[i].Y, tm.CollisionVertices[i].Z);
            var idx = new int[tm.CollisionIndices.Length];
            for (int i = 0; i < idx.Length; i++) idx[i] = tm.CollisionIndices[i];
            return new CollisionMesh(pos, idx);
        }
        catch { return null; }
    }

    // Decode a resolved .sm entry's first usable collision section. Cached per entry so a vehicle that reuses the same
    // wheel/tread .sm across parts decodes it once.
    private readonly Dictionary<RefractorFlatArchiveEntry, CollisionMesh?> _colEntryCache = new();
    private CollisionMesh? BuildCollisionFromEntry(RefractorFlatArchiveEntry entry)
    {
        if (_colEntryCache.TryGetValue(entry, out var hit)) return hit;
        CollisionMesh? result = null;
        try
        {
            byte[] bytes = OwningArchive(entry).Read(entry);
            if (StandardMesh.TryParse(bytes, out var sm) && sm is not null)
                for (int s = 0; s < sm.CollisionSections.Count; s++)
                {
                    if (_colSection >= 0 && s != _colSection) continue;
                    if (StandardMesh.TryParseCollision(sm.CollisionSections[s], out var verts, out var idx) && idx.Length > 0)
                    {
                        var pos = new Vector3[verts.Length];
                        for (int i = 0; i < verts.Length; i++) pos[i] = new Vector3(verts[i].X, verts[i].Y, verts[i].Z);
                        result = new CollisionMesh(pos, idx);
                        break;
                    }
                }
        }
        catch { result = null; }
        _colEntryCache[entry] = result;
        return result;
    }

    private int _colSection = -1;
    /// <summary>Which of a mesh's collision sections the collision lookups decode: -1 the first it has (COL01 when
    /// there is one), 0 COL01, 1 COL02. A .sm carries them in that order - COL01 the coarse hull, COL02 the detailed
    /// one, which in-game tests show is what soldiers and vehicles collide with. Changing it clears the caches.
    /// BF1942 tree meshes have one hull, shown for every choice.</summary>
    public int CollisionSection
    {
        get => _colSection;
        set
        {
            if (value == _colSection) return;
            _colSection = value;
            _colCache.Clear(); _colEntryCache.Clear(); _vehColCache.Clear(); _staticColCache.Clear();
        }
    }

    /// <summary>What a template's mesh carries for collision, per section (0 = COL01, 1 = COL02...): vertex and face
    /// counts. Empty when the mesh has none or does not resolve.</summary>
    public IReadOnlyList<(int Section, int Vertices, int Faces)> CollisionSectionsOf(string template)
    {
        var res = new List<(int, int, int)>();
        var entry = Resolve(template) ?? (LodStem(template) is { } stem ? Resolve(stem) : null);
        if (entry is null) return res;
        try
        {
            if (StandardMesh.TryParse(OwningArchive(entry).Read(entry), out var sm) && sm is not null)
                for (int s = 0; s < sm.CollisionSections.Count; s++)
                    if (StandardMesh.TryParseCollision(sm.CollisionSections[s], out var verts, out var idx))
                        res.Add((s, verts.Length, idx.Length / 3));
        }
        catch { }
        return res;
    }

    /// <summary>Open the given RFA archives (missing paths are skipped). Later archives do not override earlier ones.</summary>
    public static MeshLibrary Open(params string[] archivePaths)
    {
        var lib = new MeshLibrary();
        foreach (var path in archivePaths)
        {
            // A DIRECTORY is a valid source: an extracted level keeps its own objects as loose files, and reading
            // them through the same entry API is what makes a map's custom content visible in a project.
            bool isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) continue;
            if (Path.GetFileName(path).StartsWith("~")) continue;   // ~$… temp/lock leftovers (e.g. a stray ~$andardMesh.rfa)
            RefractorFlatArchive arc;
            // A corrupt / partial / non-RFA file must NOT crash the whole editor (it's loaded straight-line, outside
            // the level-load try/catch) — skip it and keep going.
            try { arc = isDir ? RefractorFlatArchive.FromFolder(path) : new RefractorFlatArchive(path); }
            catch (Exception ex) { System.Console.WriteLine($"MeshLibrary: skipping unreadable source '{Path.GetFileName(path)}' ({ex.GetType().Name})"); continue; }
            lib._archives.Add(arc);
            foreach (var e in arc.Entries)
            {
                lib.IndexCategory(e.Name);   // derive object->category from the archive folder structure (any mod)
                var norm = e.Name.Replace('\\', '/');
                var baseName = norm[(norm.LastIndexOf('/') + 1)..];   // strip path
                // Two-segment key ("parentFolder/name.ext") alongside the leaf key, so same-named meshes in
                // different folders (per-car level folders) stay individually addressable.
                string? tail2 = null;
                int sl2 = norm.LastIndexOf('/');
                if (sl2 > 0) { int sl1 = norm.LastIndexOf('/', sl2 - 1); tail2 = norm[(sl1 + 1)..]; }
                if (baseName.EndsWith(".sm", StringComparison.OrdinalIgnoreCase))
                {
                    _ = lib._byName.TryAdd(baseName, e);
                    if (tail2 is not null) _ = lib._byTail2.TryAdd(tail2, e);
                    if (norm.StartsWith("aiMeshes/", StringComparison.OrdinalIgnoreCase) || norm.Contains("/aiMeshes/", StringComparison.OrdinalIgnoreCase))
                        _ = lib._aiByName.TryAdd(baseName[..^3], e);
                }
                else if (baseName.EndsWith(".tm", StringComparison.OrdinalIgnoreCase)) _ = lib._treeByName.TryAdd(baseName[..^3], e);   // BF1942 tree mesh (treeMesh.rfa)
                else if (baseName.EndsWith(".skn", StringComparison.OrdinalIgnoreCase)) _ = lib._sknByName.TryAdd(baseName[..^4], e);
                else if (baseName.EndsWith(".ske", StringComparison.OrdinalIgnoreCase)) _ = lib._skeByName.TryAdd(baseName[..^4], e);
                else if (baseName.EndsWith(".rs", StringComparison.OrdinalIgnoreCase))
                {
                    _ = lib._rsByName.TryAdd(baseName, e);
                    if (tail2 is not null) _ = lib._rsByTail2.TryAdd(tail2, e);
                }
                else if (baseName.EndsWith(".con", StringComparison.OrdinalIgnoreCase))
                {
                    lib._conEntries.Add(e);   // any .con may define ObjectTemplate.geometry for a static object
                    // Multi-part assemblies (vehicles, stationary/hand weapons) live in per-template folders
                    // with an Objects.con hierarchy + sibling Geometries.con; index them all for assembly.
                    var pth = e.Name.Replace('\\', '/');
                    // Match "vehicles" ANYWHERE in the path (not just "/Vehicles/") so mod folder variants like
                    // Op_Remembrance's "Objects/E_Vehicles/..." (Enhanced Vehicles) are recognized as assemblies too.
                    // A LEVEL's own objects count as well: a map may ship custom vehicles and props inside its .rfa
                    // (Interstate's Akina_Mountain carries the AE86 and friends), which the engine mounts for that map
                    // alone, so they exist in no mod archive and used to be invisible to the Object Library.
                    if (baseName.Equals("Objects.con", StringComparison.OrdinalIgnoreCase)
                        && (pth.Contains("vehicles", StringComparison.OrdinalIgnoreCase)
                            || pth.Contains("/Stationary_Weapons/", StringComparison.OrdinalIgnoreCase)
                            || pth.Contains("/HandWeapons/", StringComparison.OrdinalIgnoreCase)
                            || IsLevelLocalObjectPath(norm)))
                        lib._vehicleCons.Add(e);
                }
            }
        }
        return lib;
    }

    /// <summary>Layer in a directory of <c>.rs</c> files (e.g. a level's Standardmesh/ folder) that take
    /// precedence over the archive shaders, so per-level material overrides apply.</summary>
    public void AttachShaderOverrides(string? dir)
    {
        if (dir is null || !Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*.rs"))
            _rsOverrideFiles[Path.GetFileName(f)] = f;
    }

    /// <summary>Number of distinct .sm files visible across the opened archives.</summary>
    public int MeshCount => _byName.Count;

    /// <summary>The .sm basenames visible across the opened archives (e.g. "sheridan_m1.sm").</summary>
    public IEnumerable<string> MeshBaseNames => _byName.Keys;

    /// <summary>Template names that resolve by multi-part assembly — the folder names under
    /// /Vehicles/, /Stationary_Weapons/, /HandWeapons/ (e.g. "Sheridan", "Stationary_M60"). These don't
    /// appear as a single .sm, so a catalog built from mesh names alone would miss them.</summary>
    public IEnumerable<string> AssembledTemplateNames
    {
        get
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in _vehicleCons)
            {
                var segs = e.Name.Replace('\\', '/').Split('/');
                if (segs.Length < 2) continue;
                var folder = segs[^2];
                // Skip Objects.con that sit in a generic sub-folder (e.g. .../Stationary_M60/Ai/Objects.con) — that
                // folder name ("Ai") is not a real template, just an AI-definition holder.
                if (_genericFolders.Contains(folder)) continue;
                if (seen.Add(folder)) yield return folder;
            }
        }
    }

    /// <summary>Object name (LOD-stripped, lower-cased) -> a friendly category label, derived purely from the
    /// archive folder structure (e.g. <c>objects/Vehicles/Land/M113/...</c> -> "Land Vehicles"). Works for any
    /// BF1942/BFV mod without a hand-maintained catalog; unknown folders become their own category.</summary>
    public IReadOnlyDictionary<string, string> CategoryOf => _categoryOf;

    private static readonly HashSet<string> _genericFolders = new(StringComparer.OrdinalIgnoreCase)
    // "objects" is generic too: a level's objects/objects.con is its object LIST, not a template called "objects".
    { "art", "meshes", "mesh", "textures", "texture", "tex", "common", "sounds", "sound", "ai", "animations", "anim", "lods", "lod", "objects" };

    /// <summary>The category a level's own embedded objects are filed under, so a mapper can find the handful of
    /// things that belong to THIS map without hunting through the mod's thousands.</summary>
    public const string MapObjectsCategory = "Map Objects";

    /// <summary>True for a path like <c>bf1942/levels/&lt;Map&gt;/objects/&lt;Template&gt;/Objects.con</c> - a level's
    /// OWN object, which sits one level shallower than a mod's <c>objects/&lt;Category&gt;/&lt;Template&gt;/</c> and so
    /// was missed by both the assembly index and the category index.</summary>
    private static bool IsLevelLocalObjectPath(string normalizedPath)
    {
        var segs = normalizedPath.Split('/');
        int oi = Array.FindIndex(segs, s => s.Equals("objects", StringComparison.OrdinalIgnoreCase));
        return oi > 0 && Array.FindIndex(segs, 0, oi, s => s.Equals("levels", StringComparison.OrdinalIgnoreCase)) >= 0;
    }

    private static string StemName(string n) =>
        System.Text.RegularExpressions.Regex.Replace(n, @"_(?:m\d+|l\d+|lod\d+)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Map an archive folder (the segment under <c>objects/</c>, plus a Vehicles subtype) to a display
    /// category. Unknown folders pass through title-cased so a mod's own folders still group sensibly.</summary>
    public static string CategoryLabel(string folder) => folder.ToLowerInvariant() switch
    {
        "vehicles/land" => "Land Vehicles",
        "vehicles/air" => "Air Vehicles",
        "vehicles/sea" => "Water Vehicles",
        "vehicles" => "Vehicles",
        "stationary_weapons" => "Stationary Weapons",
        "handweapons" => "Hand Weapons",
        "vegetation" => "Vegetation",
        "overgrowth" => "Overgrowth",
        "undergrowth" => "Undergrowth",
        "effects" => "Effects",
        "soldiers" => "Soldiers",
        "c99_meshes" => "Destructibles",
        "items" => "Pickups",
        "buildings" => "Structures",
        "common" => "Misc",
        "move_files" => "Misc",
        var f when f.StartsWith("objects_") => "Structures",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(folder.Replace('_', ' ').Replace('/', ' ')),
    };

    // Parse one entry path; if it sits under an "objects" root, record its object folder -> category.
    private void IndexCategory(string entryName)
    {
        var segs = entryName.Replace('\\', '/').Split('/');
        int oi = -1;
        for (int i = 0; i < segs.Length; i++) if (segs[i].Equals("objects", StringComparison.OrdinalIgnoreCase)) { oi = i; break; }
        if (oi < 0 || oi + 2 >= segs.Length) return;

        // A level's own objects are laid out objects/<Template>/... - no category folder in between - so the normal
        // walk below reads the FILE name as the object and gives up. File them under one obvious heading instead.
        // Assignment, not TryAdd: a map that ships its own version of an object overrides the mod's in-game, and the
        // level archives are indexed last, so the map's label should win here too.
        if (IsLevelLocalObjectPath(entryName.Replace((char)92, '/')))
        {
            // The template is the folder the file SITS IN, walking back past generic holders - NOT the first folder
            // under objects/. Levels nest to whatever depth they like: Akina keeps objects/AE86/Objects.con while
            // DC Basrah Nights keeps Objects/Buildings/Common/BN-clouds1_m1/objects.con, and reading the first
            // segment there would file a category name ("Buildings") as though it were an object.
            for (int i = segs.Length - 2; i > oi; i--)
            {
                var local = segs[i];
                if (local.Length == 0 || local.Contains('.') || _genericFolders.Contains(local)) continue;
                var lk = StemName(local).ToLowerInvariant();
                if (lk.Length > 0) _categoryOf[lk] = MapObjectsCategory;
                break;
            }
            return;
        }

        string folder = segs[oi + 1];
        int objIdx = oi + 2;
        // Vehicles split into Land/Air/Sea one level deeper.
        if (folder.Equals("Vehicles", StringComparison.OrdinalIgnoreCase) && oi + 3 < segs.Length)
        { folder = "Vehicles/" + segs[oi + 2]; objIdx = oi + 3; }
        // Step past generic sub-folders (Common, Art, ...) to reach the actual object folder.
        while (objIdx < segs.Length - 1 && _genericFolders.Contains(segs[objIdx])) objIdx++;
        if (objIdx >= segs.Length) return;

        string objName = segs[objIdx];
        if (objName.Length == 0 || _genericFolders.Contains(objName) || objName.Contains('.')) return;   // skip files / generic
        var key = StemName(objName).ToLowerInvariant();
        if (key.Length > 0 && !_categoryOf.ContainsKey(key)) _categoryOf[key] = CategoryLabel(folder);
    }

    /// <summary>
    /// Resolve a template to flattened LOD0 geometry, or <c>false</c> if no mesh matches.
    /// Results (including misses) are cached, so repeated lookups for the same template are free.
    /// </summary>
    public bool TryGet(string template, out Mesh mesh)
    {
        if (!_cache.TryGetValue(template, out var cached))
        {
            cached = Build(template);
            _cache[template] = cached;
        }
        mesh = cached!;
        return cached is not null;
    }

    /// <summary>Resolve a template's DISPLAY mesh consistently everywhere: the full assembled vehicle hierarchy
    /// FIRST (whole hull+turret+wheels / the entire car), else a single StandardMesh. Placed objects (GlObjects),
    /// the model viewer and previews all call this, so a placed vehicle never falls back to a low-detail single mesh
    /// while the model viewer shows the full assembly — the Yamato/PrinceOW "placed = low LOD" mismatch came from
    /// the placement path trying TryGet (a single .sm) FIRST and short-circuiting the assembly.</summary>
    public bool TryGetRenderMesh(string template, out Mesh mesh)
    {
        if (TryGetAssembledMesh(template, out var a) && a is not null) { mesh = a; return true; }
        // An animation preset's wrapper: its object, in the wrapper's rest pose (it has no mesh of its own).
        if (TryGetAnimatedRestMesh(template, out var anim)) { mesh = anim; return true; }
        // Generic multi-part STATIC objects (a Bundle/LodObject with child templates) BEFORE the single-mesh path. A
        // Bundle root that ALSO carries its own ObjectTemplate.geometry — e.g. the galleon rGalleonAnchored_Hull = hull
        // + ~30 addTemplate masts/sails/rigging/railings, or Bocage's landrep1_supply repair depot — would otherwise
        // short-circuit to TryGet (the root's hull-only .sm) and DROP every child part. TryGetStaticAssembled self-guards
        // (returns false for a plain geometry-only object with no children -> falls through to the cheap TryGet path),
        // and AssembleTemplate includes the root's own geometry plus each LodObject's first alternative, so plain
        // buildings and LOD objects are unchanged; only multi-part Bundles gain their missing pieces.
        if (TryGetStaticAssembled(template, out var c) && c is not null) { mesh = c; return true; }
        // A skinned bundle placed on its own (a flag, a banner) never reaches the hierarchy walk, so give it the
        // same rest-pose correction here - otherwise the map shows the bind pose, upside down.
        if (TryGetSkinnedRest(template, out var sk) && sk is not null) { mesh = sk; return true; }
        if (TryGet(template, out var b) && b is not null) { mesh = b; return true; }
        mesh = null!;
        return false;
    }

    /// <summary>A template that declares both a geometry and a <c>createSkeleton</c>, resolved to its skeleton's
    /// REST pose rather than the .sm's bind pose. False for everything else, which is nearly everything.</summary>
    public bool TryGetSkinnedRest(string template, out Mesh mesh)
    {
        mesh = null!;
        EnsureAllTemplates();
        if (_allTemplates is null || !_allTemplates.TryGetValue(template, out var tpl)) return false;
        if (tpl.Skeleton is null || tpl.Geometry is not { Length: > 0 } g) return false;
        EnsureObjectGeometry();
        string meshName = _geomFile is not null && _geomFile.TryGetValue(g, out var f) ? f : g;
        if (!TryGet(meshName, out var raw) && !TryGet(g, out raw)) return false;
        var posed = RestPosed(raw, meshName, tpl.Skeleton) ?? RestPosed(raw, g, tpl.Skeleton);
        if (posed is null) return false;
        mesh = posed;
        return true;
    }

    /// <summary>One geometry of an assembled vehicle: a resolved mesh and its transform relative to the
    /// vehicle origin (parts are positioned/rotated by the vehicle's Objects.con hierarchy).</summary>
    public sealed record VehiclePart(Mesh Mesh, Matrix4x4 Local)
    {
        /// <summary>The mesh (geometry file) this part was resolved from, for <see cref="MaterialPart.LightmapKey"/>.</summary>
        public string? Geometry { get; init; }
    }

    /// <summary>
    /// Assemble a complete vehicle from its <c>Objects.con</c> part hierarchy: walk the
    /// <c>create</c>/<c>geometry</c>/<c>addTemplate</c>/<c>setPosition</c>/<c>setRotation</c> tree,
    /// accumulating transforms, and collect every part's mesh at its place on the vehicle (hull, turret,
    /// barrel, wheels, treads…). Returns false if the vehicle's con isn't found or yields no geometry.
    /// LOD alternatives (<c>LodObject</c>: Complex/Simple/Wreck) take the FIRST (highest-detail) child only.
    /// </summary>
    public bool TryAssembleVehicle(string vehicle, out VehiclePart[] parts)
    {
        parts = Array.Empty<VehiclePart>();
        if (string.IsNullOrWhiteSpace(vehicle)) return false;
        if (_vehCache.TryGetValue(vehicle, out var cached)) { parts = cached ?? Array.Empty<VehiclePart>(); return cached is { Length: > 0 }; }

        VehiclePart[]? result = null;
        if (TryLoadVehicleHierarchy(vehicle, out var templates, out var geoFiles, out var rootName))
        {
            try
            {
                var acc = new List<VehiclePart>();
                AssembleTemplate(templates, geoFiles, rootName, Matrix4x4.Identity, acc, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                if (acc.Count > 0) result = acc.ToArray();
            }
            catch { result = null; }
        }
        _vehCache[vehicle] = result;
        parts = result ?? Array.Empty<VehiclePart>();
        return result is { Length: > 0 };
    }

    /// <summary>Locate a vehicle/weapon's part hierarchy: find its folder's Objects.con, parse the cons DIRECTLY in
    /// that folder (Objects/Geometries/Weapons.con; sub-dir cons like Ai/, Sounds/ are EXCLUDED so an Ai/Objects.con
    /// can neither pollute the template list nor — sorting first in the archive — hijack the root pick), and choose the
    /// root template (folder-named, else the main Objects.con's first create, else templates[0]). Shared by the render
    /// (<see cref="TryAssembleVehicle"/>) and collision (<see cref="TryAssembleVehicleCollision"/>) walkers.</summary>
    private bool TryLoadVehicleHierarchy(string vehicle, out List<ConTemplate> templates, out Dictionary<string, string> geoFiles, out string rootName)
    {
        templates = new(); geoFiles = new(StringComparer.OrdinalIgnoreCase); rootName = vehicle;
        RefractorFlatArchiveEntry? conEntry = null;
        string vlow = vehicle.ToLowerInvariant();
        foreach (var e in _vehicleCons)
        {
            var segs = e.Name.Replace('\\', '/').Split('/');
            if (segs.Length >= 2 && segs[^2].Equals(vehicle, StringComparison.OrdinalIgnoreCase)) { conEntry = e; break; }
        }
        if (conEntry is null)
            foreach (var e in _vehicleCons)
                if (e.Name.Replace('\\', '/').ToLowerInvariant().Contains("/" + vlow + "/")) { conEntry = e; break; }
        // (3) A con that DEFINES a PlayerControlObject named `vehicle` even though its FOLDER has a different name:
        // interstate places stratosvigi/stratosking, both defined INSIDE the single stratos/ folder (no folder is
        // named after them), and the base mustang plane lives in the Air/Mustang folder. Without this, those placed
        // templates assemble to nothing -> a proxy box ("custom vehicles not loading"). First-wins (mod archives
        // first) so a mod's redefinition shadows the base.
        if (conEntry is null)
        {
            EnsurePcoFolders();
            if (_pcoFolder!.TryGetValue(vehicle, out var fdir))
                conEntry = _vehicleCons.FirstOrDefault(e =>
                {
                    var p = e.Name.Replace('\\', '/'); int s = p.LastIndexOf('/');
                    return s >= 0 && p[..s].Equals(fdir, StringComparison.OrdinalIgnoreCase);
                });
        }
        if (conEntry is null) return false;
        try
        {
            string dir = conEntry.Name.Replace('\\', '/');
            dir = dir[..dir.LastIndexOf('/')];                  // the vehicle folder
            var sb = new System.Text.StringBuilder();
            foreach (var arc in _archives)
                foreach (var e in arc.Entries)
                {
                    var en = e.Name.Replace('\\', '/');
                    if (!en.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase) || !en.EndsWith(".con", StringComparison.OrdinalIgnoreCase)) continue;
                    if (en.IndexOf('/', dir.Length + 1) >= 0) continue;   // only cons directly in the folder, not sub-dirs
                    sb.Append(System.Text.Encoding.Latin1.GetString(arc.Read(e))).Append('\n');
                }
            var text = sb.ToString();
            templates = ParseConTemplates(text);
            geoFiles = ParseGeometryFiles(text);
            // Root template: the exact template named `vehicle` (so a placed stratosvigi assembles AS stratosvigi);
            // else the folder's main spawnable (its first PlayerControlObject) — NOT the first `create`, which is
            // often a tiny helper SimpleObject (interstate's stratos folder leads with a 64-tri headlight glow, which
            // is exactly why the model viewer showed a blob); else the first template.
            rootName = templates.FirstOrDefault(t => t.Name.Equals(vehicle, StringComparison.OrdinalIgnoreCase))?.Name
                    ?? templates.FirstOrDefault(t => t.Type.Equals("PlayerControlObject", StringComparison.OrdinalIgnoreCase))?.Name
                    ?? FirstTemplateName(conEntry)
                    ?? (templates.Count > 0 ? templates[0].Name : vehicle);
            return templates.Count > 0;
        }
        catch { return false; }
    }

    private readonly Dictionary<string, (CollisionMesh Col, Matrix4x4 Local)[]?> _vehColCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Assemble a vehicle's per-part COLLISION meshes (decoded .sm collision sections) with each part's local
    /// transform, mirroring <see cref="TryAssembleVehicle"/>'s hierarchy walk. Parts whose .sm has no collision section
    /// are skipped. Returns false if the vehicle won't assemble or no part carries collision. Cached per vehicle.</summary>
    public bool TryAssembleVehicleCollision(string vehicle, out (CollisionMesh Col, Matrix4x4 Local)[] parts)
    {
        parts = Array.Empty<(CollisionMesh, Matrix4x4)>();
        if (string.IsNullOrWhiteSpace(vehicle)) return false;
        if (_vehColCache.TryGetValue(vehicle, out var cached))
        { parts = cached ?? Array.Empty<(CollisionMesh, Matrix4x4)>(); return cached is { Length: > 0 }; }

        (CollisionMesh, Matrix4x4)[]? result = null;
        if (TryLoadVehicleHierarchy(vehicle, out var templates, out var geoFiles, out var rootName))
        {
            try
            {
                var acc = new List<(CollisionMesh, Matrix4x4)>();
                AssembleCollision(templates, geoFiles, rootName, Matrix4x4.Identity, acc, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                if (acc.Count > 0) result = acc.ToArray();
            }
            catch { result = null; }
        }
        _vehColCache[vehicle] = result;
        parts = result ?? Array.Empty<(CollisionMesh, Matrix4x4)>();
        return result is { Length: > 0 };
    }

    /// <summary>Collision counterpart of <see cref="AssembleTemplate"/>: walks the same part tree but accumulates each
    /// part's decoded COLLISION mesh (resolving geometry the SAME way the render walker does) + its world-local transform.</summary>
    private void AssembleCollision(List<ConTemplate> all, Dictionary<string, string> geoFiles, string name,
        Matrix4x4 parent, List<(CollisionMesh, Matrix4x4)> acc, HashSet<string> visiting, int depth)
    {
        if (depth > 24 || !visiting.Add(name)) return;
        var tpl = FindTemplate(all, name);
        if (tpl is not null)
        {
            if (tpl.Geometry is { Length: > 0 } g)
            {
                string meshName = geoFiles.TryGetValue(g, out var file) ? file : g;
                var entry = Resolve(meshName) ?? (meshName != g ? Resolve(g) : null);
                if (entry is not null && BuildCollisionFromEntry(entry) is { } cm) acc.Add((cm, parent));
            }
            var children = tpl.Children;
            if (tpl.IsLod && children.Count > 0) children = new() { children[0] };   // first LOD only — match render
            foreach (var (child, pos, rot) in children)
            {
                var local = Matrix4x4.CreateFromYawPitchRoll(Rad(rot.X), Rad(rot.Y), Rad(rot.Z))
                          * Matrix4x4.CreateTranslation(pos.X, pos.Y, pos.Z) * parent;
                AssembleCollision(all, geoFiles, child, local, acc, visiting, depth + 1);
            }
        }
        visiting.Remove(name);
    }

    private readonly Dictionary<string, (CollisionMesh Col, Matrix4x4 Local)[]?> _staticColCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Collision counterpart of <see cref="TryAssembleStatic"/>: assemble a generic multi-part Bundle/LodObject's
    /// per-part collision from the GLOBAL registry (works for vehicles/objects defined OUTSIDE the /Vehicles/ folders —
    /// e.g. a custom map's <c>objects/&lt;name&gt;/</c> vehicle). Returns false for a single-geometry template (handled by
    /// <see cref="TryGetCollision"/>). Cached.</summary>
    public bool TryAssembleStaticCollision(string template, out (CollisionMesh Col, Matrix4x4 Local)[] parts)
    {
        parts = Array.Empty<(CollisionMesh, Matrix4x4)>();
        if (string.IsNullOrWhiteSpace(template)) return false;
        if (_staticColCache.TryGetValue(template, out var cached)) { parts = cached ?? Array.Empty<(CollisionMesh, Matrix4x4)>(); return cached is { Length: > 0 }; }
        EnsureAllTemplates();
        EnsureObjectGeometry();
        (CollisionMesh, Matrix4x4)[]? result = null;
        if (_allTemplates is not null && _allTemplates.TryGetValue(template, out var root) && (root.IsLod || root.Children.Count > 0))
        {
            try
            {
                var all = _allTemplates.Values.ToList();
                var acc = new List<(CollisionMesh, Matrix4x4)>();
                AssembleCollision(all, _geomFile!, template, Matrix4x4.Identity, acc, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
                if (acc.Count > 0) result = acc.ToArray();
            }
            catch { result = null; }
        }
        _staticColCache[template] = result;
        parts = result ?? Array.Empty<(CollisionMesh, Matrix4x4)>();
        return result is { Length: > 0 };
    }

    /// <summary>Resolve a placed/spawned template's COLLISION the SAME comprehensive way <see cref="TryGetRenderMesh"/>
    /// resolves its display mesh: assembled vehicle (stock vehicle/weapon folders) → generic Bundle/LodObject (custom
    /// map vehicles in any folder) → a single-mesh collision (identity transform). So the collision overlay covers
    /// exactly what renders, regardless of where the template is defined.</summary>
    public bool TryGetRenderCollision(string template, out (CollisionMesh Col, Matrix4x4 Local)[] parts)
    {
        if (TryAssembleVehicleCollision(template, out parts) && parts.Length > 0) return true;
        if (TryAssembleStaticCollision(template, out parts) && parts.Length > 0) return true;
        if (TryGetCollision(template, out var single) && single is not null) { parts = new[] { (single, Matrix4x4.Identity) }; return true; }
        parts = Array.Empty<(CollisionMesh, Matrix4x4)>();
        return false;
    }

    private readonly Dictionary<string, Mesh?> _vehMeshCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Assemble a vehicle and FLATTEN it into a single <see cref="Mesh"/> (each part's geometry baked into
    /// vehicle-local space by its hierarchy transform). Lets a vehicle render anywhere a normal object mesh
    /// can — e.g. a vehicle template dropped as a static object. Returns false if the vehicle won't assemble.
    /// </summary>
    public bool TryGetAssembledMesh(string vehicle, out Mesh mesh)
    {
        mesh = null!;
        if (string.IsNullOrWhiteSpace(vehicle)) return false;
        if (_vehMeshCache.TryGetValue(vehicle, out var cached)) { mesh = cached!; return cached is not null; }

        Mesh? flat = TryAssembleVehicle(vehicle, out var parts) ? FlattenParts(parts) : null;
        _vehMeshCache[vehicle] = flat;
        mesh = flat!;
        return flat is not null;
    }

    /// <summary>One spinning bundle of an <see cref="AnimChain"/>: where its frame sits in its parent's, the pivot it turns
    /// about and its speed (deg/s; x = yaw, y = pitch, z = roll, as placements turn).</summary>
    public sealed record AnimStage(Matrix4x4 Local, Vector3 Pivot, Vector3 SpeedDeg);

    /// <summary>
    /// A template that is only spinning bundles round ONE object: a root bundle with no mesh of its own and one child, a
    /// chain of single-child bundles (spinning ones and plain ones of its own) down to the object - what an animation
    /// preset writes (<c>ObjectAnimation</c>: a bounce is three stacked spins, a wobble two round a tilt). Nested bundles
    /// turn in their parent's frame (measured in both games), so the object's place at time t is <see cref="At"/>.
    /// </summary>
    public sealed record AnimChain(string Leaf, Matrix4x4 LeafLocal, AnimStage[] Stages)
    {
        /// <summary>The object's transform relative to the placed template at <paramref name="t"/> seconds.</summary>
        public Matrix4x4 At(float t)
        {
            var m = LeafLocal;
            for (int k = Stages.Length - 1; k >= 0; k--)
            {
                var st = Stages[k];
                var spin = Matrix4x4.CreateTranslation(-st.Pivot)
                         * Matrix4x4.CreateFromYawPitchRoll(st.SpeedDeg.X * t * MathF.PI / 180f, st.SpeedDeg.Y * t * MathF.PI / 180f,
                                                            st.SpeedDeg.Z * t * MathF.PI / 180f)
                         * Matrix4x4.CreateTranslation(st.Pivot);
                m = m * spin * st.Local;
            }
            return m;
        }

        /// <summary>From the pose the template is drawn in (t = 0) to the pose at <paramref name="t"/>.</summary>
        public Matrix4x4 FromRest(float t) => Matrix4x4.Invert(At(0f), out var inv) ? inv * At(t) : Matrix4x4.Identity;
    }

    private readonly Dictionary<string, AnimChain?> _chainCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Mesh?> _animRestCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The template's animation chain, or false when it is not one (see <see cref="AnimChain"/>).</summary>
    public bool TryGetAnimationChain(string template, out AnimChain chain)
    {
        chain = null!;
        if (string.IsNullOrWhiteSpace(template)) return false;
        if (_chainCache.TryGetValue(template, out var cached)) { chain = cached!; return cached is not null; }
        EnsureAllTemplates();
        AnimChain? found = null;
        if (_allTemplates!.TryGetValue(template, out var root) && !root.IsRotational && !root.IsLod
            && string.IsNullOrEmpty(root.Geometry) && root.Children.Count == 1)
        {
            var stages = new List<AnimStage>();
            var acc = Matrix4x4.Identity;
            var node = root;
            for (int depth = 0; depth < 24; depth++)
            {
                var (child, pos, rot) = node.Children[0];
                var local = Matrix4x4.CreateFromYawPitchRoll(Rad(rot.X), Rad(rot.Y), Rad(rot.Z)) * Matrix4x4.CreateTranslation(pos) * acc;
                _allTemplates.TryGetValue(child, out var ct);
                // Only the chain's own bundles are walked through - named after the root, as a preset names them - so a
                // stock object that happens to be a one-child bundle is the object, not more chain.
                bool own = ct is not null && child.StartsWith(template + "_", StringComparison.OrdinalIgnoreCase)
                           && string.IsNullOrEmpty(ct.Geometry) && !ct.IsLod && ct.Children.Count == 1;
                if (own && ct!.IsRotational && ct.RotSpeed != Vector3.Zero)
                { stages.Add(new AnimStage(local, ct.Pivot, ct.RotSpeed)); acc = Matrix4x4.Identity; node = ct; continue; }
                if (own && !ct!.IsRotational) { acc = local; node = ct; continue; }
                if (stages.Count > 0 && !(ct?.IsRotational ?? false)) found = new AnimChain(child, local, stages.ToArray());
                break;
            }
        }
        _chainCache[template] = found;
        chain = found!;
        return found is not null;
    }

    /// <summary>The object of an animation chain in its rest pose (t = 0), as one mesh - what the viewport draws and
    /// picks; the viewport moves it on from there with <see cref="AnimChain.FromRest"/>.</summary>
    private bool TryGetAnimatedRestMesh(string template, out Mesh mesh)
    {
        mesh = null!;
        if (_animRestCache.TryGetValue(template, out var cached)) { mesh = cached!; return cached is not null; }
        Mesh? made = null;
        if (TryGetAnimationChain(template, out var ch) && TryGetRenderMesh(ch.Leaf, out var leaf) && leaf is not null)
        {
            var rest = ch.At(0f);
            made = leaf with { Positions = leaf.Positions.Select(p => Vector3.Transform(p, rest)).ToArray() };
        }
        _animRestCache[template] = made;
        mesh = made!;
        return made is not null;
    }

    /// <summary>A continuously-spinning object part (a BF1942 RotationalBundle — windmill blades, watermill wheel, mod
    /// fans/rotors): its resolved mesh, the static placement transform from the template root to the part, the local
    /// pivot, and the per-axis rotation speed (deg/s). The editor rotates it about the pivot each frame; view-only.</summary>
    public sealed record AnimatedPart(Mesh Mesh, Matrix4x4 StaticLocal, Vector3 Pivot, Vector3 SpeedDeg);
    private readonly Dictionary<string, AnimatedPart[]> _animCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The continuously-rotating parts of a placed template, or false if none. The spinning part is kept
    /// SEPARATE from the flattened static mesh (which never contains it) so the editor can draw it with a time-varying
    /// transform. Data-driven (any setContinousRotationSpeed object), so it covers windmills, watermills and mods alike.</summary>
    public bool TryGetAnimatedParts(string template, out AnimatedPart[] parts)
    {
        parts = Array.Empty<AnimatedPart>();
        if (string.IsNullOrWhiteSpace(template)) return false;
        if (_animCache.TryGetValue(template, out var cached)) { parts = cached; return cached.Length > 0; }
        // An animation chain is moved whole by the viewport (TryGetAnimationChain); its bundles are not parts as well.
        if (TryGetAnimationChain(template, out _)) { _animCache[template] = Array.Empty<AnimatedPart>(); return false; }
        EnsureAllTemplates();
        EnsureObjectGeometry();
        var acc = new List<AnimatedPart>();
        if (_allTemplates is not null && _allTemplates.ContainsKey(template))
            try { CollectAnimated(template, Matrix4x4.Identity, acc, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0); } catch { }
        var arr = acc.ToArray();
        _animCache[template] = arr;
        parts = arr;
        return arr.Length > 0;
    }

    // Walk the template hierarchy; a child that is a RotationalBundle with a non-zero speed becomes an AnimatedPart at
    // its accumulated placement (and is NOT descended into for the static flatten). Everything else recurses normally.
    private void CollectAnimated(string name, Matrix4x4 parent, List<AnimatedPart> acc, HashSet<string> visiting, int depth)
    {
        if (depth > 24 || !visiting.Add(name)) return;
        if (_allTemplates!.TryGetValue(name, out var tpl))
        {
            var children = tpl.Children;
            if (tpl.IsLod && children.Count > 0) children = new() { children[0] };
            foreach (var (child, pos, rot) in children)
            {
                var local = Matrix4x4.CreateFromYawPitchRoll(Rad(rot.X), Rad(rot.Y), Rad(rot.Z))
                          * Matrix4x4.CreateTranslation(pos.X, pos.Y, pos.Z) * parent;
                if (_allTemplates.TryGetValue(child, out var ct) && ct.IsRotational
                    && (ct.RotSpeed.X != 0f || ct.RotSpeed.Y != 0f || ct.RotSpeed.Z != 0f))
                {
                    var m = ResolveTemplateMesh(ct);
                    if (m is not null) acc.Add(new AnimatedPart(m, local, ct.Pivot, ct.RotSpeed));
                }
                else CollectAnimated(child, local, acc, visiting, depth + 1);
            }
        }
        visiting.Remove(name);
    }

    // Resolve one template to a mesh: its assembled subtree if it has children/LODs, else its own geometry (alias -> .sm).
    private Mesh? ResolveTemplateMesh(ConTemplate ct)
    {
        if ((ct.IsLod || ct.Children.Count > 0) && TryAssembleStatic(ct.Name, out var sub) && sub.Length > 0)
            return FlattenParts(sub);
        if (!string.IsNullOrEmpty(ct.Geometry))
        {
            string g = ct.Geometry!; string file = _geomFile!.TryGetValue(g, out var f) && f.Length > 0 ? f : g;
            if (TryGet(file, out var m) && m is not null) return m;
            if (TryGet(g, out m) && m is not null) return m;
        }
        return null;
    }

    /// <summary>Bake an assembled part list (each part = a mesh + its accumulated local transform) into one flat
    /// render mesh: transform every part's vertices into object space and concatenate the material parts.</summary>
    private static Mesh? FlattenParts(VehiclePart[] parts)
    {
        var pos = new List<Vector3>();
        var uvs = new List<System.Numerics.Vector2>();
        var lmuvs = new List<System.Numerics.Vector2>();   // 2nd UV (object lightmap), carried per part
        bool anyLm = false;
        var mats = new List<MaterialPart>();
        foreach (var vp in parts)
        {
            int baseV = pos.Count;
            var P = vp.Mesh.Positions;
            var L = vp.Mesh.LightmapUvs;                    // each part's baked-lightmap UVs (null if the .sm has none)
            for (int i = 0; i < P.Length; i++)
            {
                pos.Add(Vector3.Transform(P[i], vp.Local));
                uvs.Add(i < vp.Mesh.Uvs.Length ? vp.Mesh.Uvs[i] : default);
                lmuvs.Add(L is not null && i < L.Length ? L[i] : default);
            }
            if (L is not null) anyLm = true;
            foreach (var mp in vp.Mesh.Parts)
            {
                var idx = new int[mp.Indices.Length];
                for (int k = 0; k < idx.Length; k++) idx[k] = mp.Indices[k] + baseV;
                // `with`, not a field-by-field rebuild: listing the fields here silently DROPPED every render
                // state added later, so a vehicle's glass lost its opacity and its depthWrite while the same
                // material on a static object kept them. Only the indices are rebased.
                // A part at the object's origin is lit by its own mesh's map, which carries the object's position.
                mats.Add(mp with { Indices = idx, LightmapKey = vp.Geometry is { Length: > 0 } && vp.Local.IsIdentity ? vp.Geometry : mp.LightmapKey });
            }
        }
        return mats.Count > 0
            ? new Mesh(pos.ToArray(), uvs.ToArray(), mats.ToArray())
              {
                  LightmapUvs = anyLm ? lmuvs.ToArray() : null,
                  // An assembly is vertex-lit when its lightmapped parts are (mixed ones go by the first that has an unwrap).
                  VertexLit = (parts.FirstOrDefault(vp => vp.Mesh.LightmapUvs is not null)?.Mesh ?? parts[0].Mesh).VertexLit,
              }
            : null;
    }

    private readonly Dictionary<string, Mesh?> _staticAsmCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Assemble a generic multi-part STATIC object (a Bundle/LodObject hierarchy defined anywhere — not just a
    /// /Vehicles/ folder) from the GLOBAL template + geometry-file registries, then flatten it. Returns false for a
    /// plain single-geometry template (those go through the cheaper <see cref="TryGet"/>). Cached.</summary>
    public bool TryGetStaticAssembled(string template, out Mesh mesh)
    {
        mesh = null!;
        if (string.IsNullOrWhiteSpace(template)) return false;
        if (_staticAsmCache.TryGetValue(template, out var cached)) { mesh = cached!; return cached is not null; }
        Mesh? flat = TryAssembleStatic(template, out var parts) ? FlattenParts(parts) : null;
        _staticAsmCache[template] = flat;
        mesh = flat!;
        return flat is not null;
    }

    /// <summary>Walk a placed template's part hierarchy from the global registry (Bundle children, LodObject first
    /// alternative, addTemplate transforms) and collect each resolvable part's mesh — the same walker the vehicle
    /// path uses, but for templates that live outside the vehicle/weapon folders. Only fires for roots that are a
    /// LodObject or that have child templates (a plain geometry-only object is left to <see cref="TryGet"/>).</summary>
    public bool TryAssembleStatic(string template, out VehiclePart[] parts)
    {
        parts = Array.Empty<VehiclePart>();
        EnsureAllTemplates();
        EnsureObjectGeometry();
        if (_allTemplates is null || !_allTemplates.TryGetValue(template, out var root)) return false;
        if (!root.IsLod && root.Children.Count == 0) return false;   // single-geometry object -> let TryGet handle it
        try
        {
            var all = _allTemplates.Values.ToList();
            var acc = new List<VehiclePart>();
            AssembleTemplate(all, _geomFile!, template, Matrix4x4.Identity, acc, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
            if (acc.Count > 0) { parts = acc.ToArray(); return true; }
        }
        catch { }
        return false;
    }

    /// <summary>The primary geometry MESH NAME a placed template renders as — needed to match per-instance object
    /// lightmaps, which the bake names by GEOMETRY (Bocage's <c>landrep1_supply</c> repair depot is lit by
    /// <c>landrep1_m1_&lt;pos&gt;.tga</c>, not <c>landrep1_supply_&lt;pos&gt;.tga</c>). Returns the template's own
    /// <c>ObjectTemplate.geometry</c> .sm file; else the first geometry found walking a Bundle/LodObject hierarchy; else
    /// the template name itself (normal buildings, where the placed template == the geometry == the lightmap name).</summary>
    public string PrimaryGeometryName(string template)
    {
        if (string.IsNullOrWhiteSpace(template)) return template;
        EnsureObjectGeometry();
        EnsureAllTemplates();
        string GeomFile(string g) => _geomFile!.TryGetValue(g, out var f) && f.Length > 0 ? f : g;
        if (_objGeom!.TryGetValue(template, out var direct) && direct.Length > 0) return GeomFile(direct);
        if (_allTemplates!.TryGetValue(template, out var root))
        {
            var g = FirstGeometry(root, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
            if (g is not null) return GeomFile(g);
        }
        return template;
    }

    /// <summary>Every LOD mesh a placed template is drawn with, by MESH NAME, highest detail first - the names the
    /// game gives that object's lightmaps. Retail Hue lights <c>O_HueHouse_B</c> (a Bundle whose LodObject holds
    /// <c>O_HueHouse_B_M1</c> and <c>_M2</c>) through <c>O_HueHouse_B_M1_&lt;pos&gt;.tga</c> AND
    /// <c>O_HueHouse_B_M2_&lt;pos&gt;.tga</c>, one per LOD, each on that LOD mesh's own unwrap; a file named after the
    /// placed template is never read. A plain single-geometry template yields its one mesh. Children placed at an
    /// offset inside a Bundle are left out (the engine would name those by their own position).</summary>
    /// <summary>
    /// The mesh a placed template is DRAWN with, in the object's own space: a Bundle with all its children in place (a
    /// split sewer's 32 pieces, its lamp fittings), a LodObject's first alternative, else its single mesh - what the
    /// viewport shows. Everything that traces the level (the bakes' ray scene, the traced views, sun shadows) uses
    /// this. It used the first LOD geometry alone, so a Bundle's children were not there to light or to block light:
    /// the split sewer vanished from the traced view but for piece 0, and its other 31 pieces cast no shadow in a bake.
    /// </summary>
    public bool TryGetSceneMesh(string template, out Mesh mesh)
    {
        // Something that moves can neither keep a baked light nor cast a baked shadow: out of the traced scene.
        if (TryGetAnimationChain(template, out _)) { mesh = null!; return false; }
        if (TryGetStaticAssembled(template, out var a) && a is not null) { mesh = a; return true; }
        var name = LodGeometryNames(template).FirstOrDefault();
        if (name is not null && TryGet(name, out var m) && m is not null) { mesh = m; return true; }
        mesh = null!;
        return false;
    }

    public IReadOnlyList<string> LodGeometryNames(string template)
    {
        var res = new List<string>();
        if (string.IsNullOrWhiteSpace(template)) return res;
        EnsureObjectGeometry();
        EnsureAllTemplates();
        string GeomFile(string g) => _geomFile!.TryGetValue(g, out var f) && f.Length > 0 ? f : g;
        void Add(string g) { var n = GeomFile(g); if (!res.Contains(n, StringComparer.OrdinalIgnoreCase)) res.Add(n); }
        if (_objGeom!.TryGetValue(template, out var direct) && direct.Length > 0) Add(direct);
        if (_allTemplates!.TryGetValue(template, out var root)) CollectLodGeometries(root, Add, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0);
        if (res.Count == 0) res.Add(template);
        return res;
    }

    private void CollectLodGeometries(ConTemplate tpl, Action<string> add, HashSet<string> visiting, int depth)
    {
        if (depth > 24) return;
        if (tpl.Geometry is { Length: > 0 } g) add(g);
        foreach (var (child, pos, rot) in tpl.Children)
        {
            if (!tpl.IsLod && (pos != Vector3.Zero || rot != Vector3.Zero)) continue;   // an offset part, not an alternative
            if (!visiting.Add(child)) continue;
            if (_allTemplates!.TryGetValue(child, out var ct)) CollectLodGeometries(ct, add, visiting, depth + 1);
        }
    }

    /// <summary>How many AI meshes the loaded archives carry (<c>aiMeshes/*.sm</c>).</summary>
    public int AiMeshCount => _aiByName.Count;

    /// <summary>
    /// The AI mesh the game uses for a placed template, or null when it has none. The engine finds one by NAME - it
    /// cuts a geometry's name at its last '_' and loads <c>AIMeshes/&lt;stem&gt;_a1</c> (BF1942.exe builds
    /// "AIMeshes/" + stem + "_a1.aim" at 0x751a1f; BfVietnam.exe carries the same strings and a compileAIMeshes command).
    /// Read against BF1942's 90 shipped AI meshes, the geometry names explain the most of them, so every geometry in
    /// the template's part tree is tried, the object's own first: <c>barack_m1</c> -&gt; <c>aiMeshes/barack_a1</c>.
    /// </summary>
    public (string Name, string Entry)? AiMeshFor(string template)
    {
        if (string.IsNullOrWhiteSpace(template) || _aiByName.Count == 0) return null;
        EnsureObjectGeometry();
        EnsureAllTemplates();
        var names = new List<string>();
        void Add(string g)
        {
            if (string.IsNullOrEmpty(g)) return;
            names.Add(Leaf(g));
            if (_geomFile!.TryGetValue(g, out var f) && f.Length > 0) names.Add(Leaf(f));
        }
        if (_objGeom!.TryGetValue(template, out var direct)) Add(direct);
        if (_allTemplates!.TryGetValue(template, out var root))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<ConTemplate>();
            stack.Push(root);
            while (stack.Count > 0 && seen.Count < 256)
            {
                var t = stack.Pop();
                if (!seen.Add(t.Name)) continue;
                if (t.Geometry is { Length: > 0 } g) Add(g);
                foreach (var (child, _, _) in t.Children)
                    if (_allTemplates.TryGetValue(child, out var ct)) stack.Push(ct);
            }
        }
        names.Add(template);
        foreach (var n in names)
        {
            int us = n.LastIndexOf('_');
            if (us <= 0) continue;
            var ai = n[..us] + "_a1";
            if (_aiByName.TryGetValue(ai, out var e)) return (ai, e.Name);
        }
        return null;
    }

    /// <summary>An AI mesh's shape (its collision-style section) for drawing, or null.</summary>
    public CollisionMesh? AiMeshShape(string aiName)
    {
        if (!_aiByName.TryGetValue(aiName, out var e)) return null;
        try
        {
            if (!StandardMesh.TryParse(OwningArchive(e).Read(e), out var sm) || sm is null) return null;
            foreach (var sec in sm.CollisionSections)
                if (StandardMesh.TryParseCollision(sec, out var verts, out var idx) && idx.Length > 0)
                {
                    var pos = new Vector3[verts.Length];
                    for (int i = 0; i < verts.Length; i++) pos[i] = new Vector3(verts[i].X, verts[i].Y, verts[i].Z);
                    return new CollisionMesh(pos, idx);
                }
            // An AI mesh written as ordinary LOD geometry: its first LOD's triangles.
            if (sm.Lods.Count > 0)
            {
                var pos = new List<Vector3>(); var idx2 = new List<int>();
                foreach (var m in sm.Lods[0])
                {
                    int b = pos.Count;
                    foreach (var v in m.Vertices) pos.Add(new Vector3(v.X, v.Y, v.Z));
                    foreach (var (a, b2, c) in m.Faces) { idx2.Add(b + a); idx2.Add(b + b2); idx2.Add(b + c); }
                }
                if (idx2.Count > 0) return new CollisionMesh(pos.ToArray(), idx2.ToArray());
            }
        }
        catch { }
        return null;
    }

    // Depth-first walk for the first ObjectTemplate.geometry in a Bundle/LodObject hierarchy (LodObject -> first child).
    private string? FirstGeometry(ConTemplate tpl, HashSet<string> visiting, int depth)
    {
        if (depth > 24) return null;
        if (tpl.Geometry is { Length: > 0 } g) return g;
        var children = tpl.Children;
        if (tpl.IsLod && children.Count > 0) children = new() { children[0] };
        foreach (var (child, _, _) in children)
        {
            if (!visiting.Add(child)) continue;
            if (_allTemplates!.TryGetValue(child, out var ct))
            {
                var r = FirstGeometry(ct, visiting, depth + 1);
                if (r is not null) return r;
            }
        }
        return null;
    }

    private sealed class ConTemplate
    {
        public string Name = "";
        public string Type = "";
        public string? Geometry;
        public bool IsLod;                                     // LodObject: children are alternatives (take first)
        public bool IsRotational;                              // RotationalBundle: spins continuously about Pivot
        public Vector3 RotSpeed;                               // setContinousRotationSpeed (deg/s, per axis)
        public Vector3 Pivot;                                  // setPivotPosition (local pivot for the spin)
        public readonly List<(string Child, Vector3 Pos, Vector3 Rot)> Children = new();
        // The BfVietnam 1.2 tunnel system's three template flags (o_tunnelsA / o_Tunnel_Hole_m1 and friends).
        public bool IsBelowGround;                             // isBelowGround 1: lives under the terrain, culled with it
        public bool IsEntryPoint;                              // isEntryPoint 1: soldiers may pass the terrain near it
        public bool HasMap;                                    // hasMap 1: an underground minimap is bound to it
        public string? Skeleton;                               // createSkeleton animations/<name>.ske (an AnimatedBundle)
        public string? SoundScript;                            // loadSoundScript <file>.ssc
        public bool AutoPlaySound;                             // autoPlaySound 1: an ambient, heard by distance
        public bool LevelLocal;                                // declared under levels/<Map>/objects: the map's own
    }

    /// <summary>What a placed object means to the tunnel system, resolved through the whole template registry:
    /// an entrance is either flagged itself or carries an <c>entrance</c> child that is. <c>EntryOffsets</c> are
    /// the local positions of those children (the hole object has three shafts, the hut one).</summary>
    public sealed record TunnelInfo(bool BelowGround, bool EntryPoint, bool HasMap, IReadOnlyList<Vector3> EntryOffsets);

    /// <summary>Whether ANY loaded .con declares this template, mesh or not. An ammo spawner, an effect or a sound
    /// has nothing to draw, but it exists and the game creates it; only a name nothing declares is missing. The map
    /// check used to call both "missing", which sent people hunting for objects that were never lost.</summary>
    public bool KnowsTemplate(string template)
    {
        EnsureAllTemplates();
        return _allTemplates is not null && _allTemplates.ContainsKey(template);
    }

    /// <summary>The template's name as its .con spells it (the registry is case-insensitive), or null when nothing
    /// declares it. Exact, like <see cref="KnowsTemplate"/> - no LOD suffix is added or stripped.</summary>
    public string? DeclaredTemplateName(string template)
    {
        EnsureAllTemplates();
        return _allTemplates is not null && _allTemplates.TryGetValue(template, out var t) ? t.Name : null;
    }

    /// <summary>How many templates the loaded .con files declare. Zero means the registry cannot vouch for any name
    /// (e.g. only a StandardMesh archive was opened), so a check against it would reject everything.</summary>
    public int TemplateCount
    {
        get { EnsureAllTemplates(); return _allTemplates?.Count ?? 0; }
    }

    private Dictionary<string, List<string>>? _templatesByMeshStem;       // library stem -> templates drawing it (lazy)

    /// <summary>The templates whose <c>ObjectTemplate.geometry</c> draws a mesh the Object Library lists under this
    /// stem (<see cref="RefractorForge.Formats.Con.LibraryTemplate.DisplayName"/>): "O_USAmmo" -> USAmmobox, whose
    /// geometry is O_USAmmo_M1.sm. For resolving a library entry whose template is named nothing like its mesh.</summary>
    public IReadOnlyList<string> TemplatesDrawing(string meshStem)
    {
        EnsureObjectGeometry();
        if (_templatesByMeshStem is null)
        {
            var idx = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (tpl, geom) in _objGeom!)
            {
                string file = _geomFile!.TryGetValue(geom, out var f) ? f : geom;
                string stem = RefractorForge.Formats.Con.LibraryTemplate.DisplayName(Leaf(file));
                if (!idx.TryGetValue(stem, out var list)) idx[stem] = list = new List<string>();
                list.Add(tpl);
            }
            _templatesByMeshStem = idx;
        }
        return _templatesByMeshStem.TryGetValue(meshStem, out var hit) ? hit : Array.Empty<string>();
    }

    public TunnelInfo? TunnelInfoOf(string template)
    {
        EnsureAllTemplates();
        if (_allTemplates is null || !_allTemplates.TryGetValue(template, out var t)) return null;
        var offs = new List<Vector3>();
        bool entry = t.IsEntryPoint;
        foreach (var (child, pos, _) in t.Children)
            if (_allTemplates.TryGetValue(child, out var ct) && ct.IsEntryPoint) { entry = true; offs.Add(pos); }
        if (!t.IsBelowGround && !entry && !t.HasMap) return null;
        return new TunnelInfo(t.IsBelowGround, entry, t.HasMap, offs);
    }

    /// <summary>What sound a placed template carries, if any: the <c>.ssc</c> it loads and whether it is an AMBIENT
    /// (<c>autoPlaySound</c> - started with the level and heard by distance, like the game's generators and speakers)
    /// or tied to the object being DRAWN, which is what an object with a sound script but no autoPlaySound does.
    /// <para>
    /// Only the template ITSELF counts. This used to walk children eight deep to find "the sounding part", which
    /// turned out to classify a large share of ordinary scenery as sound emitters: 301 of BFVietnam's object .con
    /// files load a sound script and nearly all of them are EFFECTS, so any building with a fire, a smoke plume or a
    /// generator effect somewhere in its tree got sound rings and a volume label in the editor.
    /// </para></summary>
    public (string Script, bool AutoPlay, bool LevelLocal)? SoundOf(string template)
    {
        EnsureAllTemplates();
        if (_allTemplates is null || template is null) return null;
        if (!_allTemplates.TryGetValue(template, out var t)) return null;
        return t.SoundScript is { Length: > 0 } s ? (s, t.AutoPlaySound, t.LevelLocal) : null;
    }

    /// <summary>The sound a placed object should be shown EMITTING in the editor - which is a much smaller set than
    /// the templates that merely carry a script.
    /// <para>
    /// A sound emitter in a map editor means an AMBIENT: it has an audible radius, it can be previewed by walking up
    /// to it, and the mapper placed it to be heard. That is <c>autoPlaySound 1</c>. Without that flag the engine
    /// plays the script while the object is DRAWN, which is how the games attach a sound to a gun firing, an engine
    /// running, a shell exploding or a turret turning - nothing with a place on the map.
    /// </para><para>
    /// The shipped data is unambiguous. Of BFVietnam's 413 templates carrying a script, 36 are ambients and they are
    /// exactly the right ones - <c>o_gen_sound_m1</c>, the Hue speakers, the NVA radio, the flags. The other 377 are
    /// EffectBundles, FireArms, Engines, Projectiles and RotationalBundles. **BF1942 does not use the flag at all**:
    /// all 428 of its sound-carrying templates are gameplay sounds, so every emitter the editor drew on a BF1942 map
    /// was a false one - windmills, factories, guard towers, the harbour dock, flags and every placed turret.
    /// </para><para>
    /// The exception is a template the LEVEL itself declares, which is how the editor's own video and sound screens
    /// are built: a look-at screen leaves <c>autoPlaySound</c> out on purpose, and the mapper who made it should
    /// still see it.
    /// </para></summary>
    public (string Script, bool AutoPlay)? PlacedSoundOf(string template)
    {
        if (SoundOf(template) is not { } s) return null;
        return s.AutoPlay || s.LevelLocal ? (s.Script, s.AutoPlay) : null;
    }

    /// <summary>The first ObjectTemplate.create name in a single .con entry (the main Objects.con's root), or null.</summary>
    private string? FirstTemplateName(RefractorFlatArchiveEntry conEntry)
    {
        try
        {
            var text = System.Text.Encoding.Latin1.GetString(OwningArchive(conEntry).Read(conEntry));
            var t = ParseConTemplates(text);
            return t.Count > 0 ? t[0].Name : null;
        }
        catch { return null; }
    }

    /// <summary>Parse an Objects.con into a name→template map of the part hierarchy.</summary>
    private static List<ConTemplate> ParseConTemplates(string text)
    {
        var list = new List<ConTemplate>();
        ConTemplate? cur = null;
        Vector3 pendingPos = Vector3.Zero, pendingRot = Vector3.Zero;
        bool havePending = false;
        int pendingChildIdx = -1;

        bool inBlockComment = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            // beginrem..endrem comments out whole regions, and retail uses it inside vehicles: KettenKrad's physics
            // comments out two front wheels, the SBD a camera. Drawing them put parts on the vehicle the game never has.
            if (inBlockComment) { if (line.StartsWith("endrem", StringComparison.OrdinalIgnoreCase)) inBlockComment = false; continue; }
            if (line.StartsWith("beginrem", StringComparison.OrdinalIgnoreCase)) { inBlockComment = true; continue; }
            if (line.Length == 0 || line.StartsWith("rem", StringComparison.OrdinalIgnoreCase)) continue;
            if (!line.StartsWith("ObjectTemplate.", StringComparison.OrdinalIgnoreCase)) continue;
            var rest = line.Substring("ObjectTemplate.".Length);
            var sp = rest.IndexOf(' ');
            string cmd = sp < 0 ? rest : rest.Substring(0, sp);
            string arg = sp < 0 ? "" : rest.Substring(sp + 1).Trim();

            if (cmd.Equals("create", StringComparison.OrdinalIgnoreCase))
            {
                var t = arg.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                cur = new ConTemplate { Type = t.Length > 0 ? t[0] : "", Name = t.Length > 1 ? t[1] : "" };
                cur.IsLod = cur.Type.Equals("LodObject", StringComparison.OrdinalIgnoreCase);
                cur.IsRotational = cur.Type.Equals("RotationalBundle", StringComparison.OrdinalIgnoreCase);
                list.Add(cur);
                pendingChildIdx = -1;
            }
            else if (cur is null) continue;
            else if (cmd.Equals("geometry", StringComparison.OrdinalIgnoreCase)) cur.Geometry = arg.Trim();
            else if (cmd.Equals("addTemplate", StringComparison.OrdinalIgnoreCase))
            {
                cur.Children.Add((arg.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? arg, Vector3.Zero, Vector3.Zero));
                pendingChildIdx = cur.Children.Count - 1;
            }
            else if (cmd.Equals("setPosition", StringComparison.OrdinalIgnoreCase) && pendingChildIdx >= 0)
            {
                var c = cur.Children[pendingChildIdx]; cur.Children[pendingChildIdx] = (c.Child, ParseVec(arg), c.Rot);
            }
            else if (cmd.Equals("setRotation", StringComparison.OrdinalIgnoreCase) && pendingChildIdx >= 0)
            {
                var c = cur.Children[pendingChildIdx]; cur.Children[pendingChildIdx] = (c.Child, c.Pos, ParseVec(arg));
            }
            // Continuous object rotation (RotationalBundle: windmill blades, watermill wheel, mod fans/rotors). These
            // apply to the template itself (not a child), so no pendingChildIdx guard. Note the engine's spelling
            // "Continous". View-only: surfaced via TryGetAnimatedParts and spun per-frame in the editor.
            // BF1942 writes setContinousRotationSpeed; BfVietnam's scripts drop the "set" (its exe knows only the bare name).
            else if (cmd.Equals("setContinousRotationSpeed", StringComparison.OrdinalIgnoreCase)
                     || cmd.Equals("continousRotationSpeed", StringComparison.OrdinalIgnoreCase)) cur.RotSpeed = ParseVec(arg);
            else if (cmd.Equals("isBelowGround", StringComparison.OrdinalIgnoreCase)) cur.IsBelowGround = arg.StartsWith("1");
            else if (cmd.Equals("isEntryPoint", StringComparison.OrdinalIgnoreCase)) cur.IsEntryPoint = arg.StartsWith("1");
            else if (cmd.Equals("hasMap", StringComparison.OrdinalIgnoreCase)) cur.HasMap = arg.StartsWith("1");
            else if (cmd.Equals("createSkeleton", StringComparison.OrdinalIgnoreCase)) cur.Skeleton = arg.Trim();
            else if (cmd.Equals("loadSoundScript", StringComparison.OrdinalIgnoreCase)) cur.SoundScript = arg.Trim();
            else if (cmd.Equals("autoPlaySound", StringComparison.OrdinalIgnoreCase)) cur.AutoPlaySound = arg.StartsWith("1");
            else if (cmd.Equals("setPivotPosition", StringComparison.OrdinalIgnoreCase)
                     || cmd.Equals("pivotPosition", StringComparison.OrdinalIgnoreCase)) cur.Pivot = ParseVec(arg);
            else if (cmd.Equals("setObjectTemplate", StringComparison.OrdinalIgnoreCase))
            {
                // An ObjectSpawner spawns this template at runtime; for the editor we surface the SPAWNED object's mesh
                // so it appears where the spawner sits (Dystopia_City's Mario BrickBlock/QuestionBlock spawners spawn at
                // map start). Format: "setObjectTemplate <index> <templateName>"; take the trailing name, skip NULLs.
                var sp2 = arg.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                var spawned = sp2.Length > 0 ? sp2[^1] : null;
                if (!string.IsNullOrEmpty(spawned) && !spawned.Equals("NULL_OBJECT", StringComparison.OrdinalIgnoreCase)
                    && !int.TryParse(spawned, out _))
                {
                    cur.Children.Add((spawned, Vector3.Zero, Vector3.Zero));
                    pendingChildIdx = cur.Children.Count - 1;
                }
            }
        }
        _ = (pendingPos, pendingRot, havePending);
        return list;
    }

    /// <summary>Map each <c>GeometryTemplate.create StandardMesh &lt;alias&gt;</c> to its
    /// <c>GeometryTemplate.file &lt;mesh&gt;</c> (the actual .sm basename). ObjectTemplate.geometry names
    /// reference these aliases, which often differ from the mesh file (e.g. Ve_Mig17_Fus_M1 -> Ve_Mig17_Main_M1).</summary>
    private static Dictionary<string, string> ParseGeometryFiles(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? curAlias = null;
        bool inBlockComment = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (inBlockComment) { if (line.StartsWith("endrem", StringComparison.OrdinalIgnoreCase)) inBlockComment = false; continue; }
            if (line.StartsWith("beginrem", StringComparison.OrdinalIgnoreCase)) { inBlockComment = true; continue; }
            if (!line.StartsWith("GeometryTemplate.", StringComparison.OrdinalIgnoreCase)) continue;
            var rest = line.Substring("GeometryTemplate.".Length);
            var sp = rest.IndexOf(' ');
            string cmd = sp < 0 ? rest : rest.Substring(0, sp);
            string arg = sp < 0 ? "" : rest.Substring(sp + 1).Trim();
            if (cmd.Equals("create", StringComparison.OrdinalIgnoreCase))
            {
                var t = arg.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                curAlias = t.Length > 1 ? t[1] : null;            // create StandardMesh <alias>
            }
            else if (cmd.Equals("file", StringComparison.OrdinalIgnoreCase) && curAlias is not null)
            {
                if (!map.ContainsKey(curAlias)) map[curAlias] = arg.Trim();
            }
        }
        return map;
    }

    private static Vector3 ParseVec(string s)
    {
        var p = s.Split('/');
        float F(int i) => i < p.Length && float.TryParse(p[i].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 0f;
        return new Vector3(F(0), F(1), F(2));
    }

    /// <summary>Resolve a child template by name, mirroring the engine's name resolution:
    /// (1) the vehicle's own folder, (2) the GLOBAL registry of every ObjectTemplate — many vehicles share parts from a
    /// "Common" folder (Op_Remembrance's A4 loadout variants reuse A4_Common's lodA4Cockpit/…; the engine has one global
    /// namespace), and (3) the <c>setRandomGeometries N</c> pattern: <c>addTemplate X</c> + <c>setRandomGeometries N</c>
    /// means the real templates are <c>X1</c>…<c>XN</c> (the engine random-picks one) — take the first variant, the same
    /// way we take the first LOD alternative. (3) is why Op_Remembrance's Huey LOD bundles assembled to nothing.</summary>
    private ConTemplate? FindTemplate(List<ConTemplate> all, string name)
    {
        var tpl = all.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (tpl is null) { EnsureAllTemplates(); _allTemplates!.TryGetValue(name, out tpl); }
        if (tpl is null)
        {
            var v1 = name + "1";                              // setRandomGeometries: pick the first variant
            tpl = all.FirstOrDefault(t => t.Name.Equals(v1, StringComparison.OrdinalIgnoreCase));
            if (tpl is null) { EnsureAllTemplates(); _allTemplates!.TryGetValue(v1, out tpl); }
        }
        return tpl;
    }

    private void AssembleTemplate(List<ConTemplate> all, Dictionary<string, string> geoFiles, string name, Matrix4x4 parent, List<VehiclePart> acc, HashSet<string> visiting, int depth)
    {
        if (depth > 24 || !visiting.Add(name)) return;        // guard cycles / runaway depth
        var tpl = FindTemplate(all, name);
        if (tpl is not null)
        {
            if (tpl.Geometry is { Length: > 0 } g)
            {
                // Resolve the geometry: first as a GeometryTemplate alias -> .sm file, else by the name itself.
                string meshName = geoFiles.TryGetValue(g, out var file) ? file : g;
                if ((TryGet(meshName, out var m) || TryGet(g, out m)) && m is not null)
                    acc.Add(new VehiclePart(RestPosed(m, meshName, tpl.Skeleton) ?? RestPosed(m, g, tpl.Skeleton) ?? m, parent) { Geometry = LeafStem(meshName) });
            }

            var children = tpl.Children;
            if (tpl.IsLod && children.Count > 0) children = new() { children[0] };   // first LOD alternative only
            foreach (var (child, pos, rot) in children)
            {
                // A continuously-rotating part (RotationalBundle, e.g. windmill blades) is drawn SEPARATELY as an animated
                // part (TryGetAnimatedParts), so skip it here — otherwise it'd be baked into the static mesh in place AND
                // drawn spinning, giving a doubled/ghosted result.
                // Use the SAME template lookup CollectAnimated/TryGetAnimatedParts uses: fall back to the GLOBAL registry
                // when the child isn't in the local `all` list. Otherwise a cross-folder rotating part (e.g. DCF mod
                // objects) is animated by TryGetAnimatedParts but NOT skipped here, so it ends up baked into the static
                // mesh AND drawn spinning — the "ghost duplicate".
                var ctc = FindTemplate(all, child);
                if (ctc is null && _allTemplates is not null && _allTemplates.TryGetValue(child, out var gctc)) ctc = gctc;
                if (ctc is not null && ctc.IsRotational && (ctc.RotSpeed.X != 0f || ctc.RotSpeed.Y != 0f || ctc.RotSpeed.Z != 0f)) continue;
                var local = Matrix4x4.CreateFromYawPitchRoll(Rad(rot.X), Rad(rot.Y), Rad(rot.Z))
                          * Matrix4x4.CreateTranslation(pos.X, pos.Y, pos.Z)
                          * parent;
                AssembleTemplate(all, geoFiles, child, local, acc, visiting, depth + 1);
            }
        }
        visiting.Remove(name);
    }

    private static float Rad(float deg) => deg * MathF.PI / 180f;

    private static string LeafStem(string path)
    {
        var n = path.Replace((char)92, '/');
        n = n[(n.LastIndexOf('/') + 1)..];
        int dot = n.LastIndexOf('.');
        return dot > 0 ? n[..dot] : n;
    }

    /// <summary>
    /// The shape a SKINNED mesh actually has when nothing is animating it: its skeleton's rest pose.
    /// <para>
    /// An <c>AnimatedMesh</c>'s <c>.sm</c> stores the BIND pose, which is the modeller's T-pose in the skin's own
    /// space and NOT what the engine draws - the engine puts every vertex through its bones. Drawing the raw .sm
    /// therefore gets both the orientation and the anchor wrong. The Tango's US flag is the clean example: its bind
    /// pose is upside down (the texture's top edge sits at the mesh's bottom) and straddles its attach point, so the
    /// boat flew an inverted flag centred on its mast. Posed, the cloth hangs the right way up from a hoist edge at
    /// the origin, which is why the .con can anchor it at the top of the staff with a plain setPosition.
    /// </para><para>
    /// <c>worldPos = sum(weight * boneWorld * bindLocal)</c>, exactly the runtime's skinning with the identity clip.
    /// The .sm splits vertices at UV and normal seams so it has MORE of them than the .skn, which is welded; each is
    /// matched to its skin vertex by EXACT bind position, the same weld the ReplayViewer's soldier rig verified at
    /// 740/740 vertices. A mesh with no skin, no skeleton, or no matches keeps its bind pose - this only ever adds
    /// correctness where the data is there to add it.
    /// </para></summary>
    private Mesh? RestPosed(Mesh mesh, string? meshName, string? skeletonPath)
    {
        if (mesh.Positions.Length == 0 || string.IsNullOrWhiteSpace(meshName) || string.IsNullOrWhiteSpace(skeletonPath)) return null;
        string skn = LeafStem(meshName!), ske = LeafStem(skeletonPath!);
        if (!_sknByName.TryGetValue(skn, out var sknEntry) || !_skeByName.TryGetValue(ske, out var skeEntry)) return null;
        string key = skn + "|" + ske;
        if (_restCache.TryGetValue(key, out var cached)) return cached;
        Mesh? built = null;
        try { built = BuildRestPose(mesh, sknEntry, skeEntry); } catch { built = null; }
        _restCache[key] = built;
        return built;
    }

    private Mesh? BuildRestPose(Mesh mesh, RefractorFlatArchiveEntry sknEntry, RefractorFlatArchiveEntry skeEntry)
    {
        var skin = RefractorForge.Formats.Animation.Skin.Load(OwningArchive(sknEntry).Read(sknEntry));
        var skel = RefractorForge.Formats.Animation.Skeleton.Load(OwningArchive(skeEntry).Read(skeEntry));
        if (skin.Vertices.Count == 0 || skel.Bones.Count == 0) return null;
        var bone = skin.MapToSkeleton(skel);
        var world = skel.ComputeWorld();                       // column-major float[16] per bone, world = parent * local

        var posed = new Dictionary<(float, float, float), Vector3>(skin.Vertices.Count);
        foreach (var v in skin.Vertices)
        {
            var acc = Vector3.Zero;
            foreach (var inf in v.Influences)
            {
                int bi = inf.LocalBoneIndex >= 0 && inf.LocalBoneIndex < bone.Length ? bone[inf.LocalBoneIndex] : -1;
                if (bi < 0 || bi >= world.Length) continue;
                var m = world[bi];
                acc += inf.Weight * new Vector3(
                    m[0] * inf.BindX + m[4] * inf.BindY + m[8] * inf.BindZ + m[12],
                    m[1] * inf.BindX + m[5] * inf.BindY + m[9] * inf.BindZ + m[13],
                    m[2] * inf.BindX + m[6] * inf.BindY + m[10] * inf.BindZ + m[14]);
            }
            posed[(v.X, v.Y, v.Z)] = acc;
        }

        var pos = new Vector3[mesh.Positions.Length];
        int hit = 0;
        for (int i = 0; i < pos.Length; i++)
        {
            var p = mesh.Positions[i];
            if (posed.TryGetValue((p.X, p.Y, p.Z), out var w)) { pos[i] = w; hit++; }
            else pos[i] = p;
        }
        // A partial weld means the .skn belongs to some other mesh of the same name; leave the bind pose alone
        // rather than tear half the geometry off its neighbours.
        if (hit < pos.Length) return null;
        return mesh with { Positions = pos };
    }

    /// <summary>
    /// Resolve a vehicle's main BODY mesh from its spawn name (e.g. "sheridan", "t54", "f4phantom").
    /// BFV vehicles are multi-part assemblies (Ve_&lt;name&gt;_Main/_body/_Fus + turret, wheels, gun, …);
    /// the parts are part-local so a full build needs the vehicle's .con hierarchy. As a useful
    /// approximation we render just the hull/fuselage (authored roughly in place), which gives the
    /// right silhouette, footprint and facing. Returns false if no body-like part is found.
    /// </summary>
    public bool TryGetVehicleBody(string vehicle, out Mesh mesh)
    {
        mesh = null!;
        if (string.IsNullOrWhiteSpace(vehicle)) return false;
        string key = "vb::" + vehicle;                       // cache under a distinct key
        if (_cache.TryGetValue(key, out var cached)) { mesh = cached!; return cached is not null; }

        // Body part naming, most-specific first: tanks/ground use _Main or _body, aircraft/boats _Fus.
        // Prefer the high-detail _m1 over _L1 (low) so the editor shows the better silhouette.
        string[] suffixes = { "_main_m1", "_body_m1", "_fus_m1", "_main", "_body", "_fus", "_hull_m1", "_hull" };
        string vlow = vehicle.ToLowerInvariant();
        RefractorFlatArchiveEntry? bestEntry = null; int bestRank = int.MaxValue;
        foreach (var kv in _byName)
        {
            string n = kv.Key.ToLowerInvariant();
            if (!n.EndsWith(".sm")) continue;
            string stem = n[..^3];                            // drop ".sm"
            // must be a part of THIS vehicle: "ve_<vehicle>..." (the Ve_ prefix is universal for vehicles)
            if (!stem.StartsWith("ve_" + vlow)) continue;
            for (int r = 0; r < suffixes.Length; r++)
                if (stem.EndsWith(suffixes[r]) && r < bestRank) { bestRank = r; bestEntry = kv.Value; break; }
        }

        Mesh? built = bestEntry is null ? null : BuildFromEntry(bestEntry);
        _cache[key] = built;
        mesh = built!;
        return built is not null;
    }

    /// <summary>True if a <c>.sm</c> file matching this template exists in the loaded archives (whether or not it
    /// parses). Lets the editor tell "missing asset — load the right .rfa" apart from "mesh found but unsupported".</summary>
    public bool HasMeshEntry(string template) => Resolve(template) is not null || ResolveTree(template) is not null;

    /// <summary>Explain WHY a template does or doesn't resolve to display geometry. Walks the same steps as
    /// <see cref="TryGetRenderMesh"/> and reports the first one that breaks, so the <c>objaudit</c> gate (and a
    /// future missing-asset tooltip) can say "the .con chain is broken HERE" instead of just "not found".</summary>
    public string Diagnose(string template)
    {
        if (TryGetAssembledMesh(template, out var am) && am is not null) return $"OK assembled ({am.Triangles} tris)";
        if (TryGet(template, out var m) && m is not null) return $"OK mesh ({m.Triangles} tris)";

        // Mirror Build()'s steps and report the first break.
        var byName = ResolveByName(template);
        if (byName is not null) return $"PARSE_FAIL: entry '{byName.Name}' found but yields no LOD0 geometry";
        EnsureObjectGeometry();
        EnsureAllTemplates();
        if (_objGeom!.TryGetValue(template, out var geom))
        {
            string file = _geomFile!.TryGetValue(geom, out var f) ? f : geom;
            var e = ResolveByName(file) ?? (!file.Equals(geom, StringComparison.OrdinalIgnoreCase) ? ResolveByName(geom) : null);
            if (e is not null) return $"PARSE_FAIL: geometry '{geom}' -> entry '{e.Name}' found but yields no geometry";
            if (ResolveTree(template) is not null) return $"PARSE_FAIL: .tm for '{template}' found but yields no geometry";
            return _geomFile.ContainsKey(geom)
                ? $"SM_MISSING: geometry '{geom}' -> file '{file}', but no matching .sm/.tm in any opened archive"
                : $"GEOM_UNMAPPED: geometry '{geom}' has no GeometryTemplate.file and no '{geom}' mesh in any opened archive";
        }
        if (_allTemplates!.TryGetValue(template, out var tpl))
        {
            if (tpl.Children.Count > 0) return $"NO_PARTS: '{tpl.Type}' with {tpl.Children.Count} child template(s), none produced geometry";
            return $"NO_GEOMETRY: '{tpl.Type}' template defines no geometry (mesh-less by design?)";
        }
        return "NO_TEMPLATE: no ObjectTemplate.create in any opened archive and no mesh matches the name";
    }

    private RefractorFlatArchiveEntry? Resolve(string template)
    {
        var e = ResolveByName(template);
        if (e is not null) return e;

        // Object templates whose name differs from the mesh (helipads, medic lockers, many gameplay-ish static
        // objects): follow ObjectTemplate.geometry -> the geometry's .sm, parsed from the archive .con files.
        EnsureObjectGeometry();
        if (_objGeom!.TryGetValue(template, out var geom))
        {
            string mesh = _geomFile!.TryGetValue(geom, out var f) ? f : geom;
            var r = ResolveByName(mesh) ?? (mesh != geom ? ResolveByName(geom) : null);
            if (r is not null) return r;
        }
        // The name may ITSELF be a GeometryTemplate alias whose .sm file is named differently (e.g. a vehicle part
        // geometry "Stryker_Hull_M1" -> file "STRYKER_hull"). This is the case when a mod overrides a vehicle's
        // Objects.con but its Geometries.con lives in a DIFFERENT archive/folder (so the vehicle-LOCAL alias map
        // misses it, and parts silently drop). _geomFile scans EVERY .con, so it maps the alias wherever it lives.
        if (_geomFile!.TryGetValue(template, out var direct) && !direct.Equals(template, StringComparison.OrdinalIgnoreCase))
            return ResolveByName(direct);
        return null;
    }

    /// <summary>Resolve a NAME directly to a .sm entry: exact + LOD-suffixed + "_off" variants + a shortest-prefix
    /// fallback. (The object-template indirection lives in <see cref="Resolve"/>.)</summary>
    private RefractorFlatArchiveEntry? ResolveByName(string t)
    {
        // PATH-AWARE first: GeometryTemplate.file values are often PATHS, and per-vehicle level folders reuse the
        // same LEAF names (Akina_Mountain: nine cars, each with BodyWhite.sm / Lwheel.sm / ...). Stripping straight
        // to the leaf made every car resolve to the FIRST one's meshes, so when the ref carries a folder, try the
        // "parentFolder/name" key before falling back to the bare leaf.
        t = t.Replace('\\', '/');
        int psl = t.LastIndexOf('/');
        if (psl > 0)
        {
            int p2 = t.LastIndexOf('/', psl - 1);
            var stem = t[(p2 + 1)..];                        // "AE86/BodyWhite"
            foreach (var cand in new[] { stem + ".sm", stem + "_m1.sm", stem + "_m2.sm" })
                if (_byTail2.TryGetValue(cand, out var e2)) return e2;
        }
        int sl = t.LastIndexOf('/'); if (sl >= 0) t = t[(sl + 1)..];
        foreach (var cand in new[] { t + ".sm", t + "_m1.sm", t + "_m2.sm" })
            if (_byName.TryGetValue(cand, out var e)) return e;

        if (t.Contains("_off", StringComparison.OrdinalIgnoreCase))
        {
            string stripped = t.Replace("_off", "", StringComparison.OrdinalIgnoreCase);
            foreach (var cand in new[] { stripped + ".sm", stripped + "_m1.sm", stripped + "_m2.sm" })
                if (_byName.TryGetValue(cand, out var e)) return e;
        }

        RefractorFlatArchiveEntry? best = null; int bestLen = int.MaxValue;
        foreach (var kv in _byName)
            if (kv.Key.StartsWith(t, StringComparison.OrdinalIgnoreCase) && kv.Key.Length < bestLen)
            { best = kv.Value; bestLen = kv.Key.Length; }
        return best;
    }

    /// <summary>Build the ObjectTemplate-name -> geometry and GeometryTemplate-alias -> .sm-file maps once, by
    /// scanning every archive .con. Lazy: only paid when a static object doesn't resolve by name.</summary>
    private void EnsureObjectGeometry()
    {
        if (_objGeom is not null) return;
        _objGeom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _geomFile = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _conEntries)
        {
            string text;
            try { text = System.Text.Encoding.Latin1.GetString(OwningArchive(e).Read(e)); } catch { continue; }
            if (text.IndexOf("ObjectTemplate.geometry", StringComparison.OrdinalIgnoreCase) < 0
                && text.IndexOf("GeometryTemplate.file", StringComparison.OrdinalIgnoreCase) < 0) continue;
            foreach (var t in ParseConTemplates(text))
                if (t.Geometry is { Length: > 0 } g) _objGeom.TryAdd(t.Name, g);
            foreach (var kv in ParseGeometryFiles(text))
                _geomFile.TryAdd(kv.Key, kv.Value);
        }
    }

    // Build (once, lazily) a registry of EVERY ObjectTemplate across all archives, so a vehicle's addTemplate can
    // resolve part templates defined in another folder (shared "Common" folders). First-wins (mod archives first).
    private void EnsureAllTemplates()
    {
        if (_allTemplates is not null) return;
        _allTemplates = new Dictionary<string, ConTemplate>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _conEntries)
        {
            string text;
            try { text = System.Text.Encoding.Latin1.GetString(OwningArchive(e).Read(e)); } catch { continue; }
            if (text.IndexOf("ObjectTemplate.create", StringComparison.OrdinalIgnoreCase) < 0) continue;
            bool local = IsLevelLocalObjectPath(e.Name.Replace((char)92, '/'));   // declared by the level itself
            foreach (var t in ParseConTemplates(text))
            {
                if (t.Name.Length == 0) continue;
                t.LevelLocal = local;
                _allTemplates.TryAdd(t.Name, t);
            }
        }
    }

    /// <summary>Index every PlayerControlObject (the spawnable vehicle/emplacement root) to the folder whose con
    /// DEFINES it, so a template placed in a level resolves even when its name differs from its folder name —
    /// interstate's stratos/ folder defines stratosvigi/stratosking, the base Air/Mustang folder defines mustang.
    /// First-wins (archives are mod-first) so a mod's redefinition shadows the base. Cons in AI/ or Sounds/ sub-folders
    /// are skipped so the hierarchy load reads the real vehicle folder, not a sub-dir.</summary>
    private void EnsurePcoFolders()
    {
        if (_pcoFolder is not null) return;
        _pcoFolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in _vehicleCons)
        {
            string path = e.Name.Replace('\\', '/');
            int sl = path.LastIndexOf('/'); if (sl < 0) continue;
            string dir = path[..sl];
            string leaf = dir[(dir.LastIndexOf('/') + 1)..];
            if (leaf.Equals("AI", StringComparison.OrdinalIgnoreCase) || leaf.Equals("Sounds", StringComparison.OrdinalIgnoreCase)) continue;
            string text;
            try { text = System.Text.Encoding.Latin1.GetString(OwningArchive(e).Read(e)); } catch { continue; }
            if (text.IndexOf("PlayerControlObject", StringComparison.OrdinalIgnoreCase) < 0) continue;
            foreach (var t in ParseConTemplates(text))
                if (t.Type.Equals("PlayerControlObject", StringComparison.OrdinalIgnoreCase) && t.Name.Length > 0)
                    _pcoFolder.TryAdd(t.Name, dir);
        }
    }

    private Mesh? Build(string template)
    {
        if (MemFor(template) is { } mem) return TryBuildMeshFromSm(mem.Sm, mem.Rs, out var mm) ? mm : null;
        var entry = Resolve(template);
        if (entry is not null) return BuildFromEntry(entry);
        // No .sm: try a BF1942 TreeMesh (.tm) — trees/bushes use a separate format the .sm resolver never finds.
        var tree = ResolveTree(template);
        if (tree is not null) return BuildFromEntry(tree);
        // BF1942 BAKED OVERGROWTH: the overgrowth bake writes static objects whose template name is the source
        // tree/mesh with a "bak" prefix (bakeu_birtch2_m1 -> eu_birtch2_m1 = EU_Birtch2_M1.tm). Those baked names
        // aren't defined templates, so without this they'd be amber diamonds — a whole forest of them. Strip the
        // prefix and resolve the underlying mesh/tree. Only fires when the "bak*" name has no mesh of its own.
        if (template.StartsWith("bak", StringComparison.OrdinalIgnoreCase) && template.Length > 3)
        {
            string s = template[3..];
            var e2 = Resolve(s);
            if (e2 is not null) return BuildFromEntry(e2);
            var t2 = ResolveTree(s);
            if (t2 is not null) return BuildFromEntry(t2);
        }
        // LOD-SUFFIXED PLACEMENTS: many maps place "<stem>_m1" while the template AND mesh are plain "<stem>"
        // (interstate's 2005 places sidewalkplacebig_m1 / city_building2_m1; the embedded Objects.con creates
        // sidewalkplacebig and the mesh is city_building2.sm). ResolveByName only ADDS suffixes, never strips
        // them, so these were invisible. Strip one trailing _mN/_lN/_lodN and re-run the whole chain — TryGet
        // shares the cache and can recurse for doubled suffixes. Only fires when nothing else matched, so a
        // formerly-invisible placement can only gain a mesh, never change one.
        if (LodStem(template) is { } stem && TryGet(stem, out var sm2) && sm2 is not null) return sm2;
        return null;
    }

    /// <summary>"sidewalkplacebig_m1" -> "sidewalkplacebig"; null when the name has no LOD suffix to strip.</summary>
    private static string? LodStem(string t)
    {
        var s = System.Text.RegularExpressions.Regex.Replace(
            t, @"_(?:m|l|lod)\d+$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return s.Length > 0 && !s.Equals(t, StringComparison.OrdinalIgnoreCase) ? s : null;
    }

    /// <summary>Resolve a template to a BF1942 .tm tree mesh: by its own name, or via ObjectTemplate.geometry ->
    /// GeometryTemplate.file -> the .tm basename (the same indirection the .sm path uses).</summary>
    private RefractorFlatArchiveEntry? ResolveTree(string template)
    {
        static string Norm(string s)
        {
            s = s.Replace('\\', '/'); int i = s.LastIndexOf('/'); if (i >= 0) s = s[(i + 1)..];
            if (s.EndsWith(".tm", StringComparison.OrdinalIgnoreCase)) s = s[..^3];
            return s;
        }
        if (_treeByName.TryGetValue(Norm(template), out var e)) return e;
        EnsureObjectGeometry();
        if (_objGeom!.TryGetValue(template, out var geom))
        {
            string file = _geomFile!.TryGetValue(geom, out var f) ? f : geom;
            if (_treeByName.TryGetValue(Norm(file), out var te)) return te;
            if (_treeByName.TryGetValue(Norm(geom), out var ge)) return ge;
        }
        return null;
    }

    // Tree material -> the foliage texture (from texture.rfa via the texture lib) + a foliage-green fallback colour.
    private (Vector3 Color, Texture2D? Tex) ResolveTreeMaterial(string texName)
        => (new Vector3(0.36f, 0.55f, 0.30f), _textures?.Resolve(texName));

    private Mesh? BuildFromEntry(RefractorFlatArchiveEntry entry)
    {
        byte[] bytes;
        try { bytes = OwningArchive(entry).Read(entry); }
        catch { return null; }
        // BF1942 tree mesh (.tm): a different format from .sm — flatten it (trunk opaque, leaves alpha-tested).
        if (entry.Name.EndsWith(".tm", StringComparison.OrdinalIgnoreCase))
        {
            if (!RefractorForge.Formats.Rfa.TreeMesh.TryParse(bytes, out var tm) || tm is null || tm.Vertices.Length == 0)
                return null;
            return MeshFromTreeMesh(tm, ResolveTreeMaterial);
        }
        if (!StandardMesh.TryParse(bytes, out var sm) || sm is null || sm.Lods.Count == 0 || sm.Lods[0].Count == 0)
            return null;

        // Bind the matching .rs shader (level overrides win, else the archive shader next to the mesh).
        var shaders = LoadShaders(entry);
        return BuildFromParsed(sm, shaders);
    }

    /// <summary>
    /// Build a render-ready mesh from raw <c>.sm</c> bytes that are not in any archive - a mesh this session has
    /// just rewritten, typically one the lightmap unwrapper has widened and given a second UV set. Without this
    /// the editor could write such a mesh into the level but not SHOW it, and the object would go on drawing with
    /// the unpatched geometry until the map was saved and reopened.
    /// </summary>
    /// <param name="rsText">The mesh's shader, or null for untextured material colours.</param>
    public bool TryBuildMeshFromSm(byte[] smBytes, string? rsText, out Mesh mesh)
    {
        mesh = null!;
        if (!StandardMesh.TryParse(smBytes, out var sm) || sm is null || sm.Lods.Count == 0 || sm.Lods[0].Count == 0)
            return false;
        RsShaderSet? shaders = null;
        if (rsText is { Length: > 0 })
        {
            try { shaders = RsShaderSet.Parse(rsText); } catch { shaders = null; }
        }
        var built = BuildFromParsed(sm, shaders);
        if (built is null) return false;
        mesh = built;
        return true;
    }

    /// <summary>The shared half of <see cref="BuildFromEntry"/>: flatten a parsed mesh's LOD0 into one vertex
    /// array plus a material part per section. Extracted so a mesh built in memory takes exactly the same path an
    /// archived one does - including the second UV set, which is the whole point of patching a mesh.</summary>
    private Mesh? BuildFromParsed(StandardMesh sm, RsShaderSet? shaders)
    {
        var pos = new List<Vector3>();
        var uvs = new List<System.Numerics.Vector2>();
        var lmuvs = new List<System.Numerics.Vector2>();
        bool anyLm = false;
        var parts = new List<MaterialPart>();
        foreach (var m in sm.Lods[0])
        {
            int @base = pos.Count;
            int vcount = m.Vertices.Length;
            for (int i = 0; i < vcount; i++)
            {
                pos.Add(new Vector3(m.Vertices[i].X, m.Vertices[i].Y, m.Vertices[i].Z));
                var uv = i < m.Uvs.Length ? m.Uvs[i] : default;
                uvs.Add(new System.Numerics.Vector2(uv.U, uv.V));
                var lm = m.HasLightmapUv && i < m.LightmapUvs.Length ? m.LightmapUvs[i] : default;
                lmuvs.Add(new System.Numerics.Vector2(lm.U, lm.V));
                if (m.HasLightmapUv) anyLm = true;
            }
            var idx = new List<int>(m.Faces.Length * 3);
            foreach (var (a, b, c) in m.Faces)
            {
                if ((uint)a >= (uint)vcount || (uint)b >= (uint)vcount || (uint)c >= (uint)vcount) continue;
                if (a == b || b == c || a == c) continue;     // drop degenerate / strip-stitch triangles
                idx.Add(@base + a); idx.Add(@base + b); idx.Add(@base + c);
            }
            if (idx.Count == 0) continue;
            RsShaderSet.MaterialShader? sh = null;
            shaders?.Materials.TryGetValue(m.Name, out sh);
            var tex = _textures?.Resolve(sh?.Texture);
            // Foliage/cutout sheets and explicit fade materials are alpha-tested so the transparent
            // parts of the atlas don't render as opaque rectangles.
            // Glass/canopy (explicit `transparent`) blends softly with NORMAL lighting; foliage/fences/cutout sheets
            // (fade flag, foliage names, or genuine cutout alpha) are HARD alpha-tested with flat foliage lighting.
            // `transparent true` and `alphaTestRef` are INDEPENDENT render states, not two spellings of one choice:
            // the first turns alpha blending on, the second turns an alpha test on, and a material may use both.
            // The proof is `blendDest` - a blend DESTINATION FACTOR - sitting on 39 of the 100 materials that
            // declare a ref; you cannot have a blend factor without blending. Treating the pair as "cutout, not
            // blend" made Interstate's headlight glows and some trees vanish.
            // So: blend whenever the shader says transparent, and separately discard below the ref when it names
            // one. That is what fixes the Willys' grill - its sheet is 71% low-alpha, and the bug was never the
            // blending, it was blending those low-alpha texels instead of discarding them.
            bool blend = sh?.Transparent == true;
            // The texture's own alpha is only a LAST RESORT, used when the .rs told us nothing about this material.
            // BF1942 vehicle skins routinely keep a SPECULAR/gloss mask in the alpha channel - the Willys' willy3_z
            // is 62% low-alpha - and reading that as a cutout mask discards most of the surface. That is what made
            // the jeep's engine grill see-through: the shader threw away every texel the gloss mask left dark.
            // When a material HAS a shader, believe it: `textureFade`/`transparent` and the foliage name list decide.
            // ...but only when the ref is REACHABLE. Eight stock materials name a threshold their own texture never
            // gets near - Interstate's headlight beam `phareblanc` is a gradient peaking at alpha 0.34 behind a
            // ref of 0.70, and the disco lights and jet canopies are the same shape. Testing those erases the
            // surface completely, which is plainly not what the author meant, so the ref is ignored and the
            // material simply blends. The 66 refs that DO keep something (the Willys grille, fences, hangar
            // windows) are honoured exactly as written.
            float? aref = sh?.AlphaTestRef is { } r && AlphaReaches(tex, r) ? r : null;
            // No shader to consult -> read the alpha channel itself, exactly as the .tm tree path does.
            var auto = sh is null ? ProfileAlpha(tex) : default;
            // `glossMapInAlphaDiffuse` settles the question outright: the alpha channel is a SPECULAR mask and means
            // nothing about transparency, so the material is solid whatever its name or its histogram suggest. This
            // is the assault Huey: its cockpit interior is `ve_hueycockpit`, whose name trips the "cockpit" rule in
            // IsCutout below, and reading that gloss mask as coverage rendered the inside of the aircraft - and so
            // the aircraft - nearly invisible. The transport has no cockpit mesh, which is why only one was wrong.
            bool glossAlpha = sh?.GlossInAlpha == true;
            bool cutout = !blend && !glossAlpha
                          && (aref is not null || sh?.TextureFade == true || IsCutout(sh?.Texture) || auto.Cutout);
            // Vegetation is lit flat; a material the .rs explicitly alpha-tested is a hard surface and is shaded solid.
            bool foliage = cutout && aref is null;
            parts.Add(new MaterialPart(idx.ToArray(), RsShaderSet.ColorFor(sh), tex, AlphaTest: cutout, Blend: blend,
                                       TextureName: sh?.Texture, AlphaRef: aref ?? (auto.Cutout ? auto.Ref : null),
                                       Foliage: foliage,
                                       // A blended pane keeps its authored minimum rather than a guessed one, and
                                       // glass that says depthWrite false must not stamp depth: the viewport draws
                                       // objects unsorted, so a pane that wrote depth erased whatever came after it.
                                       Opacity: blend ? sh?.Opacity : null,
                                       DepthWrite: sh?.DepthWrite != false,
                                       TwoSided: sh?.TwoSided == true, Unlit: sh?.Unlit == true, Additive: sh?.Additive == true)
                      { Diffuse = sh?.Diffuse ?? Vector3.One, SelfIllum = sh?.SelfIllum ?? Vector3.Zero, Ambient = sh?.Ambient ?? Vector3.One });
        }
        if (parts.Count == 0) return null;
        return new Mesh(pos.ToArray(), uvs.ToArray(), parts.ToArray())
        {
            LightmapUvs = anyLm ? lmuvs.ToArray() : null,   // only carry a 2nd UV set when the mesh actually has one
            VertexLit = sm.Lods[0].All(x => x.VertexByteSize < 64),
        };
    }

    private static bool IsCutout(string? tex)
    {
        if (tex is null) return false;
        string t = tex.ToLowerInvariant();
        return t.Contains("leaf") || t.Contains("palm") || t.Contains("tree") || t.Contains("fern")
            || t.Contains("bush") || t.Contains("vine") || t.Contains("plant") || t.Contains("grass")
            || t.Contains("frond") || t.Contains("foliage") || t.Contains("portal")
            // cutout/transparent hard-surface names common on vehicles + structures
            || t.Contains("fence") || t.Contains("wire") || t.Contains("chain") || t.Contains("net")
            || t.Contains("grate") || t.Contains("window") || t.Contains("glass") || t.Contains("railing")
            || t.Contains("canopy") || t.Contains("cockpit") || t.Contains("windscreen") || t.Contains("windsh");
    }

    // True when a decoded texture actually contains transparency (a leaf/cutout atlas): a meaningful fraction of texels
    // are non-opaque. Lets the .tm foliage path mark leaf materials alpha-tested by their REAL alpha (DXT5 leaf atlases)
    // rather than a fragile group-index guess. Sampled (not full-scanned) for speed.
    /// <summary>Would an alpha test at <paramref name="aref"/> leave anything of this texture on screen? Used to
    /// reject a threshold no texel can satisfy, which would silently delete the whole surface. Unknown textures
    /// answer true - we cannot show what we could not load either way.</summary>
    private static bool AlphaReaches(Texture2D? tex, float aref)
    {
        if (tex?.Rgba is not { Length: > 0 } d) return true;
        int n = d.Length / 4, cut = (int)(aref * 255), step = Math.Max(1, n / 16384), sampled = 0, keep = 0;
        for (int i = 0; i < n; i += step) { sampled++; if (d[i * 4 + 3] >= cut) keep++; }
        return sampled > 0 && (float)keep / sampled >= 0.01f;
    }

    /// <summary>What a texture's alpha channel says about how to draw it, worked out from the channel itself rather
    /// than guessed from its name: whether it is a cutout at all, and the threshold to cut it at.
    ///
    /// The threshold is Otsu's method - the split that best separates the transparent population from the solid one,
    /// i.e. the bottom of the valley between them. BF1942's palm leaf sheet <c>pahile_c</c> lands at 0.45 rather
    /// than the flat 0.33 we used to assume for everything.</summary>
    public readonly record struct AlphaProfile(bool Cutout, float Ref);

    // Textures are shared across many materials and meshes, and these sheets run to 2048x2048, so profile once.
    private static readonly Dictionary<Texture2D, AlphaProfile> _alphaProfiles = new();

    public static AlphaProfile ProfileAlpha(Texture2D? tex)
    {
        if (tex?.Rgba is not { Length: > 0 } d) return new AlphaProfile(false, 0.33f);
        lock (_alphaProfiles)
        {
            if (_alphaProfiles.TryGetValue(tex, out var hit)) return hit;
            int n = d.Length / 4, step = Math.Max(1, n / 16384), sampled = 0, trans = 0, solid = 0;
            var hist = new int[256];
            for (int i = 0; i < n; i += step) { int a = d[i * 4 + 3]; sampled++; hist[a]++; if (a < 128) trans++; else if (a >= 240) solid++; }

            var prof = new AlphaProfile(false, 0.33f);
            if (sampled > 0)
            {
                float tf = (float)trans / sampled, sf = (float)solid / sampled;
                // A cutout needs BOTH a real transparent region and a real solid one. Note what is deliberately NOT
                // required: that the two be cleanly separated. Demanding that (mid < 12%) threw away every antialiased
                // leaf sheet - BF1942's pahile_c is 61% transparent and 20% solid but 18.6% in between, so the palms
                // on Wake rendered as opaque white cards. Anti-aliasing is not a reason to call something opaque.
                if (tf > 0.02f && tf < 0.95f && sf > 0.02f)
                {
                    // Otsu: maximise between-class variance over the alpha histogram.
                    double sum = 0; for (int i = 0; i < 256; i++) sum += (double)i * hist[i];
                    double sumB = 0, wB = 0, best = -1; int cut = 84;
                    for (int i = 0; i < 256; i++)
                    {
                        wB += hist[i]; if (wB == 0) continue;
                        double wF = sampled - wB; if (wF <= 0) break;
                        sumB += (double)i * hist[i];
                        double mB = sumB / wB, mF = (sum - sumB) / wF, between = wB * wF * (mB - mF) * (mB - mF);
                        if (between > best) { best = between; cut = i; }
                    }
                    // Clamped: an extreme automatic threshold would either erase the sheet or keep its whole halo.
                    prof = new AlphaProfile(true, Math.Clamp(cut / 255f, 0.20f, 0.80f));
                }
            }
            _alphaProfiles[tex] = prof;
            return prof;
        }
    }

    private static bool HasTransparency(Texture2D? tex)
    {
        if (tex?.Rgba is not { Length: > 0 } d) return false;
        int n = d.Length / 4; if (n == 0) return false;
        // Real transparency (glass / cutout / fences / window holes) is BIMODAL: a meaningful transparent region AND
        // a meaningful solid region. We reject two false positives that hurt: (1) only a trickle of sub-opaque alpha,
        // which is usually a gloss/spec mask on metal panels -- not transparency; (2) a near-FULLY-transparent channel,
        // which is an unused/garbage alpha that would otherwise make the WHOLE mesh vanish (this was hiding vehicles).
        int step = Math.Max(1, n / 8192), sampled = 0, trans = 0, solid = 0;
        for (int i = 0; i < n; i += step) { int a = d[i * 4 + 3]; sampled++; if (a < 128) trans++; else if (a >= 240) solid++; }
        if (sampled == 0) return false;
        float tf = (float)trans / sampled, sf = (float)solid / sampled;
        float mid = 1f - tf - sf;
        // A real cutout mask is BIMODAL - a texel is either a hole or it is not - so almost nothing sits between.
        // A SPECULAR/gloss mask is the opposite: a smooth ramp, mostly mid-tones. The Willys' willy3_z is 62%
        // below the halfway mark but 23% in between, and reading it as a cutout discarded most of the engine
        // grill, leaving it see-through. Requiring bimodality tells the two apart (leaf atlases sit near 5%).
        return tf > 0.02f && tf < 0.85f && sf > 0.05f && mid < 0.12f;
    }

    /// <summary>Find and parse the .rs shader set for a mesh entry (basename match; level override first).</summary>
    private RsShaderSet? LoadShaders(RefractorFlatArchiveEntry smEntry)
    {
        string norm = smEntry.Name.Replace('\\', '/');
        string baseName = norm[(norm.LastIndexOf('/') + 1)..];
        string rsName = Path.ChangeExtension(baseName, ".rs");
        try
        {
            if (_rsOverrideFiles.TryGetValue(rsName, out var file))
                return RsShaderSet.Parse(File.ReadAllText(file));
            // Prefer the SIBLING .rs (same folder as the .sm): per-car level folders reuse leaf names, so the
            // leaf-keyed lookup would hand every car the FIRST car's materials/textures.
            int sl2 = norm.LastIndexOf('/');
            if (sl2 > 0)
            {
                int sl1 = norm.LastIndexOf('/', sl2 - 1);
                var tail2 = Path.ChangeExtension(norm[(sl1 + 1)..], ".rs");
                if (_rsByTail2.TryGetValue(tail2, out var sib))
                    return RsShaderSet.Parse(System.Text.Encoding.Latin1.GetString(OwningArchive(sib).Read(sib)));
            }
            if (_rsByName.TryGetValue(rsName, out var e))
                return RsShaderSet.Parse(System.Text.Encoding.Latin1.GetString(OwningArchive(e).Read(e)));
        }
        catch { /* shader is optional; fall back to default coloring */ }
        return null;
    }

    /// <summary>The raw text + archive entry name of a mesh's sibling <c>.rs</c> render shader (honouring any
    /// attached override folder), for tools that rewrite material bindings — e.g. the skybox face editor, which
    /// ships a level-side override .rs pointing a face at a different texture or a Bink movie. False when the
    /// mesh has no indexed .rs.</summary>
    /// <summary>
    /// The raw bytes of a mesh's <c>.sm</c>, as they sit in the archive - what a lightmap unwrap has to start
    /// from, because the unwrapper rewrites the FILE and everything it must preserve (the collision BSP tails,
    /// the shadow block, the portal chunk) lives in bytes this library never decodes.
    /// </summary>
    /// <param name="nameOrTemplate">A mesh name, or a placed template - resolved the same way the renderer
    /// resolves geometry, so a caller can hand over either.</param>
    public bool TryGetMeshBytes(string nameOrTemplate, out string entryName, out byte[] bytes)
    {
        entryName = ""; bytes = Array.Empty<byte>();
        if (MemFor(nameOrTemplate) is { } mem) { entryName = Leaf(nameOrTemplate) + ".sm"; bytes = mem.Sm; return true; }
        var entry = Resolve(nameOrTemplate) ?? (LodStem(nameOrTemplate) is { } stem ? Resolve(stem) : null);
        if (entry is null) return false;
        try { bytes = OwningArchive(entry).Read(entry); entryName = entry.Name; return true; }
        catch { return false; }
    }

    /// <summary>
    /// A mesh's <c>.sm</c> bytes by its EXACT name (any case): the file <c>&lt;name&gt;.sm</c>, or the file a
    /// GeometryTemplate of that name points at. None of <see cref="TryGetMeshBytes"/>'s forgiving fallbacks
    /// (<c>_m1</c>/<c>_m2</c> suffixes, prefix matches) - the growth generator needs the engine's answer, and the
    /// engine gives a type whose geometry is missing no record at all rather than a near miss.
    /// </summary>
    public bool TryGetExactMeshBytes(string meshName, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(meshName)) return false;
        string leaf = Leaf(meshName);
        if (_memMeshes.TryGetValue(leaf, out var mem)) { bytes = mem.Sm; return true; }
        RefractorFlatArchiveEntry? e = _byName.TryGetValue(leaf + ".sm", out var hit) ? hit : null;
        if (e is null)
        {
            EnsureObjectGeometry();
            if (_geomFile!.TryGetValue(meshName, out var file) && _byName.TryGetValue(Leaf(file) + ".sm", out var viaAlias)) e = viaAlias;
        }
        if (e is null) return false;
        try { bytes = OwningArchive(e).Read(e); return true; }
        catch { return false; }
    }

    /// <summary>The bytes of the first archive entry whose path ends with <paramref name="pathSuffix"/> (any case,
    /// either slash), in mount order - for files that live beside the meshes, such as
    /// <c>standardMesh/overGrowthGeometries.wst</c>.</summary>
    public bool TryReadEntry(string pathSuffix, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        string want = pathSuffix.Replace('\\', '/');
        foreach (var arc in _archives)
            foreach (var e in arc.Entries)
                if (e.Name.Replace('\\', '/').EndsWith(want, StringComparison.OrdinalIgnoreCase))
                {
                    try { bytes = arc.Read(e); return true; } catch { return false; }
                }
        return false;
    }

    /// <summary>The GeometryTemplate name an object template's <c>ObjectTemplate.geometry</c> names (not the file it
    /// loads), or null when the template sets none. Overgrowth's importSceneObjects compares this name.</summary>
    public string? GeometryTemplateOf(string template)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;
        EnsureObjectGeometry();
        return _objGeom!.TryGetValue(template, out var g) && g.Length > 0 ? g : null;
    }

    public bool TryGetRsText(string meshName, out string entryName, out string text)
    {
        entryName = ""; text = "";
        if (_memMeshes.TryGetValue(Leaf(meshName), out var mem) && mem.Rs is { Length: > 0 } memRs)
        { entryName = Leaf(meshName) + ".rs"; text = memRs; return true; }
        // A GeometryTemplate.file value is often a PATH ("../standardMesh/stecrate1_M1"), but shaders are indexed by
        // leaf. Looked up with the path, a level-local prop's shader was simply not found.
        meshName = Leaf(meshName);
        string rsName = meshName + ".rs";
        try
        {
            if (_rsOverrideFiles.TryGetValue(rsName, out var file))
            { entryName = rsName; text = File.ReadAllText(file); return true; }
            if (_rsByName.TryGetValue(rsName, out var e))
            { entryName = e.Name; text = System.Text.Encoding.Latin1.GetString(OwningArchive(e).Read(e)); return true; }
        }
        catch { }
        return false;
    }

    private RefractorFlatArchive OwningArchive(RefractorFlatArchiveEntry e)
    {
        foreach (var arc in _archives)
            if (arc.Entries.Contains(e)) return arc;
        return _archives[0];
    }
}
