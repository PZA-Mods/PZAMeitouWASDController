// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// The Scrap Carbine of Stobe's Foundry by PZA in the over-the-shoulder and first-person views (2026-12-12, the user: "Our own semi-auto fire
// with a magazine. Works with WASD AND THE CONTROLLER"; "Can I ADS?"):
// - while the steered character holds the Scrap Carbine (FoundryApi version 4, CarbineState) and no flak or artillery gun is manned:
//   a left-mouse press (the mouse look on) or an RT press fires ONE round at what the crosshair is on (semi-automatic: one per press);
//   holding the right mouse button or LT aims down the sights: the lens narrows (AdsLens) and the Foundry tightens the spread;
// - the aim point: the first body or the ground along the crosshair's ray from the camera (AimPoint), so the round goes where the crosshair is
//   at any range (the muzzle sits beside the camera);
// - the magazine and the reload show under the crosshair (Crosshair: ten pips and the reload bar); the Foundry reloads by itself when empty.
// Neither mod references the other: the Foundry's FoundryApi is bound by name (AirCombatLink.TypeName), each member optional.
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

/// <summary>Pure rules of the carbine route (the offline check calls them).</summary>
public static class CarbineRules
{
    /// <summary>The lens while fully down the sights, as a share of the view's lens.</summary>
    public const float AdsLens = 0.55f;
    /// <summary>How fast the lens eases in and out of the sights (share a second).</summary>
    public const float AdsRate = 6f;
    /// <summary>How far the crosshair's ray looks for a body or the ground (u); past it the round flies along the ray.</summary>
    public const float Reach = 3000f, Step = 8f;
    /// <summary>A body for the crosshair's ray: an upright cylinder (u).</summary>
    public const float BodyRadius = 4.5f, BodyHeight = 18f;

    /// <summary>The lens share now: eased toward the sights (1) or away (0) by <paramref name="dt"/> seconds.</summary>
    public static float Ease(float now, bool ads, float dt)
    {
        float target = ads ? 1f : 0f, n = float.IsFinite(now) ? Math.Clamp(now, 0f, 1f) : 0f;
        float k = float.IsFinite(dt) ? Math.Clamp(dt * AdsRate, 0f, 1f) : 1f;
        return n + (target - n) * k;
    }

    /// <summary>The view's lens times the sights' narrowing for an eased share 0..1.</summary>
    public static double Lens(double degrees, float share) =>
        degrees * (1.0 - (1.0 - AdsLens) * (float.IsFinite(share) ? Math.Clamp(share, 0f, 1f) : 0f));

    /// <summary>
    /// Where the crosshair's ray from <paramref name="eye"/> along <paramref name="forward"/> (unit) first meets a body (feet positions) or the
    /// ground (<paramref name="groundAt"/>, NaN where unknown); along the ray at Reach when it meets neither.
    /// </summary>
    public static Vector3 AimPoint(Vector3 eye, Vector3 forward, IReadOnlyList<Vector3> bodies, Func<float, float, float> groundAt)
    {
        if (!(forward.LengthSquared() > 1e-6f)) return eye;
        forward = Vector3.Normalize(forward);
        float best = Reach;
        foreach (var feet in bodies)
            if (BodyHit(eye, forward, feet) is { } t && t < best) best = t;
        for (float s = Step; s < best; s += Step)
        {
            var p = eye + forward * s;
            float g = groundAt(p.X, p.Z);
            if (float.IsFinite(g) && p.Y <= g) return eye + forward * Math.Max(0f, s - Step * 0.5f);
        }
        return eye + forward * best;
    }

    /// <summary>Half the forward cone a round may leave in, degrees off the shooter's facing (2026-12-14, the user: "they can shoot
    /// backwards"): a press aimed wider waits for the turn (AimHold) for up to <see cref="ConeWait"/> seconds, else it is dropped.</summary>
    public const float ConeHalfDeg = 60f, ConeWait = 0.35f;
    /// <summary>Seconds after a shot the shooter keeps facing the crosshair (hip fire).</summary>
    public const float AimAfterShot = 1.0f;

