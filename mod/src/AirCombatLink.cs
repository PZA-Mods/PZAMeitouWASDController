// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The Gun view with Stobe's Foundry (user 2026-12-04: "I want this to be compatible with WASD/Controller support (imagine sitting in this and
// being instantly in the 3rd person view with its crosshair? Lol)"). The Foundry's public door, FoundryApi (v1, its commit 95ff33f), is found by
// type name: neither mod references the other. While the steered character mans a flak mount:
// - the view goes to the Gun view at once: the camera behind the breech, looking along the barrel (the view it had comes back after);
// - the mouse / right stick aim the gun (Aim each tick: a hold that lapses 30 ticks after the last call, then the gun's own aim and fire resume);
// - left mouse / RT fire (Fire every tick while held: one shell per reload);
// - the crosshair takes the hit chance's colour, with a reload bar under it;
// - pad B or Shift+Enter leaves the gun (the Foundry's own "Leave the flak gun" works as before).
// No move order, jump or tumble while manning. Z / N still switch to the shoulder or first-person view (the gun's own aim takes over there).
// With WASD Control off or the Foundry not installed nothing here runs.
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
    /// <summary>The view tilt range when the Foundry's limits are unusable: 85 degrees up to 5 degrees down (radians, positive looks down).</summary>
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
    public const string TypeName = "PZA.AirCombat.Meitou.FoundryApi";
    /// <summary>Its name before Foundry 0.17.43, tried second.</summary>
    public const string OldTypeName = "PZA.AirCombat.Meitou.AirCombatApi";
    /// <summary>Stobe's Foundry's API type when it is loaded (FoundryApi, or AirCombatApi in an older Foundry).</summary>
    internal static Type? FindType() => AccessTools.TypeByName(TypeName) ?? AccessTools.TypeByName(OldTypeName);

    static bool s_resolved;
    static long s_probeAt;
    static int s_version;
    static MethodInfo? s_manning, s_pose, s_limits, s_aim, s_fire, s_reload, s_chance, s_leave, s_aiming, s_onSpot;
    static MethodInfo? s_behemothRiding, s_behemothWeaponName, s_behemothWeaponNeedsAim, s_behemothFire;
    static MethodInfo? s_charges, s_detonate, s_carBombIn;
    static PropertyInfo? s_behemothWeaponCountProp;
    static FieldInfo? s_behemothWeaponCountField;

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
    /// <summary>
    /// 0.12.2-test.4 (user 2026-12-12: "third person camera doesn't work with the guns?"): the player's hand is on the gun in the Gun view AND in
    /// the over-the-shoulder and first-person views (before, those two let the gun aim itself: the mouse and RT did nothing). The Normal view
    /// (the strategy camera) still leaves the gun to its crew rules.
    /// </summary>
    public static bool GunHand => Mount != 0 && Driver.On && Views.Current is View.Gun or View.Shoulder or View.First;

    /// <summary>The shoulder / first-person eye the frame placed last (Driver.View; NaN: none yet), for the aim in those views.</summary>
    public static Vector3 ViewEye = new(float.NaN);

    /// <summary>How far the shoulder / first-person crosshair looks for the ground, u (300 m: past every gun's range).</summary>
    public const float SightReach = 3000f, SightStep = 10f;

    /// <summary>
    /// The camera's (yaw, view pitch) that point the Gun view's sight (from <paramref name="sightEye"/>, the pivot + Lift) at the place the
    /// shoulder / first-person crosshair sees on the ground (from <paramref name="eye"/> along the view's look). Null: the look meets no
    /// ground within SightReach (the sky): the caller aims along the look itself. Pure, with the ground as a function (x, z) -> height.
    /// </summary>
    public static (float CamYaw, float ViewPitch)? SightFromView(Vector3 eye, float camYaw, float viewPitch, Vector3 sightEye, Func<float, float, float> groundAt)
    {
        if (!float.IsFinite(eye.X + eye.Y + eye.Z + camYaw + viewPitch + sightEye.X + sightEye.Y + sightEye.Z)) return null;
        var look = -new Vector3(MathF.Cos(viewPitch) * MathF.Sin(camYaw), MathF.Sin(viewPitch), MathF.Cos(viewPitch) * MathF.Cos(camYaw));
        float before = 0;
        for (float s = SightStep; s <= SightReach; s += SightStep)
        {
            var p = eye + look * s;
            float g;
            try { g = groundAt(p.X, p.Z); } catch { g = float.NaN; }
            if (!float.IsFinite(g) || p.Y > g) { before = s; continue; }
            float lo = before, hi = s;
            for (int k = 0; k < 12; k++)
            {
                float mid = 0.5f * (lo + hi);
                var q = eye + look * mid;
                float gq;
                try { gq = groundAt(q.X, q.Z); } catch { gq = float.NaN; }
                if (float.IsFinite(gq) && q.Y <= gq) hi = mid; else lo = mid;
            }
            var hit = eye + look * hi;
            var n = hit - sightEye;
            if (n.LengthSquared() < 1f) return null;
            n = Vector3.Normalize(n);
            return (MathF.Atan2(-n.X, -n.Z), MathF.Asin(Math.Clamp(-n.Y, -1f, 1f)));
        }
        return null;
    }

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

    /// <summary>Binds FoundryApi once it is loaded (looked for again every 10 seconds until then; mods load in any order).</summary>
    static void Resolve()
    {
        if (s_resolved) return;
        long now = Environment.TickCount64;
        if (now - s_probeAt < 10_000 && s_probeAt != 0) return;
        s_probeAt = now;
        var t = TypeOverride is not null ? TypeOverride() : FindType();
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
        // version 9, optional: Stobe Behemoth shoulder-mounted weapons radial
        s_behemothRiding = t.GetMethod("BehemothRiding", flags, [id, typeof(int).MakeByRefType()]);
        s_behemothWeaponCountProp = t.GetProperty("BehemothWeaponCount", flags);
        s_behemothWeaponCountField = t.GetField("BehemothWeaponCount", flags);
        s_behemothWeaponName = t.GetMethod("BehemothWeaponName", flags, [i]);
        s_behemothWeaponNeedsAim = t.GetMethod("BehemothWeaponNeedsAim", flags, [i]);
        s_behemothFire = t.GetMethod("BehemothFire", flags, [i, i, typeof(Vector3)]);
        // version 10, all three or none: the player's IEDs on command (IedDial)
        bool ieds = s_version >= 10;
        s_charges = ieds ? t.GetMethod("CommandCharges", flags, [i.MakeByRefType(), i.MakeByRefType()]) : null;
        s_detonate = ieds ? t.GetMethod("DetonateCommandCharges", flags, Type.EmptyTypes) : null;
        s_carBombIn = ieds ? t.GetMethod("CarBombIn", flags, [i]) : null;
        var miss = new List<string>();
        if (ieds && (s_charges is null || s_detonate is null || s_carBombIn is null))
        {
            miss.Add("CommandCharges / DetonateCommandCharges / CarBombIn");
            s_charges = s_detonate = s_carBombIn = null;
        }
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
        s_behemothRiding = s_behemothWeaponName = s_behemothWeaponNeedsAim = s_behemothFire = null;
        s_charges = s_detonate = s_carBombIn = null;
        s_behemothWeaponCountProp = null;
        s_behemothWeaponCountField = null;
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
            Log.Exception("FoundryApi." + m.Name, e);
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

    /// <summary>FoundryApi version 10 or newer is bound: the player's IEDs on command.</summary>
    public static bool HasCommandCharges
    {
        get
        {
            Resolve();
            return s_charges is not null;
        }
    }

    /// <summary>The player's charges that <see cref="DetonateCommandCharges"/> would set off; false (and zeros) for none.</summary>
    public static bool CommandCharges(out int planted, out int carBombs)
    {
        (planted, carBombs) = (0, 0);
        if (!HasCommandCharges) return false;
        var args = new object?[] { 0, 0 };
        if (!Call(s_charges, args, false)) return false;
        (planted, carBombs) = (args[0] is int p ? p : 0, args[1] is int c ? c : 0);
        return true;
    }

    /// <summary>Sets them all off at the next tick (IedDial asks the player twice first).</summary>
    public static bool DetonateCommandCharges() => HasCommandCharges && Call(s_detonate, [], false);

    /// <summary>Whether VehicleFramework vehicle <paramref name="vehicleId"/> carries one of them.</summary>
    public static bool CarBombIn(int vehicleId) => HasCommandCharges && Call(s_carBombIn, [vehicleId], false);

    /// <summary>True when FoundryApi v9+ Behemoth weapon hooks are bound.</summary>
    public static bool HasBehemoth
    {
        get
        {
            Resolve();
            return s_behemothRiding is not null && s_behemothFire is not null;
        }
    }

    /// <summary>Whether <paramref name="id"/> is mounted on Stobe's shoulder now, and which behemoth id.</summary>
    public static bool BehemothRiding(CharacterId id, out int behemothId)
    {
        behemothId = 0;
        if (!HasBehemoth) return false;
        var args = new object?[] { id, 0 };
        if (!Call(s_behemothRiding, args, false)) return false;
        behemothId = args[1] is int b ? b : 0;
        return behemothId != 0;
    }

    /// <summary>Number of Stobe Behemoth weapons (8 in FoundryApi v9).</summary>
    public static int BehemothWeaponCount
    {
        get
        {
            Resolve();
            try
            {
                if (s_behemothWeaponCountProp?.GetValue(null) is int p && p > 0) return p;
                if (s_behemothWeaponCountField?.GetValue(null) is int f && f > 0) return f;
            }
            catch (Exception) { }
            return 8;
        }
    }

    /// <summary>Display name of Stobe weapon <paramref name="index"/> (API string, falling back to local Strings).</summary>
    public static string BehemothWeaponName(int index)
    {
        Resolve();
        string? name = Call<string?>(s_behemothWeaponName, [index], null);
        return !string.IsNullOrWhiteSpace(name) ? name : Strings.Get("behemoth.w" + index);
    }

    /// <summary>Whether Stobe weapon <paramref name="index"/> aims at the crosshair/ADS point (0..4) or triggers instantly (5..7).</summary>
    public static bool BehemothWeaponNeedsAim(int index)
    {
        Resolve();
        return Call(s_behemothWeaponNeedsAim, [index], index < 5);
    }

    /// <summary>Queues Stobe weapon <paramref name="weaponIndex"/> on <paramref name="behemothId"/> toward <paramref name="aimPoint"/>.</summary>
    public static bool BehemothFire(int behemothId, int weaponIndex, Vector3 aimPoint) =>
        HasBehemoth && Call(s_behemothFire, [behemothId, weaponIndex, aimPoint], false);

    /// <summary>Behemoth id the currently controlled player character is riding, or 0.</summary>
    public static int RidingBehemoth(object player)
    {
        if (!HasBehemoth) return 0;
        var lead = Driver.ControlledId ?? Access.GetFollow(player);
        return lead is { } id && BehemothRiding(id, out int bid) ? bid : 0;
    }

    /// <summary>Fires Stobe weapon <paramref name="weaponIndex"/> from the radial menu at the crosshair/ADS aim point (or instantly for Stomp/Sweep/Roar).</summary>
    public static bool FireBehemothFromRadial(object player, int weaponIndex)
    {
        if (!HasBehemoth) return false;
        if ((Driver.ControlledId ?? Access.GetFollow(player)) is not { } lead) return false;
        if (!BehemothRiding(lead, out int bid)) return false;
        Vector3 aim = Vector3.Zero;
        if (BehemothWeaponNeedsAim(weaponIndex))
        {
            if (CarbineLink.PickAimPoint(player, lead) is { } pt && float.IsFinite(pt.X)) aim = pt;
            else if (Access.View(player)?.CurrentSnapshot?.Characters.FirstOrDefault(c => c.Id == lead) is { } snap) aim = snap.Position;
        }
        bool ok = BehemothFire(bid, weaponIndex, aim);
        Counters.Add(ok ? "behemoth.fire." + weaponIndex : "behemoth.fire_failed." + weaponIndex);
        if (ok) Access.Notice(player, Strings.Format("notice.behemoth_fire", BehemothWeaponName(weaponIndex)));
        return ok;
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
        // Foundry 0.8.1 (user 2026-12-08: "Shell here ... put me into 3rd/1st person mode and wouldn't let me mark a location"): while a spot
        // is being chosen the Gun view stays out; it comes when the choice is over
        if (manning && Call(s_aiming, [], false)) { manning = false; Counters.Add("gun.aiming_skip"); }
        // Foundry 0.8.2 (user 2026-12-09: "the character will just man the gun ... and then it does nothing unless you fire"): a gun with a spot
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
        var rig = session.Camera.Strategy;
        if (Views.Current != View.Gun)
        {
            if (!GunHand) return true;   // the Normal view: the gun aims itself
            // 0.12.2-test.4: the shoulder / first-person view aims the gun at what its crosshair sees on the ground (the sight's angles from the
            // pivot, so Stobe's Foundry lays its shot on that point); on the sky, along the look
            float refY = ViewEye.Y;
            var sightEye = Pivot + new Vector3(0, GunRules.Lift, 0);
            var (cy, vp) = SightFromView(ViewEye, rig.Yaw, Views.Pitch, sightEye, (x, z) => Access.EyeGroundAt(session.Camera, x, z, refY))
                is { } s ? s : (rig.Yaw, Views.Pitch);
            if (Call(s_aim, [mount, GunRules.GunYaw(cy), GunRules.GunPitch(vp)], false)) Counters.Add("gun.aim_view");
            FireAndLeave(session, mount, gunner, fire, leave);
            return true;
        }

        if (TestHook.Live && TestHook.GunAim is { } test)
        {
            // the headless run's aim: the view turns to it, so the picture shows what the gun aims at
            rig.Rotate(GunRules.Wrap(GunRules.CamYaw(test.Yaw) - rig.Yaw));
            Views.Pitch = Math.Clamp(GunRules.ViewPitch(test.Pitch), Views.GunUp, Views.GunDown);
            Counters.Add("gun.test_aim");
        }
        float yaw = GunRules.GunYaw(rig.Yaw), pitch = GunRules.GunPitch(Views.Pitch);
        if (Call(s_aim, [mount, yaw, pitch], false)) Counters.Add("gun.aim");
        FireAndLeave(session, mount, gunner, fire, leave);
        return true;
    }

    static void FireAndLeave(WorldSession session, int mount, CharacterId? gunner, bool fire, bool leave)
    {
        if (fire && Call(s_fire, [mount], false))
        {
            Counters.Add("gun.fire");
            Log.Line(Strings.Format("log.gun_fire", mount));
        }
        else if (fire) Counters.Add("gun.fire_refused");   // asked, but the Foundry's Fire said no (reloading, no ammo, a missing call)
        if (leave && gunner is { } who)
        {
            // 0.12.3-strafe.7: on a vehicle-mounted gun (Gun Hauler / Flak Hauler), Foundry's Leave cannot unseat a VehicleFramework rider,
            // so the next tick re-assigns the gunner and snaps back into Gun view; leave the vehicle seat too when riding.
            if (VehicleDrive.Role != RideRole.None) VehicleLink.Leave(SessionView.Of(session)!, who);
            if (Call(s_leave, [who], false))
            {
                Counters.Add("gun.leave_asked");
                Log.Line(Strings.Format("log.gun_leave", mount));
            }
        }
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
