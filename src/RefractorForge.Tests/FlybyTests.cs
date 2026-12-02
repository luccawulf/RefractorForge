using System;
using System.Collections.Generic;
using System.Linq;
using RefractorForge.Formats.Con;
using RefractorForge.Formats.Geometry;
using Xunit;

namespace RefractorForge.Tests;

/// <summary>Flybys (<see cref="Flyby"/>): a copy of a plane or helicopter with its controls held, as Ia Drang Lake's
/// MiG21 - which parts it finds, what it copies, what it writes, and how the save carries it.</summary>
public class FlybyTests
{
    // A MiG21 as BfVietnam builds it: the engine a child of the root, the body wing two bundles down, with a rudder and
    // a tail flap beside it, and physics in a later "active" block. Normalised to LF: a raw literal takes the source
    // file's line endings, and a Windows checkout turns them into CRLF, where the tests' "...\n" edits find nothing.
    private static readonly string Jet = """
        ObjectTemplate.create PlayerControlObject Jet
        ObjectTemplate.networkableInfo Jet_body_info
        ObjectTemplate.addTemplate lodJet
        ObjectTemplate.addTemplate Jet_Engine
        ObjectTemplate.setPosition 0/0/-6
        ObjectTemplate.create LodObject lodJet
        ObjectTemplate.addTemplate JetComplex
        ObjectTemplate.addTemplate JetSimple
        ObjectTemplate.create Bundle JetComplex
        ObjectTemplate.addTemplate Jet_BodyWing
        ObjectTemplate.addTemplate Jet_FlapPitch
        ObjectTemplate.addTemplate Jet_BodyWingVertical
        ObjectTemplate.setRotation 0/0/-90
        ObjectTemplate.addTemplate Jet_Rudder
        ObjectTemplate.create SimpleObject JetSimple
        ObjectTemplate.create Wing Jet_BodyWing
        ObjectTemplate.wingLift 8
        ObjectTemplate.create Wing Jet_FlapPitch
        ObjectTemplate.minRotation 0/-17/0
        ObjectTemplate.maxRotation 0/17/0
        ObjectTemplate.inputToPitch c_PIPitch
        ObjectTemplate.wingLift 2
        ObjectTemplate.create Wing Jet_BodyWingVertical
        ObjectTemplate.wingLift 3
        ObjectTemplate.create Wing Jet_Rudder
        ObjectTemplate.minRotation 0/-20/0
        ObjectTemplate.maxRotation 0/20/0
        ObjectTemplate.inputToPitch c_PIYaw
        ObjectTemplate.wingLift 1.7
        ObjectTemplate.create Engine Jet_Engine
        ObjectTemplate.minRotation 0/0/-1000
        ObjectTemplate.maxRotation 0/0/5000
        ObjectTemplate.inputToRoll c_PIThrottle
        ObjectTemplate.engineType c_ETPlane
        ObjectTemplate.torque 100
        ObjectTemplate.differential 6.6
        ObjectTemplate.active Jet
        ObjectTemplate.mass 2500
        """.Replace("\r\n", "\n");

    // A Huey: collective, pitch and tail engines straight under the root.
    private const string Heli = """
        ObjectTemplate.create PlayerControlObject Heli
        ObjectTemplate.mass 7000
        ObjectTemplate.addTemplate HeliMain
        ObjectTemplate.addTemplate HeliTail
        ObjectTemplate.addTemplate HeliPitch
        ObjectTemplate.addTemplate HeliRoll
        ObjectTemplate.create Engine HeliMain
        ObjectTemplate.minRotation 0/0/-150
        ObjectTemplate.maxRotation 0/0/150
        ObjectTemplate.inputToRoll c_PIThrottle
        ObjectTemplate.engineType c_ETHelicopter
        ObjectTemplate.torque 180
        ObjectTemplate.create Engine HeliTail
        ObjectTemplate.minRotation 0/0/-100
        ObjectTemplate.maxRotation 0/0/100
        ObjectTemplate.inputToRoll c_PIYaw
        ObjectTemplate.engineType c_ETHelicopter
        ObjectTemplate.create Engine HeliPitch
        ObjectTemplate.minRotation 0/0/-50
        ObjectTemplate.maxRotation 0/0/50
        ObjectTemplate.inputToRoll c_PIPitch
        ObjectTemplate.engineType c_ETHelicopter
        ObjectTemplate.create Engine HeliRoll
        ObjectTemplate.minRotation 0/0/-50
        ObjectTemplate.maxRotation 0/0/50
        ObjectTemplate.inputToRoll c_PIRoll
        ObjectTemplate.engineType c_ETHelicopter
        """;

