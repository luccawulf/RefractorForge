using System.Linq;
using RefractorForge.Formats.Con;
using RefractorForge.Render;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>The animation test level's scripts: each game's own spelling, and the stacked spins in the ratio that makes
/// a bounce a straight line (+w, -2w, +w) and a wobble face one way (+w, -w).</summary>
public class AnimationTemplatesTests
{
    [Fact]
    public void Each_game_gets_its_own_spelling()
    {
        var bfv = LightCalibration.AnimationTemplates(false, "o_Bench_M1", "o_NVARadio_M1", 0.35f);
        var b42 = LightCalibration.AnimationTemplates(true, "eu_cart_M1", "Eubarrel_M1", 0.35f);
        Assert.Contains("ObjectTemplate.continousRotationSpeed 45/0/0", bfv);
        Assert.Contains("ObjectTemplate.hasCollisionPhysics 0", bfv);
        Assert.DoesNotContain("ObjectTemplate.setMaxSpeed", bfv);
        Assert.Contains("ObjectTemplate.setContinousRotationSpeed 45/0/0", b42);
        Assert.Contains("ObjectTemplate.setHasCollisionPhysics 0", b42);
        Assert.Contains("ObjectTemplate.setPosition", b42);          // setPosition keeps its set in both games
    }

    [Fact]
    public void The_stacked_spins_are_in_the_ratio_that_bounces_and_wobbles()
    {
        var bfv = LightCalibration.AnimationTemplates(false, "o_Bench_M1", "o_NVARadio_M1", 0.35f);
        var ts = TemplateScripts.Parse(new[] { ("o.con", bfv) });
        string Speed(string t) => ts.Object(t)!.Lines.Select(TemplateScripts.Command).First(c => c.Cmd == "continousRotationSpeed").Arg;
        Assert.Equal("0/180/0", Speed("rfanim_bouncey_a"));
        Assert.Equal("0/-360/0", Speed("rfanim_bouncey_b"));
        Assert.Equal("0/180/0", Speed("rfanim_bouncey_c"));
        Assert.Equal("0/0/180", Speed("rfanim_bouncez_a"));
        Assert.Equal("120/0/0", Speed("rfanim_wobble_a"));
        Assert.Equal("-120/0/0", Speed("rfanim_wobble_b"));
        // every template a bundle adds is defined, or is the stock prop
        foreach (var d in ts.All)
            foreach (var l in d.Lines.Select(TemplateScripts.Command).Where(c => c.Cmd == "addTemplate"))
            {
                var name = TemplateScripts.FirstToken(l.Arg);
                Assert.True(ts.Object(name) is not null || name is "o_Bench_M1" or "o_NVARadio_M1", name);
            }
    }
}
