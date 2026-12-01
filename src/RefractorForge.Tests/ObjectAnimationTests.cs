using System.Collections.Generic;
using System.Linq;
using RefractorForge.Formats.Con;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>Animation presets for placed objects (<see cref="ObjectAnimation"/>): wrapper names, the scripts each game
/// reads, and the manifest the editor reads them back by.</summary>
public class ObjectAnimationTests
{
    private static readonly AnimSettings Bounce = new(AnimPreset.Bounce, Height: 0.6f, Period: 2f);

    [Fact]
    public void A_wrapper_name_is_stable_and_a_valid_template_name()
    {
        var a = ObjectAnimation.WrapperName("o_NVARadio_M1", Bounce);
        Assert.Equal(a, ObjectAnimation.WrapperName("o_NVARadio_M1", Bounce with { }));
        Assert.NotEqual(a, ObjectAnimation.WrapperName("o_NVARadio_M1", Bounce with { Height = 0.8f }));
        Assert.NotEqual(a, ObjectAnimation.WrapperName("o_NVARadio_M1", Bounce with { Collision = true }));
        Assert.NotEqual(a, ObjectAnimation.WrapperName("o_Bench_M1", Bounce));
        Assert.StartsWith("rfanim_o_nvaradio_m1_bounce_", a);
        Assert.Matches("^[a-z0-9_]+$", a);
        Assert.True(ObjectAnimation.IsWrapper(a));
    }

    [Fact]
    public void A_bounce_is_the_tusi_couple_and_keeps_its_lowest_point_where_it_was_placed()
    {
        var w = ObjectAnimation.WrapperName("o_NVARadio_M1", Bounce);
        var ts = TemplateScripts.Parse(new[] { ("o.con", ObjectAnimation.Script(w, "o_NVARadio_M1", Bounce, false)) });
        string Arg(string t, string cmd) => ts.Object(t)!.Lines.Select(TemplateScripts.Command).First(c => c.Cmd == cmd).Arg;
        Assert.Equal("0/180/0", Arg(w + "_a", "continousRotationSpeed"));     // 360 / 2 s
        Assert.Equal("0/-360/0", Arg(w + "_b", "continousRotationSpeed"));
        Assert.Equal("0/180/0", Arg(w + "_c", "continousRotationSpeed"));
        // arms r = 0.6 / 4 = 0.15, the centre 2r up: travel 0 .. 4r = 0.6
        Assert.Equal("0/0.3/0", Arg(w, "setPosition"));
        Assert.Equal("0/0.15/0", Arg(w + "_a", "setPosition"));
        Assert.Equal("0/0.15/0", Arg(w + "_b", "setPosition"));
        Assert.Equal("0", Arg(w, "hasCollisionPhysics"));
        foreach (var d in ts.All)
            foreach (var c in d.Lines.Select(TemplateScripts.Command).Where(c => c.Cmd == "addTemplate"))
            {
                var n = TemplateScripts.FirstToken(c.Arg);
                Assert.True(ts.Object(n) is not null || n == "o_NVARadio_M1", n);
            }
    }

    [Fact]
    public void Each_game_gets_its_spelling_and_collision_follows_the_setting()
    {
        var s = new AnimSettings(AnimPreset.Spin, SpinAxis.Tumble, Speed: 30f, PivotY: 0.5f, Collision: true);
        var w = ObjectAnimation.WrapperName("eu_cart_M1", s);
        var b42 = ObjectAnimation.Script(w, "eu_cart_M1", s, true);
        var bfv = ObjectAnimation.Script(w, "eu_cart_M1", s, false);
        Assert.Contains("ObjectTemplate.setContinousRotationSpeed 0/30/0", b42);
        Assert.Contains("ObjectTemplate.setHasCollisionPhysics 1", b42);
        Assert.Contains("ObjectTemplate.continousRotationSpeed 0/30/0", bfv);
        Assert.Contains("ObjectTemplate.hasCollisionPhysics 1", bfv);
        Assert.DoesNotContain("hasCollisionPhysics 0", bfv);
        // a tumble turns about the object's middle: the spin stands at the pivot, the object half its height down
        Assert.Contains("ObjectTemplate.addTemplate eu_cart_M1\r\nObjectTemplate.setPosition 0/-0.5/0", bfv);
    }

    [Fact]
    public void The_manifest_reads_back_every_wrapper()
    {
        var set = new Dictionary<string, (string, AnimSettings)>
        {
            [ObjectAnimation.WrapperName("o_NVARadio_M1", Bounce)] = ("o_NVARadio_M1", Bounce),
            [ObjectAnimation.WrapperName("o_Bench_M1", new AnimSettings(AnimPreset.Spin, SpinAxis.Roll, -60f, PivotY: 0.4f))] =
                ("o_Bench_M1", new AnimSettings(AnimPreset.Spin, SpinAxis.Roll, -60f, PivotY: 0.4f)),
            [ObjectAnimation.WrapperName("Eubarrel_M1", new AnimSettings(AnimPreset.Wobble, Lean: 20f, Period: 3f, Collision: true))] =
                ("Eubarrel_M1", new AnimSettings(AnimPreset.Wobble, Lean: 20f, Period: 3f, Collision: true)),
        };
        var back = ObjectAnimation.ReadManifest(ObjectAnimation.ScriptFile(set, false));
        Assert.Equal(3, back.Count);
        foreach (var kv in set)
        {
            Assert.Equal(kv.Value.Item1, back[kv.Key].Child);
            Assert.Equal(kv.Value.Item2.Key, back[kv.Key].Settings.Key);
            Assert.Equal(kv.Key, ObjectAnimation.WrapperName(back[kv.Key].Child, back[kv.Key].Settings));   // same name from what was read
        }
    }
}