    /// <summary>Whether <paramref name="point"/> lies inside the forward cone of a shooter at <paramref name="feet"/> facing Meitou yaw
    /// <paramref name="yaw"/> (yaw 0 faces +Z, (sin, cos) on X / Z). A point closer than 12 u (straight ahead for the Foundry) or not finite is
    /// inside.</summary>
    public static bool InCone(Vector3 feet, float yaw, Vector3 point)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Z) || !float.IsFinite(yaw)) return true;
        var flat = new Vector2(point.X - feet.X, point.Z - feet.Z);
        if (flat.LengthSquared() < 12f * 12f) return true;
        flat = Vector2.Normalize(flat);
        float cos = flat.X * MathF.Sin(yaw) + flat.Y * MathF.Cos(yaw);
        return cos >= MathF.Cos(ConeHalfDeg * MathF.PI / 180f);
    }

    /// <summary>The distance along the ray to an upright body cylinder at <paramref name="feet"/>, or null.</summary>
    public static float? BodyHit(Vector3 eye, Vector3 forward, Vector3 feet)
    {
        var d = new Vector2(forward.X, forward.Z);
        var o = new Vector2(eye.X - feet.X, eye.Z - feet.Z);
        float a = Vector2.Dot(d, d);
        if (a < 1e-8f) return null;
        float b = 2 * Vector2.Dot(o, d), c = Vector2.Dot(o, o) - BodyRadius * BodyRadius, disc = b * b - 4 * a * c;
        if (disc < 0) return null;
        float t = (-b - MathF.Sqrt(disc)) / (2 * a);
        if (t < 1f) return null;   // the camera sits in it, or it is behind
        float y = eye.Y + forward.Y * t;
        return y >= feet.Y && y <= feet.Y + BodyHeight ? t : null;
    }
}

public static class CarbineLink
{
    static bool s_resolved;
    static long s_probeAt;
    static MethodInfo? s_watch, s_fire, s_state, s_fireRay;
    static PropertyInfo? s_fullAuto;

    /// <summary>The Foundry's "Carbine full auto" setting (FoundryApi v7); false where it has none.</summary>
    static bool FullAuto
    {
        get
        {
            try { return s_fullAuto?.GetValue(null) is true; }
            catch { return false; }
        }
    }

    /// <summary>The steered character holds the Scrap Carbine (last control tick), with its magazine for the crosshair.</summary>
    public static bool Held { get; private set; }
    public static int Rounds { get; private set; }
    public static int Magazine { get; private set; } = 10;
    public static float Reload { get; private set; }
    public static bool NoAmmo { get; private set; }
    /// <summary>The sights' lens share now (0 hip, 1 fully down the sights), eased once a frame.</summary>
    public static float AdsShare { get; private set; }

    /// <summary>The carbine route has the views' buttons: WASD on, a close view, the carbine held, no gun manned.</summary>
    public static bool Active => Held && Driver.On && Views.Current is View.Shoulder or View.First && !AirCombatLink.GunHand && !BuildPan.On;

    /// <summary>The input step's asks for the next tick.</summary>
    /// <summary>The right mouse button held, from the window's mouse (Look.Frame); null where it cannot be read.</summary>
    public static bool? RawRight { get; set; }
    public static bool? RawLeft { get; set; }
    /// <summary>Aiming down the sights now (CATS's aim to call follows it).</summary>
    public static bool AdsNow => s_ads;
    static bool s_firePressed, s_ads;
    /// <summary>The fire button held (left mouse or RT): with the Foundry's full auto on, a round is asked every tick while it is.</summary>
    static bool s_fireHeld;
    static long s_inputAt;
    /// <summary>A press waiting for the turn into the cone (ms, TickCount64; 0 none), and the last shot's time.</summary>
    static long s_pendingSince, s_shotAt;

    /// <summary>
    /// The shooter faces the crosshair now (StrafeHost holds the facing on the camera whatever the Strafe setting): the carbine route is active and
    /// it aims down the sights, a press waits for the turn, or a shot went off within AimAfterShot (2026-12-14, the user: "right clicking and my
    /// character is NOT aiming", "when they run it's ... standing in place aiming").
    /// </summary>
    public static bool AimHold => Active && (s_ads || s_pendingSince != 0
        || s_shotAt != 0 && Environment.TickCount64 - s_shotAt < CarbineRules.AimAfterShot * 1000);

