// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Strafe in the world (2026-12-06; rules and the request: StrafeRules; the strafe design of 2026-12-06).
// - The host (StrafeHost, from Driver) sends a StrafeCommand for the character it steers: on with the camera's facing, or off. This tick system
//   takes it in its serial Inputs step and publishes the held character (its CharacterCold, slot and the yaw) for three optional Harmony patches;
//   they only read what was published (serial write, parallel reads within the tick), and each one leaves every other character alone:
//   1. MovementSystem.Face, postfix: the held character's yaw is the camera's, set after the game turned it to its walk. Its walk is the nav
//      agent's path velocity and never reads the yaw (MovementSystem.Drive), so it keeps going sideways or back.
//   2. AnimationSystem.Update, prefix + postfix: out of combat Meitou plays the forward walk at the unsigned speed; for the held character the
//      velocity is taken in the facing's frame (StrafeRules.Frame, Meitou's own maths), the side-stepping state runs (StrafeRules.Step) and the
//      speed given to the pick is the signed forward speed.
//   3. AnimationSystem.PickGait, prefix + postfix: the pick sees the combat stance for the held character (route (a), the user's pick
//      2026-12-06), so the legs get the game's side step (`strafe lower`) and back shuffle, the upper body the guard; restored after the pick.
//   In a fight none of this runs: the game's own footwork already faces the target and side-steps.
// - A patch that does not go on (a Meitou that renamed a method) is counted and logged once; the setting then has no effect.
// - Nothing is saved: a loaded save holds no strafe; the held id and yaw go into the state hash.
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Game.Host;
using Meitou.Simulation.Player;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace PZA.WASDControl.Meitou;

/// <summary>Hold <see cref="Id"/>'s facing at <see cref="Yaw"/> (Meitou's character yaw) while it walks, or let go (<see cref="On"/> false).</summary>
public sealed record StrafeCommand(CharacterId Id, bool On, float Yaw) : SimCommand;

public sealed class StrafeSystem : ITickSystem, IStateHashed
{
    CharacterId? _id;
    float _yaw;
    long _held, _lastLog = long.MinValue / 2;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var c in commands)
        {
            if (c is not StrafeCommand s) continue;
            if (s.On && float.IsFinite(s.Yaw))
            {
                if (_id != s.Id) Counters.Add("strafe.hold");
                (_id, _yaw) = (s.Id, StrafeRules.Wrap(s.Yaw));
            }
            else if (_id == s.Id)
            {
                _id = null;
                Counters.Add("strafe.release");
            }
        }
        Publish(world);
    }

    /// <summary>Serial: the published character is checked again (it may have gone down or been taken), and while held a line says what the
    /// walk does against the facing every two seconds (H1: velocity about 90 degrees off the yaw for a side push, the speed kept).</summary>
    public void SlowWorld(World world)
    {
        Publish(world);
        if (_id is not { } id || !world.Characters.TryResolveNext(id, out int slot)) return;

        _held++;
        long now = Environment.TickCount64;
        if (now - _lastLog < 2000) return;
        _lastLog = now;
        var n = world.Characters.Next[slot];
        var v = new Vector2(n.Velocity.X, n.Velocity.Z);
        float speed = v.Length();
        float off = speed > 0.1f ? MathF.Abs(StrafeRules.Wrap(MathF.Atan2(v.X, v.Y) - n.Yaw)) * (180f / MathF.PI) : 0;
        var (fwd, side) = StrafeRules.Frame(n.Velocity, n.Yaw);
        Log.Line(Strings.Format("log.strafe_walk", id.Slot, off, speed, fwd, side, StrafePatch.LastStrafeShare, StrafePatch.FaceSet, StrafePatch.AnimSet));
    }

    void Publish(World world)
    {
        var table = world.Characters;
        if (_id is { } id && table.TryResolveNext(id, out int slot) && table.Cold(slot) is { } cold && Eligible(table.Next[slot], cold))
            StrafePatch.Set(world, cold, slot, _yaw);
        else
            StrafePatch.Clear();
    }

    /// <summary>On its feet and free: alive, the player's, not carried, in a bed, cage or seat, nor fighting (a mod's hold, Meitou 0.2x, stops the walk itself: MovementSystem.HeldStill returns before Face).</summary>
    static bool Eligible(in CharacterHot n, CharacterCold cold) =>
        n.Alive && cold.IsPlayer && !cold.InCombat && cold.CarriedBy.IsNone && cold.InSomething == default;

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_id is { } id ? id : default);
        hasher.Add(_id is null ? 0 : _yaw);
    }
}

/// <summary>The three optional patches (see the file comment). Positional parameters (__N), checked by type when they go on.</summary>
public static class StrafePatch
{
    /// <summary>Which patches are on.</summary>
    public static bool FaceOn { get; private set; }
    public static bool AnimOn { get; private set; }
    public static bool StanceOn { get; private set; }
    /// <summary>All three are on: the setting does something.</summary>
    public static bool Installed => FaceOn && AnimOn && StanceOn;

