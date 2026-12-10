// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The Gun view with PZA's Air Combat (user 2026-12-04: "I want this to be compatible with WASD/Controller support (imagine sitting in this and
// being instantly in the 3rd person view with its crosshair? Lol)"). Air Combat's public door, AirCombatApi (v1, its commit 95ff33f), is found by
// type name: neither mod references the other. While the steered character mans a flak mount:
// - the view goes to the Gun view at once: the camera behind the breech, looking along the barrel (the view it had comes back after);
// - the mouse / right stick aim the gun (Aim each tick: a hold that lapses 30 ticks after the last call, then the gun's own aim and fire resume);
// - left mouse / RT fire (Fire every tick while held: one shell per reload);
// - the crosshair takes the hit chance's colour, with a reload bar under it;
// - pad B or Shift+Enter leaves the gun (Air Combat's own "Leave the flak gun" works as before).
// No move order, jump or tumble while manning. Z / N still switch to the shoulder or first-person view (the gun's own aim takes over there).
// With WASD Control off or Air Combat not installed nothing here runs.
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

/// <summary>The Gun view's rules with no game attached (pure: the check and the fuzzer).</summary>
public static class GunRules
{
    /// <summary>The boom behind the breech and the lift of the look point over it (world units, 10 to the metre).</summary>
    public const float Boom = 16f, Lift = 4f;
    /// <summary>The view tilt range when Air Combat's limits are unusable: 85 degrees up to 5 degrees down (radians, positive looks down).</summary>
    public const float DefaultUp = -1.4835f, DefaultDown = 0.0873f;

    /// <summary>An angle wrapped into (-pi, pi]; 0 for a non-finite angle.</summary>
    public static float Wrap(float a)
    {
        if (!float.IsFinite(a)) return 0;
        a = MathF.IEEERemainder(a, MathF.Tau);
        return a <= -MathF.PI ? a + MathF.Tau : a;
    }

    /// <summary>The camera rig's yaw (it looks along (-sin y, -cos y)) as the gun's yaw (F169: a yaw faces (sin g, cos g)), and back.</summary>
    public static float GunYaw(float camYaw) => Wrap(camYaw + MathF.PI);
    public static float CamYaw(float gunYaw) => Wrap(gunYaw + MathF.PI);

    /// <summary>The views' tilt (positive looks down) as the gun's pitch (above the horizon), and back.</summary>
    public static float GunPitch(float viewPitch) => float.IsFinite(viewPitch) ? -viewPitch : 0;
    public static float ViewPitch(float gunPitch) => float.IsFinite(gunPitch) ? -gunPitch : 0;

    /// <summary>The view tilt range for the gun's pitch arc (pitchMin..pitchMax above the horizon); the default arc for unusable limits.</summary>
    public static (float Up, float Down) TiltRange(float pitchMin, float pitchMax)
    {
        if (!float.IsFinite(pitchMin) || !float.IsFinite(pitchMax) || pitchMin > pitchMax) return (DefaultUp, DefaultDown);
        float up = -Math.Clamp(pitchMax, -1.55f, 1.55f), down = -Math.Clamp(pitchMin, -1.55f, 1.55f);
        return (up, down);
    }

    /// <summary>
    /// What one input step asks of the gun (2026-12-06, the user in game: "left-clicking fires nothing"): fire while the left button is held with
    /// the mouse look on and no text box has the keys, or while RT is held; <c>NoLook</c>: the left button is held but the mouse look is off (the
    /// pointer is free, so the click goes to the game's select, which Clicks.GunClick turns into a shot on release).
    /// </summary>
    public static (bool Fire, bool NoLook) FireAsk(bool lookOn, bool editing, bool leftDown, bool padTrigger) =>
        ((!editing && leftDown && lookOn) || padTrigger, !editing && leftDown && !lookOn);

    /// <summary>A yaw held inside the arc yawMin..yawMax (a full circle wraps only); the arc's nearer end when outside.</summary>
    public static float ClampYaw(float yaw, float yawMin, float yawMax)
    {
        yaw = Wrap(yaw);
        if (!float.IsFinite(yawMin) || !float.IsFinite(yawMax) || yawMax - yawMin >= MathF.Tau - 1e-3f || yawMin > yawMax) return yaw;
        float mid = (yawMin + yawMax) / 2, off = Wrap(yaw - mid), half = (yawMax - yawMin) / 2;
        return Wrap(mid + Math.Clamp(off, -half, half));
    }

