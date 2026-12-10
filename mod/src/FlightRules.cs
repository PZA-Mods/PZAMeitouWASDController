// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Controlled 3D flight's pure rules (Tier 2). No Meitou types: the offline check and the fuzzer drive them
// with made-up ground, walls and roofs. FlightSystem flies them in the world; FlightVisual pitches and banks the drawn body and spawns ground dust.
// - Free Flight profile: take off from flat ground or mid-air, hover smoothly when neutral, fly along the 3D push (camera yaw + pitch, optional
//   invert pitch, or climb/descend override), boost up to BoostSpeed, cap speed while an unloaded zone's collision gathers (StreamCap).
// - Smooth feel: exponential velocity easing, bounded angular yaw turn rate (MaxTurnRate) so turns carve graceful arcs without yaw snaps, and
//   smoothly eased Superman forward lean + turn-rate banking.
// - Collision & bounds: swept sub-steps against building walls and roofs/ceilings (LedgeRules.SegmentHits), map-edge clamp, and altitude
//   ceiling under KenshiCamera.FlightHeight (3000 u) so zones keep streaming.
// - World units are decimetres (10 u = 1 m), time is seconds, angles are radians.
using System.Numerics;

namespace PZA.WASDControl.Meitou;

/// <summary>Flight feel profile (FreeFlight now; Elytra / Jetpack plug in later without changing FlightSystem).</summary>
public enum FlightProfile { FreeFlight }

/// <summary>Current flight regime, derived from speed and vertical angle.</summary>
public enum FlightMode { Hover, Cruise, Dive }

/// <summary>Per-tick control input: world-space 3D push (length 0..1), boost flag, and zone-streaming speed cap.</summary>
public readonly record struct FlightInput(Vector3 Steer, bool Boost = false, bool StreamCap = false);

/// <summary>3D orientation for FlightVisual (radians).</summary>
public readonly record struct FlightAttitude(float Yaw, float Pitch, float Roll);

/// <summary>One flyer's simulation state: feet position, velocity (u/s), 3D attitude (rad), elapsed seconds, and mode.</summary>
public readonly record struct FlightState(Vector3 At, Vector3 Velocity, float Yaw, float Pitch, float Roll, float Age, FlightMode Mode);

public static class FlightRules
{
    /// <summary>Cruise speed (9 m/s), boost speed (22 m/s), and streaming-capped speed while a zone gathers (5.5 m/s).</summary>
    public const float CruiseSpeed = 90f, BoostSpeed = 220f, StreamCapSpeed = 55f;
    /// <summary>Exponential velocity responsiveness (/s) for cruise, boost, and hover braking — smooth curves instead of abrupt linear stops.</summary>
    public const float CruiseEase = 4.5f, BoostEase = 6.0f, HoverEase = 5.5f;
    /// <summary>Subtle gravity assist when steering downward (3 m/s^2).</summary>
    public const float DiveAssist = 30f;
    /// <summary>Initial upward lift on ground takeoff (2.4 m/s) and takeoff landing grace (0.4 s).</summary>
    public const float TakeoffLift = 24f, TakeoffGrace = 0.4f;
    /// <summary>Input dead zone (fraction of full stick), max simulation step (s), and max swept collision sub-step (1.2 m).</summary>
    public const float DeadZone = 0.2f, MaxStep = 0.25f, SubStep = 12f;
    /// <summary>Landing gap (20 cm), soft-landing vertical speed limit (6 m/s down), and takeoff clear height (2.5 m).</summary>
    public const float LandGap = 2f, SoftLandSpeed = 60f, OpenAir = 25f;
    /// <summary>Max altitude above terrain (800 m, up into the clouds) and map-edge safety margin (20 m).</summary>
    public const float MaxAltitude = 8000f, MapMargin = 200f;
    /// <summary>Dynamic camera FOV kick at full boost (degrees), ramping in above 80% cruise speed.</summary>
    public const float MaxFovKickDeg = 12f;
    /// <summary>Speed below which neutral flight counts as Hover (1.5 m/s) and downward velocity angle for Dive (~20 deg).</summary>
    public const float HoverSpeed = 15f, DiveAngle = 0.35f;
    /// <summary>Neutral look-down pitch of Meitou's normal StrategyCamera (~26 deg) subtracted so pushing forward in Normal view flies level.</summary>
    public const float NormalCameraNeutralPitch = 0.45f;
    /// <summary>Smooth angular turn rate limit (rad/s) so heading carves arcs and banking never spikes.</summary>
    public const float MaxTurnRate = 4.5f;
    /// <summary>Visual attitude limits (radians): forward Superman lean at full cruise (~66 deg), pitch clamp, max bank (45 deg), bank gain, ease rate.</summary>
    public const float CruiseLean = 1.15f, MaxPitch = 1.40f, MinPitch = -1.35f, MaxRoll = 0.7853982f, RollPerTurn = 0.32f, AttitudeEase = 5.5f;
    /// <summary>Body probe heights above feet for wall checks, and head clearance for ceiling/roof checks (1.8 m).</summary>
    public static readonly float[] BodyHeights = [2f, 9f, 16f];
    public const float CeilingClear = 18f;