    /// <summary>How often each patch acted (the log line's counts; a rule that never logs is a failed test).</summary>
    public static long FaceSet, AnimSet, StanceSet;
    /// <summary>The held character's side-step share after the last pick (H3).</summary>
    public static float LastStrafeShare;

    static volatile CharacterCold? s_cold;
    static World? s_world;
    static int s_slot = -1;
    static float s_yaw;

    // the held character's animation state between ticks (written only by the thread that steps it)
    static StrafeRules.StepState s_step;
    static float s_forward;
    [ThreadStatic] static bool t_inUpdate;

    /// <summary>Serial (StrafeSystem): the held character this tick.</summary>
    public static void Set(World world, CharacterCold cold, int slot, float yaw)
    {
        if (!ReferenceEquals(s_cold, cold)) { s_step = default; s_forward = 0; }
        (s_world, s_slot, s_yaw) = (world, slot, yaw);
        s_cold = cold;
    }

    /// <summary>Serial: nobody is held.</summary>
    public static void Clear()
    {
        s_cold = null;
        s_world = null;
        s_slot = -1;
    }

    public static string Apply(Harmony h)
    {
        var parts = new List<string>();
        FaceOn = Try(h, typeof(MovementSystem), "Face", m => Param(m, 2, typeof(CharacterHot), true) && Param(m, 3, typeof(CharacterCold)),
            postfix: nameof(FacePostfix), parts: parts, label: "face");
        AnimOn = Try(h, typeof(AnimationSystem), "Update", m => Param(m, 0, typeof(CharacterAnimation)) && Param(m, 1, typeof(CharacterCold))
            && Param(m, 2, typeof(float)) && Param(m, 3, typeof(float)), prefix: nameof(UpdatePrefix), postfix: nameof(UpdatePostfix), parts: parts, label: "anim");
        StanceOn = Try(h, typeof(AnimationSystem), "PickGait", m => Param(m, 0, typeof(CharacterAnimation)) && Param(m, 1, typeof(CharacterCold))
            && Param(m, 2, typeof(AnimationStance), true), prefix: nameof(PickGaitPrefix), postfix: nameof(PickGaitPostfix), parts: parts, label: "stance");
        return Strings.Format("log.strafe_patch", string.Join(", ", parts));
    }

    static bool Param(MethodInfo m, int i, Type t, bool byRef = false)
    {
        var ps = m.GetParameters();
        if (i >= ps.Length) return false;
        var pt = ps[i].ParameterType;
        return byRef ? pt.IsByRef && pt.GetElementType() == t : pt == t;
    }

    static bool Try(Harmony h, Type type, string name, Func<MethodInfo, bool> fits, string? prefix = null, string? postfix = null,
        List<string>? parts = null, string label = "")
    {
        var m = AccessTools.GetDeclaredMethods(type).FirstOrDefault(x => x.Name == name && fits(x));
        if (m is null)
        {
            Counters.Add("strafe.unavailable." + label);
            parts?.Add(label + " missing");
            return false;
        }
        try
        {
            h.Patch(m, prefix: prefix is null ? null : new HarmonyMethod(AccessTools.Method(typeof(StrafePatch), prefix)),
                postfix: postfix is null ? null : new HarmonyMethod(AccessTools.Method(typeof(StrafePatch), postfix)));
            parts?.Add(label + " on");
            return true;
        }
        catch (Exception e)
        {
            Counters.Add("strafe.unavailable." + label);
            parts?.Add(label + " failed (" + e.GetType().Name + ": " + e.Message + ")");
            return false;
        }
    }

    /// <summary>MovementSystem.Face(prev, in p, ref n, cold, ref s): the held character faces the camera.</summary>
    static void FacePostfix(ref CharacterHot __2, CharacterCold __3)
    {
        try
        {
            if (__3 is null || !ReferenceEquals(__3, s_cold) || __3.InCombat || !Installed) return;
            __2.Yaw = s_yaw;
            Interlocked.Increment(ref FaceSet);
        }
        catch
        {
            // never reaches the game: the game's own facing stands
        }
    }

    /// <summary>AnimationSystem.Update(a, cold, speed, dt, ...): the signed forward speed and the side-stepping state for the held character.</summary>
    static void UpdatePrefix(CharacterAnimation __0, CharacterCold __1, ref float __2, float __3)
    {
        t_inUpdate = false;
        try
        {
            if (__0 is null || __1 is null || !ReferenceEquals(__1, s_cold) || __1.InCombat || !Installed) return;
            if (s_world is not { } world || s_slot < 0) return;
            var table = world.Characters;
            if (s_slot >= table.Next.Length) return;

            var n = table.Next[s_slot];
            var p = table.Previous[s_slot];
            var v = StrafeRules.CappedToMoved(n.Velocity, p.Position, n.Position, __3);
            var (forward, side) = StrafeRules.Frame(v, n.Yaw);
            s_step = StrafeRules.Step(s_step, forward, side, __3, out float strafeSpeed);
            __0.Strafing = s_step.Strafing;
            __0.StrafeTimer = s_step.Timer;
            __0.StrafeSpeed = strafeSpeed;
            s_forward = StrafeRules.Smooth(s_forward, forward, __3);
            __2 = s_forward;
            t_inUpdate = true;
            Interlocked.Increment(ref AnimSet);
        }
        catch
        {
            t_inUpdate = false;
        }
    }

