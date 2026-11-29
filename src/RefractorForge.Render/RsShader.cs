using System.Globalization;
using System.Numerics;

namespace RefractorForge.Render;

/// <summary>
/// Parses Refractor <c>.rs</c> "render shader" files, which bind each StandardMesh material to a
/// texture, diffuse/specular colors and (optionally) a normal map. One <c>.rs</c> sits next to each
/// <c>.sm</c> in the archives. We use the bindings to color materials correctly per-surface; when the
/// game's texture archive is available, the same <see cref="MaterialShader.Texture"/> names feed real
/// texture sampling.
/// </summary>
public sealed class RsShaderSet
{
    /// <summary><paramref name="AlphaTestRef"/> is the engine's cutoff for a material that CUTS OUT rather than
    /// blends. Refractor overloads <c>transparent true</c>: on its own it means real alpha blending (glass, canopies,
    /// gunsights), but paired with an <c>alphaTestRef</c> it means an alpha TEST at that threshold - grilles, decals,
    /// ropes, painted markings. Across the stock BF1942 shaders that split is 178 blends vs 59 cutouts, and getting
    /// it wrong is what made the Willys' engine grill see-through: its sheet is 71% low-alpha, so blending it left
    /// almost nothing on screen where the engine punches a clean grille out of it.</summary>
    /// <param name="GlossInAlpha">The material declares <c>glossMapInAlphaDiffuse</c>: its texture's alpha channel
    /// is a SPECULAR GLOSS MASK, not transparency. 398 of BFVietnam's 1994 shaders say this (BF1942's older ones
    /// never do, which is why that game needs the statistical guess). Reading such a channel as transparency is what
    /// made the assault Huey's cockpit interior vanish - its <c>ve_hueycockpit</c> alpha is mostly dark gloss.</param>
    /// <param name="Opacity">The material's own <c>opacity</c>, which the shaders comment as "minimum opacity" -
    /// what a blended pane keeps when its texture alpha is zero. BFVietnam glass uses 0.2 alongside a
    /// <c>reflectivity</c> the viewport cannot show, so the pane reads far emptier here than in game.</param>
    /// <param name="DepthWrite">False when the material declares <c>depthWrite false</c> - blended glass must not
    /// stamp the depth buffer, or whatever is drawn after it never appears through the pane.</param>
    /// <param name="TwoSided"><c>twosided true</c>: drawn from both sides (the engine culls a face seen from behind otherwise).</param>
    /// <param name="Unlit"><c>lighting false</c>: full bright whatever way it faces - a lamp's lens, a glow.</param>
    /// <param name="Additive"><c>blendDest one</c>: added onto what is behind it - a glow, a flare.</param>
    public sealed record MaterialShader(string Name, string? Texture, Vector3 Diffuse, bool TextureFade,
                                        bool Transparent = false, float? AlphaTestRef = null,
                                        bool GlossInAlpha = false, float? Opacity = null, bool DepthWrite = true,
                                        bool TwoSided = false, bool Unlit = false, bool Additive = false)
    {
        /// <summary><c>selfillum r g b</c>: light the surface carries of its own. On a mesh without a tangent frame
        /// it joins the two lights in the vertex colour, under the lightmap (measured - see EngineLight.Lights).</summary>
        public Vector3 SelfIllum { get; init; }
        /// <summary><c>materialAmbient r g b</c> (1 when unstated): what scales the level's ambient on an object with no
        /// lightmap. BfVietnam's vegetation sets .4 beside a diffuse of .5 and a selfillum of .3.</summary>
        public Vector3 Ambient { get; init; } = Vector3.One;
    }

    private readonly Dictionary<string, MaterialShader> _byName = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, MaterialShader> Materials => _byName;

