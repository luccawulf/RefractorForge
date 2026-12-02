using System.Numerics;

namespace RefractorForge.Viewer;

/// <summary>
/// The feed in the bottom-left of the viewport that says when someone else changes the map while collaborating
/// ("lucas moved 3 objects", "sam sculpted the terrain"). Edits arrive as a stream - a drag sends ~60 MOVEs a second,
/// a sculpt stroke a TERRAIN op per dab - so the feed GROUPS them: edits of one kind by one person within
/// <see cref="Window"/> seconds of the last fold into one line, and an object count counts distinct objects.
/// Pure bookkeeping; <c>Program.cs</c> feeds it from <c>CollabDrain</c> and draws <see cref="Visible"/>.
/// </summary>
public sealed class ChangeFeed
{
    /// <summary>Seconds a line stays after its last edit.</summary>
    public const double Life = 6.0;
    /// <summary>Seconds within which the same person's same kind of edit joins the existing line.</summary>
    public const double Window = 3.0;
    public const int MaxVisible = 5;

    public sealed class Entry
    {
        public required string ClientId { get; init; }
        public required string Who { get; init; }
        public required string Kind { get; init; }
        public required bool Pending { get; init; }
        public uint Color { get; set; }
        public HashSet<string> Ids { get; } = new();
        /// <summary>What a single placement placed (its template), for "lucas placed M113".</summary>
        public string? Subject { get; set; }
        /// <summary>Where the latest edit in the line happened, when it has a place: clicking the line flies there.</summary>
        public Vector3? Where { get; set; }
        public double Last { get; set; }
    }

    private readonly List<Entry> _entries = new();

    /// <summary>The kind a wire payload belongs to, or null for traffic that is not an edit anyone made (a lighting
    /// bake trigger is ignored on arrival). Unknown verbs from a newer build still read as "changed the map".</summary>
    public static string? KindOf(string payload)
    {
        int sp = payload.IndexOf(' ');
        string verb = sp < 0 ? payload : payload[..sp];
        return verb switch
        {
            "ADD" or "DEL" or "MOVE" or "ROT" or "SCALE" or "TPL" => verb,
            "TERRAIN" or "ATLAS" or "MATERIAL" or "GAMEPLAY" or "WATER" or "OVERGROWTH" or "ANNOT" or "OBJMESH" => verb,
            "LIGHT" or "LIGHTRIG" => "LIGHT",
            "LVLFILE" or "FILE" => "FILES",
            "LIGHTBAKE" => null,
            "" => null,
            _ => "MAP",
        };
    }

    private static bool IsObjectKind(string kind) => kind is "ADD" or "DEL" or "MOVE" or "ROT" or "SCALE" or "TPL";

