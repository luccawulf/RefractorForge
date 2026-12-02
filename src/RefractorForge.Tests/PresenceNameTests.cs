using RefractorForge.Collab;
using RefractorForge.Formats.Geometry;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// A collaborator whose name has a space in it was invisible to everyone (2026-12-02: a second PC joined under its
/// Windows account name, "First Last"). PRESENCE is space-separated with the name in the middle, so the relay could
/// not read the line and dropped every one of them. The relay now reads it, and passes it on in a form the editors
/// already out there can read too.
/// </summary>
public class PresenceNameTests
{
    private sealed class Ep(string id) : IClientEndpoint
    {
        public string ClientId { get; } = id;
        public readonly List<string> Lines = new();
        public void Deliver(string line) => Lines.Add(line);
        public void Close() { }
    }

    /// <summary>How every editor up to v0.36 reads a PRESENCE line; throws on one it cannot.</summary>
    private static (string Id, string Name, string Sel, Vec3 At, string Heading) AsV036Reads(string line)
    {
        var p = line["PRESENCE ".Length..].Split(' ', 6);
        return (p[0], p[1], p[2], Vec3.Parse(p[3]), p.Length > 4 ? p[4] : "0");
    }

    private static (Ep Main, Ep Spare, RelayServer Relay) TwoPeople(string spareName)
    {
        var relay = new RelayServer();
        var main = new Ep("u1"); var spare = new Ep("u2");
        relay.Register(main); relay.OnLine("u1", Message.Join("u1", "lucas").Encode());
        relay.Register(spare); relay.OnLine("u2", "JOIN u2 " + spareName);
        return (main, spare, relay);
    }

    [Theory]
    [InlineData("First Last")]
    [InlineData("a b c d")]
    public void An_old_editors_spaced_name_reaches_the_others_readable_by_old_editors(string name)
    {
        var (main, _, relay) = TwoPeople(name);
        main.Lines.Clear();
        relay.OnLine("u2", $"PRESENCE u2 {name} o7 628.3532/27.78061/155.604 1.5 0.0128");   // as v0.35 / v0.36 send it
        var line = Assert.Single(main.Lines);
        var seen = AsV036Reads(line);
        Assert.Equal("u2", seen.Id);
        Assert.Equal(name, seen.Name.Replace(' ', ' '));
        Assert.Equal("o7", seen.Sel);
        Assert.Equal(155.604f, seen.At.Z, 3);
        Assert.Equal("1.5", seen.Heading);
    }

    [Fact]
    public void The_greeting_on_joining_is_readable_by_old_editors_too()
    {
        var (main, _, _) = TwoPeople("First Last");
        var hello = Assert.Single(main.Lines, l => l.StartsWith("PRESENCE u2 "));
        Assert.Equal("First Last", AsV036Reads(hello).Name.Replace(' ', ' '));
    }

    [Fact]
    public void A_name_with_spaces_comes_back_as_it_was_typed()
    {
        var m = Message.Decode(Message.Presence("u2", "First Last", "-", new Vec3(1, 2, 3), 1.5f, -0.25f).Encode());
        Assert.Equal("First Last", m.Args[1]);
        Assert.Equal("-", m.Args[2]);
        Assert.Equal("1/2/3", m.Args[3]);
        Assert.Equal("1.5", m.Args[4]);
        Assert.Equal("-0.25", m.Args[5]);
    }

    [Fact]
    public void A_name_without_spaces_is_passed_on_untouched_extra_fields_and_all()
    {
        // The relay forwards what it does not understand, so a newer editor can add fields.
        var (main, _, relay) = TwoPeople("spare");
        main.Lines.Clear();
        const string line = "PRESENCE u2 spare - 1/2/3 0.5 0.1 somethingnew";
        relay.OnLine("u2", line);
        Assert.Equal(line, Assert.Single(main.Lines));
    }

    [Theory]
    [InlineData("PRESENCE u2 spare - 1/2/3")]           // before headings were sent
    [InlineData("PRESENCE u2 spare - 1/2/3 0.5")]       // before pitch
    public void Older_shorter_lines_still_read(string line)
    {
        var m = Message.Decode(line);
        Assert.Equal("spare", m.Args[1]);
        Assert.Equal("1/2/3", m.Args[3]);
    }

    [Fact]
    public void A_line_with_no_position_is_still_refused() =>
        Assert.ThrowsAny<Exception>(() => Message.Decode("PRESENCE u2 spare - nowhere 0 0"));
}