    public static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>Sanitizes a 3D steering push: finite, zero inside DeadZone, length clamped to 1.</summary>
    public static Vector3 Push(Vector3 steer)
    {
        if (!Finite(steer)) return Vector3.Zero;
        float len = steer.Length();
        if (!float.IsFinite(len) || len < DeadZone) return Vector3.Zero;
        return len > 1f ? steer / len : steer;
    }

    /// <summary>Builds a world-space 3D steering push from camera-relative stick (X = right, Y = forward), camera yaw/pitch
    /// (Meitou convention: looks along (-sin yaw, -sin pitch, -cos yaw), pitch &gt; 0 looks down), optional vertical climb/descend [-1..1],
    /// and optional <paramref name="invertPitch"/> (flips the vertical flight pitch axis: pulling/looking down climbs, up dives).</summary>
    public static Vector3 SteerFromCamera(Vector2 stick, float camYaw, float camPitch, float vertical = 0f, bool invertPitch = false)
    {
        if (!float.IsFinite(stick.X) || !float.IsFinite(stick.Y) || !float.IsFinite(camYaw) || !float.IsFinite(camPitch) || !float.IsFinite(vertical))
            return Vector3.Zero;
        float effectivePitch = Math.Clamp(invertPitch ? -camPitch : camPitch, -1.35f, 1.35f);
        float cp = MathF.Cos(effectivePitch), sp = MathF.Sin(effectivePitch);
        float sy = MathF.Sin(camYaw), cy = MathF.Cos(camYaw);
        var forward = new Vector3(-cp * sy, -sp, -cp * cy);
        var right = new Vector3(cy, 0f, -sy);
        float vert = Math.Clamp(vertical, -1f, 1f);
        var combined = forward * stick.Y + right * stick.X + new Vector3(0f, vert, 0f);
        return Push(combined);
    }

    /// <summary>Active top speed for the current boost and zone-streaming state.</summary>
    public static float SpeedCap(bool boost, bool streamCap) =>
        streamCap ? StreamCapSpeed : boost ? BoostSpeed : CruiseSpeed;

    /// <summary>Clamps an incoming velocity to finite values within cap.</summary>
    public static Vector3 ClampVelocity(Vector3 v, float cap = BoostSpeed)
    {
        if (!Finite(v) || !float.IsFinite(cap) || cap <= 0f) return Vector3.Zero;
        float len = v.Length();
        if (!float.IsFinite(len)) return Vector3.Zero;
        return len > cap ? v / len * cap : v;
    }

    /// <summary>Initial state when entering flight from ground or mid-air.</summary>
    public static FlightState Takeoff(Vector3 feet, Vector3 currentVel, float yaw, bool fromGround)
    {
        var at = Finite(feet) ? feet : Vector3.Zero;
        var v = ClampVelocity(currentVel, CruiseSpeed);
        if (fromGround) v = new Vector3(v.X, MathF.Max(v.Y, TakeoffLift), v.Z);
        float y = float.IsFinite(yaw) ? WrapAngle(yaw) : 0f;
        return new FlightState(at, v, y, 0f, 0f, 0f, FlightMode.Hover);
    }

    /// <summary>One tick of controlled 3D flight: smooth exponential velocity easing, bounded yaw turn rate, mode, and 3D attitude.</summary>
    public static FlightState Step(FlightState s, FlightInput input, float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f) return s;
        dt = MathF.Min(dt, MaxStep);

        var at = Finite(s.At) ? s.At : Vector3.Zero;
        var v = ClampVelocity(s.Velocity, BoostSpeed);
        var push = Push(input.Steer);
        float cap = SpeedCap(input.Boost, input.StreamCap);

        Vector3 target = push * cap;
        float k = push == Vector3.Zero ? HoverEase : input.Boost ? BoostEase : CruiseEase;
        float blend = 1f - MathF.Exp(-k * dt);
        var nv = v + (target - v) * blend;
        if (push == Vector3.Zero && nv.LengthSquared() < 0.01f) nv = Vector3.Zero;

