using System.Numerics;
using RefractorForge.Viewer;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>
/// The arithmetic behind how other collaborators are drawn: their initials on the far badge, when the camera turns
/// into the badge, where the off-screen arrow sits (including for someone BEHIND you, where a naive projection points
/// the wrong way), the on-screen box their selection's brackets frame, and colours that never collide.
/// </summary>
public class PeerVisualsTests
{
    [Theory]
    [InlineData("lucas", "LU")]
    [InlineData("John Smith", "JS")]
    [InlineData("ai-bridge", "AB")]
    [InlineData("x", "X")]
    [InlineData("  ", "?")]
    [InlineData("", "?")]
    public void Initials_come_from_the_first_two_words_or_letters(string name, string initials) =>
        Assert.Equal(initials, PeerVisuals.Initials(name));

    [Theory]
    [InlineData(10f, false, true)]   // small -> badge
    [InlineData(15f, false, false)]  // camera stays a camera until it drops under 14 px
    [InlineData(15f, true, true)]    // badge stays a badge until the camera would be 18 px: no flicker at the line
    [InlineData(19f, true, false)]
    public void The_camera_becomes_a_badge_with_a_margin(float px, bool wasBadge, bool badge) =>
        Assert.Equal(badge, PeerVisuals.UseBadge(px, wasBadge));

    private static readonly Vector2 Fb = new(1000, 800), Min = new(100, 50), Max = new(900, 750);

    [Fact]
    public void A_peer_in_view_gets_no_edge_arrow() =>
        Assert.False(PeerVisuals.EdgePoint(new Vector4(0.1f, 0.1f, 5f, 10f), Fb, Min, Max, 20f, out _, out _));

    [Fact]
    public void A_peer_just_inside_the_edge_is_in_view_not_an_arrow()
    {
        // x = 875 px: inside the visible 100..900, but within the 30 px inset. Judged against the inset it became an
        // arrow beside its own camera and lost its name label (the reviewer's probe).
        float ndcX = 875f / Fb.X * 2f - 1f;
        Assert.False(PeerVisuals.EdgePoint(new Vector4(ndcX * 10f, 0f, 5f, 10f), Fb, Min, Max, 30f, out _, out _));
    }

    [Fact]
    public void Jumping_to_a_peer_stands_behind_them_looking_their_way()
    {
        // Their camera sits inside a 3.3 m double-sided marker and its cone, so landing exactly on it fills the view.
        var at = PeerVisuals.JumpBehind(new Vector3(100, 50, 200), 0f, 0f, 8f);
        Assert.Equal(new Vector3(100, 50, 192), at);
        var turned = PeerVisuals.JumpBehind(new Vector3(0, 0, 0), MathF.PI / 2f, 0f, 8f);   // facing +X
        Assert.Equal(-8f, turned.X, 3); Assert.Equal(0f, turned.Z, 3);
    }

    [Fact]
    public void A_peer_off_the_right_of_the_screen_is_pointed_at_from_the_right_edge()
    {
        // NDC x = 3 -> far right of the framebuffer; y = 0 -> the framebuffer's middle (400).
        Assert.True(PeerVisuals.EdgePoint(new Vector4(30f, 0f, 5f, 10f), Fb, Min, Max, 20f, out var at, out var ang));
        Assert.Equal(Max.X - 20f, at.X, 2);
        Assert.InRange(at.Y, Min.Y + 20f, Max.Y - 20f);
        Assert.InRange(ang, -0.2f, 0.2f);   // pointing right
    }

    [Fact]
    public void A_peer_behind_and_to_the_right_is_pointed_at_from_the_right_not_the_left()
    {
        // Behind the camera w < 0, so x/w flips sign and a naive projection lands on the LEFT.
        Assert.True(PeerVisuals.EdgePoint(new Vector4(5f, 0f, -12f, -10f), Fb, Min, Max, 20f, out var at, out _));
        Assert.Equal(Max.X - 20f, at.X, 2);
    }

    [Fact]
    public void A_peer_straight_behind_is_pointed_at_from_the_bottom_edge()
    {
        Assert.True(PeerVisuals.EdgePoint(new Vector4(0f, 0f, -12f, -10f), Fb, Min, Max, 20f, out var at, out _));
        Assert.Equal(Max.Y - 20f, at.Y, 2);
    }

    [Fact]
    public void Screen_bounds_frame_a_cube_in_front_of_the_camera_and_skip_one_behind_it()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 10), Vector3.Zero, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 1000f / 800f, 0.1f, 1000f);
        var vp = view * proj;
        var r = PeerVisuals.ScreenBounds(Matrix4x4.Identity, new Vector3(-1), new Vector3(1), vp, Fb);
        Assert.NotNull(r);
        var (lo, hi) = r!.Value;
        Assert.Equal(500f, (lo.X + hi.X) * 0.5f, 1);   // centred on the framebuffer
        Assert.Equal(400f, (lo.Y + hi.Y) * 0.5f, 1);
        Assert.True(hi.X - lo.X > 50f && hi.X - lo.X < 400f);
        Assert.Null(PeerVisuals.ScreenBounds(Matrix4x4.CreateTranslation(0, 0, 30), new Vector3(-1), new Vector3(1), vp, Fb));
    }

    [Fact]
    public void Colour_slots_stay_put_and_never_collide_among_present_peers()
    {
        var s = new PeerVisuals.ColorSlots();
        var present = new List<string> { "a", "b" };
        Assert.Equal(0, s.SlotFor("a", present, 5));
        Assert.Equal(1, s.SlotFor("b", present, 5));
        present.Remove("a");
        Assert.Equal(1, s.SlotFor("b", present, 5));   // b keeps its colour when a leaves
        present.Add("c");
        Assert.Equal(0, s.SlotFor("c", present, 5));   // the newcomer takes the freed one
        present.Add("a");
        int aSlot = s.SlotFor("a", present, 5);
        Assert.NotEqual(0, aSlot); Assert.NotEqual(1, aSlot);
    }
}