    /// <summary>One frame's input (Driver): a press fires once; the right button or LT held aims down the sights.</summary>
    public static void Input(bool lookOn, bool editing, bool leftPressed, bool rightDown, bool padRtPressed, bool padLtDown, bool leftDown = false, bool padRtDown = false)
    {
        long now = Environment.TickCount64;
        float dt = s_inputAt == 0 ? 0f : Math.Min(0.25f, (now - s_inputAt) / 1000f);
        s_inputAt = now;
        // the right button as the mouse itself holds it (Look.Frame reads it each frame); the tick's input only has the press
        if (RawRight is { } raw)
        {
            if (raw && !rightDown) Counters.Add("carbine.right_held_raw");
            rightDown = raw;
        }
        if (RawLeft is { } rawLeft) leftDown = rawLeft;
        bool mouse = lookOn && !editing;
        // the normal camera's right-button aim (RightFromNormal): back to the normal camera when the button is let go, or when the player
        // changed the view meanwhile (Z / N)
        if (s_fromNormal && (!rightDown || Views.Current != View.Shoulder || !Driver.On))
        {
            bool back = Views.Current == View.Shoulder && Driver.On;
            s_fromNormal = false;
            if (back)
            {
                Views.Set(View.Normal, _ => { });
                Counters.Add("carbine.normal_aim_back");
            }
        }
        s_ads = Active && (mouse && rightDown || s_fromNormal && rightDown || padLtDown);
        if (Active && (mouse && leftPressed || padRtPressed)) s_firePressed = true;
        s_fireHeld = Active && (mouse && leftDown || padRtDown);
        AdsShare = CarbineRules.Ease(AdsShare, s_ads, dt);
    }

    /// <summary>The right button went down in the normal camera with the carbine out (0.13.0, 2026-12-15, the user: "right clicking with the gun
    /// still does nothing... it's not like you can Mouse & KB this yet"): the over-the-shoulder view while it is held, down the sights.</summary>
    static bool s_fromNormal;

    /// <summary>PickedRightDown in the normal camera (Clicks.RightDown): true takes the press (the carbine aims) instead of the game's order.</summary>
    public static bool RightFromNormal()
    {
        if (!Driver.On || Views.Current != View.Normal || !Held || AirCombatLink.GunHand || BuildPan.On) return false;
        s_fromNormal = true;
        Views.Set(View.Shoulder, _ => { });
        Counters.Add("carbine.normal_aim");
        return true;
    }

    /// <summary>A left click the select hook swallowed while the carbine is up (the mouse look off): one press.</summary>
    public static void Clicked()
    {
        s_firePressed = true;
        Counters.Add("carbine.click_fire");
    }

    /// <summary>WASD off or a new world.</summary>
    public static void Off()
    {
        Held = false;
        s_firePressed = s_ads = s_fromNormal = s_fireHeld = false;
        s_pendingSince = s_shotAt = 0;
        AdsShare = 0f;
    }

    static void Resolve()
    {
        if (s_resolved) return;
        long now = Environment.TickCount64;
        if (now - s_probeAt < 10_000 && s_probeAt != 0) return;
        s_probeAt = now;
        if (AirCombatLink.FindType() is not { } t) return;
        s_resolved = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        Type id = typeof(CharacterId);
        s_watch = t.GetMethod("CarbineWatch", flags, [id, typeof(bool)]);
        s_fire = t.GetMethod("CarbineFire", flags, [id, typeof(Vector3), typeof(bool)]);
        // FoundryApi v8 (Foundry 0.17.38): the crosshair's ray, the Foundry zeroes it against the round's own hull test; v7: full auto
        s_fireRay = t.GetMethod("CarbineFireRay", flags, [id, typeof(Vector3), typeof(Vector3), typeof(bool)]);
        s_fullAuto = t.GetProperty("CarbineFullAuto", flags);
        s_state = t.GetMethod("CarbineState", flags, [id, typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(float).MakeByRefType(),
            typeof(float).MakeByRefType(), typeof(bool).MakeByRefType()]);
        Log.Line(s_watch is not null && s_fire is not null && s_state is not null
            ? "Scrap Carbine: Stobe's Foundry's carbine linked (fire and sights in the close views)"
            : "Scrap Carbine: this Stobe's Foundry has no carbine API (needs 0.14.0 or later)");
    }