    // A BF1942 fighter: set-spelled, no fixed main wing - its lift is in the aileron pair.
    private const string Fighter = """
        ObjectTemplate.create PlayerControlObject Fighter
        ObjectTemplate.setMass 2500
        ObjectTemplate.addTemplate FighterEngine
        ObjectTemplate.addTemplate FighterAileronL
        ObjectTemplate.addTemplate FighterAileronR
        ObjectTemplate.addTemplate FighterElevator
        ObjectTemplate.addTemplate FighterBodyWingVertical
        ObjectTemplate.addTemplate FighterRudder
        ObjectTemplate.create Engine FighterEngine
        ObjectTemplate.setMinRotation -0.3/0/-3000
        ObjectTemplate.setMaxRotation 0.3/0/5000
        ObjectTemplate.setInputToRoll c_PIThrottle
        ObjectTemplate.setEngineType c_ETPlane
        ObjectTemplate.create Wing FighterAileronL
        ObjectTemplate.setMinRotation 0/-30/0
        ObjectTemplate.setMaxRotation 0/30/0
        ObjectTemplate.setInputToPitch c_PIRoll
        ObjectTemplate.setWingLift 2.4
        ObjectTemplate.create Wing FighterAileronR
        ObjectTemplate.setMinRotation 0/-30/0
        ObjectTemplate.setMaxRotation 0/30/0
        ObjectTemplate.setInputToPitch c_PIRoll
        ObjectTemplate.setWingLift 2.4
        ObjectTemplate.create Wing FighterElevator
        ObjectTemplate.setMinRotation 0/-10/0
        ObjectTemplate.setMaxRotation 0/20/0
        ObjectTemplate.setInputToPitch c_PIPitch
        ObjectTemplate.setWingLift 0.5
        ObjectTemplate.create Wing FighterBodyWingVertical
        ObjectTemplate.setWingLift 2
        ObjectTemplate.create Wing FighterRudder
        ObjectTemplate.setMinRotation 0/-15/0
        ObjectTemplate.setMaxRotation 0/15/0
        ObjectTemplate.setInputToPitch c_PIYaw
        ObjectTemplate.setWingLift 1.5
        """;

    private static ObjectTemplateIndex Index(params string[] scripts)
        => ObjectTemplateIndex.Build(scripts.Select((t, i) => ($"s{i}.con", t.Replace("\n", "\r\n"))));

    private static string Last(string text, string template, string cmd)
    {
        var idx = Index(text);
        return idx.Get(template)!.Lines.Last(l => l.Split(' ')[0].Equals("ObjectTemplate." + cmd, System.StringComparison.OrdinalIgnoreCase)).Split(' ', 2)[1];
    }

