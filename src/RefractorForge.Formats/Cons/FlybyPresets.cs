using System;
using System.Collections.Generic;
using System.Linq;

namespace RefractorForge.Formats.Con;

/// <summary>
/// How each vehicle flies a flyby, MEASURED: the editor's settings for it and a small flight model fitted to its
/// path, read out of the BfVietnam dedicated server's memory while it flew (lightcal flytrace, 2026-12-01, on
/// calibration copies of Ia Drang Lake). Each aircraft spawned at rest 150 m up, in bounds, at round start.
/// <para>What the measurements showed, which the presets are built around:</para>
/// <list type="bullet">
/// <item>A plane flies where it is spawned IN BOUNDS (not past the combat area, not over deathMaterial): out of bounds
/// the game only starts its engine at round start, and every later pass falls out of the sky.</item>
/// <item>Cutting only the main wing (Ia Drang Lake's way) suits the MiG21 started 17 deg nose up; most others need
/// every horizontal surface cut alike (it keeps the plane's own pitch balance) and a start pitch of their own - the
/// F-4 and the AC-47 pitch up hard and start nose DOWN.</item>
/// <item>Every plane first sinks 20-60 m while it gets up to speed (it spawns at rest), then levels and swings gently
/// up and down - spawn it 60 m or more above anything in its way.</item>
/// <item>The rudder turns it steadily; the harder the turn, the faster it sinks.</item>
/// <item>A helicopter's lift comes from its own flight model once its rotor runs: the rocket's torque, differential
/// and rotation change nothing. Its tilt decides it: about 8-10 deg nose down holds its height at 20-26 m/s; more
/// sinks. Its tail cannot be made to turn it reliably.</item>
/// </list>
/// </summary>
public static class FlybyPresets
{
    /// <summary>A vehicle's flight, fitted: it reaches <see cref="Speed"/> (m/s) with time constant
    /// <see cref="SpeedTime"/>; climbs (or sinks, below zero) <see cref="Climb"/> m/s on average after an initial drop of
    /// <see cref="Drop"/> m while it gets going; turns <see cref="TurnRate"/> deg/s per unit of Turn and sinks
    /// <see cref="TurnSink"/> m/s more per unit of Turn.</summary>
    public sealed record Model(float Speed, float SpeedTime, float Climb, float Drop, float TurnRate, float TurnSink, bool Measured);

    /// <summary>A vehicle's preset: the settings the editor starts it with, its start pitch (negative = nose up, as
    /// spawn rotations are written), and its fitted flight.</summary>
    public sealed record Preset(string Vehicle, FlybySettings Settings, float StartPitch, Model Flight, string Note);

