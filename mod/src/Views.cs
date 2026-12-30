// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The camera views (docs/design.md "Views"): over-the-shoulder and first person, as the RE_Kenshi plugin had them on Ctrl and P; here on
// Z and N (the user's choice, 2026-11-16; wheel steps at the zoom limits maybe later). The rig keeps turning, tilting and following; once a frame,
// right after Meitou's follow camera places the view (SandboxScenario.FollowCamera), the eye is moved to the shoulder or the head.
using System.Numerics;

namespace PZA.WASDControl.Meitou;

public enum View
{
    Normal,
    Shoulder,
    First,
    /// <summary>Behind a Stobe's Foundry flak gun the steered character mans (AirCombatLink, 2026-12-04).</summary>
    Gun,
}

/// <summary>What the input asks of the views this control tick.</summary>
public readonly record struct ViewInput(bool Z, bool N);

/// <summary>The outcome of one mouse-wheel / D-pad zoom step when <see cref="DcSettings.WheelZoom"/> is on.</summary>
public readonly record struct WheelZoomResult(View View, float Distance, bool Consumed);

public static class Views
{
    /// <summary>The view now (Normal while WASD Control is off).</summary>
    public static View Current = View.Normal;

    /// <summary>Over-the-shoulder: the boom, the height of the look point above the feet and its shift to the right (the plugin's ini
    /// defaults OtsDistance 20, OtsHeight 15, OtsSide 4, in Kenshi's units, which Meitou keeps).</summary>
    public const float ShoulderDistance = 20, ShoulderHeight = 15, ShoulderSide = 4;
    /// <summary>
    /// How far above the look point a map feature's top may be and still count as ground for the over-the-shoulder eye (2 m). 0.11.5: a rock or a
    /// low wall behind the walker still lifts the eye over it; a gate or an arch overhead no longer does (it lifted the eye onto its top).
    /// </summary>
    public const float FeatureLift = 20;

    /// <summary>The ground the eye keeps above (pure): the terrain / floor <paramref name="ground"/>, raised by <paramref name="feature"/> only when
    /// that top is finite and at most <see cref="FeatureLift"/> above <paramref name="refY"/>.</summary>
    public static float CameraGround(float ground, float? feature, float refY)
    {
        if (feature is not { } f || !float.IsFinite(f) || !float.IsFinite(refY) || f > refY + FeatureLift) return ground;
        return float.IsFinite(ground) ? MathF.Max(ground, f) : f;
    }
    /// <summary>First person: how far in front of the head bone the eye sits (out of the face), and the tiny boom that puts the eye there.
    /// 0.10.1 (user 2026-11-18: "EVER SO SLIGHTLY a little too far ahead ... when RUNNING in first person, the hands come up and seemingly
    /// clip through your cam"): 2 -> 1.5, five centimetres back, so the running arms stay in front of the near plane and more of the
    /// character's own chest shows when looking down. 0.11.0 (user 2026-11-20: "First Person needs to kinda go back to how we originally had it
    /// at least with how forward/back the eyes start"; screenshot: from 1.5 the eye sat inside the shoulder and arm): back to the original 2.</summary>
    public const float FaceAhead = 2, FirstBoom = 1;
    /// <summary>
    /// First person at a full run (user 2026-11-30: "when you run full speed the arms are constantly ... in front of you, and they kinda like...
    /// make it hard to see"; the pick "A: raise eye at run"): the eye rises RunLift (9 cm) and moves RunAhead (3 cm) further out, above the hands'
    /// arc, only in the full-run gait (Meitou's SpeedMode.Free) and looking roughly ahead; walking, jogging and looking down keep the 0.11.0 spot
    /// (the gear view looking down). Keyed to the gait, not a speed: a full run is 7.1 m/s for a fresh character (headless 2026-11-30) and 10.6
    /// m/s for the user's. The share grows from RunFrom to RunFull (world units/s, so a standing start eases in) and fades out as the look goes
    /// from LookAhead down to LookDown (the look's vertical component). Setting "First-person run view": Clear / As is.
    /// </summary>
    public const float RunLift = 0.9f, RunAhead = 0.3f, RunFrom = 30f, RunFull = 50f, LookAhead = -0.15f, LookDown = -0.4f;

