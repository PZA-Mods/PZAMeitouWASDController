// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The glider's pure rules (2026-11-23). No Meitou types: the
// offline check and the fuzzer drive them with made-up ground. GlideSystem flies them in the world.
// - Open: the jump key in the air (during a jump or leap) or at a drop's lip, with at least OpenAir of air under the feet or under the way
//   ahead (OpenAhead), as Breath of the Wild's paraglider.
// - Flight: the horizontal speed turns toward the steering (Speed with a full push, Drift along the heading with none) by at most Accel a
//   second; the vertical speed eases toward -Sink by at most SinkEase a second (a fall's speed is caught, never a jolt). The heading follows
//   the horizontal speed. World units are decimetres, time is seconds.
// - Landing: feet within LandGap of the ground. The sink is a soft landing: no fall damage.
// - Walls: a step whose body (BodyHeights over the feet) crosses a building keeps its height change but not its sideways move (it slides down
//   the wall). Ground that rises more than StepUp over the last place is a wall too.
using System.Numerics;

namespace PZA.WASDControl.Meitou;

/// <summary>One glide's state: where the feet are, the speed (world units/s) and the seconds it has lasted.</summary>
public readonly record struct GlideState(Vector3 At, Vector3 Velocity, float Age);

public static class GlideRules
{
    /// <summary>Air needed under the feet to open (2.5 m), and how far ahead the way is read for it (1.5 m and 3 m).</summary>
    public const float OpenAir = 25f;
    public static readonly float[] OpenAhead = [0f, 15f, 30f];
    /// <summary>Forward speed with a full push (5.5 m/s), the drift with none (1.2 m/s), the steady sink (1.4 m/s).</summary>
    public const float Speed = 55f, Drift = 12f, Sink = 14f;
    /// <summary>How fast the speeds change: sideways (4.5 m/s each second), and toward the sink (8 m/s each second).</summary>
    public const float Accel = 45f, SinkEase = 80f;
    /// <summary>The dive (the boost key held, user 2026-11-29: "the descent speed when gliding is so fucking slow there needs to be a way to boost
    /// that too"): the sink target 6 m/s instead of 1.4, the forward target 1.6 times the glide's.</summary>
    public const float DiveSink = 60f, DiveShare = 1.6f;
    /// <summary>A let-go press (jump or R3) this soon after the glide opened is not taken (the press that opened it, a double tap).</summary>
    public const float ReleaseGrace = 0.4f;
    /// <summary>A push under this share of a full one is no push (the stick's rest).</summary>
    public const float DeadZone = 0.2f;
    /// <summary>The feet this close to the ground have landed (20 cm).</summary>
    public const float LandGap = 2f;
    /// <summary>Ground under the next place may rise this much over the feet before it counts as a wall (80 cm: a slope is landed on).</summary>
    public const float StepUp = 8f;
    /// <summary>The longest glide (3 minutes; a cap, not a game rule: the tallest drops in Kenshi take well under a minute).</summary>
    public const float MaxSeconds = 180f;
    /// <summary>The longest tick step the rules take (a broken or huge tick never throws the glider across the map).</summary>
    public const float MaxStep = 0.25f;
    /// <summary>The fastest fall a glide opens with (6 m/s down) and the most lift (1.5 m/s up): the canopy catches the rest.</summary>
    public const float OpenFallCap = 60f, OpenRiseCap = 15f;
    /// <summary>The take-off from a lip: this share of Speed outward, and a small hop up (1 m/s).</summary>
    public const float LipShare = 0.7f, LipHop = 10f;
    /// <summary>The body's heights over the feet tested against buildings (feet, waist, head under the canopy).</summary>
    public static readonly float[] BodyHeights = [2f, 9f, 16f];
    /// <summary>The landing looks this far for walkable floor when the touched ground is not (2.5 m).</summary>
    public const float SnapReach = 25f;
    /// <summary>The jump clip held while gliding: pza_jump_forward at its apex (1.0 s of 2.37 s: arms up and forward, legs tucked).</summary>
    public const float HoldClipTime = 1.0f;