    /// <summary>
    /// The view on a manning edge: starting to man a gun goes to the Gun view and keeps the view it had (never Gun itself); leaving it gives that
    /// view back if the Gun view is still on. Between the edges the player's own switches (Z, N) are left alone.
    /// </summary>
    public static (View Next, View Saved) Transition(bool manning, bool wasManning, View current, View saved)
    {
        if (manning && !wasManning) return (View.Gun, current == View.Gun ? View.Normal : current);
        if (!manning && wasManning) return (current == View.Gun ? (saved == View.Gun ? View.Normal : saved) : current, View.Normal);
        if (!manning && current == View.Gun) return (View.Normal, View.Normal);   // never a Gun view without a gun
        return (current, saved == View.Gun ? View.Normal : saved);
    }

    /// <summary>The crosshair colour for a hit chance: Kenshi's ink at 0, a desert green at 1 (alpha kept).</summary>
    public static Vector4 Tint(Vector4 ink, float chance)
    {
        float c = float.IsFinite(chance) ? Math.Clamp(chance, 0, 1) : 0;
        var hit = new Vector4(0.55f, 0.85f, 0.35f, ink.W);
        return Vector4.Lerp(ink, hit, c);
    }

    /// <summary>The look point and boom of the Gun view: behind the breech, looking along the aim (eye = target + back · distance).</summary>
    public static (Vector3 Target, float Distance) Pose(Vector3 pivot, float camYaw, float viewPitch, Func<float, float, float>? groundAt = null, float clearance = 4f)
    {
        var target = pivot + new Vector3(0, Lift, 0);
        float distance = Boom;
        var back = new Vector3(MathF.Cos(viewPitch) * MathF.Sin(camYaw), MathF.Sin(viewPitch), MathF.Cos(viewPitch) * MathF.Cos(camYaw));
        if (groundAt is not null && back.Y < -0.05f)
        {
            var eye = target + back * distance;
            float g;
            try { g = groundAt(eye.X, eye.Z); } catch { g = float.NaN; }
            if (float.IsFinite(g) && eye.Y < g + clearance) distance = Math.Clamp((g + clearance - target.Y) / back.Y, 3f, Boom);
        }
        return (target, distance);
    }
}

public static class AirCombatLink
{
    public const string TypeName = "PZA.AirCombat.Meitou.AirCombatApi";

    static bool s_resolved;
    static long s_probeAt;
    static int s_version;
    static MethodInfo? s_manning, s_pose, s_limits, s_aim, s_fire, s_reload, s_chance, s_leave, s_aiming, s_onSpot;

    /// <summary>What the bind missed (empty: all there); for the log and the offline check.</summary>
    public static string Missing { get; private set; } = "";
    /// <summary>The offline check's stand-in (null: the real lookup).</summary>
    internal static Func<Type?>? TypeOverride;

    /// <summary>The mount the steered character mans (0: none) and what the crosshair shows.</summary>
    public static int Mount { get; private set; }
    public static float HitChance { get; private set; }
    public static float Reload { get; private set; }
    public static Vector3 Pivot { get; private set; }
    /// <summary>The Gun view drives the gun now (the crosshair's tint, the clicks' rule, the pad's RT / B).</summary>
    public static bool GunActive => Mount != 0 && Driver.On && Views.Current == View.Gun;

    /// <summary>The input step's asks for the next tick: fire held, leave pressed.</summary>
    public static bool FireHeld, LeavePressed;

    /// <summary>The input step (Driver): the mouse and the pad's fire (GunRules.FireAsk); a held left button with the mouse look off is
    /// counted (gun.fire_nolook: its click fires on release through Clicks.GunClick).</summary>
    public static void Input(bool lookOn, bool editing, bool leftDown, bool padTrigger)
    {
        var (fire, noLook) = GunRules.FireAsk(lookOn, editing, leftDown, padTrigger);
        if (fire) FireHeld = true;
        if (noLook) Counters.Add("gun.fire_nolook");
    }

    /// <summary>A left click in the Gun view that the select hook swallowed (Clicks.AllowSelect): it fires on the next tick.</summary>
    public static void Clicked()
    {
        FireHeld = true;
        Counters.Add("gun.fire_click");
    }

    /// <summary>The asks since the last tick, taken (cleared) by the tick.</summary>
    public static (bool Fire, bool Leave) TakeAsks()
    {
        var asks = (FireHeld, LeavePressed);
        FireHeld = LeavePressed = false;
        return asks;
    }