    private static readonly Dictionary<string, Preset> ByVehicle = new(StringComparer.OrdinalIgnoreCase)
    {
        // Planes. Speeds at 1 / 3 / 5 s and the vertical swing are from the traces; turn rates from rudder 0.3 - 1.
        ["MiG21"] = new("MiG21", new FlybySettings(1f, 0.125f), -17.33f,
            new Model(140f, 1.3f, 0f, 15f, 23f, 14f, true), "Ia Drang Lake's own recipe: level for about 8 s, then it climbs."),
        ["Mig17"] = new("Mig17", new FlybySettings(1f, 0.45f, AllWings: true), -5f,
            new Model(146f, 1.2f, 0f, 20f, 27f, 0f, true), "Close to level."),
        ["F4Phantom"] = new("F4Phantom", new FlybySettings(1f, 0.1f, AllWings: true), 10f,
            new Model(150f, 0.9f, 2f, 25f, 30f, -20f, true), "Pitches up hard: starts 10 deg nose down."),
        ["A1Skyraider"] = new("A1Skyraider", new FlybySettings(1f, 0.38f, AllWings: true), 0f,
            new Model(126f, 1.6f, 0f, 55f, 40f, 30f, true), "Drops about 55 m getting going, then level."),
        ["A1Skyraider_Alt"] = new("A1Skyraider_Alt", new FlybySettings(1f, 0.35f, AllWings: true), 0f,
            new Model(126f, 1.6f, 0f, 60f, 40f, 30f, true), "Drops about 60 m getting going, then level."),
        ["Corsair"] = new("Corsair", new FlybySettings(1f, 0.3f, AllWings: true), -5f,
            new Model(160f, 1.2f, 0f, 30f, 30f, 15f, false), "Swings about 25 m up and down."),
        ["AC-47"] = new("AC-47", new FlybySettings(0.25f, 0.1f, AllWings: true), 15f,
            new Model(150f, 1.3f, 0f, 60f, 20f, 15f, false), "Swings about 40 m up and down; starts 15 deg nose down."),
        // Helicopters: tilt is the setting (NoseDown); the speed is reached slowly.
        ["UH1Transport"] = new("UH1Transport", new FlybySettings(1f, 1f, 0f, 9f), 9f,
            new Model(28f, 10f, -1.5f, 0f, 0f, 0f, true), "About 20 m/s after 12 s, holding its height."),
        ["UH1Assault"] = new("UH1Assault", new FlybySettings(1f, 1f, 0f, 9f), 9f,
            new Model(28f, 10f, -1.5f, 0f, 0f, 0f, false), "As the transport Huey."),
        ["Cobra"] = new("Cobra", new FlybySettings(1f, 1f, 0f, 10f), 10f,
            new Model(32f, 9f, -2f, 0f, 0f, 0f, true), "About 24 m/s after 12 s, sinking slowly."),
        ["Mi8"] = new("Mi8", new FlybySettings(1f, 1f, 0f, 10f), 10f,
            new Model(27f, 10f, -1f, 0f, 0f, 0f, true), "About 20 m/s after 12 s, holding its height."),
        ["Mi8Cargo"] = new("Mi8Cargo", new FlybySettings(1f, 1f, 0f, 10f), 10f,
            new Model(27f, 10f, -1f, 0f, 0f, 0f, false), "As the Mi-8."),
        ["OH-6"] = new("OH-6", new FlybySettings(1f, 1f, 0f, 9f), 9f,
            new Model(34f, 9f, -2f, 0f, 0f, 0f, true), "About 26 m/s after 12 s, sinking slowly."),
        ["KA-25"] = new("KA-25", new FlybySettings(1f, 1f, 0f, 10f), 10f,
            new Model(28f, 10f, -1.5f, 0f, 0f, 0f, false), "Not measured: taken as the Mi-8."),
        ["Chinook"] = new("Chinook", new FlybySettings(1f, 1f, 0f, 20f), 20f,
            new Model(15f, 12f, 1f, 0f, 0f, 0f, false), "Climbs and creeps forward at 10 deg; 20 deg not measured yet."),
    };

    /// <summary>The preset for a vehicle: its measured one, else the generic one for its kind (unmeasured).</summary>
    public static Preset For(string vehicle, FlybyKind kind)
    {
        if (ByVehicle.TryGetValue(vehicle, out var p)) return p;
        return kind == FlybyKind.Helicopter
            ? new Preset(vehicle, FlybySettings.For(kind), 10f, new Model(26f, 10f, -1.5f, 0f, 0f, 0f, false), "Not measured: taken as a Huey.")
            : new Preset(vehicle, FlybySettings.For(kind), -17.33f, new Model(140f, 1.3f, 0f, 20f, 23f, 14f, false), "Not measured: Ia Drang Lake's MiG21 recipe.");
    }

    public static bool IsMeasured(string vehicle) => ByVehicle.TryGetValue(vehicle, out var p) && p.Flight.Measured;

