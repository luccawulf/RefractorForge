using System.Net;
using System.Net.Sockets;
using System.Text;
using RefractorForge.Collab;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// The live relay aborted 151 times in a month (2026-11): a connection reset while a client was still logging in made
/// <c>ReadLine</c> throw on that client's own thread, and nothing there caught it, so the whole process went down and
/// took every connected editor with it. Port scanners do exactly that - connect, then reset - so it happened a few
/// times a day. Each step of the login is cut here in turn, and the relay must still answer the next caller.
/// </summary>
public class RelayConnectionResetTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "rf_relay_reset_" + Guid.NewGuid().ToString("N"));
    private readonly MapLibrary _lib;
    private readonly TcpRelayHost _host;
    private const string Pass = "secret";

    public RelayConnectionResetTests()
    {
        Directory.CreateDirectory(_tmp);
        _lib = new MapLibrary(_tmp, Pass, null);
        _host = new TcpRelayHost(_lib, IPAddress.Loopback, 0);
        _host.Start();
    }

    public void Dispose()
    {
        _host.Stop();
        try { Directory.Delete(_tmp, true); } catch { }
    }

    private sealed class Peer : IDisposable
    {
        public readonly TcpClient Sock;
        public readonly StreamReader In;
        public readonly StreamWriter Out;
        public Peer(int port)
        {
            Sock = new TcpClient("127.0.0.1", port) { ReceiveTimeout = 5000 };
            var s = Sock.GetStream();
            In = new StreamReader(s, Encoding.UTF8);
            Out = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true };
        }
        public void Send(Message m) => Out.WriteLine(m.Encode());
        /// <summary>Lines up to and including the first that starts with <paramref name="type"/>.</summary>
        public void ReadThrough(string type)
        {
            for (int i = 0; i < 100; i++)
            {
                var l = In.ReadLine() ?? throw new IOException("closed before " + type);
                if (l.StartsWith(type, StringComparison.Ordinal)) return;
            }
            throw new IOException("no " + type);
        }
        /// <summary>A hard close: the peer gets a RST, not a FIN - what a scanner or a dropped line sends.</summary>
        public void Reset()
        {
            Sock.Client.LingerState = new LingerOption(true, 0);
            Sock.Client.Close();
        }
        public void Dispose() { try { Sock.Dispose(); } catch { } }
    }

    /// <summary>A wrong password still gets its refusal: the relay is up and serving.</summary>
    private void AssertStillServing()
    {
        Thread.Sleep(300);   // give a crashing thread time to take the process down before we look
        using var p = new Peer(_host.Port);
        p.Send(Message.Auth("wrong"));
        p.Send(Message.Join("probe", "probe"));
        Assert.StartsWith("ERROR", p.In.ReadLine() ?? "");
    }

    [Fact]
    public void A_reset_before_the_password_does_not_stop_the_relay()
    {
        var p = new Peer(_host.Port);
        Thread.Sleep(200);   // the relay is now blocked reading the AUTH line
        p.Reset();
        AssertStillServing();
    }

    [Fact]
    public void A_reset_after_the_password_does_not_stop_the_relay()
    {
        var p = new Peer(_host.Port);
        p.Send(Message.Auth(Pass));
        Thread.Sleep(200);   // reading JOIN
        p.Reset();
        AssertStillServing();
    }

    [Fact]
    public void A_reset_in_the_lobby_does_not_stop_the_relay()
    {
        var p = new Peer(_host.Port);
        p.Send(Message.Auth(Pass));
        p.Send(Message.Join("lobby", "lobby"));
        p.ReadThrough("MAPEND");   // reading PICKMAP
        p.Reset();
        AssertStillServing();
    }

    [Fact]
    public void A_reset_while_waiting_for_the_base_does_not_stop_the_relay_and_leaves_no_one_behind()
    {
        var p = new Peer(_host.Port);
        p.Send(Message.Auth(Pass));
        p.Send(Message.Join("waiting", "waiting"));
        p.ReadThrough("MAPEND");
        p.Send(Message.PickMap("Reset_Test"));
        p.ReadThrough("MAPOK");     // attached to the map now, reading BASE
        p.Reset();
        AssertStillServing();
        // The attached client is let go, not left as a ghost in the map's client count.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && _lib.List().First(e => e.Name == "Reset_Test").Clients != 0) Thread.Sleep(20);
        Assert.Equal(0, _lib.List().First(e => e.Name == "Reset_Test").Clients);
    }
}
