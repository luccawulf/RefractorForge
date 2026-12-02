using System.Numerics;
using RefractorForge.Viewer;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// The bottom-left feed that says when someone else changes the map. A drag streams ~60 MOVEs a second and a sculpt
/// stroke a stream of TERRAIN ops, so one line per message would be a waterfall; these pin the grouping and the
/// wording.
/// </summary>
public class ChangeFeedTests
{
    private const uint Teal = 0xFF75A01D;

    private static string Only(ChangeFeed f, double now)
    {
        var v = f.Visible(now);
        Assert.Single(v);
        return ChangeFeed.Text(v[0]);
    }

    [Fact]
    public void A_five_second_drag_of_one_object_is_one_line()
    {
        var f = new ChangeFeed();
        for (int i = 0; i < 300; i++) f.Note("c1", "lucas", Teal, $"MOVE o7 {i}/0/0", new Vector3(i, 0, 0), false, i / 60.0);
        Assert.Equal("lucas moved an object", Only(f, 5.0));
        Assert.Equal(new Vector3(299, 0, 0), f.Visible(5.0)[0].Where);   // the line flies you to where it ended up
    }

    [Fact]
    public void Moving_three_objects_counts_three()
    {
        var f = new ChangeFeed();
        foreach (var id in new[] { "a", "b", "c", "a", "b" }) f.Note("c1", "lucas", Teal, $"MOVE {id} 1/2/3", null, false, 1.0);
        Assert.Equal("lucas moved 3 objects", Only(f, 1.5));
    }

    [Fact]
    public void Two_people_editing_at_once_get_a_line_each()
    {
        var f = new ChangeFeed();
        f.Note("c1", "lucas", Teal, "MOVE a 1/2/3", null, false, 1.0);
        f.Note("c2", "sam", Teal, "MOVE b 1/2/3", null, false, 1.1);
        Assert.Equal(2, f.Visible(1.2).Count);
    }

    [Fact]
    public void A_single_placement_names_what_was_placed() =>
        Assert.Equal("lucas placed M113", Only(Noted("ADD o1 M113 1/2/3 0/0/0"), 1.0));

    [Fact]
    public void Several_placements_are_counted()
    {
        var f = new ChangeFeed();
        f.Note("c1", "lucas", Teal, "ADD o1 M113 1/2/3 0/0/0", null, false, 1.0);
        f.Note("c1", "lucas", Teal, "ADD o2 M113 4/2/3 0/0/0", null, false, 1.1);
        Assert.Equal("lucas placed 2 objects", Only(f, 1.2));
    }

    [Theory]
    [InlineData("TERRAIN 0 0 64 64 abc", "lucas sculpted the terrain")]
    [InlineData("WATER 1/2/3", "lucas changed the water")]
    [InlineData("LIGHTRIG xyz", "lucas changed the lighting")]
    [InlineData("DEL o1", "lucas deleted an object")]
    [InlineData("FILE Textures/x.dds abc", "lucas updated level files")]
    public void World_and_object_edits_read_as_plain_sentences(string payload, string text) =>
        Assert.Equal(text, Only(Noted(payload), 1.0));

    [Fact]
    public void A_lighting_bake_trigger_says_nothing() => Assert.Empty(Noted("LIGHTBAKE go").Visible(1.0));

    [Fact]
    public void An_edit_held_back_from_your_copy_says_so()
    {
        var f = new ChangeFeed();
        f.Note("c1", "lucas", Teal, "MOVE a 1/2/3", null, true, 1.0);
        Assert.EndsWith("(not in your copy yet - Download changes)", Only(f, 1.0));
    }

    [Fact]
    public void Someone_who_never_said_their_name_is_someone() =>
        Assert.StartsWith("Someone ", ChangeFeed.Text(Noted("MOVE a 1/2/3", who: "").Visible(1.0)[0]));

    [Fact]
    public void Lines_fade_out_after_six_seconds()
    {
        var f = Noted("MOVE a 1/2/3");
        Assert.Single(f.Visible(6.9));
        Assert.Empty(f.Visible(7.1));
    }

    [Fact]
    public void The_same_kind_of_edit_after_a_pause_is_a_new_line()
    {
        var f = new ChangeFeed();
        f.Note("c1", "lucas", Teal, "MOVE a 1/2/3", null, false, 1.0);
        f.Note("c1", "lucas", Teal, "MOVE a 1/2/4", null, false, 4.5);   // 3.5 s later
        Assert.Equal(2, f.Visible(4.6).Count);
    }

    [Fact]
    public void At_most_five_lines_show_newest_last()
    {
        var f = new ChangeFeed();
        string[] ops = { "TERRAIN x", "WATER x", "MATERIAL x", "OVERGROWTH x", "GAMEPLAY x", "ATLAS x" };
        for (int i = 0; i < ops.Length; i++) f.Note("c1", "lucas", Teal, ops[i], null, false, 1.0 + i * 0.1);
        var v = f.Visible(1.6);
        Assert.Equal(5, v.Count);
        Assert.Equal("lucas repainted the ground texture", ChangeFeed.Text(v[^1]));
    }

    // A collaborator's Ctrl+Z (and a map-sync upload's echo) re-sends each touched object's WHOLE state - ADD + TPL +
    // MOVE + ROT + SCALE - and only the part that differs is a change. The rest must not become feed lines
    // ("sam placed M113" for an undo of a move was the reviewer's repro).
    private static readonly Func<string, (string Tpl, Vector3 Pos, Vector3 Rot, float Scale)?> Here =
        id => id == "o7" ? ("M113", new Vector3(10, 20, 30), new Vector3(90, 0, 0), 1f) : null;

    [Theory]
    [InlineData("ADD o7 M113 10/20/30 90/0/0", true)]       // it already exists
    [InlineData("TPL o7 M113", true)]
    [InlineData("MOVE o7 10/20/30.00001", true)]
    [InlineData("ROT o7 90/0/0", true)]
    [InlineData("SCALE o7 1", true)]
    [InlineData("MOVE o7 10/20/31", false)]                 // the one that actually moves it
    [InlineData("TPL o7 M48", false)]
    [InlineData("ADD o8 M113 1/2/3 0/0/0", false)]          // a new object
    [InlineData("DEL o7", false)]
    [InlineData("TERRAIN 0 0 64 64 abc", false)]            // world ops are never judged this way
    public void An_op_that_changes_nothing_is_not_a_change(string payload, bool noOp) =>
        Assert.Equal(noOp, ChangeFeed.IsNoOp(payload, Here));

    private static ChangeFeed Noted(string payload, string who = "lucas")
    {
        var f = new ChangeFeed();
        f.Note("c1", who, Teal, payload, null, false, 1.0);
        return f;
    }
}