    static bool s_wasManning;
    static View s_saved = View.Normal;

    public static bool Available
    {
        get
        {
            Resolve();
            return s_manning is not null;
        }
    }

    /// <summary>Binds AirCombatApi once it is loaded (looked for again every 10 seconds until then; mods load in any order).</summary>
    static void Resolve()
    {
        if (s_resolved) return;
        long now = Environment.TickCount64;
        if (now - s_probeAt < 10_000 && s_probeAt != 0) return;
        s_probeAt = now;
        var t = TypeOverride is not null ? TypeOverride() : AccessTools.TypeByName(TypeName);
        if (t is null) return;
        Bind(t);
    }

    /// <summary>Binds every member by name and shape; logs what is missing. Needs Manning and MountPose to work at all.</summary>
    internal static void Bind(Type t)
    {
        s_resolved = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
        Type id = typeof(CharacterId), i = typeof(int), f = typeof(float), fOut = typeof(float).MakeByRefType(), v3Out = typeof(Vector3).MakeByRefType();
        s_version = t.GetField("Version", flags)?.GetValue(null) is int ver ? ver : 0;
        s_manning = t.GetMethod("Manning", flags, [id, typeof(int).MakeByRefType()]);
        s_pose = t.GetMethod("MountPose", flags, [i, v3Out, fOut, fOut]);
        s_limits = t.GetMethod("MountLimits", flags, [i, fOut, fOut, fOut, fOut]);
        s_aim = t.GetMethod("Aim", flags, [i, f, f]);
        s_fire = t.GetMethod("Fire", flags, [i]);
        s_reload = t.GetMethod("Reload", flags, [i]);
        s_chance = t.GetMethod("HitChance", flags, [i]);
        s_leave = t.GetMethod("Leave", flags, [id]);
        s_aiming = t.GetProperty("Aiming", flags)?.GetGetMethod();   // version 2, optional: choosing a spot to shell
        s_onSpot = t.GetMethod("OnSpot", flags, [i]);                // version 3, optional: the gun has a spot order and shells it itself
        var miss = new List<string>();
        if (s_manning is null) miss.Add("Manning");
        if (s_pose is null) miss.Add("MountPose");
        if (s_limits is null) miss.Add("MountLimits");
        if (s_aim is null) miss.Add("Aim");
        if (s_fire is null) miss.Add("Fire");
        if (s_reload is null) miss.Add("Reload");
        if (s_chance is null) miss.Add("HitChance");
        if (s_leave is null) miss.Add("Leave");
        if (s_pose is null) s_manning = null;   // no view without the gun's pose
        Missing = string.Join(", ", miss);
        Log.Line(Missing == ""
            ? Strings.Format("log.aircombat_linked", s_version)
            : Strings.Format("log.aircombat_partial", s_version, Missing));
    }

    /// <summary>For the offline check: binds again on the next call.</summary>
    internal static void Unbind()
    {
        s_resolved = false;
        s_probeAt = 0;
        s_manning = s_pose = s_limits = s_aim = s_fire = s_reload = s_chance = s_leave = s_aiming = s_onSpot = null;
        Missing = "";
        Mount = 0;
        s_wasManning = false;
        s_saved = View.Normal;
    }

    static T Call<T>(MethodInfo? m, object?[] args, T fallback)
    {
        if (m is null) return fallback;
        try { return m.Invoke(null, args) is T r ? r : fallback; }
        catch (Exception e)
        {
            Log.Exception("AirCombatApi." + m.Name, e);
            return fallback;
        }
    }

    /// <summary>Whether <paramref name="id"/> mans a mount now, and which.</summary>
    public static bool Manning(CharacterId id, out int mount)
    {
        mount = 0;
        if (!Available) return false;
        var args = new object?[] { id, 0 };
        if (!Call(s_manning, args, false)) return false;
        mount = args[1] is int m ? m : 0;
        return mount != 0;
    }

    /// <summary>WASD Control off or a new world: nothing is manned for the view; the view itself is the driver's.</summary>
    public static void Off()
    {
        Mount = 0;
        s_wasManning = false;
        s_saved = View.Normal;
        FireHeld = LeavePressed = false;
    }

