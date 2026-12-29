// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Tier 2 visual 3D pitch & bank for controlled flight.
// - Patches Meitou's private static CharacterRenderer.WorldOf(in CharacterInstance, CharacterAsset, float) with an optional Harmony postfix.
// - For the one actively flying character (matched by DrawKey), rotates the local skeleton around its pelvis pivot (PivotY = 9.5 u) by
//   CreateRotationX(pitch) * CreateRotationZ(roll) before WorldOf's scale, yaw, lowering, and translation. Because CharacterRenderer.Track
//   copies WorldOf's result into World / PreviousWorld immediately, DLSS/FSR/TAA motion vectors, shadows, and bone meshes inherit the 3D
//   attitude automatically.
// - Smoothly eases Pitch and Roll per render frame (like Views.EasePitch) so 30 Hz sim ticks look fluid at 120+ FPS.
// - Graceful fallback: if WorldOf's signature changes in a future Meitou release, Installed stays false and flight runs upright (Tier 1).
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

/// <summary>Display-only ground dust/splash burst queued by FlightSystem on takeoff or landing.</summary>
public readonly record struct FlightDust(Vector3 At, bool Takeoff, bool Wet);

public static class FlightVisual
{
    /// <summary>Pelvis pivot height in local skeleton units (decimetres): pitching/banking rotates around the torso, not the feet.</summary>
    public const float PivotY = 9.5f;
    /// <summary>Per-frame exponential easing time constant (seconds).</summary>
    public const float EaseSeconds = 0.045f;

    /// <summary>Whether the Harmony postfix on CharacterRenderer.WorldOf is installed.</summary>
    public static bool Installed { get; private set; }
    /// <summary>Number of frames the postfix rotated the flying character (falsifier for an inlined WorldOf).</summary>
    public static long Fired => Interlocked.Read(ref s_fired);

    static long s_fired;
    static bool s_active;
    static long s_activeKey;
    static float s_shownPitch, s_shownRoll, s_shownFovKick, s_lastLean;

    /// <summary>The whole-body pitch to show under flight clip <paramref name="clip"/> (pure): the flight's pitch for upright clips;
    /// for a leaning clip the flight's pitch less that clip's own level, within +-1.5 rad.</summary>
    public static float PitchTarget(float flightPitch, string? clip)
    {
        if (!float.IsFinite(flightPitch)) return 0f;
        float level = clip switch { "cruise" => FlightRules.CruiseLean, "dive" => FlightRules.MaxPitch, _ => float.NaN };
        return float.IsFinite(level) ? Math.Clamp(flightPitch - level, -1.5f, 1.5f) : flightPitch;
    }
    static long s_shownAt;
    static float s_windTimer, s_boostBurstCooldown;
    static bool s_wasFast;
    static int s_windSide;

    /// <summary>Smoothed dynamic vertical FOV kick (degrees, 0..FlightRules.MaxFovKickDeg) from current flight speed.</summary>
    public static float FovKickDeg => Volatile.Read(ref s_shownFovKick);
    /// <summary>Total high-speed wind-break / slipstream bursts fired.</summary>
    public static long WindFired => Interlocked.Read(ref s_windFired);
    static long s_windFired;

    static Func<object, long>? s_getKey;
    static Func<object, bool>? s_hasCustom;
    static MethodInfo? s_drawKey;
    static Type? s_hostType;
    static readonly ConcurrentQueue<FlightDust> s_dust = new();
    static FieldInfo? s_gpuField, s_particlesField;
    static MethodInfo? s_burstMethod;
    static bool s_particlesLookedUp;
    /// <summary>Total dust/splash bursts fired (for diagnostics and headless checks).</summary>
    public static long DustFired => Interlocked.Read(ref s_dustFired);
    static long s_dustFired;

    /// <summary>Queues a ground dust (or water splash) burst at <paramref name="at"/> for the next render frame. Display-only.</summary>
    public static void QueueDust(Vector3 at, bool takeoff, bool wet)
    {
        if (!FlightRules.Finite(at)) return;
        if (s_dust.Count < 8) s_dust.Enqueue(new FlightDust(at, takeoff, wet));
    }

    /// <summary>Applies local pitch (around +X: positive leans forward into Superman pose) and roll (around +Z: banks into turns)
    /// around <paramref name="pivotY"/> before <paramref name="world"/>'s scale, yaw, lowering and translation.</summary>
    public static Matrix4x4 ApplyAttitude(Matrix4x4 world, float pitch, float roll, float pivotY = PivotY)
    {
        if (!float.IsFinite(pitch) || !float.IsFinite(roll) || !float.IsFinite(pivotY)) return world;
        if (MathF.Abs(pitch) < 1e-4f && MathF.Abs(roll) < 1e-4f) return world;
        var local = Matrix4x4.CreateTranslation(0f, -pivotY, 0f)
            * Matrix4x4.CreateRotationX(pitch)
            * Matrix4x4.CreateRotationZ(roll)
            * Matrix4x4.CreateTranslation(0f, pivotY, 0f);
        return local * world;
    }