    /// <summary>
    /// The flight for these settings: the preset's measured flight, scaled for whatever differs from the preset's own
    /// settings by what the calibration runs showed - an estimate (<paramref name="estimated"/>) whenever they differ.
    /// <list type="bullet">
    /// <item>Thrust: speed goes as about its fourth root (the AC-47 at 0.15 / 0.25 / 1: about 139 / 152 / 215 m/s) and it
    /// gets going faster.</item>
    /// <item>Wing lift: about 45 m/s more climb for each doubling's worth of lift (the A-1 at 0.25 / 0.35 / 0.5 sank 18,
    /// held, and climbed 15 m/s five seconds in).</item>
    /// <item>A helicopter's tilt: faster as the root of its tangent, and about 0.74 m/s more sink for every degree
    /// (8 deg: -1.4, 15: -6.5, 25: -14 m/s).</item>
    /// </list>
    /// </summary>
    public static Model ModelFor(string vehicle, FlybyKind kind, FlybySettings s, out bool estimated)
    {
        var p = For(vehicle, kind);
        var m = p.Flight;
        var b = p.Settings;
        estimated = !m.Measured;
        if (kind == FlybyKind.Plane)
        {
            float tr = Math.Max(0.02f, s.Thrust) / Math.Max(0.02f, b.Thrust);
            float lr = b.Lift > 0 ? Math.Max(0f, s.Lift) / b.Lift : 1f;
            if (MathF.Abs(tr - 1f) > 1e-3f || MathF.Abs(lr - 1f) > 1e-3f || s.AllWings != b.AllWings) estimated = true;
            m = m with
            {
                Speed = m.Speed * MathF.Pow(tr, 0.25f),
                SpeedTime = m.SpeedTime / MathF.Sqrt(tr),
                Climb = m.Climb + Math.Clamp(45f * (lr - 1f), -60f, 60f),
            };
        }
        else
        {
            float d = s.NoseDown - b.NoseDown;
            if (MathF.Abs(d) > 0.01f) estimated = true;
            float deg = MathF.PI / 180f;
            float tanR = MathF.Tan(Math.Clamp(s.NoseDown, 1f, 60f) * deg) / MathF.Tan(Math.Clamp(b.NoseDown, 1f, 60f) * deg);
            m = m with { Speed = m.Speed * MathF.Sqrt(Math.Max(0.05f, tanR)), Climb = m.Climb - 0.74f * d };
        }
        return m;
    }

    /// <summary>
    /// Where a flyby goes, from its spawner (position, yaw in degrees clockwise from north) and turn: points every
    /// <paramref name="step"/> seconds for <paramref name="seconds"/>. It is the fitted model, not a simulation - a
    /// plane's slow swing up and down is not in it - so it shows the line it takes, not every metre of height.
    /// </summary>
    public static List<(float T, float X, float Y, float Z)> Predict(Model m, float turn, float x, float y, float z, float yawDeg,
                                                                      float seconds, float step = 0.5f)
    {
        var pts = new List<(float, float, float, float)> { (0f, x, y, z) };
        float hdg = yawDeg * MathF.PI / 180f;
        float px = x, py = y, pz = z;
        float rate = turn * m.TurnRate * MathF.PI / 180f;
        float climb = m.Climb - MathF.Abs(turn) * m.TurnSink;
        for (float t = step; t <= seconds + 1e-3f; t += step)
        {
            float tm = t - step * 0.5f;
            float v = m.Speed * (1f - MathF.Exp(-tm / MathF.Max(0.1f, m.SpeedTime)));
            // The turn builds up with the speed (a rudder turns a plane at rest hardly at all).
            hdg += rate * (v / MathF.Max(1f, m.Speed)) * step;
            px += MathF.Sin(hdg) * v * step;
            pz += MathF.Cos(hdg) * v * step;
            // The initial drop happens while it gets going (the first ~3 time constants), the steady climb after.
            float dropRate = m.Drop / MathF.Max(0.1f, 3f * m.SpeedTime);
            py += (tm < 3f * m.SpeedTime ? -dropRate : 0f) * step + climb * step;
            pts.Add((t, px, py, pz));
        }
        return pts;
    }

    /// <summary>The turn (-1 .. 1, positive right) whose path from this spawner passes nearest a point, and how near:
    /// straight, and the rudder in steps of 0.05 each way, searched over the path's first <paramref name="seconds"/>.</summary>
    public static (float Turn, float Miss) TurnToward(Model m, float x, float y, float z, float yawDeg, float tx, float tz, float seconds)
    {
        float bestTurn = 0f, bestMiss = float.MaxValue;
        bool canTurn = m.TurnRate > 0f;
        for (int i = -20; i <= 20; i++)
        {
            float turn = i * 0.05f;
            if (!canTurn && i != 0) continue;
            float miss = Predict(m, turn, x, y, z, yawDeg, seconds, 0.25f)
                .Min(p => MathF.Sqrt((p.X - tx) * (p.X - tx) + (p.Z - tz) * (p.Z - tz)));
            if (miss < bestMiss - 0.01f || (MathF.Abs(miss - bestMiss) < 0.01f && MathF.Abs(turn) < MathF.Abs(bestTurn)))
            { bestMiss = miss; bestTurn = turn; }
        }
        return (bestTurn, bestMiss);
    }
}
