using System.Numerics;

namespace RefractorForge.Viewer;

/// <summary>
/// The arithmetic behind how other collaborators are drawn, kept out of <c>Program.cs</c> so it can be tested:
/// initials for the far badge, the near/far switch, the off-screen arrow, the screen box a selection's brackets frame,
/// and the colour each collaborator keeps. Screen positions use the same convention as the rest of the overlay -
/// the projection spans the whole framebuffer and the panels sit on top of it.
/// </summary>
public static class PeerVisuals
{
    /// <summary>Two letters for the badge: the first letters of the first two words ("John Smith" -> "JS"), else the
    /// first two of a single word ("lucas" -> "LU"). "?" for a blank name.</summary>
    public static string Initials(string name)
    {
        var words = (name ?? "").Split(new[] { ' ', '_', '-', '.' }, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "?";
        string s = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}" : words[0][..Math.Min(2, words[0].Length)];
        return s.ToUpperInvariant();
    }

    /// <summary>Whether a collaborator is drawn as the flat badge instead of the 3D camera, from how many pixels tall
    /// the camera would be. Under 14 px it is a speck and becomes the badge; it only turns back at 18 px, so someone
    /// hovering at the boundary does not flicker between the two.</summary>
    public static bool UseBadge(float cameraPx, bool wasBadge) => wasBadge ? cameraPx < 18f : cameraPx < 14f;

    /// <summary>
    /// Where the arrow for a collaborator who is NOT in view goes: on the visible rectangle (<paramref name="min"/>..
    /// <paramref name="max"/>, inset by <paramref name="inset"/>), along the line from its centre toward them, with
    /// <paramref name="angle"/> (radians, screen space, 0 = right, +y down) pointing their way. False when they are in
    /// view. Someone behind the camera has w &lt; 0, which flips x/w and y/w, so their direction is read from clip x/y
    /// directly - otherwise a person behind you on the right is pointed at from the left.
    /// </summary>
    public static bool EdgePoint(Vector4 clip, Vector2 fb, Vector2 min, Vector2 max, float inset, out Vector2 at, out float angle)
    {
        var lo = min + new Vector2(inset); var hi = max - new Vector2(inset);
        var c = (min + max) * 0.5f;
        Vector2 d;
        if (clip.W > 1e-4f)
        {
            var p = new Vector2((clip.X / clip.W * 0.5f + 0.5f) * fb.X, (1f - (clip.Y / clip.W * 0.5f + 0.5f)) * fb.Y);
            // In view is judged against the viewport itself; the inset only places the arrow. Judged against the inset,
            // someone just inside the edge became an arrow beside their own camera and lost their label.
            if (p.X >= min.X && p.X <= max.X && p.Y >= min.Y && p.Y <= max.Y) { at = p; angle = 0f; return false; }
            d = p - c;
        }
        else d = new Vector2(clip.X, -clip.Y);
        if (d.LengthSquared() < 1e-10f) d = new Vector2(0f, 1f);   // dead behind: point down, "turn round"
        float t = float.MaxValue;
        if (MathF.Abs(d.X) > 1e-9f) t = MathF.Min(t, ((d.X > 0 ? hi.X : lo.X) - c.X) / d.X);
        if (MathF.Abs(d.Y) > 1e-9f) t = MathF.Min(t, ((d.Y > 0 ? hi.Y : lo.Y) - c.Y) / d.Y);
        at = c + d * t;
        angle = MathF.Atan2(d.Y, d.X);
        return true;
    }

    /// <summary>Where "(jump to)" puts your camera: <paramref name="back"/> metres behind a collaborator along the way
    /// they face (at their height), so you look over their shoulder instead of from inside their marker.</summary>
    public static Vector3 JumpBehind(Vector3 at, float heading, float pitch, float back)
    {
        float cp = MathF.Cos(pitch);
        var fwd = new Vector3(cp * MathF.Sin(heading), MathF.Sin(pitch), cp * MathF.Cos(heading));
        return at - new Vector3(fwd.X, 0f, fwd.Z) * back;
    }

    /// <summary>The screen rectangle an object's bounding box covers, or null if any corner is behind the camera (the
    /// brackets would then frame nonsense). <paramref name="world"/> is the object's transform, the box is in its
    /// local space.</summary>
    public static (Vector2 Min, Vector2 Max)? ScreenBounds(Matrix4x4 world, Vector3 bmin, Vector3 bmax, Matrix4x4 viewProj, Vector2 fb)
    {
        var m = world * viewProj;
        var lo = new Vector2(float.MaxValue); var hi = new Vector2(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? bmin.X : bmax.X, (i & 2) == 0 ? bmin.Y : bmax.Y, (i & 4) == 0 ? bmin.Z : bmax.Z);
            var c = Vector4.Transform(new Vector4(corner, 1f), m);
            if (c.W <= 1e-4f) return null;
            var p = new Vector2((c.X / c.W * 0.5f + 0.5f) * fb.X, (1f - (c.Y / c.W * 0.5f + 0.5f)) * fb.Y);
            lo = Vector2.Min(lo, p); hi = Vector2.Max(hi, p);
        }
        return (lo, hi);
    }

    /// <summary>The colour each collaborator keeps. A slot is handed out when someone is first seen - the lowest one
    /// nobody present holds - and kept while they stay, so their camera, label, minimap dot, brackets and feed lines
    /// always agree; it is freed when they leave. (Colouring by position in the peer list, as before, shifted
    /// everyone's colour whenever somebody left.)</summary>
    public sealed class ColorSlots
    {
        private readonly Dictionary<string, int> _slot = new();

        public int SlotFor(string clientId, ICollection<string> present, int slots)
        {
            foreach (var gone in _slot.Keys.Where(k => !present.Contains(k)).ToList()) _slot.Remove(gone);
            if (_slot.TryGetValue(clientId, out int s)) return s;
            var used = _slot.Values.ToHashSet();
            s = 0;
            while (s < slots && used.Contains(s)) s++;
            if (s >= slots) s = _slot.Count % Math.Max(1, slots);   // more people than colours: share, evenly
            return _slot[clientId] = s;
        }
    }
}