    static object? Call(MethodInfo? m, object?[] args)
    {
        if (m is null) return null;
        try { return m.Invoke(null, args); }
        catch (Exception e)
        {
            Log.Exception("FoundryApi." + m.Name, e);
            return null;
        }
    }

    /// <summary>
    /// One control tick (WASD on, a close view): watch the steered character's carbine; a press fires at the crosshair's point.
    /// </summary>
    public static void Tick(WorldSession session, CharacterId? who)
    {
        Resolve();
        bool fire = s_firePressed;
        s_firePressed = false;
        bool auto = s_fireHeld && FullAuto;   // full auto: every tick while the button is held; the Foundry keeps the rate
        // watched in the normal camera too (no aim there): Held then tells RightFromNormal the carbine is out
        if (who is not { } id || s_watch is null || Views.Current is not (View.Shoulder or View.First or View.Normal))
        {
            Held = false;
            return;
        }
        Call(s_watch, [id, s_ads]);
        var args = new object?[] { id, 0, 10, 0f, 0f, false };
        Held = Call(s_state, args) is true;
        if (Held)
        {
            (Rounds, Magazine, Reload, NoAmmo) = ((int)args[1]!, (int)args[2]!, (float)args[3]!, (bool)args[5]!);
            Counters.Add(s_ads ? "carbine.ads" : "carbine.held");
        }
        long now = Environment.TickCount64;
        if (!Active)
        {
            s_pendingSince = 0;
            return;
        }
        if ((fire || auto) && s_pendingSince == 0) s_pendingSince = now;
        if (s_pendingSince == 0) return;
        var point = Point(session, id);
        // the forward cone: a round never leaves behind or beside the shooter; the press waits while AimHold turns it to the crosshair
        if (Lead(session, id) is { } lead && !CarbineRules.InCone(lead.Feet, lead.Yaw, point))
        {
            if (now - s_pendingSince <= CarbineRules.ConeWait * 1000)
            {
                Counters.Add("carbine.fire_turning");
                return;
            }
            s_pendingSince = 0;
            Counters.Add("carbine.fire_out_of_cone");
            return;
        }
        s_pendingSince = 0;
        // the crosshair's own ray where the Foundry takes it (it finds the point on the round's hull test: zeroed), else the point
        bool ok = s_fireRay is not null && s_lastRay is { } r
            ? Call(s_fireRay, [id, r.Origin, r.Direction, s_ads]) is true
            : Call(s_fire, [id, point, s_ads]) is true;
        if (ok) s_shotAt = now;
        if (ok || !auto) Counters.Add(ok ? (s_fireRay is not null && s_lastRay is not null ? "carbine.fire_ray" : "carbine.fire_asked") : "carbine.fire_refused");
    }

    static (Vector3 Feet, float Yaw)? Lead(WorldSession session, CharacterId id)
    {
        foreach (var c in session.CurrentSnapshot.Characters)
            if (c.Id == id) return (c.Position, c.Yaw);
        return null;
    }