    static void UpdatePostfix(CharacterAnimation __0)
    {
        if (!t_inUpdate) return;
        t_inUpdate = false;
        LastStrafeShare = __0?.StrafeShare ?? 0;
    }

    /// <summary>AnimationSystem.PickGait(a, cold, in stance, ...): the combat stance for the pick (side step, back shuffle, guard).</summary>
    static void PickGaitPrefix(CharacterCold __1, ref AnimationStance __2, out bool __state)
    {
        __state = false;
        try
        {
            if (!t_inUpdate || !ReferenceEquals(__1, s_cold) || __2.Combat) return;
            __2 = __2 with { Combat = true };
            __state = true;
            Interlocked.Increment(ref StanceSet);
        }
        catch
        {
            __state = false;
        }
    }

    static void PickGaitPostfix(ref AnimationStance __2, bool __state)
    {
        if (__state) __2 = __2 with { Combat = false };
    }
}

/// <summary>The host's side (Driver, each control tick): the hold from the push, the view and the setting, sent as StrafeCommands.</summary>
public static class StrafeHost
{
    static StrafeRules.Hold s_hold;
    static CharacterId? s_sent;
    static float s_sentYaw;
    static long s_wantedTick = -1, s_lastTick = -1;
    static long s_logAt;

    /// <summary>Whether the hold is on now (the jog cap).</summary>
    public static bool On => s_hold.On;

    /// <summary>One control tick for the steered <paramref name="lead"/> on its feet; <paramref name="steerYaw"/> is the camera yaw the walk
    /// uses (Driver.Steer). Returns whether the jog cap applies.</summary>
    public static bool Tick(WorldSession session, CharacterSnapshot lead, Vector2 intent, float steerYaw, bool eligible, float speed) =>
        Tick(SessionView.Of(session)!, lead, intent, steerYaw, eligible, speed);

    public static bool Tick(SessionView session, CharacterSnapshot lead, Vector2 intent, float steerYaw, bool eligible, float speed)
    {
        float dt = s_lastTick < 0 ? session.TickSeconds : (session.Tick - s_lastTick) * session.TickSeconds;
        s_lastTick = session.Tick;
        s_wantedTick = session.Tick;
        bool allowed = StrafeRules.Allowed(Driver.Settings.Strafe, Views.Current) && StrafePatch.Installed;
        if (StrafeRules.Allowed(Driver.Settings.Strafe, Views.Current) && !StrafePatch.Installed) Counters.Add("strafe.not_installed");
        bool was = s_hold.On;
        // aiming the Scrap Carbine (2026-12-14): the shooter faces the crosshair whatever the Strafe setting, moving or not
        bool aim = CarbineLink.AimHold && StrafePatch.Installed;
        s_hold = StrafeRules.NextAiming(s_hold, intent, allowed, aim, eligible, speed, dt);
        if (aim && s_hold.On) Counters.Add("strafe.aim_hold");
        if (s_hold.On != was) Trace(s_hold.On, intent);

        if (s_hold.On)
        {
            float yaw = StrafeRules.Facing(steerYaw);
            if (s_sent != lead.Id || MathF.Abs(StrafeRules.Wrap(yaw - s_sentYaw)) > 0.005f)
            {
                if (s_sent is { } other && other != lead.Id) Send(session, other, false, 0);
                Send(session, lead.Id, true, yaw);
            }
        }
        else if (s_sent is { } id) Send(session, id, false, 0);
        return s_hold.On;
    }

    /// <summary>After each control tick (Patches): a tick that steered nobody on foot (flight, glide, a vehicle, a jump, WASD off) lets go.</summary>
    public static void EndTick(WorldSession session) => EndTick(SessionView.Of(session)!);

    public static void EndTick(SessionView session)
    {
        if (session.Tick == s_wantedTick) return;
        if (s_hold.On) Trace(false, Vector2.Zero);
        s_hold = default;
        if (s_sent is { } id) Send(session, id, false, 0);
    }

    /// <summary>A new world: nothing of the old one is kept or sent.</summary>
    public static void Forget()
    {
        s_hold = default;
        s_sent = null;
        s_lastTick = -1;
    }

    static void Send(SessionView session, CharacterId id, bool on, float yaw)
    {
        session.Enqueue(new StrafeCommand(id, on, yaw) { Tick = session.Tick });
        if (on) (s_sent, s_sentYaw) = (id, yaw);
        else if (s_sent == id) s_sent = null;
    }

    static void Trace(bool on, Vector2 intent)
    {
        long now = Environment.TickCount64;
        if (now - s_logAt < 250) return;   // a push wobbling at the edge: at most four lines a second
        s_logAt = now;
        float deg = intent.LengthSquared() < 1e-4f ? 0 : StrafeRules.PushAngle(intent) * (180f / MathF.PI);
        Log.Line(Strings.Format(on ? "log.strafe_on" : "log.strafe_off", deg, Views.Current));
    }
}