    /// <summary>
    /// The file's statements, one per yield. NOT one per line: the grammar terminates a statement with <c>;</c> and
    /// retail packs more than one onto a line. <c>standardMesh/C02F_rice_M1.rs</c> ends
    /// <c>materialSpecularPower 12.5;\ttexture "texture/C04F_rice_grass";</c> - so a line-based reader saw only the
    /// specular power, never the texture, and the rice paddies loaded untextured. A trailing <c>//</c> comment is
    /// cut first (retail shaders carry them), and quotes are respected so neither a <c>;</c> nor a <c>//</c> inside
    /// a texture name can split anything.
    /// </summary>
    private static IEnumerable<string> Statements(string text)
    {
        foreach (var rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            bool q = false;
            for (int i = 0; i + 1 < line.Length; i++)
            {
                if (line[i] == '"') q = !q;
                else if (!q && line[i] == '/' && line[i + 1] == '/') { line = line[..i]; break; }
            }
            q = false;
            int start = 0;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') q = !q;
                else if (!q && line[i] == ';')
                {
                    var frag = line[start..i].Trim();
                    if (frag.Length > 0) yield return frag;
                    start = i + 1;
                }
            }
            var tail = line[start..].Trim();
            if (tail.Length > 0) yield return tail;
        }
    }

    /// <summary>A statement's first word (<c>lighting</c> of <c>lighting false</c>).</summary>
    private static string Keyword(string line)
    {
        int end = 0;
        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
        return line[..end];
    }

    public static RsShaderSet Parse(string text)
    {
        var set = new RsShaderSet();
        string? curName = null, curTex = null;
        Vector3 diffuse = Vector3.One; bool fade = false; bool transp = false; bool inBlock = false;
        float? alphaRef = null; bool gloss = false; float? opacity = null; bool depthWrite = true;
        bool twoSided = false, unlit = false, additive = false;
        Vector3 selfIllum = Vector3.Zero;
        Vector3 ambient = Vector3.One;

        foreach (var line in Statements(text))
        {
            if (line.StartsWith("subshader", StringComparison.OrdinalIgnoreCase))
            {
                // subshader "Name" "StandardMesh/Default"
                var q = SplitQuoted(line);
                curName = q.Count > 0 ? q[0] : null;
                curTex = null; diffuse = Vector3.One; fade = false; transp = false; alphaRef = null;
                gloss = false; opacity = null; depthWrite = true;
                twoSided = false; unlit = false; additive = false; selfIllum = Vector3.Zero; ambient = Vector3.One;
            }
            else if (line.StartsWith("{")) inBlock = true;
            else if (line.StartsWith("}"))
            {
                if (curName is not null)
                    set._byName[curName] = new MaterialShader(curName, curTex, diffuse, fade, transp, alphaRef,
                                                             gloss, opacity, depthWrite, twoSided, unlit, additive) { SelfIllum = selfIllum, Ambient = ambient };
                inBlock = false; curName = null;
            }
            else if (inBlock && curName is not null)
            {
                if (line.StartsWith("texture", StringComparison.OrdinalIgnoreCase))
                {
                    var q = SplitQuoted(line);
                    if (q.Count > 0) curTex = q[0];
                }
                else if (line.StartsWith("materialDiffuse", StringComparison.OrdinalIgnoreCase))
                {
                    var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 4 &&
                        float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var r) &&
                        float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var g) &&
                        float.TryParse(p[3].TrimEnd(';'), NumberStyles.Float, CultureInfo.InvariantCulture, out var b))
                        diffuse = new Vector3(r, g, b);
                }
                else if (line.StartsWith("materialAmbient", StringComparison.OrdinalIgnoreCase))
                {
                    var p = line.Split("//")[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 4 &&
                        float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ar) &&
                        float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ag) &&
                        float.TryParse(p[3].TrimEnd(';'), NumberStyles.Float, CultureInfo.InvariantCulture, out var ab))
                        ambient = new Vector3(ar, ag, ab);
                }
                else if (Keyword(line).TrimEnd(';').Equals("selfillum", StringComparison.OrdinalIgnoreCase))
                {
                    var p = line.Split("//")[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (p.Length >= 4 &&
                        float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var sr) &&
                        float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var sg) &&
                        float.TryParse(p[3].TrimEnd(';'), NumberStyles.Float, CultureInfo.InvariantCulture, out var sbl))
                        selfIllum = new Vector3(sr, sg, sbl);
                }
                else if (line.StartsWith("textureFade", StringComparison.OrdinalIgnoreCase))
                    fade = line.Contains("true", StringComparison.OrdinalIgnoreCase);
                else if (line.StartsWith("transparent", StringComparison.OrdinalIgnoreCase))
                    transp = line.Contains("true", StringComparison.OrdinalIgnoreCase);   // BF1942 glass/canopy: alpha-blended material
                else if (line.StartsWith("glossMapInAlphaDiffuse", StringComparison.OrdinalIgnoreCase))
                    gloss = line.Contains("true", StringComparison.OrdinalIgnoreCase);
                else if (line.StartsWith("depthWrite", StringComparison.OrdinalIgnoreCase))
                    depthWrite = !line.Contains("false", StringComparison.OrdinalIgnoreCase);
                else if (line.StartsWith("twosided", StringComparison.OrdinalIgnoreCase))
                    twoSided = line.Contains("true", StringComparison.OrdinalIgnoreCase);
                else if (Keyword(line).Equals("lighting", StringComparison.OrdinalIgnoreCase))      // not lightingSpecular
                    unlit = line.Contains("false", StringComparison.OrdinalIgnoreCase);
                else if (Keyword(line).Equals("blendDest", StringComparison.OrdinalIgnoreCase))
                    additive = line[Keyword(line).Length..].Split("//")[0].Trim().TrimEnd(';').Trim().Equals("one", StringComparison.OrdinalIgnoreCase);
                else if (line.StartsWith("opacity", StringComparison.OrdinalIgnoreCase))
                {
                    // "Opacity .2;//minimun opacity" - a trailing comment is normal here, so cut at the ';' or '//'.
                    var v = line[7..].Split("//")[0].Trim().TrimEnd(';').Trim();
                    if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var op))
                        opacity = Math.Clamp(op, 0f, 1f);
                }
                else if (line.StartsWith("alphaTestRef", StringComparison.OrdinalIgnoreCase))
                {
                    // "alphaTestRef 0.7" - texels below this alpha are DISCARDED outright. Its presence is what
                    // distinguishes a cutout from a blend, so record the value even when it is malformed-but-present.
                    var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    alphaRef = p.Length >= 2 && float.TryParse(p[1].TrimEnd(';'), NumberStyles.Float, CultureInfo.InvariantCulture, out var ar)
                        ? Math.Clamp(ar, 0f, 1f) : 0.5f;
                }
            }
        }
        return set;
    }

    private static List<string> SplitQuoted(string s)
    {
        var outp = new List<string>(); int i = 0;
        while (i < s.Length)
        {
            int a = s.IndexOf('"', i); if (a < 0) break;
            int b = s.IndexOf('"', a + 1); if (b < 0) break;
            outp.Add(s.Substring(a + 1, b - a - 1)); i = b + 1;
        }
        return outp;
    }

    /// <summary>A representative surface color for a material, derived from its shader. Uses the texture
    /// name (the most descriptive signal — e.g. <c>O_fishinghut_bamboo</c>, <c>palmLeaf</c>,
    /// <c>concrete</c>) tinted by the authored diffuse. This is a stand-in until the real texture bitmaps
    /// are available; the binding itself is exact.</summary>
    public static Vector3 ColorFor(MaterialShader? m)
    {
        if (m is null) return new Vector3(0.72f, 0.68f, 0.60f);
        string t = (m.Texture ?? "").ToLowerInvariant();
        Vector3 baseColor;
        if (m.TextureFade || t.Contains("portal") || t.Contains("black"))
            baseColor = new Vector3(0.20f, 0.22f, 0.24f);                 // alpha/cutout/glow billboards
        else if (Has(t, "leaf", "palm", "jungle", "tree", "bush", "grass", "fern", "vine", "plant", "foliage", "ivy", "branch"))
            baseColor = new Vector3(0.27f, 0.45f, 0.24f);                 // foliage green
        else if (Has(t, "bamboo", "wood", "straw", "thatch", "log", "plank", "timber"))
            baseColor = new Vector3(0.66f, 0.52f, 0.34f);                 // wood/bamboo tan
        else if (Has(t, "roof", "tile", "clay", "shingle"))
            baseColor = new Vector3(0.50f, 0.33f, 0.27f);                 // roof terracotta
        else if (Has(t, "metal", "steel", "iron", "tin", "chrome", "gun", "barrel"))
            baseColor = new Vector3(0.48f, 0.50f, 0.53f);                 // metal grey
        else if (Has(t, "concrete", "cement", "stone", "rock", "plaster", "wall", "brick", "sand"))
            baseColor = new Vector3(0.66f, 0.63f, 0.56f);                 // masonry/sand
        else if (Has(t, "cloth", "canvas", "tarp", "sandbag", "bag", "tent", "fabric"))
            baseColor = new Vector3(0.60f, 0.56f, 0.40f);                 // canvas khaki
        else if (Has(t, "water"))
            baseColor = new Vector3(0.30f, 0.44f, 0.52f);
        else if (Has(t, "dirt", "mud", "ground", "earth"))
            baseColor = new Vector3(0.48f, 0.40f, 0.30f);
        else
            baseColor = new Vector3(0.70f, 0.66f, 0.58f);                 // default light stone
        // tint by authored diffuse (kept gentle so near-white diffuse leaves the base intact)
        var d = Vector3.Lerp(Vector3.One, m.Diffuse, 0.5f);
        return baseColor * d;
    }

    private static bool Has(string s, params string[] keys)
    {
        foreach (var k in keys) if (s.Contains(k)) return true;
        return false;
    }

    /// <summary>Write a <c>.rs</c> shader set from material bindings — the inverse of <see cref="Parse"/>. Each
    /// material becomes a subshader block binding its texture + diffuse colour, so an exported standard mesh is
    /// textured in-game.
    ///
    /// The emitting itself lives in <see cref="RefractorForge.Formats.Mesh.RsWriter"/>, which knows the two rules
    /// this method used to break: every statement needs a semicolon, and the texture reference must be
    /// folder-qualified. <see cref="Parse"/> is deliberately lenient about both, so a round-trip through it could
    /// never tell you whether what you wrote would actually load.</summary>
    public static string Write(IEnumerable<(string Material, string? Texture, Vector3 Diffuse)> materials,
                               string textureFolder = "texture")
        => Formats.Mesh.RsWriter.Write(
               materials.Select(m => new Formats.Mesh.RsWriter.Material(
                   m.Material, m.Texture, new Formats.Geometry.Vec3(m.Diffuse.X, m.Diffuse.Y, m.Diffuse.Z))),
               textureFolder);
}