    /// <summary>The crosshair's point: the camera's ray (ViewEye along the view's yaw and pitch) to the first body or the ground.</summary>
    /// <summary>
    /// Zeroing (2026-12-15, the user: "did we 'zero' it like ... the howitzer/field gun/flak? Because the aim feels weird"): the crosshair's point
    /// from the game's own pick at the crosshair's pixel, the ray and the drawn-body hit the hover, the action pointer and the clicks use
    /// (PlayerInterface.Ray, WorldPicking.PickWhereAt with your own character left out, WorldPicking.PickReach for the ground and floors). The
    /// Foundry fires from the muzzle toward that 3D point, so the muzzle's offset from the camera cancels at every range. Null when a member is
    /// missing (the old ray march then answers).
    /// </summary>
    static Vector3? Picked(CharacterId self)
    {
        if (Driver.Player is not { } player) return null;
        if (!s_pickResolved)
        {
            s_pickResolved = true;
            var pi = player.GetType();
            s_ray = AccessTools.Method(pi, "Ray", [typeof(Vector2)]);
            s_picking = AccessTools.Property(pi, "Picking");
            var wp = s_picking?.PropertyType;
            s_pickWhereAt = wp is null ? null : AccessTools.Method(wp, "PickWhereAt", [typeof(Vector2), typeof(Func<CharacterSnapshot, bool>)]);
            s_pickReach = wp is null ? null : AccessTools.Method(wp, "PickReach", [typeof(Vector3), typeof(Vector3), typeof(float)]);
            Log.Line(s_ray is not null && s_pickWhereAt is not null && s_pickReach is not null
                ? "Scrap Carbine: the crosshair's point comes from the game's own pick (zeroed: the round goes where the crosshair is)"
                : "Scrap Carbine: the game's pick is missing, the crosshair's point is estimated");
        }
        if (s_ray is null || s_picking is null || s_pickWhereAt is null || s_pickReach is null) return null;
        var pixel = Access.Pointer(player);
        if (s_ray.Invoke(player, [pixel]) is not ValueTuple<Vector3, Vector3> ray) return null;
        var (origin, dir) = ray;
        if (!(dir.LengthSquared() > 1e-8f)) return null;
        dir = Vector3.Normalize(dir);
        s_lastRay = (origin, dir);
        var picking = s_picking.GetValue(player);
        if (picking is null) return null;
        Func<CharacterSnapshot, bool> accept = c => c.Id != self;
        float t = CarbineRules.Reach;
        if (s_pickWhereAt.Invoke(picking, [pixel, accept]) is ValueTuple<CharacterId, float> body && float.IsFinite(body.Item2) && body.Item2 > 0)
            t = body.Item2;
        if (s_pickReach.Invoke(picking, [origin, dir, CarbineRules.Reach]) is ValueTuple<float, float?> reach && float.IsFinite(reach.Item1) && reach.Item1 > 0)
            t = MathF.Min(t, reach.Item1);
        return origin + dir * t;
    }

    static bool s_pickResolved;
    /// <summary>The crosshair's ray of the last pick (CarbineFireRay), null when the pick failed.</summary>
    static (Vector3 Origin, Vector3 Direction)? s_lastRay;
    static MethodInfo? s_ray, s_pickWhereAt, s_pickReach;
    static PropertyInfo? s_picking;

    /// <summary>Resolves the current crosshair/ADS world aim point for <paramref name="self"/> (reused by Stobe Behemoth radial weapons).</summary>
    internal static Vector3? PickAimPoint(object player, CharacterId self)
    {
        try
        {
            if (Picked(self) is { } exact && float.IsFinite(exact.X)) return exact;
        }
        catch (Exception) { }
        if (Access.View(player)?.Local is { } session)
        {
            var pt = Point(session, self);
            if (float.IsFinite(pt.X)) return pt;
        }
        return null;
    }

    static Vector3 Point(WorldSession session, CharacterId self)
    {
        s_lastRay = null;
        try
        {
            if (Picked(self) is { } exact && float.IsFinite(exact.X))
            {
                Counters.Add("carbine.aim_pick");
                return exact;
            }
        }
        catch (Exception e)
        {
            Log.Exception("carbine pick", e);
            s_ray = null;   // the old ray march from now on
        }
        Counters.Add("carbine.aim_estimated");
        var rig = session.Camera.Strategy;
        float yaw = rig.Yaw, pitch = Views.Pitch;
        var back = new Vector3(MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch), MathF.Cos(pitch) * MathF.Cos(yaw));
        var eye = AirCombatLink.ViewEye;
        if (!float.IsFinite(eye.X))
        {
            Counters.Add("carbine.no_eye");
            return new Vector3(float.NaN);
        }
        var bodies = new List<Vector3>();
        foreach (var c in session.CurrentSnapshot.Characters)
            if (c.Id != self) bodies.Add(c.Position);
        float refY = eye.Y;
        return CarbineRules.AimPoint(eye, -back, bodies, (x, z) => Access.EyeGroundAt(session.Camera, x, z, refY));
    }
}
