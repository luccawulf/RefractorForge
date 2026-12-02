using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using RefractorForge.Collab;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// Moderation enforced by a real multi-map relay over TCP. The target and the watcher connect from 127.0.0.2 / .3 so a
/// ban by address lands on them and not on the admin (127.0.0.1).
/// </summary>
public class ModerationRelayTests : IDisposable
{
    private const string Key = "the admin key";
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "rf_mod_" + Guid.NewGuid().ToString("N"));
    private MapLibrary _lib = null!;
    private TcpRelayHost _host = null!;

    private void Start(string? adminKey)
    {
        Directory.CreateDirectory(_tmp);
        _lib = new MapLibrary(_tmp, null, null);
        _host = new TcpRelayHost(_lib, IPAddress.Loopback, 0, new Moderation(adminKey));
        _host.Start();
    }

    public void Dispose()
    {
        try { _host?.Stop(); } catch { }
        try { Directory.Delete(_tmp, true); } catch { }
    }

    /// <summary>One editor: joins a map and collects every line the relay sends it.</summary>
    private sealed class Peer : IDisposable
    {
        private readonly TcpClient _sock;
        private readonly StreamWriter _out;
        private readonly BlockingCollection<string> _lines = new();
        /// <summary>Every line ever received - Wait() consumes lines, so "never saw X" is asked of this.</summary>
        public readonly ConcurrentQueue<string> All = new();
        public bool Saw(string fragment) => All.Any(l => l.Contains(fragment));
        public readonly string Id;
        public volatile bool Closed;

        public Peer(int port, string localIp, string id, string name, string map)
        {
            Id = id;
            _sock = new TcpClient(new IPEndPoint(IPAddress.Parse(localIp), 0));
            _sock.Connect(IPAddress.Loopback, port);
            var s = _sock.GetStream();
            var reader = new StreamReader(s, Encoding.UTF8);
            _out = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true };
            new Thread(() =>
            {
                try { string? l; while ((l = reader.ReadLine()) != null) { All.Enqueue(l); _lines.Add(l); } } catch { }
                Closed = true; _lines.Add("<closed>");
            }) { IsBackground = true }.Start();
            Send(Message.Join(id, name));
            if (Wait(l => l.StartsWith("MAPEND") || l.StartsWith("ERROR")) is { } first && first.StartsWith("ERROR")) return;
            Send(Message.PickMap(map));
            Assert.NotNull(Wait(l => l.StartsWith("MAPOK")));
            Send(Message.Base("-", 0, "level"));
            Assert.NotNull(Wait(l => l.StartsWith("SYNCEND")));
        }

        public void Send(Message m) { try { _out.WriteLine(m.Encode()); } catch { } }
        public void Op(long localId, string wire) => Send(Message.Op(0, Id, localId, wire));

        /// <summary>The first line (from now) that matches, or null after the timeout.</summary>
        public string? Wait(Func<string, bool> match, int ms = 3000)
        {
            var until = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < until)
                if (_lines.TryTake(out var l, 50)) { if (match(l)) return l; if (l == "<closed>") return null; }
            return null;
        }
        public void Dispose() { try { _sock.Dispose(); } catch { } }
    }

    private Peer Join(string ip, string id, string name, string map = "Hand") => new(_host.Port, ip, id, name, map);

    private Peer Admin(string map = "Hand")
    {
        var a = Join("127.0.0.1", "adm", "boss", map);
        a.Send(Message.Admin(Key));
        Assert.NotNull(a.Wait(l => l == "ADMINOK"));
        return a;
    }

    [Fact]
    public void Without_an_admin_key_nobody_is_admin_and_edits_flow_as_before()
    {
        Start(null);
        using var a = Join("127.0.0.1", "a", "a");
        using var t = Join("127.0.0.2", "t", "t");
        a.Send(Message.Admin("anything"));
        Assert.NotNull(a.Wait(l => l.StartsWith("ADMINNO")));
        a.Send(Message.Kick("t"));
        t.Op(1, "MOVE o1 1/2/3");
        Assert.NotNull(a.Wait(l => l.StartsWith("OP ") && l.Contains(" t ") && l.Contains("MOVE o1")));
        Assert.False(t.Closed);
    }

    [Fact]
    public void Five_wrong_keys_end_the_connection()
    {
        Start(Key);
        using var a = Join("127.0.0.1", "a", "a");
        for (int i = 0; i < Moderation.MaxKeyTries; i++)
        {
            a.Send(Message.Admin("guess " + i));
            Assert.NotNull(a.Wait(l => l.StartsWith("ADMINNO")));
        }
        Assert.Null(a.Wait(_ => false, 1500));
        Assert.True(a.Closed);
    }

    [Fact]
    public void The_right_key_makes_an_admin_who_sees_everyone_and_their_address()
    {
        Start(Key);
        using var t = Join("127.0.0.2", "t", "target");
        using var a = Join("127.0.0.1", "adm", "boss");
        a.Send(Message.Admin(Key));
        Assert.NotNull(a.Wait(l => l == "ADMINOK"));
        Assert.NotNull(a.Wait(l => l.StartsWith("MODUSER t 127.0.0.2 Hand - 0 target")));
    }

    [Fact]
    public void Someone_who_is_not_admin_cannot_kick_ban_or_restrict()
    {
        Start(Key);
        using var t = Join("127.0.0.2", "t", "target");
        using var x = Join("127.0.0.3", "x", "sneaky");
        // The refusal is answered once per two seconds (a flood of them must not cost the relay a write each), so
        // one ADMINNO is expected; that none of the three did anything is what matters.
        foreach (var m in new[] { Message.Kick("t"), Message.Ban("t"), Message.Restrict("t", "objects") }) x.Send(m);
        Assert.NotNull(x.Wait(l => l.StartsWith("ADMINNO")));
        t.Op(1, "MOVE o1 1/2/3");
        Assert.NotNull(x.Wait(l => l.StartsWith("OP ") && l.Contains("MOVE o1")));
        Assert.False(t.Closed);
        Assert.False(t.Saw("PERMS"));
    }

    [Fact]
    public void A_kicked_user_is_disconnected_and_may_come_back()
    {
        Start(Key);
        using var a = Admin();
        var t = Join("127.0.0.2", "t", "target");
        a.Send(Message.Kick("t"));
        Assert.NotNull(t.Wait(l => l.StartsWith("ERROR")));
        Assert.Null(t.Wait(_ => false, 800));
        Assert.True(t.Closed);
        t.Dispose();
        using var back = Join("127.0.0.2", "t", "target");
        Assert.False(back.Closed);
    }

    [Fact]
    public void A_banned_address_is_refused_until_the_ban_is_lifted()
    {
        Start(Key);
        using var a = Admin();
        var t = Join("127.0.0.2", "t", "target");
        a.Send(Message.Ban("t"));
        Assert.NotNull(t.Wait(l => l.StartsWith("ERROR")));
        t.Dispose();
        Assert.NotNull(a.Wait(l => l == "MODBAN 127.0.0.2"));
        using (var again = Join("127.0.0.2", "t2", "target"))
            Assert.True(again.Closed || again.Wait(_ => false, 800) is null && again.Closed);
        a.Send(Message.Unban("127.0.0.2"));
        Thread.Sleep(200);
        using var back = Join("127.0.0.2", "t3", "target");
        Assert.False(back.Closed);
    }

    [Fact]
    public void An_admin_cannot_ban_their_own_address()
    {
        Start(Key);
        using var a = Admin();
        using var housemate = Join("127.0.0.1", "h", "housemate");
        a.Send(Message.Ban("h"));
        Assert.NotNull(a.Wait(l => l.StartsWith("ADMINNO")));
        Assert.False(housemate.Closed);
    }

    [Fact]
    public void A_restricted_edit_reaches_nobody_while_other_edits_still_flow()
    {
        Start(Key);
        using var a = Admin();
        using var t = Join("127.0.0.2", "t", "target");
        using var w = Join("127.0.0.3", "w", "watcher");
        var room = _lib.Open("Hand")!;
        long seqBefore = room.Relay.Sequence;

        a.Send(Message.Restrict("t", "objects"));
        Assert.NotNull(t.Wait(l => l == "PERMS t objects"));
        Assert.NotNull(w.Wait(l => l == "PERMS t objects"));

        t.Op(1, "ADD o9 M113 1/2/3 0/0/0");
        Assert.NotNull(t.Wait(l => l == "DENIED objects ADD"));
        t.Op(2, "WATER 1/2/3");
        Assert.NotNull(w.Wait(l => l.StartsWith("OP ") && l.Contains("WATER")));
        Assert.Null(room.Relay.SnapshotDoc().FindById("o9"));
        Assert.Equal(seqBefore + 1, room.Relay.Sequence);          // only the WATER counted
    }

    [Fact]
    public void A_restriction_survives_a_reconnect()
    {
        Start(Key);
        using var a = Admin();
        var t = Join("127.0.0.2", "t", "target");
        a.Send(Message.Restrict("t", "lighting,objects"));
        Assert.NotNull(t.Wait(l => l.StartsWith("PERMS t ")));
        t.Dispose();
        Thread.Sleep(200);
        using var back = new Peer(_host.Port, "127.0.0.2", "t-new", "target", "Hand");
        back.Op(1, "MOVE o1 1/2/3");
        Assert.NotNull(back.Wait(l => l == "DENIED objects MOVE"));
    }

    // ---- the reviewer's probes (2026-12-02): each broke the "a modified editor cannot get round it" promise ----

    [Fact]
    public void A_second_connection_under_the_same_id_cannot_shed_a_restriction()
    {
        Start(Key);
        using var a = Admin();
        using var r = Join("127.0.0.2", "r", "restricted");
        using var w = Join("127.0.0.3", "w", "watcher");
        a.Send(Message.Restrict("r", "lighting,terrain,objects,files"));
        Assert.NotNull(r.Wait(l => l.StartsWith("PERMS r ")));
        // A second socket joins as "r" and leaves: it used to take the only moderation entry for "r" with it.
        using (var twin = new Peer(_host.Port, "127.0.0.2", "r", "restricted", "Hand")) { }
        Thread.Sleep(300);
        r.Op(5, "MOVE o1 7/7/7");
        Thread.Sleep(1200);
        Assert.False(w.Saw("MOVE o1 7/7/7"), "the restricted edit was relayed");
    }

    [Fact]
    public void Only_the_connection_that_presents_the_key_becomes_admin()
    {
        Start(Key);
        using var evil = Join("127.0.0.3", "adm", "evil");      // takes the admin's id first
        using var victim = Join("127.0.0.2", "v", "victim");
        using var a = Join("127.0.0.1", "adm", "boss");
        a.Send(Message.Admin(Key));
        Assert.NotNull(a.Wait(l => l == "ADMINOK"));
        evil.Send(Message.Kick("v"));
        Assert.NotNull(evil.Wait(l => l.StartsWith("ADMINNO")));
        Assert.Null(victim.Wait(l => l.StartsWith("ERROR"), 800));
    }

    [Fact]
    public void A_payload_with_a_leading_space_reaches_nobody()
    {
        Start(Key);
        using var a = Admin();
        using var t = Join("127.0.0.2", "t", "target");
        using var w = Join("127.0.0.3", "w", "watcher");
        a.Send(Message.Restrict("t", "objects"));
        Assert.NotNull(t.Wait(l => l.StartsWith("PERMS t ")));
        t.Send(Message.Op(0, "t", 2, " DEL o1"));                 // "OP 0 t 2  DEL o1": the verb used to read as ""
        w.Op(3, "MOVE o2 1/1/1");                                  // something that IS relayed, to know we waited long enough
        Assert.NotNull(w.Wait(l => l.Contains("MOVE o2")));
        Thread.Sleep(300);
        Assert.False(w.Saw("DEL o1"), "the malformed op was relayed");
    }

    [Fact]
    public void A_malformed_op_is_relayed_to_nobody_even_from_an_unrestricted_client()
    {
        Start(null);
        using var t = Join("127.0.0.2", "t", "target");
        using var w = Join("127.0.0.3", "w", "watcher");
        t.Send(Message.Op(0, "t", 1, " DEL o1"));
        t.Op(2, "MOVE o2 1/1/1");
        Assert.NotNull(w.Wait(l => l.Contains("MOVE o2")));
        Thread.Sleep(300);
        Assert.False(w.Saw("DEL o1"), "the malformed op was relayed");
    }

    [Fact]
    public void A_client_that_never_reads_does_not_stall_another_map()
    {
        Start(Key);
        // The flooder joins map One and then writes forever without reading: every refusal it earns is queued to a
        // socket nobody drains. Map Two must carry on regardless.
        var flood = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.4"), 0));
        flood.Connect(IPAddress.Loopback, _host.Port);
        var fs = flood.GetStream();
        var fw = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = false };
        fw.WriteLine(Message.Join("f", "flood").Encode()); fw.WriteLine(Message.PickMap("One").Encode());
        fw.WriteLine(Message.Base("-", 0, "level").Encode()); fw.Flush();
        var stop = false;
        var t = new Thread(() => { try { while (!stop) { for (int i = 0; i < 500; i++) fw.WriteLine("KICK zz"); fw.Flush(); } } catch { } }) { IsBackground = true };
        t.Start();
        Thread.Sleep(1500);
        try
        {
            using var p = Join("127.0.0.2", "p", "p", "Two");
            using var q = Join("127.0.0.3", "q", "q", "Two");
            p.Op(1, "MOVE o1 1/2/3");
            Assert.NotNull(q.Wait(l => l.Contains("MOVE o1"), 3000));
        }
        finally { stop = true; try { flood.Dispose(); } catch { } }
    }

    [Fact]
    public void A_socket_opened_before_a_ban_cannot_join_afterwards()
    {
        Start(Key);
        using var a = Admin();
        // An idle lobby socket from the address about to be banned: joined, never picked a map.
        var lobby = new TcpClient(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
        lobby.Connect(IPAddress.Loopback, _host.Port);
        var ls = lobby.GetStream();
        var lr = new StreamReader(ls, Encoding.UTF8);
        var lw = new StreamWriter(ls, new UTF8Encoding(false)) { AutoFlush = true };
        lw.WriteLine(Message.Join("lob", "lobby").Encode());
        while (!(lr.ReadLine() ?? "MAPEND").StartsWith("MAPEND")) { }
        var t = Join("127.0.0.2", "t", "target");
        a.Send(Message.Ban("t"));
        Assert.NotNull(t.Wait(l => l.StartsWith("ERROR")));
        t.Dispose();
        lw.WriteLine(Message.PickMap("Hand").Encode());
        lobby.ReceiveTimeout = 3000;
        string? reply;
        try { reply = lr.ReadLine(); } catch (IOException) { reply = null; }
        Assert.True(reply is null || reply.StartsWith("ERROR"), "the banned lobby socket was let in: " + reply);
        lobby.Dispose();
    }

    [Fact]
    public void An_admin_on_one_map_can_kick_someone_on_another()
    {
        Start(Key);
        using var a = Admin("MapA");
        var t = Join("127.0.0.2", "t", "target", "MapB");
        Assert.NotNull(a.Wait(l => l.StartsWith("MODUSER t 127.0.0.2 MapB")));
        a.Send(Message.Kick("t"));
        Assert.NotNull(t.Wait(l => l.StartsWith("ERROR")));
        t.Dispose();
    }
}