    /// <summary>How much of the run lift applies (0 to 1; pure: the check and the fuzzer).</summary>
    public static float RunLiftShare(float speed, float lookY, string setting, bool fullRun = true)
    {
        if (!fullRun || setting == "As is" || !float.IsFinite(speed) || !float.IsFinite(lookY)) return 0;
        float bySpeed = Math.Clamp((speed - RunFrom) / (RunFull - RunFrom), 0, 1);
        float byLook = Math.Clamp((lookY - LookDown) / (LookAhead - LookDown), 0, 1);
        return bySpeed * byLook;
    }
    /// <summary>
    /// Carrying someone (play test clip 2026-11-17 19:55: the carried body on the shoulder filled half the over-the-shoulder view, and the first
    /// person eye sat inside it for a moment): the shoulder view looks from higher, further back and further out to the side, over the body;
    /// first person moves the eye further out of the face and a little up, past the body beside the head.
    /// </summary>
    public const float CarryShoulderDistance = 32, CarryShoulderHeight = 22, CarryShoulderSide = 7, CarryFaceAhead = 6, CarryEyeLift = 1.5f;
    /// <summary>The head's height above the feet when the head bone is not drawn (a typical human's, used for a frame or two).</summary>
    public const float HeadFallback = 16;
    /// <summary>
    /// The views' own tilt, radians (WorldCamera's pitch: positive looks down). The strategy rig stops the view direction at 0.2 up
    /// (KenshiCamera.MaxViewY, about 11 degrees), Kenshi's limit for its high camera; the views need to look up at a wall or the sky
    /// (user, 2026-11-17: "I want to be able to look up higher").
    /// </summary>
    public static float Pitch = StartPitch;
    /// <summary>The tilt range of the views: about 70 degrees up to about 83 degrees down (a sleeping bag at your feet).</summary>
    public const float MinPitch = -1.2f, MaxPitch = 1.45f;
    /// <summary>The tilt a view starts at: slightly down, as a person looks ahead while walking.</summary>
    public const float StartPitch = 0.12f;

    /// <summary>Tilts the views by <paramref name="radians"/> (positive looks down), within the range.</summary>
    public static void Tilt(float radians) => Pitch = Current == View.Gun
        ? Math.Clamp(Pitch + radians, GunUp, GunDown)
        : Math.Clamp(Pitch + radians, MinPitch, MaxPitch);

    /// <summary>The Gun view's tilt range (the gun's pitch arc, AirCombatLink): up to 85 degrees up, 5 down by default.</summary>
    public static float GunUp = GunRules.DefaultUp, GunDown = GunRules.DefaultDown;

    /// <summary>Sets the Gun view's tilt range (up &lt;= down; non-finite values keep the default).</summary>
    public static void SetGunRange(float up, float down)
    {
        if (!float.IsFinite(up) || !float.IsFinite(down) || up > down) (up, down) = (GunRules.DefaultUp, GunRules.DefaultDown);
        (GunUp, GunDown) = (up, down);
    }

    /// <summary>
    /// The tilt the camera shows this frame: <see cref="Pitch"/> eased in over <see cref="EaseSeconds"/>. Play test 2026-11-17 ("VERY jittery"
    /// looking up and down with the stick): the tilt changed once per control tick (30 Hz) while frames run at up to 150 Hz, so the view moved in
    /// steps; the yaw is Meitou's rig's, which eases on its own. A view that was not shown for a moment starts at the tilt itself.
    /// </summary>
    public static float ShownPitch { get; private set; } = StartPitch;
    public const float EaseSeconds = 0.035f;
    static long s_shownAt;