    [Fact]
    public void A_jet_gets_Ia_Drang_Lakes_lines_on_a_copy_and_the_stock_jet_is_left_alone()
    {
        var r = Flyby.Build(Index(Jet), "Jet", FlybySettings.For(FlybyKind.Plane), false)!;
        Assert.Equal(FlybyKind.Plane, r.Kind);
        Assert.StartsWith("rf_flyby_Jet_", r.CopyName);
        string h = r.CopyName[^6..];
        // Ia Drang Lake's MiG21, line for line: the throttle held at 5000, a rocket, torque 500, differential 58, lift 8 -> 1.
        Assert.Equal("0/0/5000", Last(r.Text, "Jet_Engine_fb" + h, "minRotation"));
        Assert.Equal("0/0/5000", Last(r.Text, "Jet_Engine_fb" + h, "maxRotation"));
        Assert.Equal("c_ETRocket", Last(r.Text, "Jet_Engine_fb" + h, "engineType"));
        Assert.Equal("500", Last(r.Text, "Jet_Engine_fb" + h, "torque"));
        Assert.Equal("58", Last(r.Text, "Jet_Engine_fb" + h, "differential"));
        Assert.Equal("1", Last(r.Text, "Jet_BodyWing_fb" + h, "wingLift"));
        // Copied: the root and every template on the way to the changed parts. Shared: everything else, by name.
        var made = Index(r.Text).Templates.Keys.ToHashSet();
        Assert.Equal(new[] { r.CopyName, "lodJet_fb" + h, "JetComplex_fb" + h, "Jet_BodyWing_fb" + h, "Jet_Engine_fb" + h }.ToHashSet(), made);
        Assert.Contains("ObjectTemplate.addTemplate Jet_FlapPitch\r\n", r.Text);
        Assert.Contains("ObjectTemplate.addTemplate JetSimple\r\n", r.Text);
        Assert.Contains("ObjectTemplate.addTemplate lodJet_fb" + h, r.Text);
        // The physics of the "active" block travels with the copy, and no "active" line names the stock jet.
        Assert.Equal("2500", Last(r.Text, r.CopyName, "mass"));
        Assert.DoesNotContain("ObjectTemplate.active", r.Text);
        // Straight: the rudder is left alone.
        Assert.DoesNotContain("Jet_Rudder_fb", r.Text);
    }

    [Fact]
    public void A_level_that_rewrites_the_stock_jet_does_not_change_its_copy()
    {
        // Ia Drang Lake's own lines, read after the mod's: the stock jet's engine a rocket, its wing cut to 1.
        const string level = "ObjectTemplate.active Jet_BodyWing\nObjectTemplate.wingLift 1\nObjectTemplate.active Jet_Engine\n"
                             + "ObjectTemplate.engineType c_ETRocket\nObjectTemplate.minRotation 0/0/5000";
        var idx = Index(Jet, level);
        var p = Flyby.Inspect(idx, "Jet");
        Assert.NotNull(p);                                       // still a plane
        Assert.Equal(8f, Assert.Single(p!.MainWings).Lift);      // the mod's lift, not the level's
        var r = Flyby.Build(idx, "Jet", FlybySettings.For(FlybyKind.Plane), false)!;
        Assert.Equal("1", Last(r.Text, "Jet_BodyWing_fb" + r.CopyName[^6..], "wingLift"));   // 8 x 0.125, cut once
    }

    [Fact]
    public void A_copy_is_not_destroyed_for_leaving_the_map_only_by_its_time_to_live()
    {
        // Every PlayerControlObject template defaults to 999999 damage for being empty outside the world (outside the
        // combat area or over deathMaterial): measured on the dedicated server, the copy died the moment it left the
        // playable ground and one spawned outside never flew; with 0 both flew on until the spawner's TimeToLive. BF1942
        // registers the same name with no "set" in front.
        foreach (var (idx, veh, kind, b42) in new[] { (Index(Jet), "Jet", FlybyKind.Plane, false), (Index(Heli), "Heli", FlybyKind.Helicopter, false),
                                                      (Index(Fighter), "Fighter", FlybyKind.Plane, true) })
        {
            var r = Flyby.Build(idx, veh, FlybySettings.For(kind), b42)!;
            Assert.Equal("0", Last(r.Text, r.CopyName, "damageForBeingOutSideWorld"));
            Assert.Single(ConLines.Split(r.Text), l => l.Contains("damageForBeingOutSideWorld"));   // the root only
        }
    }

