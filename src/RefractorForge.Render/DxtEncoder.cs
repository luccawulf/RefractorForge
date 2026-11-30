using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace RefractorForge.Render;

/// <summary>
/// Writes the DDS the game's terrain actually reads: DXT1 (BC1) with a full mip chain. Every retail BfVietnam and
/// BF1942 terrain tile is that (256x256, 9 mips, 43,832 bytes); the uncompressed 32-bit tiles the editor used to
/// write came up black in the game. Header written field for field as the shipped files have it.
/// The encoder is a range fit: each 4x4 block's two endpoints are the block's extreme colours along its principal
/// spread, quantised to 565; texels take the nearest of the four palette colours. Good enough for ground.
/// A block with any texel under half alpha is written in DXT1's three-colour mode, whose fourth index is transparent -
/// the 1-bit alpha BF1942's cut-out DXT1 textures (fences, grilles, foliage) carry, which an encode ignoring alpha
/// turned solid. An opaque texture encodes as it always did.
/// </summary>
public static class DxtEncoder
{
    public static byte[] EncodeDxt1Mipped(Texture2D top)
    {
        var levels = new List<Texture2D> { top };
        while (levels[^1].Width > 1 || levels[^1].Height > 1) levels.Add(HalveBox(levels[^1]));

        int total = 0;
        foreach (var l in levels) total += Dxt1Size(l.Width, l.Height);
        var buf = new byte[128 + total];
        buf[0] = (byte)'D'; buf[1] = (byte)'D'; buf[2] = (byte)'S'; buf[3] = (byte)' ';
        void U32(int off, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off), v);
        U32(4, 124);
        U32(8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000);   // CAPS|HEIGHT|WIDTH|PIXELFORMAT|MIPMAPCOUNT|LINEARSIZE = 0xA1007
        U32(12, (uint)top.Height);
        U32(16, (uint)top.Width);
        U32(20, (uint)Dxt1Size(top.Width, top.Height));         // dwPitchOrLinearSize: the top level's compressed size
        U32(28, (uint)levels.Count);
        U32(76, 32);
        U32(80, 0x4);                                           // DDPF_FOURCC
        buf[84] = (byte)'D'; buf[85] = (byte)'X'; buf[86] = (byte)'T'; buf[87] = (byte)'1';
        U32(108, 0x1000 | 0x8 | 0x400000);                      // TEXTURE|COMPLEX|MIPMAP = 0x401008
        int o = 128;
        foreach (var l in levels) o += EncodeLevel(l, buf, o);
        return buf;
    }

    /// <summary>
    /// DXT1 with NO mip chain - the format the menu art ships in. Of the 84 BFV levels that carry an
    /// <c>ingamemap.dds</c>, 81 are 512x512 DXT1 with no mips and the other three DXT5; not one is uncompressed,
    /// though the editor had been writing uncompressed BGRA. BF1942 agrees (184 of 240). Thumbnails are the same
    /// story at 128x128. Menu art is drawn at one size, so a chain would only be weight.
    /// </summary>
    public static byte[] EncodeDxt1Flat(Texture2D top)
    {
        var buf = new byte[128 + Dxt1Size(top.Width, top.Height)];
        buf[0] = (byte)'D'; buf[1] = (byte)'D'; buf[2] = (byte)'S'; buf[3] = (byte)' ';
        void U32(int off, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off), v);
        U32(4, 124);
        U32(8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000);             // CAPS|HEIGHT|WIDTH|PIXELFORMAT|LINEARSIZE - no MIPMAPCOUNT
        U32(12, (uint)top.Height);
        U32(16, (uint)top.Width);
        U32(20, (uint)Dxt1Size(top.Width, top.Height));
        U32(28, 0);                                             // no mip levels
        U32(76, 32);
        U32(80, 0x4);                                           // DDPF_FOURCC
        buf[84] = (byte)'D'; buf[85] = (byte)'X'; buf[86] = (byte)'T'; buf[87] = (byte)'1';
        U32(108, 0x1000);                                       // TEXTURE only - not COMPLEX, not MIPMAP
        EncodeLevel(top, buf, 128);
        return buf;
    }

    public static int Dxt1Size(int w, int h) => Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 8;
    public static int Dxt5Size(int w, int h) => Math.Max(1, (w + 3) / 4) * Math.Max(1, (h + 3) / 4) * 16;

    /// <summary>
    /// DXT5 (BC3) with a full mip chain: the format the games ship for any object texture whose alpha matters -
    /// window glass, cut-out grilles, decals with soft edges, and every BFVietnam texture whose alpha is a gloss
    /// mask. Each 4x4 block is an 8-byte interpolated-alpha block followed by the same colour block DXT1 uses.
    /// The alpha block is written in the 8-value mode (a0 &gt; a1), whose palette is exactly what
    /// <see cref="DdsTexture"/>'s decoder rebuilds, so an encode/decode round trip holds every endpoint texel.
    /// </summary>
    public static byte[] EncodeDxt5Mipped(Texture2D top)
    {
        var levels = new List<Texture2D> { top };
        while (levels[^1].Width > 1 || levels[^1].Height > 1) levels.Add(HalveBox(levels[^1]));

        int total = 0;
        foreach (var l in levels) total += Dxt5Size(l.Width, l.Height);
        var buf = new byte[128 + total];
        buf[0] = (byte)'D'; buf[1] = (byte)'D'; buf[2] = (byte)'S'; buf[3] = (byte)' ';
        void U32(int off, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(off), v);
        U32(4, 124);
        U32(8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x20000 | 0x80000);   // CAPS|HEIGHT|WIDTH|PIXELFORMAT|MIPMAPCOUNT|LINEARSIZE
        U32(12, (uint)top.Height);
        U32(16, (uint)top.Width);
        U32(20, (uint)Dxt5Size(top.Width, top.Height));
        U32(28, (uint)levels.Count);
        U32(76, 32);
        U32(80, 0x4);                                           // DDPF_FOURCC
        buf[84] = (byte)'D'; buf[85] = (byte)'X'; buf[86] = (byte)'T'; buf[87] = (byte)'5';
        U32(108, 0x1000 | 0x8 | 0x400000);                      // TEXTURE|COMPLEX|MIPMAP
        int o = 128;
        foreach (var l in levels) o += EncodeLevelDxt5(l, buf, o);
        return buf;
    }

    private static int EncodeLevelDxt5(Texture2D t, byte[] dst, int at)
    {
        int w = t.Width, h = t.Height, bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4);
        var px = t.Rgba;
        Span<byte> r = stackalloc byte[16], g = stackalloc byte[16], b = stackalloc byte[16], a = stackalloc byte[16];
        int o = at;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(w - 1, bx * 4 + (i & 3)), y = Math.Min(h - 1, by * 4 + (i >> 2));
                    int p = (y * w + x) * 4;
                    r[i] = px[p]; g[i] = px[p + 1]; b[i] = px[p + 2]; a[i] = px[p + 3];
                }
                EncodeAlphaBlock(a, dst, o);
                EncodeBlock(r, g, b, dst, o + 8);
                o += 16;
            }
        return o - at;
    }

    // The 8-value alpha block: endpoints are the block's extremes, six interpolants between them (the decoder's own
    // formula), and each texel takes the nearest. a0 == a1 is legal and means a flat block.
    private static void EncodeAlphaBlock(ReadOnlySpan<byte> a, byte[] dst, int o)
    {
        int lo = 255, hi = 0;
        for (int i = 0; i < 16; i++) { if (a[i] < lo) lo = a[i]; if (a[i] > hi) hi = a[i]; }
        dst[o] = (byte)hi; dst[o + 1] = (byte)lo;
        if (hi == lo) { for (int i = 2; i < 8; i++) dst[o + i] = 0; return; }

        Span<int> pal = stackalloc int[8];
        pal[0] = hi; pal[1] = lo;
        for (int i = 1; i <= 6; i++) pal[i + 1] = ((7 - i) * hi + i * lo) / 7;

        ulong bits = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestD = int.MaxValue;
            for (int k = 0; k < 8; k++) { int d = Math.Abs(a[i] - pal[k]); if (d < bestD) { bestD = d; best = k; } }
            bits |= (ulong)best << (3 * i);
        }
        for (int i = 0; i < 6; i++) dst[o + 2 + i] = (byte)(bits >> (8 * i));
    }

    private static int EncodeLevel(Texture2D t, byte[] dst, int at)
    {
        int w = t.Width, h = t.Height, bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4);
        var px = t.Rgba;
        Span<byte> r = stackalloc byte[16], g = stackalloc byte[16], b = stackalloc byte[16];
        Span<bool> clear = stackalloc bool[16];
        int o = at;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                bool anyClear = false;
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(w - 1, bx * 4 + (i & 3)), y = Math.Min(h - 1, by * 4 + (i >> 2));   // clamp = edge repeat
                    int p = (y * w + x) * 4;
                    r[i] = px[p]; g[i] = px[p + 1]; b[i] = px[p + 2];
                    clear[i] = px[p + 3] < 128;
                    anyClear |= clear[i];
                }
                if (anyClear) EncodeBlockCutout(r, g, b, clear, dst, o);
                else EncodeBlock(r, g, b, dst, o);
                o += 8;
            }
        return o - at;
    }

    /// <summary>A block with transparent texels in DXT1's three-colour mode (c0 &lt;= c1): the endpoints from its solid
    /// texels, index 2 their midpoint, index 3 transparent.</summary>
    private static void EncodeBlockCutout(ReadOnlySpan<byte> r, ReadOnlySpan<byte> g, ReadOnlySpan<byte> b, ReadOnlySpan<bool> clear, byte[] dst, int o)
    {
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0, solid = 0;
        for (int i = 0; i < 16; i++)
        {
            if (clear[i]) continue;
            solid++;
            if (r[i] < minR) minR = r[i]; if (r[i] > maxR) maxR = r[i];
            if (g[i] < minG) minG = g[i]; if (g[i] > maxG) maxG = g[i];
            if (b[i] < minB) minB = b[i]; if (b[i] > maxB) maxB = b[i];
        }
        if (solid == 0)
        {
            // Nothing to see: both endpoints black (c0 == c1 is three-colour mode), every texel transparent.
            BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(o), 0);
            BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(o + 4), 0xFFFFFFFFu);
            return;
        }
        float dr = maxR - minR, dg = maxG - minG, db = maxB - minB;
        int lo = -1, hi = -1; float loD = float.MaxValue, hiD = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            if (clear[i]) continue;
            float d = (r[i] - minR) * dr + (g[i] - minG) * dg + (b[i] - minB) * db;
            if (d < loD) { loD = d; lo = i; }
            if (d > hiD) { hiD = d; hi = i; }
        }
        ushort c0 = To565(r[lo], g[lo], b[lo]), c1 = To565(r[hi], g[hi], b[hi]);
        if (c0 > c1) (c0, c1) = (c1, c0);                     // c0 <= c1 selects the three-colour palette with transparency
        Span<int> pr = stackalloc int[3], pg = stackalloc int[3], pb = stackalloc int[3];
        From565(c0, out pr[0], out pg[0], out pb[0]);
        From565(c1, out pr[1], out pg[1], out pb[1]);
        pr[2] = (pr[0] + pr[1]) / 2; pg[2] = (pg[0] + pg[1]) / 2; pb[2] = (pb[0] + pb[1]) / 2;
        uint idx = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 3;
            if (!clear[i])
            {
                int bestD = int.MaxValue;
                for (int k = 0; k < 3; k++)
                {
                    int er = r[i] - pr[k], eg = g[i] - pg[k], eb = b[i] - pb[k];
                    int d = er * er + eg * eg + eb * eb;
                    if (d < bestD) { bestD = d; best = k; }
                }
            }
            idx |= (uint)best << (2 * i);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o), c0);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o + 2), c1);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(o + 4), idx);
    }

    private static void EncodeBlock(ReadOnlySpan<byte> r, ReadOnlySpan<byte> g, ReadOnlySpan<byte> b, byte[] dst, int o)
    {
        // Principal spread: project every texel onto the block's colour range diagonal and keep the two extremes.
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0;
        for (int i = 0; i < 16; i++)
        {
            if (r[i] < minR) minR = r[i]; if (r[i] > maxR) maxR = r[i];
            if (g[i] < minG) minG = g[i]; if (g[i] > maxG) maxG = g[i];
            if (b[i] < minB) minB = b[i]; if (b[i] > maxB) maxB = b[i];
        }
        float dr = maxR - minR, dg = maxG - minG, db = maxB - minB;
        int lo = 0, hi = 0; float loD = float.MaxValue, hiD = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            float d = (r[i] - minR) * dr + (g[i] - minG) * dg + (b[i] - minB) * db;
            if (d < loD) { loD = d; lo = i; }
            if (d > hiD) { hiD = d; hi = i; }
        }
        ushort c0 = To565(r[hi], g[hi], b[hi]), c1 = To565(r[lo], g[lo], b[lo]);
        if (c0 == c1)
        {
            // Solid block: one colour, every index 0. (c0 == c1 is the 3-colour mode; index 0 is still c0.)
            BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o), c0);
            BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o + 2), c1);
            dst[o + 4] = dst[o + 5] = dst[o + 6] = dst[o + 7] = 0;
            return;
        }
        if (c0 < c1) (c0, c1) = (c1, c0);                     // c0 > c1 selects the 4-colour palette
        Span<int> pr = stackalloc int[4], pg = stackalloc int[4], pb = stackalloc int[4];
        From565(c0, out pr[0], out pg[0], out pb[0]);
        From565(c1, out pr[1], out pg[1], out pb[1]);
        pr[2] = (2 * pr[0] + pr[1]) / 3; pg[2] = (2 * pg[0] + pg[1]) / 3; pb[2] = (2 * pb[0] + pb[1]) / 3;
        pr[3] = (pr[0] + 2 * pr[1]) / 3; pg[3] = (pg[0] + 2 * pg[1]) / 3; pb[3] = (pb[0] + 2 * pb[1]) / 3;
        uint idx = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestD = int.MaxValue;
            for (int k = 0; k < 4; k++)
            {
                int er = r[i] - pr[k], eg = g[i] - pg[k], eb = b[i] - pb[k];
                int d = er * er + eg * eg + eb * eb;
                if (d < bestD) { bestD = d; best = k; }
            }
            idx |= (uint)best << (2 * i);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o), c0);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o + 2), c1);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(o + 4), idx);
    }

    // ---- the careful encoder, for lightmaps ------------------------------------------------------------------------
    //
    // A lightmap is the worst case for the range fit above: mostly dark, smooth, and multiplied up by the game (a
    // lightmap-ready copy draws texture x (lightmap + LMambient)), so an endpoint rounded to 5:6:5 in a dark block shows
    // as a green or magenta tint and a visible step. Measured on an al_vietnas interior map: mean error 4.5 of 255, 99th
    // percentile 43, 5.5% of the dark texels tinted. This one refits each block's endpoints by least squares to the
    // texels that chose them, then tries the 5:6:5 neighbours of each endpoint channel by channel, and keeps whatever
    // gives the smallest squared error. Several times slower than the range fit; the bake runs it across all cores.

    /// <summary>DXT1 with mipmaps, every block fitted carefully (see above). Opaque only.</summary>
    public static byte[] EncodeDxt1MippedCareful(Texture2D top)
    {
        var plain = EncodeDxt1Mipped(top);                  // header and layout; the blocks are then written again
        var levels = new List<Texture2D> { top };
        while (levels[^1].Width > 1 || levels[^1].Height > 1) levels.Add(HalveBox(levels[^1]));
        int o = 128;
        foreach (var l in levels) o += EncodeLevelCareful(l, plain, o);
        return plain;
    }

    private static int EncodeLevelCareful(Texture2D t, byte[] dst, int at)
    {
        int w = t.Width, h = t.Height, bw = Math.Max(1, (w + 3) / 4), bh = Math.Max(1, (h + 3) / 4);
        var px = t.Rgba;
        Span<int> r = stackalloc int[16], g = stackalloc int[16], b = stackalloc int[16];
        int o = at;
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                for (int i = 0; i < 16; i++)
                {
                    int x = Math.Min(w - 1, bx * 4 + (i & 3)), y = Math.Min(h - 1, by * 4 + (i >> 2));
                    int p = (y * w + x) * 4;
                    r[i] = px[p]; g[i] = px[p + 1]; b[i] = px[p + 2];
                }
                EncodeBlockCareful(r, g, b, dst, o);
                o += 8;
            }
        return o - at;
    }

    // The squared error of a block under endpoints (c0, c1), and the indices that give it. c0 > c1 = four colours;
    // c0 == c1 = one colour (index 0 everywhere).
    private static int BlockError(ReadOnlySpan<int> r, ReadOnlySpan<int> g, ReadOnlySpan<int> b, ushort c0, ushort c1, out uint idx)
    {
        Span<int> pr = stackalloc int[4], pg = stackalloc int[4], pb = stackalloc int[4];
        From565(c0, out pr[0], out pg[0], out pb[0]);
        From565(c1, out pr[1], out pg[1], out pb[1]);
        int n = 2;
        if (c0 > c1)
        {
            pr[2] = (2 * pr[0] + pr[1]) / 3; pg[2] = (2 * pg[0] + pg[1]) / 3; pb[2] = (2 * pb[0] + pb[1]) / 3;
            pr[3] = (pr[0] + 2 * pr[1]) / 3; pg[3] = (pg[0] + 2 * pg[1]) / 3; pb[3] = (pb[0] + 2 * pb[1]) / 3;
            n = 4;
        }
        else n = 1;
        idx = 0; int total = 0;
        for (int i = 0; i < 16; i++)
        {
            int best = 0, bestD = int.MaxValue;
            for (int k = 0; k < n; k++)
            {
                int er = r[i] - pr[k], eg = g[i] - pg[k], eb = b[i] - pb[k];
                int d = er * er + eg * eg + eb * eb;
                if (d < bestD) { bestD = d; best = k; }
            }
            idx |= (uint)best << (2 * i);
            total += bestD;
        }
        return total;
    }

    private static ushort Pack565(int r5, int g6, int b5) => (ushort)((Math.Clamp(r5, 0, 31) << 11) | (Math.Clamp(g6, 0, 63) << 5) | Math.Clamp(b5, 0, 31));

    private static void EncodeBlockCareful(ReadOnlySpan<int> r, ReadOnlySpan<int> g, ReadOnlySpan<int> b, byte[] dst, int o)
    {
        ushort bestC0 = 0, bestC1 = 0; uint bestIdx = 0; int bestErr = int.MaxValue;
        void Try(ushort a, ushort c, ReadOnlySpan<int> rr, ReadOnlySpan<int> gg, ReadOnlySpan<int> bb)
        {
            if (a < c) (a, c) = (c, a);
            int e = BlockError(rr, gg, bb, a, c, out uint ix);
            if (e < bestErr) { bestErr = e; bestC0 = a; bestC1 = c; bestIdx = ix; }
        }

        // 1. The range fit, and the one colour that is the block's mean.
        int minR = 255, minG = 255, minB = 255, maxR = 0, maxG = 0, maxB = 0, sr = 0, sg = 0, sb = 0;
        for (int i = 0; i < 16; i++)
        {
            minR = Math.Min(minR, r[i]); maxR = Math.Max(maxR, r[i]); sr += r[i];
            minG = Math.Min(minG, g[i]); maxG = Math.Max(maxG, g[i]); sg += g[i];
            minB = Math.Min(minB, b[i]); maxB = Math.Max(maxB, b[i]); sb += b[i];
        }
        ushort mean = To565(sr / 16, sg / 16, sb / 16);
        Try(mean, mean, r, g, b);
        if (bestErr == 0) { Write(dst, o, bestC0, bestC1, bestIdx); return; }
        float dr = maxR - minR, dg = maxG - minG, db = maxB - minB;
        int lo = 0, hi = 0; float loD = float.MaxValue, hiD = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            float d = (r[i] - minR) * dr + (g[i] - minG) * dg + (b[i] - minB) * db;
            if (d < loD) { loD = d; lo = i; }
            if (d > hiD) { hiD = d; hi = i; }
        }
        Try(To565(r[hi], g[hi], b[hi]), To565(r[lo], g[lo], b[lo]), r, g, b);

        // 2. Least squares: the endpoints that best fit the texels as they chose them, twice over.
        for (int iter = 0; iter < 2 && bestC0 != bestC1; iter++)
        {
            double A = 0, B = 0, C = 0, x0r = 0, x0g = 0, x0b = 0, x1r = 0, x1g = 0, x1b = 0;
            for (int i = 0; i < 16; i++)
            {
                int k = (int)(bestIdx >> (2 * i)) & 3;
                double t = k == 0 ? 1.0 : k == 1 ? 0.0 : k == 2 ? 2.0 / 3.0 : 1.0 / 3.0, u = 1 - t;
                A += t * t; B += t * u; C += u * u;
                x0r += t * r[i]; x0g += t * g[i]; x0b += t * b[i];
                x1r += u * r[i]; x1g += u * g[i]; x1b += u * b[i];
            }
            double det = A * C - B * B;
            if (Math.Abs(det) < 1e-6) break;
            double e0r = (x0r * C - x1r * B) / det, e0g = (x0g * C - x1g * B) / det, e0b = (x0b * C - x1b * B) / det;
            double e1r = (x1r * A - x0r * B) / det, e1g = (x1g * A - x0g * B) / det, e1b = (x1b * A - x0b * B) / det;
            int Q(double v, int max) => (int)Math.Clamp(Math.Round(Math.Clamp(v, 0, 255) * max / 255.0), 0, max);
            Try(Pack565(Q(e0r, 31), Q(e0g, 63), Q(e0b, 31)), Pack565(Q(e1r, 31), Q(e1g, 63), Q(e1b, 31)), r, g, b);
        }

        // 3. The 5:6:5 neighbours, one channel of one endpoint at a time, while any of them helps.
        for (int pass = 0; pass < 2; pass++)
        {
            bool better = false;
            for (int ep = 0; ep < 2; ep++)
                for (int ch = 0; ch < 3; ch++)
                    for (int s = -1; s <= 1; s += 2)
                    {
                        ushort c = ep == 0 ? bestC0 : bestC1;
                        int r5 = c >> 11, g6 = (c >> 5) & 63, b5 = c & 31;
                        if (ch == 0) r5 += s; else if (ch == 1) g6 += s; else b5 += s;
                        if (r5 < 0 || r5 > 31 || g6 < 0 || g6 > 63 || b5 < 0 || b5 > 31) continue;
                        ushort n = Pack565(r5, g6, b5);
                        int before = bestErr;
                        if (ep == 0) Try(n, bestC1, r, g, b); else Try(bestC0, n, r, g, b);
                        if (bestErr < before) better = true;
                    }
            if (!better) break;
        }
        Write(dst, o, bestC0, bestC1, bestIdx);
    }

    private static void Write(byte[] dst, int o, ushort c0, ushort c1, uint idx)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o), c0);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.AsSpan(o + 2), c1);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.AsSpan(o + 4), c0 == c1 ? 0u : idx);
    }

    private static ushort To565(int r, int g, int b) => (ushort)(((r * 31 + 127) / 255 << 11) | ((g * 63 + 127) / 255 << 5) | ((b * 31 + 127) / 255));

    private static void From565(ushort c, out int r, out int g, out int b)
    {
        int r5 = c >> 11, g6 = (c >> 5) & 63, b5 = c & 31;
        r = (r5 << 3) | (r5 >> 2); g = (g6 << 2) | (g6 >> 4); b = (b5 << 3) | (b5 >> 2);
    }

    // 2x2 box filter; odd edges repeat the last texel.
    private static Texture2D HalveBox(Texture2D s)
    {
        int w = Math.Max(1, s.Width / 2), h = Math.Max(1, s.Height / 2);
        var d = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Min(s.Width - 1, x * 2), x1 = Math.Min(s.Width - 1, x * 2 + 1);
                int y0 = Math.Min(s.Height - 1, y * 2), y1 = Math.Min(s.Height - 1, y * 2 + 1);
                for (int c = 0; c < 4; c++)
                {
                    int sum = s.Rgba[(y0 * s.Width + x0) * 4 + c] + s.Rgba[(y0 * s.Width + x1) * 4 + c]
                            + s.Rgba[(y1 * s.Width + x0) * 4 + c] + s.Rgba[(y1 * s.Width + x1) * 4 + c];
                    d[(y * w + x) * 4 + c] = (byte)((sum + 2) / 4);
                }
            }
        return new Texture2D(w, h, d);
    }
}