    /// <summary>Once a frame (a view on): moves <see cref="ShownPitch"/> toward <see cref="Pitch"/>; returns it.</summary>
    public static float EasePitch()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = s_shownAt == 0 ? 1 : (float)System.Diagnostics.Stopwatch.GetElapsedTime(s_shownAt, now).TotalSeconds;
        s_shownAt = now;
        ShownPitch = Ease(ShownPitch, Pitch, dt);
        return ShownPitch;
    }

    /// <summary>The eased tilt after <paramref name="dt"/> seconds; a gap over 0.2 s (a view just turned on) jumps straight there.</summary>
    public static float Ease(float shown, float target, float dt) =>
        dt <= 0 ? shown : dt > 0.2f ? target : target + (shown - target) * MathF.Exp(-dt / EaseSeconds);

    /// <summary>World units moved per mouse-wheel notch (0.4 m: ~12 notches across 12..60).</summary>
    public const float WheelStepUnits = 4f;
    /// <summary>Strategy camera distance at or below which scrolling in under "All views" enters over-the-shoulder view (Meitou's MinDistance is 10).</summary>
    public const float NormalToShoulderDistance = 16f;

    static float s_shownDistance = ShoulderDistance;
    static long s_distAt;

    /// <summary>Once a frame (shoulder view on): eases the displayed shoulder distance toward <paramref name="target"/> so wheel notches glide.</summary>
    public static float EaseDistance(float target)
    {
        float clamped = float.IsFinite(target)
            ? Math.Clamp(target, (float)DcSettings.MinShoulderDistance, (float)DcSettings.MaxShoulderDistance)
            : ShoulderDistance;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        float dt = s_distAt == 0 ? 1 : (float)System.Diagnostics.Stopwatch.GetElapsedTime(s_distAt, now).TotalSeconds;
        s_distAt = now;
        s_shownDistance = Ease(s_shownDistance, clamped, dt);
        return s_shownDistance;
    }

    /// <summary>
    /// Pure wheel-zoom transition (Discord 2026-12-30):
    /// - "Off": never consumes.
    /// - "Shoulder": zooms shoulder distance in [MinShoulderDistance, MaxShoulderDistance] while in Shoulder view; never enters First or Normal.
    /// - "All views": the same, plus scroll in at min enters First, scroll out from First enters Shoulder at min, scroll out at max enters Normal,
    ///   and scroll in from Normal at/below <see cref="NormalToShoulderDistance"/> enters Shoulder at max.
    /// Positive <paramref name="wheel"/> zooms in (away from user, matching <see cref="Meitou.Game.Host.Input.TickInput.Wheel"/>).
    /// </summary>
    public static WheelZoomResult WheelStep(View current, float shoulderDistance, float wheel, string? mode, float normalDistance = 100f)
    {
        float min = (float)DcSettings.MinShoulderDistance, max = (float)DcSettings.MaxShoulderDistance;
        float d = float.IsFinite(shoulderDistance) ? Math.Clamp(shoulderDistance, min, max) : ShoulderDistance;
        if (mode is not ("Shoulder" or "All views") || !float.IsFinite(wheel) || MathF.Abs(wheel) < 1e-4f || current == View.Gun)
            return new(current, d, false);

        bool all = mode == "All views";
        if (current == View.Shoulder)
        {
            if (wheel > 0 && all && d <= min + 0.01f) return new(View.First, min, true);
            if (wheel < 0 && all && d >= max - 0.01f) return new(View.Normal, max, true);
            float next = Math.Clamp(MathF.Round(d - wheel * WheelStepUnits), min, max);
            return new(View.Shoulder, next, true);
        }
        if (current == View.First)
        {
            if (!all) return new(View.First, d, false);
            return wheel < 0 ? new(View.Shoulder, min, true) : new(View.First, d, true);
        }
        if (current == View.Normal && all && wheel > 0 && float.IsFinite(normalDistance) && normalDistance <= NormalToShoulderDistance)
            return new(View.Shoulder, max, true);

        return new(current, d, false);
    }

    /// <summary>The next view: Z toggles over-the-shoulder, N first person (each from any view).</summary>
    public static View Next(View current, ViewInput i)
    {
        if (i.Z) return current == View.Shoulder ? View.Normal : View.Shoulder;
        if (i.N) return current == View.First ? View.Normal : View.First;
        return current;
    }

    /// <summary>Single-button view cycle for the controller (Y / Switch Pro X): Normal -> Shoulder -> First -> Normal.</summary>
    public static View Cycle(View current) => current switch
    {
        View.Normal => View.Shoulder,
        View.Shoulder => View.First,
        _ => View.Normal,
    };

    /// <summary>A new world: back to the normal camera without a notice (Driver.NewWorld).</summary>
    public static void Reset()
    {
        ViewLens.Release("view reset");
        Current = View.Normal;
        Pitch = StartPitch;
        Counters.Add("view.reset_new_world");
    }

    /// <summary>Applies a change of view: counted, logged, shown on screen.</summary>
    public static void Set(View next, Action<string> notice)
    {
        if (next == Current) return;

        if (Current == View.Normal) Pitch = StartPitch;   // entering a view from the normal camera: look ahead
        if (next == View.Normal) ViewLens.Release("view normal");
        Current = next;
        Counters.Add("view." + next.ToString().ToLowerInvariant());
        string text = Strings.Get("notice.view." + next.ToString().ToLowerInvariant());
        Log.Line(Strings.Format("log.view", text));
        notice(text);
    }

    /// <summary>
    /// Minimum eye clearance above terrain for a given vertical FOV (radians). At wide vertical FOVs (&gt;65 deg), the bottom edge of the
    /// near clip plane drops further below the eye (near * tan(fov / 2)); keeping the eye above ground + clearance stops slopes and wide
    /// lenses from slicing into the underworld ocean.
    /// </summary>
    public static float GroundClearance(float fovRad)
    {
        float half = fovRad > 0 && float.IsFinite(fovRad) ? Math.Clamp(fovRad * 0.5f, 0.2f, 1.15f) : 0.436f;
        return MathF.Max(5f, 4.5f + 4.5f * MathF.Tan(half));
    }

    /// <summary>
    /// The over-the-shoulder boom: full while looking level or down; looking up it shortens so the eye stays above the ground (the eye sits
    /// below the look point by boom * sin(-pitch)), as a game camera pulls in when it tilts up: at most height - clearance below the look point.
    /// </summary>
    public static float ShoulderBoom(float pitch, bool carrying = false, float shoulderHeight = ShoulderHeight, float clearance = 4f,
        float shoulderDistance = ShoulderDistance)
    {
        float d = float.IsFinite(shoulderDistance) ? Math.Clamp(shoulderDistance, (float)DcSettings.MinShoulderDistance, (float)DcSettings.MaxShoulderDistance) : ShoulderDistance;
        float distance = carrying ? CarryShoulderDistance + (d - ShoulderDistance) : d;   // carrying keeps its extra 1.2 m on top
        float h = float.IsFinite(shoulderHeight) ? Math.Clamp(shoulderHeight, (float)DcSettings.MinShoulderHeight, (float)DcSettings.MaxShoulderHeight) : ShoulderHeight;
        float height = carrying ? CarryShoulderHeight + (h - ShoulderHeight) : h;
        float down = -MathF.Sin(pitch);
        if (down <= 0) return distance;

        return MathF.Max(MathF.Min(distance, MathF.Max(0f, height - clearance) / down), 6);
    }

    /// <summary>
    /// The orbit camera's look point and boom for a view (WorldCamera: eye = target + back · distance, back = (cos p · sin y, sin p, cos p · cos y)).
    /// Over-the-shoulder: the look point above the feet, shifted to the camera's right. First person: the eye just in front of the head.
    /// When <paramref name="groundAt"/> is given, keeps the camera eye above terrain + <see cref="GroundClearance"/> so wide FOVs (&gt;65 deg)
    /// and slopes never clip through the ground into the underworld ocean.
    /// </summary>
    public static (Vector3 Target, float Distance) Pose(View view, Vector3 feet, Vector3? head, float yaw, float pitch, float side = 1, bool carrying = false,
        float shoulderHeight = ShoulderHeight, float fovRad = 0, Func<float, float, float>? groundAt = null, float runLift = 0,
        float shoulderDistance = ShoulderDistance)
    {
        var back = new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw));
        var right = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
        float clearance = fovRad > 0 ? GroundClearance(fovRad) : 4f;
        if (view == View.Shoulder)
        {
            float h = float.IsFinite(shoulderHeight) ? Math.Clamp(shoulderHeight, (float)DcSettings.MinShoulderHeight, (float)DcSettings.MaxShoulderHeight) : ShoulderHeight;
            float height = carrying ? CarryShoulderHeight + (h - ShoulderHeight) : h;
            float shift = carrying ? CarryShoulderSide : ShoulderSide;
            float distance = ShoulderBoom(pitch, carrying, h, clearance, shoulderDistance);
            var target = feet + new Vector3(0, height, 0) + right * (shift * side);
            if (groundAt is not null)
            {
                float radius = MathF.Max(3f, clearance * 0.6f);
                var flatFwd = new Vector3(-MathF.Sin(yaw), 0, -MathF.Cos(yaw));
                var eye = target + back * distance;
                var mid = target + back * (distance * 0.5f);
                float g = SampleGroundArea(groundAt, eye, mid, right, flatFwd, radius);
                if (float.IsFinite(g))
                {
                    float minEyeY = g + clearance;
                    if (eye.Y < minEyeY)
                    {
                        if (back.Y < -0.05f)
                        {
                            float maxDist = (minEyeY - target.Y) / back.Y;
                            distance = Math.Clamp(maxDist, 6f, distance);
                            eye = target + back * distance;
                            mid = target + back * (distance * 0.5f);
                            float g2 = SampleGroundArea(groundAt, eye, mid, right, flatFwd, radius);
                            if (float.IsFinite(g2)) minEyeY = MathF.Max(minEyeY, g2 + clearance);
                        }
                        if (eye.Y < minEyeY) target.Y += minEyeY - eye.Y;
                    }
                }
            }
            return (target, distance);
        }

        var forward = new Vector3(-MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        var fpEye = (head ?? feet + new Vector3(0, HeadFallback, 0)) + forward * (carrying ? CarryFaceAhead : FaceAhead)
            + new Vector3(0, carrying ? CarryEyeLift : 0, 0);
        if (!carrying && runLift > 0 && float.IsFinite(runLift))
        {
            float share = MathF.Min(runLift, 1);
            fpEye += new Vector3(0, RunLift * share, 0) + forward * (RunAhead * share);
        }
        if (groundAt is not null)
        {
            float radius = MathF.Max(2f, clearance * 0.4f);
            float g = SampleGroundArea(groundAt, fpEye, fpEye, right, forward, radius);
            if (float.IsFinite(g))
            {
                float minEyeY = g + clearance * 0.5f;
                if (fpEye.Y < minEyeY) fpEye.Y = minEyeY;
            }
        }
        return (fpEye - back * FirstBoom, FirstBoom);
    }

    static float SampleGroundArea(Func<float, float, float> groundAt, Vector3 eye, Vector3 mid, Vector3 right, Vector3 forward, float radius)
    {
        float best = SampleOne(groundAt, eye.X, eye.Z);
        if (mid != eye) best = MaxFinite(best, SampleOne(groundAt, mid.X, mid.Z));
        if (radius > 0)
        {
            best = MaxFinite(best, SampleOne(groundAt, eye.X + right.X * radius, eye.Z + right.Z * radius));
            best = MaxFinite(best, SampleOne(groundAt, eye.X - right.X * radius, eye.Z - right.Z * radius));
            best = MaxFinite(best, SampleOne(groundAt, eye.X + forward.X * radius, eye.Z + forward.Z * radius));
            best = MaxFinite(best, SampleOne(groundAt, eye.X - forward.X * radius, eye.Z - forward.Z * radius));
        }
        return best;
    }

    static float SampleOne(Func<float, float, float> groundAt, float x, float z)
    {
        try { return groundAt(x, z); } catch { return float.NaN; }
    }

    static float MaxFinite(float a, float b)
    {
        if (float.IsFinite(a) && float.IsFinite(b)) return MathF.Max(a, b);
        return float.IsFinite(a) ? a : b;
    }
}
