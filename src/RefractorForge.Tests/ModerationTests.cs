using System.Net;
using System.Net.Sockets;
using System.Text;
using RefractorForge.Collab;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// Moderation on the relay: an admin key set on the server, kick, ban (by address) and four restrictions - enforced BY
/// THE RELAY, so a modified editor cannot get round them, and absent entirely when no key is set.
/// </summary>
public class ModerationTests
{
    // ---- which category an edit belongs to ---------------------------------------------------------------------

    [Theory]
    [InlineData("LIGHT 1 2 3", Restriction.Lighting)]
    [InlineData("LIGHTRIG abc", Restriction.Lighting)]
    [InlineData("LIGHTBAKE go", Restriction.Lighting)]
    [InlineData("FILE objectlightmaps/hut_1-2-3.tga AAAA", Restriction.Lighting)]
    [InlineData("FILE Textures/LightmapShadowBits.lsb AAAA", Restriction.Lighting)]
    [InlineData("FILE Textures/Lightmap_01.dds AAAA", Restriction.Lighting)]
    [InlineData("TERRAIN 0 0 64 64 x", Restriction.Terrain)]
    [InlineData("ATLAS x", Restriction.Terrain)]
    [InlineData("MATERIAL x", Restriction.Terrain)]
    [InlineData("OVERGROWTH x", Restriction.Terrain)]
    [InlineData("WATER 1/2/3", Restriction.Terrain)]
    [InlineData("ADD o1 M113 1/2/3 0/0/0", Restriction.Objects)]
    [InlineData("DEL o1", Restriction.Objects)]
    [InlineData("MOVE o1 1/2/3", Restriction.Objects)]
    [InlineData("ROT o1 0/0/0", Restriction.Objects)]
    [InlineData("SCALE o1 2", Restriction.Objects)]
    [InlineData("TPL o1 M48", Restriction.Objects)]
    [InlineData("GAMEPLAY x", Restriction.Objects)]
    [InlineData("OBJMESH x", Restriction.Objects)]
    [InlineData("ANNOT x", Restriction.Objects)]
    [InlineData("LVLFILE x", Restriction.LevelFiles)]
    [InlineData("FILE Init/Terrain.con AAAA", Restriction.LevelFiles)]
    [InlineData("FILE Textures/tx00x00.dds AAAA", Restriction.LevelFiles)]
    [InlineData("SOMETHINGNEW x", Restriction.None)]
    public void Every_edit_belongs_to_its_category(string payload, Restriction cat) =>
        Assert.Equal(cat, Moderation.CategoryOf(payload));

    [Theory]
    [InlineData(Restriction.None, "-")]
    [InlineData(Restriction.Lighting, "lighting")]
    [InlineData(Restriction.Lighting | Restriction.Objects, "lighting,objects")]
    [InlineData(Restriction.Lighting | Restriction.Terrain | Restriction.Objects | Restriction.LevelFiles, "lighting,terrain,objects,files")]
    public void Restrictions_travel_as_a_short_list(Restriction r, string wire)
    {
        Assert.Equal(wire, RestrictionText.ToWire(r));
        Assert.Equal(r, RestrictionText.Parse(wire));
    }

    [Fact]
    public void Every_moderation_line_survives_the_wire()
    {
        foreach (var m in new[]
        {
            Message.Admin("a key with spaces"), Message.AdminOk(), Message.AdminNo("wrong key"),
            Message.Kick("c1"), Message.Ban("c1"), Message.Unban("10.0.0.7"),
            Message.Restrict("c1", "lighting,terrain"), Message.Perms("c1", "-"), Message.Denied("lighting", "LIGHTBAKE"),
            Message.ModList(), Message.ModUser("c1", "10.0.0.7", "al_vietnas", "objects", true, "John Smith"),
            Message.ModBan("10.0.0.8"), Message.ModEnd(),
        })
        {
            var back = Message.Decode(m.Encode());
            Assert.Equal(m.Type, back.Type);
            Assert.Equal(m.Encode(), back.Encode());
        }
    }
}