    [Fact]
    public void The_copys_sound_scripts_still_load_the_originals_files()
    {
        // al_vietnas crashed loading in the game client (BfVietnam.exe+0x294c73, the template's sound precache): a
        // loadSoundScript is read from beside the .con that runs it, and the copy runs from <level>/<Mode>/, where the
        // engine's Sounds/F4EngineL.ssc is not - an empty sound, a null in its list. The dedicated server loads no
        // sounds, so the flyby tests there never showed it. The copy points back the way community maps do
        // (Crossroads, Dragon_Mountain: ../../../../objects/... from their Conquest folder).
        string jet = Jet.Replace("ObjectTemplate.engineType c_ETPlane",
            "ObjectTemplate.engineType c_ETPlane\nObjectTemplate.loadSoundScript Sounds/JetEngine.ssc\nObjectTemplate.loadSoundScript ..\\Common\\Sounds/Dive.ssc");
        const string level = "ObjectTemplate.active Jet_Engine\nObjectTemplate.loadSoundScript Sounds/LevelEngine.ssc";
        var idx = ObjectTemplateIndex.Build(new[]
        {
            ("objects/Vehicles/Air/Jet/Physics.con", jet.Replace("\n", "\r\n")),
            ("BfVietnam/levels/Lake/Conquest/Jet.con", level.Replace("\n", "\r\n")),
        });
        var r = Flyby.Build(idx, "Jet", FlybySettings.For(FlybyKind.Plane), false)!;
        var sounds = Index(r.Text).Get("Jet_Engine_fb" + r.CopyName[^6..])!.Lines
            .Where(l => l.StartsWith("ObjectTemplate.loadSoundScript", System.StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(new[]
        {
            "ObjectTemplate.loadSoundScript ../../../../objects/Vehicles/Air/Jet/Sounds/JetEngine.ssc",
            "ObjectTemplate.loadSoundScript ../../../../objects/Vehicles/Air/Common/Sounds/Dive.ssc",
            // A level's own line is read from beside the level's script.
            "ObjectTemplate.loadSoundScript ../../../../BfVietnam/levels/Lake/Conquest/Sounds/LevelEngine.ssc",
        }, sounds);

        // A level opened as a folder: its own files are named levels/<level>/..., the copy sits in its mode folder.
        Assert.Equal("../../Objects/Jet/Sounds/E.ssc", Flyby.SoundScriptFromCopy("levels/Lake/Objects/Jet/Objects.con", "Sounds/E.ssc"));
        Assert.Equal("@ROOT/Sound/e.ssc", Flyby.SoundScriptFromCopy("objects/Jet/Objects.con", "@ROOT/Sound/e.ssc"));

        // Where the original's script is not known the copy cannot point at its sound: silent, not a crash.
        var blind = Flyby.Build(ObjectTemplateIndex.Build(new[] { ("", jet.Replace("\n", "\r\n")) }), "Jet", FlybySettings.For(FlybyKind.Plane), false)!;
        Assert.DoesNotContain(ConLines.Split(blind.Text), l => l.Trim().StartsWith("ObjectTemplate.loadSoundScript", System.StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blind.Notes, n => n.Contains("Sounds/JetEngine.ssc"));
    }

    [Fact]
    public void A_turn_holds_the_rudder_and_thrust_scales_with_mass_over_the_engines()
    {
        var heavy = Jet.Replace("ObjectTemplate.mass 2500", "ObjectTemplate.mass 25000")
                       .Replace("ObjectTemplate.addTemplate Jet_Engine\n", "ObjectTemplate.addTemplate Jet_Engine\nObjectTemplate.addTemplate Jet_Engine2\n")
                       + "\nObjectTemplate.create Engine Jet_Engine2\nObjectTemplate.maxRotation 0/0/8000\nObjectTemplate.inputToRoll c_PIThrottle\nObjectTemplate.engineType c_ETPlane";
        var r = Flyby.Build(Index(heavy), "Jet", new FlybySettings(Thrust: 2f, Lift: 0.25f, Turn: -0.5f), false)!;
        string h = r.CopyName[^6..];
        Assert.Equal("580", Last(r.Text, "Jet_Engine_fb" + h, "differential"));    // 58 x 10 (mass) x 2 (thrust) / 2 engines
        Assert.Equal("580", Last(r.Text, "Jet_Engine2_fb" + h, "differential"));
        Assert.Equal("2", Last(r.Text, "Jet_BodyWing_fb" + h, "wingLift"));
        // Half of 20, to the left. Measured on the server: a POSITIVE rudder rotation turns the MiG21 left, so a left
        // turn (Turn below zero) holds it positive.
        Assert.Equal("0/10/0", Last(r.Text, "Jet_Rudder_fb" + h, "minRotation"));
        Assert.Equal("0/10/0", Last(r.Text, "Jet_Rudder_fb" + h, "maxRotation"));
    }

    [Fact]
    public void A_helicopter_rotor_becomes_a_rocket_that_holds_its_weight_up_through_the_tilt()
    {
        // Measured on the dedicated server: with nobody aboard a rotor engine does not run, a rocket does.
        var heli = Heli;
        var r = Flyby.Build(Index(heli), "Heli", new FlybySettings(Lift: 1f, NoseDown: 15f), false)!;
        Assert.Equal(FlybyKind.Helicopter, r.Kind);
        string h = r.CopyName[^6..];
        Assert.Equal("c_ETRocket", Last(r.Text, "HeliMain_fb" + h, "engineType"));
        Assert.Equal("0/0/5000", Last(r.Text, "HeliMain_fb" + h, "minRotation"));
        // 7000 kg x 9.81 / cos 15 deg / (5.4 N per unit x torque 500) = 26.33
        Assert.Equal("26.33", Last(r.Text, "HeliMain_fb" + h, "differential")[..5]);
        Assert.DoesNotContain("HeliPitch_fb", r.Text);   // the cyclic does nothing with nobody aboard: the tilt is the spawn's
        Assert.DoesNotContain("HeliTail_fb", r.Text);    // straight: no tail rocket
        Assert.Equal(15f, Flyby.SpawnPitch(FlybyKind.Helicopter, new FlybySettings(NoseDown: 15f)));
        Assert.Null(Flyby.SpawnPitch(FlybyKind.Plane, new FlybySettings()));
        // A dummy rotor (torque 0) is not a rotor engine.
        Assert.Single(Flyby.Inspect(Index(heli + "\nObjectTemplate.active Heli\nObjectTemplate.addTemplate HeliDummy\nObjectTemplate.create Engine HeliDummy\nObjectTemplate.inputToRoll c_PIThrottle\nObjectTemplate.engineType c_ETHelicopter\nObjectTemplate.torque 0"), "Heli")!.Engines);
    }

    [Fact]
    public void A_BF1942_fighter_is_set_spelled_and_cuts_its_aileron_pair()
    {
        var p = Flyby.Inspect(Index(Fighter), "Fighter")!;
        Assert.Equal(new[] { "FighterAileronL", "FighterAileronR" }, p.MainWings.Select(w => w.Name).ToArray());
        Assert.Equal("FighterRudder", Assert.Single(p.Rudders).Name);
        var r = Flyby.Build(Index(Fighter), "Fighter", FlybySettings.For(FlybyKind.Plane), true)!;
        string h = r.CopyName[^6..];
        Assert.Contains("ObjectTemplate.setEngineType c_ETRocket", r.Text);
        Assert.Contains("ObjectTemplate.setMinRotation 0/0/5000", r.Text);
        Assert.Equal("0.3", Last(r.Text, "FighterAileronL_fb" + h, "setWingLift"));
        Assert.DoesNotContain("FighterElevator_fb", r.Text);
        Assert.DoesNotContain("ObjectTemplate.engineType", r.Text);
    }

    [Fact]
    public void Only_planes_and_helicopters_fly_and_the_manifest_reads_back()
    {
        var idx = Index(Jet, Heli, "ObjectTemplate.create PlayerControlObject Tank\nObjectTemplate.addTemplate TankEngine\nObjectTemplate.create Engine TankEngine\nObjectTemplate.inputToRoll c_PIThrottle\nObjectTemplate.engineType c_ETCar");
        Assert.Equal(new[] { ("Jet", FlybyKind.Plane), ("Heli", FlybyKind.Helicopter) }, Flyby.FlyableVehicles(idx).ToArray());
        Assert.Null(Flyby.Build(idx, "Tank", new FlybySettings(), false));
        var s = new FlybySettings(1.5f, 0.2f, 0.3f, 0f);
        var r = Flyby.Build(idx, "Jet", s, false)!;
        Assert.Equal(r.CopyName, Flyby.CopyName("Jet", s with { }));
        Assert.NotEqual(r.CopyName, Flyby.CopyName("Jet", s with { Turn = 0f }));
        var m = Flyby.ReadManifest(r.Marker + "\r\n" + r.Text);
        Assert.Equal(("Jet", s), m[r.CopyName]);
        // A copy of a copy is not offered.
        idx.Add(r.Text);
        Assert.DoesNotContain(Flyby.FlyableVehicles(idx), f => Flyby.IsFlyby(f.Vehicle));
    }

    [Fact]
    public void The_save_puts_the_copy_ahead_of_the_spawner_with_its_own_timing_and_drops_unused_copies()
    {
        var r = Flyby.Build(Index(Jet), "Jet", FlybySettings.For(FlybyKind.Plane), false)!;
        var spawn = Flyby.AsFlyby(new VehicleSpawnDef("flyby_1", new Vec3(10, 60, 10), new Vec3(225, -17, 0), "x", 0, Team: 1), r.CopyName);
        var existing = new[] { "rem retail spawners", "ObjectTemplate.create ObjectSpawner tanksp", "ObjectTemplate.setObjectTemplate 1 Tank" };
        var text = GameplayWriter.AppendMissingSpawnerTemplates(existing, new[] { spawn });
        text = TeamVehicleCopy.AppendAdditions(text, new[] { r.Addition }, "ObjectSpawnTemplates.con");
        int copyAt = text.IndexOf("ObjectTemplate.create PlayerControlObject " + r.CopyName, System.StringComparison.Ordinal);
        int spawnerAt = text.IndexOf("ObjectTemplate.create ObjectSpawner flyby_1", System.StringComparison.Ordinal);
        Assert.True(copyAt >= 0 && spawnerAt > copyAt, "the copy is defined before the spawner names it");
        Assert.StartsWith(r.Marker, text);
        Assert.Contains("ObjectTemplate.MinSpawnDelay 50\r\nObjectTemplate.MaxSpawnDelay 60\r\n", text);
        Assert.Contains("ObjectTemplate.TimeToLive 45\r\nObjectTemplate.Distance 40\r\n", text);
        Assert.Contains("ObjectTemplate.teamOnVehicle 0", text);
        // Once only.
        Assert.Equal(text, TeamVehicleCopy.AppendAdditions(text, new[] { r.Addition }, "ObjectSpawnTemplates.con"));

        // A copy no spawner spawns any more is not saved.
        var ed = new EditableGameplay(GameplayObjects.Empty);
        ed.VehicleSpawns.Add(spawn);
        ed.Additions.Add(r.Addition);
        var stale = Flyby.Build(Index(Jet), "Jet", new FlybySettings(Thrust: 2f), false)!;
        ed.Additions.Add(stale.Addition);
        ed.Additions.Add(new GameplayAddition("ObjectSpawnTemplates.con", TeamVehicleCopy.MarkerFor("Ship_T1"), "x"));
        var saved = ed.ToImmutable().Additions.Select(a => a.Marker).ToList();
        Assert.Contains(r.Marker, saved);
        Assert.DoesNotContain(stale.Marker, saved);
        Assert.Contains(TeamVehicleCopy.MarkerFor("Ship_T1"), saved);
    }

    [Fact]
    public void The_measured_flight_goes_along_the_heading_and_a_positive_turn_bends_it_right()
    {
        var mig = FlybyPresets.For("MiG21", FlybyKind.Plane);
        Assert.True(mig.Flight.Measured);
        Assert.Equal(-17.33f, mig.StartPitch);                         // Ia Drang Lake's 17 deg nose up
        // Straight, heading east (90): after 10 s it is ~1.2 km east, still on its line.
        var east = FlybyPresets.Predict(mig.Flight, 0f, 100, 100, 100, 90f, 10f);
        var end = east[^1];
        Assert.InRange(end.X - 100, 1100, 1400);
        Assert.InRange(MathF.Abs(end.Z - 100), 0, 1);
        // Heading north, a right turn bends it east (+X), a left one west.
        var right = FlybyPresets.Predict(mig.Flight, 0.5f, 0, 100, 0, 0f, 10f)[^1];
        var left = FlybyPresets.Predict(mig.Flight, -0.5f, 0, 100, 0, 0f, 10f)[^1];
        Assert.True(right.X > 200 && left.X < -200);
        // A turn sinks it (measured: the harder, the faster).
        Assert.True(right.Y < FlybyPresets.Predict(mig.Flight, 0f, 0, 100, 0, 0f, 10f)[^1].Y);
        // The rudder that bends its path through a point on that right-hand curve is found again.
        var target = FlybyPresets.Predict(mig.Flight, 0.4f, 0, 100, 0, 0f, 12f)[^1];
        var (turn, miss) = FlybyPresets.TurnToward(mig.Flight, 0, 100, 0, 0f, target.X, target.Z, 20f);
        Assert.InRange(turn, 0.35f, 0.45f);
        Assert.True(miss < 30f);
        // A helicopter flies straight whatever it is asked: its tail cannot turn it.
        var huey = FlybyPresets.For("UH1Transport", FlybyKind.Helicopter);
        Assert.Equal(0f, FlybyPresets.TurnToward(huey.Flight, 0, 100, 0, 0f, 300, 300, 30f).Turn);
        // Something not measured falls back to its kind's preset and says so.
        Assert.False(FlybyPresets.For("SomeModPlane", FlybyKind.Plane).Flight.Measured);
    }

    [Fact]
    public void The_flight_follows_the_settings_and_says_when_it_is_an_estimate()
    {
        var mig = FlybyPresets.For("MiG21", FlybyKind.Plane);
        var asMeasured = FlybyPresets.ModelFor("MiG21", FlybyKind.Plane, mig.Settings, out bool est0);
        Assert.False(est0);
        Assert.Equal(mig.Flight, asMeasured);
        // More thrust: faster, and it gets going sooner - its path after 10 s is longer.
        var hot = FlybyPresets.ModelFor("MiG21", FlybyKind.Plane, mig.Settings with { Thrust = 2f }, out bool est1);
        Assert.True(est1);
        Assert.True(hot.Speed > mig.Flight.Speed && hot.SpeedTime < mig.Flight.SpeedTime);
        float Reach(FlybyPresets.Model m) => FlybyPresets.Predict(m, 0f, 0, 500, 0, 0f, 10f)[^1].Z;
        Assert.True(Reach(hot) > Reach(mig.Flight) + 100f);
        // More wing lift: it climbs; less: it sinks.
        Assert.True(FlybyPresets.ModelFor("MiG21", FlybyKind.Plane, mig.Settings with { Lift = 0.25f }, out _).Climb > 10f);
        Assert.True(FlybyPresets.ModelFor("MiG21", FlybyKind.Plane, mig.Settings with { Lift = 0.06f }, out _).Climb < -10f);
        // A helicopter tilted further: faster and sinking more (measured about 0.74 m/s a degree).
        var huey = FlybyPresets.For("UH1Transport", FlybyKind.Helicopter);
        var steep = FlybyPresets.ModelFor("UH1Transport", FlybyKind.Helicopter, huey.Settings with { NoseDown = 15f }, out bool est2);
        Assert.True(est2);
        Assert.True(steep.Speed > huey.Flight.Speed);
        Assert.Equal(huey.Flight.Climb - 0.74f * (15f - huey.Settings.NoseDown), steep.Climb, 3);
    }

    [Fact]
    public void A_display_copy_keeps_what_shows_and_drops_gear_seats_and_physics()
    {
        var jet = Jet + "\nObjectTemplate.active JetComplex\nObjectTemplate.addTemplate Jet_Gear\nObjectTemplate.setPosition 0/-1/2\n"
                      + "ObjectTemplate.addTemplate Jet_Seat\nObjectTemplate.create LandingGear Jet_Gear\nObjectTemplate.geometry gear_m1\n"
                      + "ObjectTemplate.create SeatObject Jet_Seat\nObjectTemplate.active JetSimple\nObjectTemplate.geometry jet_lod_m1\n"
                      + "ObjectTemplate.active Jet_Rudder\nObjectTemplate.geometry rudder_m1\nObjectTemplate.active Jet_BodyWingVertical\nObjectTemplate.geometry fin_m1";
        var text = Flyby.DisplayCopy(Index(jet), "Jet", false)!;
        var idx = Index(text);
        Assert.Equal("rfshow_Jet", Flyby.DisplayName("Jet"));
        Assert.NotNull(idx.Get("rfshow_Jet"));
        Assert.Equal("rudder_m1", idx.Get("Jet_Rudder_rfs")!.Lines.First(l => l.StartsWith("ObjectTemplate.geometry")).Split(' ')[1]);
        Assert.Contains("ObjectTemplate.setRotation 0/0/-90", text);           // the fin keeps where it sits
        Assert.DoesNotContain("gear_m1", text);                               // gear up in flight
        Assert.DoesNotContain("Jet_Seat", text);
        Assert.DoesNotContain("jet_lod_m1", text);                            // only the first, nearest look of a LodObject
        Assert.DoesNotContain("Engine", text);                                // nothing of it moves or pushes
        Assert.All(idx.Templates.Values, t => Assert.Contains("ObjectTemplate.hasCollisionPhysics 0", t.Lines));
        Assert.All(idx.Templates.Values, t => Assert.True(t.Type is "Bundle" or "SimpleObject"));
    }

    [Fact]
    public void An_orbit_carrying_an_aircraft_reads_back_and_writes_its_display_copy_with_it()
    {
        var s = new AnimSettings(AnimPreset.Orbit, Speed: -1f, Height: 200f, Period: 90f, Lean: 25f, Radius: 1200f);
        var w = ObjectAnimation.WrapperName("rfshow_Jet", s);
        var file = ObjectAnimation.ScriptFile(new Dictionary<string, (string, AnimSettings)> { [w] = ("rfshow_Jet", s) }, false, "rem display\r\n");
        var back = ObjectAnimation.ReadManifest(file)[w];
        Assert.Equal("rfshow_Jet", back.Child);
        Assert.Equal(s, back.Settings with { Collision = s.Collision });
        Assert.Contains("rem display", file);
        Assert.Contains("ObjectTemplate.setRotation 0/0/25", file);        // anticlockwise: faces +Z, left wing (inner) down
        Assert.Contains("ObjectTemplate.continousRotationSpeed -4/0/0", file);
    }

    [Fact]
    public void A_new_ordinary_spawner_keeps_writing_what_it_always_wrote()
    {
        var v = new VehicleSpawnDef("Spawner", new Vec3(0, 0, 0), new Vec3(0, 0, 0), "M151", 1);
        var text = GameplayWriter.AppendMissingSpawnerTemplates(new string[0], new[] { v });
        Assert.Contains("ObjectTemplate.SpawnDelay 20\r\nObjectTemplate.SpawnDelayAtStart 0\r\nObjectTemplate.TimeToLive 120\r\nObjectTemplate.Distance 200\r\n", text);
        Assert.DoesNotContain("teamOnVehicle", text);
        Assert.DoesNotContain("DamageWhenLost", text);
        // An edited one is written as edited, the first time.
        var edited = GameplayWriter.AppendMissingSpawnerTemplates(new string[0], new[] { v with { MinSpawnDelay = 30, MaxSpawnDelay = 45, TimeToLive = 60 } });
        Assert.Contains("ObjectTemplate.MinSpawnDelay 30\r\nObjectTemplate.MaxSpawnDelay 45\r\n", edited);
        Assert.Contains("ObjectTemplate.TimeToLive 60", edited);
    }
}