    /// <summary>Whether a glide may open with <paramref name="air"/> world units under the feet (the most of the readings under and ahead).</summary>
    public static bool CanOpen(float air) => float.IsFinite(air) && air >= OpenAir;

    /// <summary>The most air among <paramref name="readings"/>, ignoring broken ones (NaN: none readable).</summary>
    public static float MostAir(IEnumerable<float> readings)
    {
        float best = float.NaN;
        foreach (float r in readings)
            if (float.IsFinite(r) && (float.IsNaN(best) || r > best)) best = r;
        return best;
    }

    /// <summary>The steering as a usable push: finite, at most 1 long, zero inside the dead zone.</summary>
    public static Vector2 Push(Vector2 steer)
    {
        if (!float.IsFinite(steer.X) || !float.IsFinite(steer.Y)) return Vector2.Zero;
        float len = steer.Length();
        if (!float.IsFinite(len) || len < DeadZone) return Vector2.Zero;
        return len > 1 ? steer / len : steer;
    }

    /// <summary>A unit heading, or zero for a broken or zero one.</summary>
    public static Vector2 Unit(Vector2 v)
    {
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y)) return Vector2.Zero;
        float len = v.Length();
        return float.IsFinite(len) && len > 1e-4f ? v / len : Vector2.Zero;
    }

    /// <summary>The horizontal speed the glider turns toward: Speed along the push (scaled by its length), else Drift along the heading.</summary>
    public static Vector2 Target(Vector2 steer, Vector2 heading)
    {
        var push = Push(steer);
        if (push != Vector2.Zero) return push * Speed;
        return Unit(heading) * Drift;
    }

    /// <summary>The speed a glide opens with: the horizontal kept (at most Speed), the vertical held between -OpenFallCap and OpenRiseCap.</summary>
    public static Vector3 OpenVelocity(Vector3 v) => OpenVelocity(v, Speed);

    /// <summary>The same with the horizontal held to <paramref name="cap"/> (a step keeps a dive's speed: Speed x DiveShare).</summary>
    public static Vector3 OpenVelocity(Vector3 v, float cap)
    {
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)) return Vector3.Zero;
        var h = new Vector2(v.X, v.Z);
        float len = h.Length();
        if (!float.IsFinite(len)) h = Vector2.Zero;
        else if (len > cap) h = h / len * cap;
        return new Vector3(h.X, Math.Clamp(v.Y, -OpenFallCap, OpenRiseCap), h.Y);
    }

    /// <summary>The take-off speed from a lip along <paramref name="dir"/>.</summary>
    public static Vector3 LipVelocity(Vector2 dir)
    {
        var d = Unit(dir) * (Speed * LipShare);
        return new Vector3(d.X, LipHop, d.Y);
    }

    /// <summary>One tick of flight: the speeds turned toward their targets, then the place moved by the new speed.</summary>
    public static GlideState Step(GlideState s, Vector2 steer, Vector2 heading, float dt, bool dive = false)
    {
        if (!float.IsFinite(dt) || dt <= 0) return s;
        dt = MathF.Min(dt, MaxStep);
        var v = OpenVelocity(s.Velocity, Speed * DiveShare);   // a broken speed starts again from rest; a dive's speed is kept and eases back
        var h = new Vector2(v.X, v.Z);
        var dv = Target(steer, heading) * (dive ? DiveShare : 1f) - h;
        float max = Accel * dt, dl = dv.Length();
        if (dl > max) dv = dv / dl * max;
        h += dv;
        float dy = Math.Clamp(-(dive ? DiveSink : Sink) - v.Y, -SinkEase * dt, SinkEase * dt);
        var nv = new Vector3(h.X, v.Y + dy, h.Y);
        return new GlideState(s.At + nv * dt, nv, s.Age + dt);
    }

    /// <summary>The heading after a step: the horizontal speed's direction once it is above 1 world unit/s, else the old heading.</summary>
    public static Vector2 Heading(Vector3 velocity, Vector2 old)
    {
        var h = new Vector2(velocity.X, velocity.Z);
        return float.IsFinite(h.X) && float.IsFinite(h.Y) && h.Length() > 1f ? Vector2.Normalize(h) : Unit(old);
    }

    /// <summary>Whether feet at <paramref name="feetY"/> have landed on ground at <paramref name="ground"/> (NaN: no ground read, not landed).</summary>
    /// <summary>What letting go of the glider (or bailing out of flight) does.</summary>
    public enum LetGo { Land, Tumble, Drop, Keep }

    /// <summary>
    /// What a let-go does (pure: the check and the fuzzer). Close to known ground: land there. Higher: a tumble when one would start now
    /// (<paramref name="tumbleRefusal"/> null); on a Meitou without the ragdoll patch, down to the known ground (Drop). Otherwise the glider or
    /// flight keeps the character (Keep): never let go with nothing to carry the body (2026-11-30, the user stood in mid-air after a let-go whose
    /// tumble was refused for its cooldown).
    /// </summary>
    public static LetGo LetGoOutcome(bool nearGround, bool groundKnown, bool ledgePatch, string? tumbleRefusal) =>
        nearGround && groundKnown ? LetGo.Land
        : ledgePatch && tumbleRefusal is null ? LetGo.Tumble
        : !ledgePatch && groundKnown ? LetGo.Drop
        : LetGo.Keep;

    /// <summary>Whether a let-go press is taken at glide age <paramref name="age"/> (pure: the check and the fuzzer).</summary>
    public static bool MayRelease(float age) => float.IsFinite(age) && age >= ReleaseGrace;

    public static bool Landed(float feetY, float ground) => float.IsFinite(feetY) && float.IsFinite(ground) && feetY - ground <= LandGap;

    /// <summary>The take-off grace (0.5 s): the floor left behind (ground less than OpenAir under the height the glide opened at) is no landing
    /// yet. Headless run 2026-11-23, World's End tower: a glide opened 0.8 m from the lip landed on the tower floor at its first tick.</summary>
    public const float TakeoffGrace = 0.5f;

    /// <summary>Whether a glide <paramref name="age"/> s old, opened at <paramref name="openY"/>, may land on ground at <paramref name="ground"/>.</summary>
    public static bool MayLand(float age, float openY, float ground) =>
        !(float.IsFinite(age) && age < TakeoffGrace && float.IsFinite(openY) && float.IsFinite(ground) && ground > openY - OpenAir);

    /// <summary>Whether ground at <paramref name="ground"/> under the next place is a wall for feet that were at <paramref name="fromY"/>.</summary>
    public static bool GroundWall(float fromY, float ground) => float.IsFinite(ground) && float.IsFinite(fromY) && ground > fromY + StepUp;

    /// <summary>The step kept off a wall: the new height and vertical speed, the old X / Z, no sideways speed.</summary>
    public static GlideState OffWall(GlideState from, GlideState next) =>
        new(new Vector3(from.At.X, next.At.Y, from.At.Z), new Vector3(0, next.Velocity.Y, 0), next.Age);

    /// <summary>Whether the body moving from <paramref name="a"/> to <paramref name="b"/> (the feet) crosses any of <paramref name="triangles"/>.</summary>
    public static bool BodyHits(Vector3 a, Vector3 b, IReadOnlyList<Vector3> triangles)
    {
        if (!Finite(a) || !Finite(b)) return true;
        foreach (float h in BodyHeights)
        {
            var up = new Vector3(0, h, 0);
            for (int t = 0; t + 2 < triangles.Count; t += 3)
                if (LedgeRules.SegmentHits(a + up, b + up, triangles[t], triangles[t + 1], triangles[t + 2])) return true;
        }
        return false;
    }

    /// <summary>The held clip's progress (0..1) for pza_jump_forward of <paramref name="length"/> seconds.</summary>
    public static float HoldProgress(float length) => length > 0 && float.IsFinite(length) ? Math.Clamp(HoldClipTime / length, 0, 1) : 0;

    public static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
