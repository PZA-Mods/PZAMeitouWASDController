// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Strafe (2026-12-06; player request MM-0211: "left, right, and backwards movement without having to turn the character all the
// way around"; the strafe design of 2026-12-06, the user's pick: the game's combat footwork now, Motion Lab clips later,
// sideways and back capped at jog). The pure rules, no game attached (StrafeSystem, the check and the fuzzer use them):
// - Hold: when the push is more than OnDeg off the camera's forward the character keeps facing the camera; it lets go below OffDeg
//   (hysteresis), and keeps facing through a short Grace after the push ends while it still moves (no turn-round while it slows down).
// - Facing: the character yaw that looks the way the camera looks (Meitou's yaw faces (sin, cos) on X / Z; WASD's forward is (-sin, -cos) of
//   the camera's yaw, Driver.Steer).
// - Frame: the velocity in the facing's frame, Meitou's own maths (AnimationSystem.StrafeAlongFacing): forward along the facing (negative backs
//   off), side to the right; the speed is first cut to what the step really moved (AnimationSystem.CappedToMoved).
// - Step: the side-stepping state, Meitou's AnimationSystem.Strafe with fixed ratios (the game rolls them per fighter) and a shorter hold, so a
//   push from the side to the back answers within a quarter second.
using System.Numerics;

namespace PZA.WASDControl.Meitou;

public static class StrafeRules
{
    /// <summary>The setting's choices: Off (default), Shoulder view (over the shoulder and first person), Always (also the game's camera).</summary>
    public const string Off = "Off", Shoulder = "Shoulder view", Always = "Always";

    /// <summary>The push angle off the camera's forward, degrees, past which the facing is held, and under which a held facing lets go.</summary>
    public const float OnDeg = 50, OffDeg = 40;

    /// <summary>Seconds the facing stays held after the push ends while the character still moves faster than StopSpeed.</summary>
    public const float Grace = 0.6f;

    /// <summary>Under this speed (world units a second) a let-go push ends the hold at once.</summary>
    public const float StopSpeed = 1f;

    /// <summary>The side-stepping state starts when |side| > StartRatio x |forward| and stops when |forward| > StopRatio x |side|
    /// (Meitou's roll is 1.5..4.5 and 1.5..3.5; fixed mid values here).</summary>
    public const float StartRatio = 2.5f, StopRatio = 2f;

    /// <summary>Seconds the side-stepping state holds after it flips (Meitou: AnimationSystem.StrafeHoldSeconds, 1).</summary>
    public const float FlipHold = 0.25f;

    /// <summary>The forward speed's smoothing time, seconds (Meitou smooths over 8 frames of 60 fps).</summary>
    public const float SmoothTime = 0.12f;

    /// <summary>Whether strafing may run in <paramref name="view"/> with the setting <paramref name="mode"/> (an unknown choice is Off).</summary>
    public static bool Allowed(string? mode, View view) => mode switch
    {
        Shoulder => view is View.Shoulder or View.First,
        Always => view is View.Normal or View.Shoulder or View.First,
        _ => false,
    };

    /// <summary>The push's angle off the camera's forward, radians, -pi..pi (positive to the right); NaN for a NaN push. <paramref
    /// name="intent"/> is X right, Y forward (Driver's s_intent).</summary>
    public static float PushAngle(Vector2 intent) => MathF.Atan2(intent.X, intent.Y);

    /// <summary>The hold between ticks: on, and the grace left.</summary>
    public readonly record struct Hold(bool On, float GraceLeft);

    /// <summary>
    /// The next hold. <paramref name="allowed"/>: the setting and the view (Allowed); <paramref name="eligible"/>: a steered character on its
    /// feet, not fighting, jumping, gliding, flying or aboard; <paramref name="speed"/>: its ground speed now; <paramref name="dt"/>: seconds since
    /// the last call.
    /// </summary>
    public static Hold Next(Hold was, Vector2 intent, bool allowed, bool eligible, float speed, float dt)
    {
        if (!allowed || !eligible || !float.IsFinite(intent.X) || !float.IsFinite(intent.Y)) return default;
        if (!float.IsFinite(dt) || dt < 0) dt = 0;

        if (intent.LengthSquared() < 1e-4f)
        {
            // let go: keep facing the camera while it slows down, so a back step does not turn round as it stops
            if (!was.On || !(speed > StopSpeed) || !(was.GraceLeft > 0)) return default;
            float left = was.GraceLeft - dt;
            return left > 0 ? new Hold(true, left) : default;
        }

        float deg = MathF.Abs(PushAngle(intent)) * (180f / MathF.PI);
        bool on = deg > (was.On ? OffDeg : OnDeg);
        return on ? new Hold(true, Grace) : default;
    }