        // Subtle gravity assist when intentionally diving
        if (push.Y < -0.25f) nv.Y += push.Y * DiveAssist * dt;
        nv = ClampVelocity(nv, cap);

        var nextAt = at + nv * dt;
        float speed = nv.Length();
        float hSpeed = new Vector2(nv.X, nv.Z).Length();

        // Smooth bounded yaw turn toward horizontal velocity (eliminates 1-tick yaw snaps and bank spikes)
        float oldYaw = float.IsFinite(s.Yaw) ? WrapAngle(s.Yaw) : 0f;
        float newYaw = oldYaw;
        float turnRate = 0f;
        if (hSpeed > 1f)
        {
            float wantYaw = MathF.Atan2(nv.X, nv.Z);
            float diff = WrapAngle(wantYaw - oldYaw);
            float maxStep = MaxTurnRate * dt;
            float stepYaw = Math.Clamp(diff, -maxStep, maxStep);
            newYaw = WrapAngle(oldYaw + stepYaw);
            turnRate = dt > 1e-4f ? stepYaw / dt : 0f;
        }

        // Classify flight mode
        FlightMode mode;
        if (push == Vector3.Zero && speed < HoverSpeed) mode = FlightMode.Hover;
        else if (speed >= HoverSpeed && MathF.Asin(Math.Clamp(-nv.Y / speed, -1f, 1f)) >= DiveAngle) mode = FlightMode.Dive;
        else mode = FlightMode.Cruise;

        // Target visual pitch (forward lean proportional to speed + flight path angle) and smooth bank from turn rate
        float speedShare = Math.Clamp(speed / CruiseSpeed, 0f, 1f);
        float pathPitch = speed > 1f ? MathF.Asin(Math.Clamp(-nv.Y / speed, -1f, 1f)) : 0f;
        float targetPitch = mode == FlightMode.Hover ? 0f : Math.Clamp(speedShare * CruiseLean + pathPitch * 0.65f, MinPitch, MaxPitch);
        float targetRoll = mode == FlightMode.Hover ? 0f : Math.Clamp(-turnRate * RollPerTurn, -MaxRoll, MaxRoll);

        float oldPitch = float.IsFinite(s.Pitch) ? Math.Clamp(s.Pitch, MinPitch, MaxPitch) : 0f;
        float oldRoll = float.IsFinite(s.Roll) ? Math.Clamp(s.Roll, -MaxRoll, MaxRoll) : 0f;
        float rotBlend = 1f - MathF.Exp(-AttitudeEase * dt);
        float newPitch = oldPitch + (targetPitch - oldPitch) * rotBlend;
        float newRoll = oldRoll + (targetRoll - oldRoll) * rotBlend;
        if (mode == FlightMode.Hover && MathF.Abs(newPitch) < 1e-3f) newPitch = 0f;
        if (mode == FlightMode.Hover && MathF.Abs(newRoll) < 1e-3f) newRoll = 0f;

