using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace RefractorForge.Collab;

/// <summary>What an admin can stop one collaborator doing. Everyone has full permissions until an admin says otherwise.</summary>
[Flags]
public enum Restriction { None = 0, Lighting = 1, Terrain = 2, Objects = 4, LevelFiles = 8 }

/// <summary>Restrictions on the wire: "-" for none, else a comma list ("lighting,objects").</summary>
public static class RestrictionText
{
    private static readonly (Restriction R, string W)[] Names =
        { (Restriction.Lighting, "lighting"), (Restriction.Terrain, "terrain"), (Restriction.Objects, "objects"), (Restriction.LevelFiles, "files") };

    public static string ToWire(Restriction r) =>
        r == Restriction.None ? "-" : string.Join(",", Names.Where(n => r.HasFlag(n.R)).Select(n => n.W));

    public static Restriction Parse(string s)
    {
        var r = Restriction.None;
        foreach (var part in (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            foreach (var n in Names) if (string.Equals(part, n.W, StringComparison.OrdinalIgnoreCase)) r |= n.R;
        return r;
    }
}

/// <summary>
/// The relay's moderation, shared by every map it hosts. Only constructed when the relay was started with an admin key
/// (<c>RF_ADMIN_KEY</c>); without one there is no moderation object at all and nothing behaves differently.
/// <para>
/// Whoever presents the key (ADMIN) may KICK someone (they may rejoin), BAN them (their address is refused until an
/// admin lifts it or the relay restarts) and RESTRICT them from lighting, terrain, objects or level files. The relay
/// enforces a restriction - the restricted edit is dropped before it reaches the map or anyone else, and the sender
/// gets DENIED - so a modified editor cannot get round it. A restriction is remembered by name + address for the
/// relay's lifetime, so disconnecting does not clear it. Names are self-chosen: the address is the real handle.
/// </para>
/// <para>
/// Everything is keyed by the CONNECTION, never by the client id: ids are chosen by the client and visible to every
/// peer, so keying by id let a second socket under a restricted user's id take the restriction away with it when it
/// left, and let anyone holding the admin's id be the one the relay made admin. A line from a connection moderation
/// does not know is dropped. And no socket is written while the lock is held: a client that never reads would
/// otherwise freeze every map on the relay.
/// </para>
/// </summary>
public sealed class Moderation
{
    public const int MaxKeyTries = 5;

    private sealed class Conn
    {
        public required string Id, Name, Address, Map;
        public required RelayServer Server;
        public required IClientEndpoint Ep;
        public volatile bool Admin;
        public int Tries;
        public volatile Restriction R;
        public readonly Dictionary<string, long> LastAnswer = new();
    }

    private readonly string? _key;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<IClientEndpoint, Conn> _conns = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _bans = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Restriction> _remembered = new(StringComparer.OrdinalIgnoreCase);

    public Moderation(string? adminKey) => _key = string.IsNullOrEmpty(adminKey) ? null : adminKey;

    public bool Enabled => _key is not null;

    private static string Remember(string name, string address) => name + "|" + address;

    public bool IsBanned(string address) { lock (_gate) return _bans.Contains(address); }

    /// <summary>A client has joined (any map). False when its address is banned - checked again here because a socket
    /// opened before the ban would otherwise walk in afterwards; the caller closes it. A restriction remembered for
    /// this name + address applies again, and they are told so before they can edit anything.</summary>
    public bool Connected(string clientId, string name, string address, string map, RelayServer server, IClientEndpoint ep)
    {
        var outbox = new List<(IClientEndpoint, string)>();
        lock (_gate)
        {
            if (_bans.Contains(address)) { outbox.Add((ep, Message.Error("You are banned from this server.").Encode())); }
            else
            {
                var c = new Conn { Id = clientId, Name = name, Address = address, Map = map, Server = server, Ep = ep };
                c.R = _remembered.TryGetValue(Remember(name, address), out var r) ? r : Restriction.None;
                _conns[ep] = c;
                if (c.R != Restriction.None) outbox.Add((ep, Message.Perms(clientId, RestrictionText.ToWire(c.R)).Encode()));
                RosterLocked(outbox);
            }
        }
        Send(outbox);
        return outbox.Count == 0 || !outbox[0].Item2.StartsWith("ERROR", StringComparison.Ordinal);
    }

    public void Disconnected(IClientEndpoint ep)
    {
        var outbox = new List<(IClientEndpoint, string)>();
        lock (_gate) { if (_conns.TryRemove(ep, out _)) RosterLocked(outbox); }
        Send(outbox);
    }

    /// <summary>
    /// Moderation's say on one inbound line: true = pass it on to the map. A moderation line (ADMIN, KICK, ...) is
    /// handled here and kept; an edit in a category this connection is restricted from is dropped with DENIED; a line
    /// from a connection moderation does not know is dropped. <paramref name="close"/>: end this connection.
    /// </summary>
    public bool Screen(IClientEndpoint ep, string line, out bool close)
    {
        close = false;
        if (!_conns.TryGetValue(ep, out var me)) return false;            // fail closed
        if (IsModerationLine(line)) { Handle(me, line, out close); return false; }
        var r = me.R;
        if (r == Restriction.None) return true;                            // the common case: no lock, no parsing
        var refused = Refused(r, line, out string verb);
        if (refused == Restriction.None) return true;
        Answer(me, "denied:" + (int)refused, Message.Denied(RestrictionText.ToWire(refused), verb).Encode());
        return false;
    }

    private static Restriction Refused(Restriction r, string line, out string verb)
    {
        verb = "";
        Restriction cat;
        if (line.StartsWith("OP ", StringComparison.Ordinal))
        {
            int at = -1;
            for (int k = 0; k < 4; k++) { at = line.IndexOf(' ', at + 1); if (at < 0) return r & ~Restriction.None; }
            var payload = line.AsSpan(at + 1);
            int vs = payload.IndexOf(' ');
            verb = (vs < 0 ? payload : payload[..vs]).ToString();
            cat = CategoryOf(payload);
            // Something this relay does not recognise, from someone under ANY restriction, is refused: a verb it
            // cannot classify is exactly how a restriction would be got round.
            if (cat == Restriction.None) return r;
        }
        else if (line.StartsWith("BASEPUT ", StringComparison.Ordinal) || line.StartsWith("BASEDATA ", StringComparison.Ordinal)
                 || line.StartsWith("BASEDONE", StringComparison.Ordinal))
        { cat = Restriction.LevelFiles; verb = "BASEPUT"; }
        else return Restriction.None;
        return r & cat;
    }

    private void Handle(Conn me, string line, out bool close)
    {
        close = false;
        Message m;
        try { m = Message.Decode(line); } catch { return; }
        var outbox = new List<(IClientEndpoint, string)>();
        var kicks = new List<(Conn C, string Reason)>();
        lock (_gate)
        {
            if (!_conns.ContainsKey(me.Ep)) return;
            if (m.Type == MsgType.Admin)
            {
                if (_key is null) Reply(me, "nokey", Message.AdminNo("This relay has no admin key set."), outbox);
                else if (me.Admin || KeyMatches(m.Payload))
                {
                    if (!me.Admin) Console.WriteLine($"relay: {me.Name} ({me.Address}) is now an admin.");
                    me.Admin = true;
                    outbox.Add((me.Ep, Message.AdminOk().Encode()));
                    RosterTo(me, outbox);
                }
                else
                {
                    me.Tries++;
                    outbox.Add((me.Ep, Message.AdminNo("Wrong admin key.").Encode()));
                    if (me.Tries >= MaxKeyTries)
                    {
                        close = true;
                        outbox.Add((me.Ep, Message.Error("Too many wrong admin keys.").Encode()));
                        Console.WriteLine($"relay: {me.Address} closed after {MaxKeyTries} wrong admin keys.");
                    }
                }
            }
            else if (!me.Admin) Reply(me, "notadmin", Message.AdminNo("Only an admin can do that."), outbox);
            else
            {
                switch (m.Type)
                {
                    case MsgType.Kick:
                    {
                        var targets = ById(m.Args[0]);
                        if (targets.Count == 0) { outbox.Add((me.Ep, Message.AdminNo("That user is no longer connected.").Encode())); break; }
                        foreach (var k in targets) kicks.Add((k, "You were removed from the session by an admin."));
                        Console.WriteLine($"relay: {me.Name} kicked {targets[0].Name} ({targets[0].Address}).");
                        break;
                    }
                    case MsgType.Ban:
                    {
                        var targets = ById(m.Args[0]);
                        if (targets.Count == 0) { outbox.Add((me.Ep, Message.AdminNo("That user is no longer connected.").Encode())); break; }
                        string addr = targets[0].Address;
                        if (string.Equals(addr, me.Address, StringComparison.OrdinalIgnoreCase))
                        { outbox.Add((me.Ep, Message.AdminNo("That user shares your own address - a ban would lock you out too. Kick them instead.").Encode())); break; }
                        _bans.Add(addr);
                        foreach (var c in _conns.Values.Where(c => string.Equals(c.Address, addr, StringComparison.OrdinalIgnoreCase)))
                            kicks.Add((c, "You were banned from this server by an admin."));
                        Console.WriteLine($"relay: {me.Name} banned {addr} ({targets[0].Name}).");
                        break;
                    }
                    case MsgType.Unban:
                        if (_bans.Remove(m.Args[0])) Console.WriteLine($"relay: {me.Name} lifted the ban on {m.Args[0]}.");
                        break;
                    case MsgType.Restrict:
                    {
                        var targets = ById(m.Args[0]);
                        if (targets.Count == 0) { outbox.Add((me.Ep, Message.AdminNo("That user is no longer connected.").Encode())); break; }
                        var r = RestrictionText.Parse(m.Args[1]);
                        foreach (var t in targets)
                        {
                            t.R = r;
                            if (r == Restriction.None) _remembered.Remove(Remember(t.Name, t.Address));
                            else _remembered[Remember(t.Name, t.Address)] = r;
                        }
                        string perms = Message.Perms(m.Args[0], RestrictionText.ToWire(r)).Encode();
                        foreach (var c in _conns.Values) outbox.Add((c.Ep, perms));
                        Console.WriteLine($"relay: {me.Name} set {targets[0].Name}'s restrictions to {RestrictionText.ToWire(r)}.");
                        break;
                    }
                }
                RosterLocked(outbox);
            }
        }
        // Outside the lock: a write can block on a client that does not read, and a kick takes the map's own lock.
        Send(outbox);
        foreach (var (c, reason) in kicks)
        {
            c.Server.Kick(c.Id, reason);   // the map's registration (its latest socket under that id)...
            try { c.Ep.Close(); } catch { } // ...and THIS socket, which may be an older one the map no longer lists
        }
    }

    /// <summary>One refusal per kind every two seconds per connection, written outside the lock - a client that floods
    /// refused lines (and may not even read the answers) costs nobody else anything.</summary>
    private void Answer(Conn c, string kind, string line)
    {
        lock (c.LastAnswer)
        {
            long now = Environment.TickCount64;
            if (c.LastAnswer.TryGetValue(kind, out long last) && now - last < 2000) return;
            c.LastAnswer[kind] = now;
        }
        try { c.Ep.Deliver(line); } catch { }
    }

    private void Reply(Conn c, string kind, Message m, List<(IClientEndpoint, string)> outbox)
    {
        lock (c.LastAnswer)
        {
            long now = Environment.TickCount64;
            if (c.LastAnswer.TryGetValue(kind, out long last) && now - last < 2000) return;
            c.LastAnswer[kind] = now;
        }
        outbox.Add((c.Ep, m.Encode()));
    }

    public static Restriction CategoryOf(string payload) => CategoryOf(payload.AsSpan());

    /// <summary>The category an edit (an OP's payload) belongs to. Unknown verbs: none (and refused from anyone who is
    /// under a restriction - see <see cref="Screen"/>).</summary>
    public static Restriction CategoryOf(ReadOnlySpan<char> payload)
    {
        int sp = payload.IndexOf(' ');
        var verb = sp < 0 ? payload : payload[..sp];
        switch (verb)
        {
            case "LIGHT": case "LIGHTRIG": case "LIGHTBAKE": return Restriction.Lighting;
            case "TERRAIN": case "ATLAS": case "MATERIAL": case "OVERGROWTH": case "WATER": return Restriction.Terrain;
            case "ADD": case "DEL": case "MOVE": case "ROT": case "SCALE": case "TPL":
            case "GAMEPLAY": case "OBJMESH": case "ANNOT": return Restriction.Objects;
            case "LVLFILE": return Restriction.LevelFiles;
            case "FILE":
            {
                // What a lighting bake writes: object lightmaps, the .lsb shadow bits, anything named as a lightmap.
                var rest = sp < 0 ? ReadOnlySpan<char>.Empty : payload[(sp + 1)..];
                int ps = rest.IndexOf(' ');
                string path = Uri.UnescapeDataString((ps < 0 ? rest : rest[..ps]).ToString()).Replace('\\', '/');
                bool lighting = path.StartsWith("objectlightmaps/", StringComparison.OrdinalIgnoreCase)
                             || path.Contains("/objectlightmaps/", StringComparison.OrdinalIgnoreCase)
                             || path.EndsWith(".lsb", StringComparison.OrdinalIgnoreCase)
                             || Path.GetFileName(path).Contains("lightmap", StringComparison.OrdinalIgnoreCase);
                return lighting ? Restriction.Lighting : Restriction.LevelFiles;
            }
        }
        return Restriction.None;
    }

    private static bool IsModerationLine(string line) =>
        line.StartsWith("ADMIN", StringComparison.Ordinal) && (line.Length == 5 || line[5] == ' ')
        || line.StartsWith("KICK ", StringComparison.Ordinal) || line.StartsWith("BAN ", StringComparison.Ordinal)
        || line.StartsWith("UNBAN ", StringComparison.Ordinal) || line.StartsWith("RESTRICT ", StringComparison.Ordinal);

    private bool KeyMatches(string supplied) =>
        _key is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied ?? ""), Encoding.UTF8.GetBytes(_key));

    private List<Conn> ById(string clientId) => _conns.Values.Where(c => c.Id == clientId).ToList();

    private void RosterLocked(List<(IClientEndpoint, string)> outbox) { foreach (var c in _conns.Values) if (c.Admin) RosterTo(c, outbox); }

    private void RosterTo(Conn admin, List<(IClientEndpoint, string)> outbox)
    {
        outbox.Add((admin.Ep, Message.ModList().Encode()));
        foreach (var c in _conns.Values)
            outbox.Add((admin.Ep, Message.ModUser(c.Id, c.Address, c.Map, RestrictionText.ToWire(c.R), c.Admin, c.Name).Encode()));
        foreach (var b in _bans) outbox.Add((admin.Ep, Message.ModBan(b).Encode()));
        outbox.Add((admin.Ep, Message.ModEnd().Encode()));
    }

    private static void Send(List<(IClientEndpoint Ep, string Line)> outbox)
    {
        foreach (var (ep, line) in outbox) { try { ep.Deliver(line); } catch { } }
    }
}
