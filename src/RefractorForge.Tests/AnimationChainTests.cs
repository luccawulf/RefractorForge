using System;
using System.IO;
using System.Numerics;
using RefractorForge.Formats.Con;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>The viewport's reading of an animation preset (<see cref="MeshLibrary.AnimChain"/>): the object moves the way
/// the game moved it on the test levels - a bounce straight up and down without turning, a wobble leaning by a constant
/// angle whose direction goes round, a spin about its axis - in either game's spelling.</summary>
public class AnimationChainTests
{
    private static MeshLibrary Lib(string script)
    {
        var lib = MeshLibrary.Open(Path.Combine(Path.GetTempPath(), "rf_no_such_" + Guid.NewGuid().ToString("N")[..8]));
        lib.AddScripts("Objects/RF_Animation/Objects.con", script + "ObjectTemplate.create SimpleObject radio_m1\r\nObjectTemplate.geometry radio_m1\r\n");
        return lib;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_bounce_goes_straight_up_and_down_and_never_turns(bool bf1942)
    {
        var s = new AnimSettings(AnimPreset.Bounce, Height: 0.6f, Period: 2f);
        var w = ObjectAnimation.WrapperName("radio_m1", s);
        var lib = Lib(ObjectAnimation.Script(w, "radio_m1", s, bf1942));
        Assert.True(lib.TryGetAnimationChain(w, out var ch));
        Assert.Equal("radio_m1", ch.Leaf);
        Assert.Equal(3, ch.Stages.Length);
        for (float t = 0; t < 2f; t += 0.1f)
        {
            var m = ch.At(t);
            Assert.Equal(0f, m.Translation.X, 3); Assert.Equal(0f, m.Translation.Z, 3);
            Assert.InRange(m.Translation.Y, -0.001f, 0.601f);                       // from where it was placed up 0.6 m
            Assert.True(Vector3.Distance(Vector3.TransformNormal(Vector3.UnitX, m), Vector3.UnitX) < 1e-3f, $"turned at t={t}");
        }
        Assert.Equal(0.6f, ch.At(0f).Translation.Y, 3);                              // the top, at rest
        Assert.Equal(0f, ch.At(1f).Translation.Y, 3);                                // the bottom, half a period on
        Assert.False(lib.TryGetSceneMesh(w, out _));                                 // nothing moving is in the traced scene
        Assert.False(lib.TryGetAnimatedParts(w, out _));                             // and it is not drawn twice
    }

    [Fact]
    public void An_orbit_goes_round_its_circle_nose_first_and_banked_in()
    {
        var s = new AnimSettings(AnimPreset.Orbit, Speed: 1f, Height: 150f, Period: 60f, Lean: 20f, Radius: 800f);
        var w = ObjectAnimation.WrapperName("radio_m1", s);
        Assert.True(Lib(ObjectAnimation.Script(w, "radio_m1", s, false)).TryGetAnimationChain(w, out var ch));
        Assert.Equal("radio_m1", ch.Leaf);
        for (float t = 0; t < 60f; t += 2.5f)
        {
            var m = ch.At(t);
            Assert.Equal(800f, new Vector2(m.Translation.X, m.Translation.Z).Length(), 1);   // on its circle
            Assert.Equal(150f, m.Translation.Y, 1);                                           // at its height
            // Its nose (+Z) points along its way round: at right angles to the arm.
            var nose = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, m));
            Assert.Equal(0f, Vector2.Dot(Vector2.Normalize(new Vector2(m.Translation.X, m.Translation.Z)), Vector2.Normalize(new Vector2(nose.X, nose.Z))), 2);
            // Its wings lean 20 degrees, the inner one down.
            var right = Vector3.TransformNormal(Vector3.UnitX, m);
            Assert.Equal(MathF.Sin(20f * MathF.PI / 180f), MathF.Abs(right.Y), 2);
        }
        Assert.Equal(800f, ch.At(0f).Translation.X, 1);                                       // starts on the arm, +X
        Assert.Equal(-800f, ch.At(15f).Translation.Z, 1);                                     // clockwise from above: +X to -Z
    }

    [Fact]
    public void A_wobble_leans_by_its_angle_and_the_lean_goes_round()
    {
        var s = new AnimSettings(AnimPreset.Wobble, Lean: 15f, Period: 4f);
        var w = ObjectAnimation.WrapperName("radio_m1", s);
        Assert.True(Lib(ObjectAnimation.Script(w, "radio_m1", s, false)).TryGetAnimationChain(w, out var ch));
        Vector3 Up(float t) => Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitY, ch.At(t)));
        for (float t = 0; t < 4f; t += 0.25f)
            Assert.Equal(MathF.Cos(15f * MathF.PI / 180f), Up(t).Y, 3);             // always 15 degrees off the vertical
        Assert.True(Vector3.Distance(Up(0f), Up(2f)) > 0.4f);                       // leaning the other way half a turn on
    }

    [Fact]
    public void A_spin_turns_about_its_axis_at_its_speed()
    {
        var s = new AnimSettings(AnimPreset.Spin, SpinAxis.Turntable, Speed: 90f);
        var w = ObjectAnimation.WrapperName("radio_m1", s);
        Assert.True(Lib(ObjectAnimation.Script(w, "radio_m1", s, true)).TryGetAnimationChain(w, out var ch));
        var fwd = Vector3.TransformNormal(Vector3.UnitZ, ch.At(1f));                // a quarter turn in a second
        Assert.Equal(0f, fwd.Y, 3);
        Assert.Equal(1f, MathF.Abs(fwd.X), 3);
    }

    [Fact]
    public void An_ordinary_bundle_is_not_a_chain()
    {
        var lib = Lib("ObjectTemplate.create Bundle house\r\nObjectTemplate.geometry house_m1\r\nObjectTemplate.addTemplate radio_m1\r\n");
        Assert.False(lib.TryGetAnimationChain("house", out _));
        Assert.False(lib.TryGetAnimationChain("radio_m1", out _));
    }
}