    /// <summary>
    /// True when an object op would change nothing about the object as it stands (<paramref name="current"/> looks it
    /// up by id: template, position, rotation, scale). A collaborator's undo - and a map-sync upload's echo - re-sends
    /// each touched object's whole state as ADD + TPL + MOVE + ROT + SCALE, and only the part that differs is news;
    /// the rest would fill the feed with "placed M113" for an undo of a move. World ops are never judged here.
    /// </summary>
    public static bool IsNoOp(string payload, Func<string, (string Tpl, Vector3 Pos, Vector3 Rot, float Scale)?> current)
    {
        int sp = payload.IndexOf(' ');
        if (sp < 0) return false;
        string verb = payload[..sp];
        if (verb is not ("ADD" or "MOVE" or "ROT" or "SCALE" or "TPL")) return false;   // only these five can repeat a state
        var p = payload.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (p.Length < 3 || current(p[1]) is not { } o) return false;
        static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-6f;
        static Vector3? V(string s)
        {
            var c = s.Split('/');
            var ic = System.Globalization.CultureInfo.InvariantCulture;
            return c.Length == 3 && float.TryParse(c[0], System.Globalization.NumberStyles.Float, ic, out var x)
                && float.TryParse(c[1], System.Globalization.NumberStyles.Float, ic, out var y)
                && float.TryParse(c[2], System.Globalization.NumberStyles.Float, ic, out var z) ? new Vector3(x, y, z) : null;
        }
        return verb switch
        {
            "ADD" => true,                                                     // that id already exists here
            "TPL" => string.Equals(p[2], o.Tpl, StringComparison.OrdinalIgnoreCase),
            "MOVE" => V(p[2]) is { } mv && Near(mv, o.Pos),
            "ROT" => V(p[2]) is { } rv && Near(rv, o.Rot),
            "SCALE" => float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s)
                       && MathF.Abs(s - o.Scale) < 1e-4f,
            _ => false,
        };
    }

    /// <summary>Record one op from another collaborator. <paramref name="pending"/>: this copy is not in step with the
    /// server's map, so the edit is held back and the line says so.</summary>
    public void Note(string clientId, string who, uint color, string payload, Vector3? where, bool pending, double now)
    {
        if (KindOf(payload) is not { } kind) return;
        if (string.IsNullOrWhiteSpace(who)) who = "Someone";
        _entries.RemoveAll(e => now - e.Last > Life);
        var e = _entries.LastOrDefault(x => x.ClientId == clientId && x.Kind == kind && x.Pending == pending && now - x.Last <= Window);
        if (e is null)
        {
            e = new Entry { ClientId = clientId, Who = who, Kind = kind, Pending = pending };
            _entries.Add(e);
        }
        else { _entries.Remove(e); _entries.Add(e); }   // newest last
        e.Color = color;
        e.Last = now;
        if (where is not null) e.Where = where;
        if (IsObjectKind(kind))
        {
            var parts = payload.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 1) e.Ids.Add(parts[1]);
            e.Subject = kind == "ADD" && e.Ids.Count == 1 && parts.Length > 2 ? parts[2] : null;
        }
    }

    /// <summary>The lines to draw at <paramref name="now"/>: at most <see cref="MaxVisible"/>, newest last.</summary>
    public IReadOnlyList<Entry> Visible(double now)
    {
        _entries.RemoveAll(e => now - e.Last > Life);
        return _entries.Count <= MaxVisible ? _entries.ToList() : _entries.GetRange(_entries.Count - MaxVisible, MaxVisible);
    }

    public void Clear() => _entries.Clear();

    /// <summary>The sentence a line reads.</summary>
    public static string Text(Entry e)
    {
        int n = Math.Max(1, e.Ids.Count);
        string Objects(string one, string many) => n == 1 ? string.Format(Loc.T(one), e.Who) : string.Format(Loc.T(many), e.Who, n);
        string s = e.Kind switch
        {
            "ADD" when e.Subject is not null => string.Format(Loc.T("{0} placed {1}"), e.Who, e.Subject),
            "ADD" => Objects("{0} placed an object", "{0} placed {1} objects"),
            "DEL" => Objects("{0} deleted an object", "{0} deleted {1} objects"),
            "MOVE" => Objects("{0} moved an object", "{0} moved {1} objects"),
            "ROT" => Objects("{0} rotated an object", "{0} rotated {1} objects"),
            "SCALE" => Objects("{0} resized an object", "{0} resized {1} objects"),
            "TPL" => Objects("{0} changed the model of an object", "{0} changed the model of {1} objects"),
            "TERRAIN" => string.Format(Loc.T("{0} sculpted the terrain"), e.Who),
            "ATLAS" => string.Format(Loc.T("{0} repainted the ground texture"), e.Who),
            "MATERIAL" => string.Format(Loc.T("{0} painted terrain materials"), e.Who),
            "GAMEPLAY" => string.Format(Loc.T("{0} changed the gameplay objects"), e.Who),
            "WATER" => string.Format(Loc.T("{0} changed the water"), e.Who),
            "OVERGROWTH" => string.Format(Loc.T("{0} changed the foliage"), e.Who),
            "LIGHT" => string.Format(Loc.T("{0} changed the lighting"), e.Who),
            "ANNOT" => string.Format(Loc.T("{0} edited a map note"), e.Who),
            "OBJMESH" => string.Format(Loc.T("{0} imported a model"), e.Who),
            "FILES" => string.Format(Loc.T("{0} updated level files"), e.Who),
            _ => string.Format(Loc.T("{0} changed the map"), e.Who),
        };
        return e.Pending ? s + " " + Loc.T("(not in your copy yet - Download changes)") : s;
    }
}