    /// <summary>
    /// One control tick (WASD Control on): <paramref name="gunner"/> is the steered character (or the last one, when the game holds it).
    /// True while it mans a gun: the driver then sends no move, jump or tumble this tick.
    /// </summary>
    public static bool Tick(WorldSession session, CharacterId? gunner, Action<string> notice)
    {
        int mount = 0;
        bool manning = gunner is { } g && Manning(g, out mount);
        // Air Combat 0.8.1 (user 2026-12-08: "Shell here ... put me into 3rd/1st person mode and wouldn't let me mark a location"): while a spot
        // is being chosen the Gun view stays out; it comes when the choice is over
        if (manning && Call(s_aiming, [], false)) { manning = false; Counters.Add("gun.aiming_skip"); }
        // Air Combat 0.8.2 (user 2026-12-09: "the character will just man the gun ... and then it does nothing unless you fire"): a gun with a spot
        // order shells it by itself; the Gun view's held aim would take that from it, so the view stays out until the order is ceased
        if (manning && Call(s_onSpot, [mount], false)) { manning = false; Counters.Add("gun.spot_skip"); }
        var (next, saved) = GunRules.Transition(manning, s_wasManning, Views.Current, s_saved);
        if (!manning && s_wasManning) Counters.Add("gun.leave_seen");
        bool entering = manning && !s_wasManning;
        s_saved = saved;
        s_wasManning = manning;
        Mount = manning ? mount : 0;
        if (next != Views.Current) Views.Set(next, notice);
        if (entering) Enter(session, mount);   // after Set: entering a view from the normal camera resets the tilt
        var (fire, leave) = TakeAsks();
        if (TestHook.Live)
        {
            fire |= TestHook.TakeGunFire();
            leave |= TestHook.TakeGunLeave();
        }
        if (!manning) return false;

        var args = new object?[] { mount, Vector3.Zero, 0f, 0f };
        if (Call(s_pose, args, false) && args[1] is Vector3 pivot) Pivot = pivot;
        HitChance = Call(s_chance, [mount], 0f);
        Reload = Call(s_reload, [mount], 0f);
        Counters.Add("gun.manning");
        if (Views.Current != View.Gun) return true;   // the shoulder / first-person view: the gun aims itself

        var rig = session.Camera.Strategy;
        if (TestHook.Live && TestHook.GunAim is { } test)
        {
            // the headless run's aim: the view turns to it, so the picture shows what the gun aims at
            rig.Rotate(GunRules.Wrap(GunRules.CamYaw(test.Yaw) - rig.Yaw));
            Views.Pitch = Math.Clamp(GunRules.ViewPitch(test.Pitch), Views.GunUp, Views.GunDown);
            Counters.Add("gun.test_aim");
        }
        float yaw = GunRules.GunYaw(rig.Yaw), pitch = GunRules.GunPitch(Views.Pitch);
        if (Call(s_aim, [mount, yaw, pitch], false)) Counters.Add("gun.aim");
        if (fire && Call(s_fire, [mount], false))
        {
            Counters.Add("gun.fire");
            Log.Line(Strings.Format("log.gun_fire", mount));
        }
        else if (fire) Counters.Add("gun.fire_refused");   // asked, but Air Combat's Fire said no (reloading, no ammo, a missing call)
        if (leave && gunner is { } who && Call(s_leave, [who], false))
        {
            Counters.Add("gun.leave_asked");
            Log.Line(Strings.Format("log.gun_leave", mount));
        }
        return true;
    }

    /// <summary>Starting to man a gun: the view looks along the barrel, with the gun's tilt range.</summary>
    static void Enter(WorldSession session, int mount)
    {
        var lim = new object?[] { mount, 0f, 0f, 0f, 0f };
        var (up, down) = Call(s_limits, lim, false) ? GunRules.TiltRange((float)lim[3]!, (float)lim[4]!) : (GunRules.DefaultUp, GunRules.DefaultDown);
        Views.SetGunRange(up, down);
        var pose = new object?[] { mount, Vector3.Zero, 0f, 0f };
        if (Call(s_pose, pose, false))
        {
            var rig = session.Camera.Strategy;
            rig.Rotate(GunRules.Wrap(GunRules.CamYaw((float)pose[2]!) - rig.Yaw));
            Views.Pitch = Math.Clamp(GunRules.ViewPitch((float)pose[3]!), up, down);
            if (pose[1] is Vector3 p) Pivot = p;
        }
        Counters.Add("gun.enter");
        Log.Line(Strings.Format("log.gun_enter", mount));
    }
}