    /// <summary>
    /// Next with the carbine's aim (CarbineLink.AimHold): while <paramref name="aiming"/> and <paramref name="eligible"/> the facing is held
    /// on the camera at any push, standing too, whatever the setting allows; otherwise Next.
    /// </summary>
    public static Hold NextAiming(Hold was, Vector2 intent, bool allowed, bool aiming, bool eligible, float speed, float dt) =>
        aiming && eligible ? new Hold(true, Grace) : Next(was, intent, allowed, eligible, speed, dt);

    /// <summary>The wrapped angle -pi..pi.</summary>
    public static float Wrap(float a) => float.IsFinite(a) ? MathF.IEEERemainder(a, MathF.Tau) : 0;

    /// <summary>The character yaw that looks along the camera's forward, for the steering's camera yaw <paramref name="steerYaw"/> (the camera's
    /// yaw less the look-back, Driver.Steer: forward = (-sin, -cos)).</summary>
    public static float Facing(float steerYaw) => Wrap(steerYaw + MathF.PI);

    /// <summary>The velocity cut to what the step really moved (Meitou's AnimationSystem.CappedToMoved): a walker held by a wall keeps its
    /// commanded velocity, which is taken no faster than it moved.</summary>
    public static Vector3 CappedToMoved(Vector3 velocity, Vector3 from, Vector3 to, float dt)
    {
        float commanded = velocity.Length();
        if (!(commanded > 0) || !float.IsFinite(commanded) || !(dt > 0)) return float.IsFinite(commanded) ? velocity : Vector3.Zero;

        float moved = MathF.Sqrt((to.X - from.X) * (to.X - from.X) + (to.Z - from.Z) * (to.Z - from.Z)) / dt;
        if (!float.IsFinite(moved)) return velocity;
        return moved < commanded ? velocity * (moved / commanded) : velocity;
    }

    /// <summary>The velocity in the facing <paramref name="yaw"/>'s frame (Meitou's StrafeAlongFacing): forward along it (negative backs off),
    /// side to the right.</summary>
    public static (float Forward, float Side) Frame(Vector3 v, float yaw)
    {
        float sin = MathF.Sin(yaw), cos = MathF.Cos(yaw);
        float forward = v.X * sin + v.Z * cos, side = v.Z * sin - v.X * cos;
        return float.IsFinite(forward) && float.IsFinite(side) ? (forward, side) : (0, 0);
    }

    /// <summary>The side-stepping state between ticks (CharacterAnimation.Strafing and StrafeTimer).</summary>
    public readonly record struct StepState(bool Strafing, float Timer);

    /// <summary>
    /// One step of the side-stepping state (Meitou's AnimationSystem.Strafe): it starts when |side| > <paramref name="on"/> x |forward| and stops
    /// when |forward| > <paramref name="off"/> x |side|, at most once per <paramref name="hold"/> seconds; <paramref name="strafeSpeed"/> is the
    /// side speed the side-step clip plays at (0 while not strafing, and while it walks straighter than |forward| > 1 with |side| under 0.5).
    /// </summary>
    public static StepState Step(StepState s, float forward, float side, float dt, out float strafeSpeed,
        float on = StartRatio, float off = StopRatio, float hold = FlipHold)
    {
        if (!float.IsFinite(forward)) forward = 0;
        if (!float.IsFinite(side)) side = 0;
        if (!float.IsFinite(dt) || dt < 0) dt = 0;

        float timer = MathF.Max(s.Timer - dt, 0);
        bool strafing = s.Strafing;
        bool flips = (forward != 0 || side != 0) && timer <= 0
            && (strafing ? MathF.Abs(forward) > off * MathF.Abs(side) : MathF.Abs(side) > on * MathF.Abs(forward));
        if (flips)
        {
            strafing = !strafing;
            timer = hold;
        }

        if (MathF.Abs(forward) > 1 && MathF.Abs(side) < 0.5f) side = 0;
        strafeSpeed = strafing ? side : 0;
        return new StepState(strafing, timer);
    }

    /// <summary>The smoothed forward speed: <paramref name="was"/> moved toward <paramref name="now"/> over SmoothTime (exponential).</summary>
    public static float Smooth(float was, float now, float dt)
    {
        if (!float.IsFinite(now)) return float.IsFinite(was) ? was : 0;
        if (!float.IsFinite(was) || !(dt > 0) || !float.IsFinite(dt)) return now;

        float k = 1 - MathF.Exp(-dt / SmoothTime);
        // a convex mix, clamped: never outside the two (fuzz find 2026-12-06: was + (now - was) * k cancelled to 0 for huge values)
        float mixed = was * (1 - k) + now * k;
        return float.IsFinite(mixed) ? Math.Clamp(mixed, MathF.Min(was, now), MathF.Max(was, now)) : now;
    }
}