        float age = float.IsFinite(s.Age) && s.Age >= 0f ? s.Age + dt : dt;
        return new FlightState(nextAt, nv, newYaw, newPitch, newRoll, age, mode);
    }

    /// <summary>Number of swept collision sub-steps for moving from <paramref name="a"/> to <paramref name="b"/>.</summary>
    public static int SubSteps(Vector3 a, Vector3 b)
    {
        if (!Finite(a) || !Finite(b)) return 1;
        float d = Vector3.Distance(a, b);
        if (!float.IsFinite(d) || d <= SubStep) return 1;
        return Math.Clamp((int)MathF.Ceiling(d / SubStep), 1, 32);
    }

    /// <summary>Whether the flying body moving from <paramref name="a"/> to <paramref name="b"/> crosses any building triangle.</summary>
    public static bool BodyHits(Vector3 a, Vector3 b, IReadOnlyList<Vector3> triangles)
    {
        if (!Finite(a) || !Finite(b)) return true;
        int steps = SubSteps(a, b);
        for (int s = 0; s < steps; s++)
        {
            var p0 = Vector3.Lerp(a, b, (float)s / steps);
            var p1 = Vector3.Lerp(a, b, (float)(s + 1) / steps);
            foreach (float h in BodyHeights)
            {
                var up = new Vector3(0f, h, 0f);
                for (int t = 0; t + 2 < triangles.Count; t += 3)
                    if (LedgeRules.SegmentHits(p0 + up, p1 + up, triangles[t], triangles[t + 1], triangles[t + 2])) return true;
            }
        }
        return false;
    }

    /// <summary>Whether an upward move from <paramref name="a"/> to <paramref name="b"/> hits a roof or ceiling triangle.</summary>
    public static bool CeilingHits(Vector3 a, Vector3 b, IReadOnlyList<Vector3> triangles)
    {
        if (!Finite(a) || !Finite(b)) return true;
        if (b.Y <= a.Y) return false;
        var headA = a + new Vector3(0f, CeilingClear, 0f);
        var headB = b + new Vector3(0f, CeilingClear, 0f);
        for (int t = 0; t + 2 < triangles.Count; t += 3)
            if (LedgeRules.SegmentHits(headA, headB, triangles[t], triangles[t + 1], triangles[t + 2])) return true;
        return false;
    }

    /// <summary>Slide vertically when horizontal movement hits a wall: keeps Y change, zeroes X/Z move and horizontal velocity.</summary>
    public static FlightState OffWall(FlightState from, FlightState next) =>
        next with
        {
            At = new Vector3(from.At.X, next.At.Y, from.At.Z),
            Velocity = new Vector3(0f, next.Velocity.Y, 0f),
        };

    /// <summary>Slide horizontally when upward movement hits a ceiling/roof: clamps Y to from.At.Y and zeroes upward velocity.</summary>
    public static FlightState OffCeiling(FlightState from, FlightState next) =>
        next with
        {
            At = new Vector3(next.At.X, MathF.Min(from.At.Y, next.At.Y), next.At.Z),
            Velocity = new Vector3(next.Velocity.X, MathF.Min(0f, next.Velocity.Y), next.Velocity.Z),
        };

    /// <summary>Clamps position inside map bounds [-halfWorldSize + MapMargin, halfWorldSize - MapMargin] (Meitou WorldLayout is centered at 0,0) and under groundY + MaxAltitude.</summary>
    public static FlightState ClampBounds(FlightState s, float halfWorldSize, float groundY)
    {
        var at = Finite(s.At) ? s.At : Vector3.Zero;
        var v = Finite(s.Velocity) ? s.Velocity : Vector3.Zero;
        if (float.IsFinite(halfWorldSize) && halfWorldSize > MapMargin)
        {
            float lim = halfWorldSize - MapMargin;
            if (at.X < -lim) { at.X = -lim; if (v.X < 0f) v.X = 0f; }
            else if (at.X > lim) { at.X = lim; if (v.X > 0f) v.X = 0f; }
            if (at.Z < -lim) { at.Z = -lim; if (v.Z < 0f) v.Z = 0f; }
            else if (at.Z > lim) { at.Z = lim; if (v.Z > 0f) v.Z = 0f; }
        }
        if (float.IsFinite(groundY))
        {
            float ceil = groundY + MaxAltitude;
            if (at.Y > ceil) { at.Y = ceil; if (v.Y > 0f) v.Y = 0f; }
        }
        return s with { At = at, Velocity = v };
    }

    /// <summary>Whether feet at <paramref name="feetY"/> have reached ground at <paramref name="ground"/>.</summary>
    public static bool Landed(float feetY, float ground) =>
        float.IsFinite(feetY) && float.IsFinite(ground) && feetY - ground <= LandGap;

    /// <summary>Whether a flyer <paramref name="age"/> s after takeoff at <paramref name="openY"/> may land on <paramref name="ground"/>.</summary>
    public static bool MayLand(float age, float openY, float ground) =>
        !(float.IsFinite(age) && age < TakeoffGrace && float.IsFinite(openY) && float.IsFinite(ground) && ground > openY - OpenAir);

    /// <summary>Whether downward vertical velocity <paramref name="vy"/> is gentle enough for a soft landing (else ragdoll impact).</summary>
    public static bool IsSoftLanding(float vy) => float.IsFinite(vy) && vy >= -SoftLandSpeed;

    /// <summary>Dynamic vertical FOV kick (degrees, 0..MaxFovKickDeg) for flight speed <paramref name="speed"/> (u/s): 0 in hover/slow flight, ramping smoothly into Boost.</summary>
    public static float SpeedFovBoost(float speed)
    {
        if (!float.IsFinite(speed)) return 0f;
        float lo = CruiseSpeed * 0.8f;
        if (speed <= lo) return 0f;
        float t = Math.Clamp((speed - lo) / (BoostSpeed - lo), 0f, 1f);
        return t * MaxFovKickDeg;
    }

    /// <summary>Wraps an angle in radians to [-pi, pi].</summary>
    public static float WrapAngle(float a)
    {
        if (!float.IsFinite(a)) return 0f;
        a %= MathF.Tau;
        if (a > MathF.PI) a -= MathF.Tau;
        else if (a < -MathF.PI) a += MathF.Tau;
        return a;
    }
}