    /// <summary>Exponential ease toward <paramref name="target"/> over <paramref name="dt"/> seconds; gaps over 0.2 s snap straight there.</summary>
    public static float Ease(float shown, float target, float dt) =>
        !float.IsFinite(dt) || dt <= 0f ? shown
        : dt > 0.2f ? target
        : target + (shown - target) * MathF.Exp(-dt / EaseSeconds);

    /// <summary>Clears active visual attitude (on new world or when WASD turns off).</summary>
    public static void Reset()
    {
        Volatile.Write(ref s_active, false);
        Volatile.Write(ref s_activeKey, 0L);
        Volatile.Write(ref s_shownPitch, 0f);
        s_lastLean = 0f;
        Volatile.Write(ref s_shownRoll, 0f);
        Volatile.Write(ref s_shownFovKick, 0f);
        s_shownAt = 0;
        s_windTimer = 0f;
        s_boostBurstCooldown = 0f;
        s_wasFast = false;
        while (s_dust.TryDequeue(out _)) { }
    }

    /// <summary>Called once per render frame from Driver.OnFrame (any camera view) to publish the smoothed 3D attitude, speed FOV kick, wind-break particles, and dust bursts.</summary>
    public static void Sync(object? host, World? world, CharacterId? leadId)
    {
        if (host is not null)
            while (s_dust.TryDequeue(out var d)) SpawnDust(host, d);

        FlightState? state = world is not null && leadId is { } checkId && FlightSystem.Flying(world, checkId)
            ? FlightSystem.Now(world) : null;
        if (world is not null) WasdApi.PublishFlight(state is not null ? leadId : null, state);   // a joined game: WasdApi.PublishJoined

        if (state is not { } fs)
        {
            if (Volatile.Read(ref s_active) || Volatile.Read(ref s_shownFovKick) > 0.01f) Reset();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        float dt = s_shownAt == 0 ? 1f : (float)Stopwatch.GetElapsedTime(s_shownAt, now).TotalSeconds;
        s_shownAt = now;

        float speed = fs.Velocity.Length();
        float fovKick = Ease(Volatile.Read(ref s_shownFovKick), FlightRules.SpeedFovBoost(speed), dt);
        Volatile.Write(ref s_shownFovKick, fovKick);

        if (host is not null) UpdateWindParticles(host, fs, speed, Math.Clamp(dt, 0f, 0.25f));

        if (!Installed || host is null || leadId is not { } id || TryDrawKey(host, id) is not { } key)
        {
            Volatile.Write(ref s_active, false);
            return;
        }

        // 2026-12-11: the cruise / dive clips lean the body themselves (JumpSystem.ClipLean); the whole-body pitch then carries only the
        // flight's change from that clip's own level (cruise: CruiseLean, dive: MaxPitch), so the body ends at the flight's attitude
        // plus the clip's extra lean, never both leans stacked. When the clip changes, the shown pitch takes the lean difference at
        // once (the body keeps its place) and eases from there.
        string? clip = world is not null ? JumpSystem.ShownFlightClip(world) : null;
        float lean = JumpSystem.ClipLean(clip);
        if (lean != s_lastLean) { Volatile.Write(ref s_shownPitch, Volatile.Read(ref s_shownPitch) + s_lastLean - lean); s_lastLean = lean; Counters.Add("flight.visual_lean_switch"); }
        float target = PitchTarget(fs.Pitch, clip);
        float pitch = Ease(Volatile.Read(ref s_shownPitch), target, dt);
        float roll = Ease(Volatile.Read(ref s_shownRoll), fs.Roll, dt);
        Volatile.Write(ref s_shownPitch, pitch);
        Volatile.Write(ref s_shownRoll, roll);
        Volatile.Write(ref s_activeKey, key);
        Volatile.Write(ref s_active, true);
    }

    static long? TryDrawKey(object host, CharacterId id)
    {
        var ht = host.GetType();
        if (!ReferenceEquals(ht, s_hostType))
        {
            s_hostType = ht;
            s_drawKey = AccessTools.Method(ht, "DrawKey", [typeof(CharacterId)]);
        }
        return s_drawKey is not null && s_drawKey.Invoke(host, [id]) is long key ? key : null;
    }

    /// <summary>Spawns high-speed slipstream wind wisps and a boost-engagement wind-break ring via ParticleRenderer.Burst.</summary>
    static void UpdateWindParticles(object host, FlightState fs, float speed, float dt)
    {
        if (s_boostBurstCooldown > 0f) s_boostBurstCooldown = MathF.Max(0f, s_boostBurstCooldown - dt);
        bool fast = speed >= 130f;
        if (fast && !s_wasFast && s_boostBurstCooldown <= 0f)
        {
            // Punchy radial wind-break ring when accelerating into boost
            SpawnWindRing(host, fs.At + new Vector3(0f, 10f, 0f));
            s_boostBurstCooldown = 0.8f;
        }
        s_wasFast = fast;

        if (speed < 110f) { s_windTimer = 0f; return; }
        s_windTimer -= dt;
        if (s_windTimer > 0f) return;
        s_windTimer = speed >= 160f ? 0.065f : 0.11f;

        if (TryParticles(host) is not { } particles) return;
        var dir = fs.Velocity / speed;
        var right = Vector3.Cross(Vector3.UnitY, dir);
        if (right.LengthSquared() < 1e-4f) right = Vector3.UnitX;
        else right = Vector3.Normalize(right);

        float side = (s_windSide++ & 1) == 0 ? 1f : -1f;
        var pos = fs.At + new Vector3(0f, 9.5f, 0f) + dir * 6f + right * (side * 5.5f);
        float size = speed >= 160f ? 0.75f : 0.55f;
        InvokeBurst(particles, "Dustkick_wisps", pos, 0.22f, size, 0.7f, scatters: true);
        Interlocked.Increment(ref s_windFired);
        Counters.Add("flight.wind_streak");
    }

    static void SpawnWindRing(object host, Vector3 center)
    {
        try
        {
            if (TryParticles(host) is not { } particles) return;
            const int n = 4;
            for (int i = 0; i < n; i++)
            {
                float a = i * (MathF.Tau / n);
                var pt = center + new Vector3(MathF.Cos(a) * 6f, MathF.Sin(a) * 4f, MathF.Sin(a) * 6f);
                InvokeBurst(particles, "Dustkick_wisps", pt, 0.28f, 1.0f, 0.8f, scatters: true);
            }
            InvokeBurst(particles, "kenshi_light_dust_particles1", center, 0.25f, 0.9f, 0.75f, scatters: true);
            Interlocked.Increment(ref s_windFired);
            Counters.Add("flight.wind_burst");
        }
        catch { }
    }

    static PropertyInfo? s_particlesProp;

    static object? TryParticles(object host)
    {
        if (!s_particlesLookedUp)
        {
            s_gpuField ??= AccessTools.Field(host.GetType(), "Gpu");
            if (s_gpuField?.GetValue(host) is { } gpuObj)
            {
                s_particlesLookedUp = true;
                s_particlesField = AccessTools.Field(gpuObj.GetType(), "Particles");
                s_particlesProp = s_particlesField is null ? gpuObj.GetType().GetProperty("Particles") : null;
                var pType = s_particlesField?.FieldType ?? s_particlesProp?.PropertyType;
                s_burstMethod = pType?.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .FirstOrDefault(m => m.Name == "Burst" && m.GetParameters().Length >= 4 && m.GetParameters()[0].ParameterType == typeof(string));
            }
        }
        if (s_gpuField?.GetValue(host) is not { } gpu || s_burstMethod is null) return null;
        return s_particlesField?.GetValue(gpu) ?? s_particlesProp?.GetValue(gpu);
    }

    /// <summary>Spawns a ground dust ring (Dustkick01 + Dustkick_wisps) or water splash (Footsplashes01) via Meitou's ParticleRenderer.Burst.</summary>
    static void SpawnDust(object host, FlightDust d)
    {
        try
        {
            if (TryParticles(host) is not { } particles) return;

            string mainSys = d.Wet ? "Footsplashes01" : "Dustkick01";
            float emit = d.Takeoff ? 0.35f : 0.28f;
            float size = d.Takeoff ? 1.65f : 1.35f;
            var center = d.At + new Vector3(0f, 0.5f, 0f);
            InvokeBurst(particles, mainSys, center, emit, size, 1.15f, scatters: !d.Wet);
            if (!d.Wet) InvokeBurst(particles, "Dustkick_wisps", center, emit, size * 0.9f, 1.1f, scatters: true);
            const int ring = 5;
            float radius = d.Takeoff ? 11f : 9f;
            for (int i = 0; i < ring; i++)
            {
                float a = i * (MathF.Tau / ring);
                var pt = center + new Vector3(MathF.Cos(a) * radius, 0f, MathF.Sin(a) * radius);
                InvokeBurst(particles, mainSys, pt, emit * 0.85f, size * 0.85f, 1.0f, scatters: !d.Wet);
            }
            Interlocked.Increment(ref s_dustFired);
            Counters.Add(d.Takeoff ? "flight.dust_takeoff" : "flight.dust_land");
        }
        catch
        {
            // display only: never disrupt the frame
        }
    }

    static void InvokeBurst(object particles, string system, Vector3 pos, float seconds, float size, float life, bool scatters)
    {
        var ps = s_burstMethod!.GetParameters();
        var args = new object?[ps.Length];
        args[0] = system;
        args[1] = pos;
        args[2] = Quaternion.Identity;
        args[3] = seconds;
        if (ps.Length > 4) args[4] = size;
        if (ps.Length > 5) args[5] = life;
        if (ps.Length > 6) args[6] = null;       // Vector3? recolour
        if (ps.Length > 7) args[7] = scatters;   // bool scatters
        s_burstMethod.Invoke(particles, args);
    }

    /// <summary>Installs the optional postfix on CharacterRenderer.WorldOf; returns a log line describing the outcome.</summary>
    public static string Apply(Harmony h)
    {
        var renderer = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterRenderer");
        var worldOf = renderer?.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(m => m.Name == "WorldOf" && m.ReturnType == typeof(Matrix4x4) && m.GetParameters().Length == 3);
        if (worldOf is null)
        {
            Counters.Add("flight.visual_missing");
            return "flight visual: CharacterRenderer.WorldOf not found (Tier 1 upright fallback)";
        }

        var instType = worldOf.GetParameters()[0].ParameterType;
        if (instType.IsByRef) instType = instType.GetElementType()!;
        s_getKey = BuildKeyGetter(instType);
        s_hasCustom = BuildCustomGetter(instType);
        if (s_getKey is null)
        {
            Counters.Add("flight.visual_missing");
            return "flight visual: CharacterInstance.Key not found (Tier 1 upright fallback)";
        }

        try
        {
            h.Patch(worldOf, postfix: new HarmonyMethod(AccessTools.Method(typeof(FlightVisual), nameof(WorldOfPostfix))));
            Installed = true;
            return "patched CharacterRenderer.WorldOf postfix (3D flight pitch/bank)";
        }
        catch (Exception e)
        {
            Counters.Add("flight.visual_failed");
            return "flight visual patch failed: " + e.GetType().Name + ": " + e.Message;
        }
    }

    static Func<object, long>? BuildKeyGetter(Type instType)
    {
        MemberInfo? member = (MemberInfo?)instType.GetProperty("Key", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            ?? instType.GetField("Key", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (member is null) return null;
        var p = Expression.Parameter(typeof(object), "o");
        var cast = Expression.Convert(p, instType);
        var access = Expression.MakeMemberAccess(cast, member);
        if (access.Type != typeof(long)) return null;
        return Expression.Lambda<Func<object, long>>(access, p).Compile();
    }

    static Func<object, bool> BuildCustomGetter(Type instType)
    {
        var worldProp = instType.GetProperty("World", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var rotProp = instType.GetProperty("Rotation", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (worldProp is null && rotProp is null) return static _ => false;
        var p = Expression.Parameter(typeof(object), "o");
        var cast = Expression.Convert(p, instType);
        Expression? cond = null;
        if (worldProp is not null && Nullable.GetUnderlyingType(worldProp.PropertyType) is not null)
            cond = Expression.Property(Expression.Property(cast, worldProp), "HasValue");
        if (rotProp is not null && Nullable.GetUnderlyingType(rotProp.PropertyType) is not null)
        {
            var hasRot = Expression.Property(Expression.Property(cast, rotProp), "HasValue");
            cond = cond is null ? hasRot : Expression.OrElse(cond, hasRot);
        }
        return cond is null ? static _ => false : Expression.Lambda<Func<object, bool>>(cond, p).Compile();
    }

    static void WorldOfPostfix(object __0, ref Matrix4x4 __result)
    {
        try
        {
            if (!Volatile.Read(ref s_active) || __0 is null || s_getKey is null) return;
            if (s_getKey(__0) != Volatile.Read(ref s_activeKey)) return;
            if (s_hasCustom is not null && s_hasCustom(__0)) return;
            __result = ApplyAttitude(__result, Volatile.Read(ref s_shownPitch), Volatile.Read(ref s_shownRoll));
            Interlocked.Increment(ref s_fired);
        }
        catch
        {
            // never reaches the renderer: Meitou's own matrix stands
        }
    }
}
