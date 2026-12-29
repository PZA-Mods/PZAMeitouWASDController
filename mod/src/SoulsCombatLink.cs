// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Optional reflection bridge to PZA's Soulsborne Combat mod (PZASoulsCombat, PZA.SoulsCombat.Meitou.SoulsCombatApi v1).
// Provides native Soulsborne gamepad controls while PZASoulsCombat is active (zero hard dependency):
//   In fight:    RB Light / Riposte / Roll Atk / Jump Atk | RT Heavy / Charged / Guard Counter / Jump Atk
//                LB Hold Block | LT Timed Parry | B 8-Way Roll / Backstep | R3 Lock-On | LB+R3 Leave Fight
//   Free-form:   B Roll / Backstep anywhere | R3 Lock-On nearest hostile | RT Heavy engage (LB stays Radial Dial out of fight)
using System.Numerics;
using System.Reflection;
using Meitou.Game.Host;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public static class SoulsCombatLink
{
    static bool s_resolved;
    static bool s_available;
    static Relook s_look;

    static PropertyInfo? s_active, s_inFight, s_freeForm;
    static MethodInfo? s_sendLight, s_sendHeavy, s_sendHeavyRelease, s_sendBlock, s_sendParry;
    static MethodInfo? s_sendRoll, s_sendMove, s_sendLockToggle, s_sendLeave;

    static bool s_blockSent, s_heavyHeld;
    static Vector2 s_moveSent;

    public static bool Available { get { EnsureResolved(); return s_available; } }

    public static bool Active
    {
        get
        {
            if (!Available) return false;
            try { return s_active?.GetValue(null) is true; }
            catch { return false; }
        }
    }

    public static bool InFight
    {
        get
        {
            if (!Available) return false;
            try { return s_inFight?.GetValue(null) is true; }
            catch { return false; }
        }
    }

    public static bool FreeForm
    {
        get
        {
            if (!Available) return false;
            try { return s_freeForm?.GetValue(null) is true; }
            catch { return false; }
        }
    }

    /// <summary>Soulsborne Combat is live and in an active fight (takes over LB/RB/LT/RT/B/R3).</summary>
    public static bool Live => Active && InFight;

    static void EnsureResolved()
    {
        if (s_resolved || !s_look.Due()) return;   // not there yet: look again at most every 10 s (it may load after this mod)
        try
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "PZASoulsCombat", StringComparison.OrdinalIgnoreCase));
            var api = asm?.GetType("PZA.SoulsCombat.Meitou.SoulsCombatApi");
            if (api is null) return;
            s_resolved = true;

            s_active = api.GetProperty("Active", BindingFlags.Public | BindingFlags.Static);
            s_inFight = api.GetProperty("InFight", BindingFlags.Public | BindingFlags.Static);
            s_freeForm = api.GetProperty("FreeForm", BindingFlags.Public | BindingFlags.Static);

            s_sendLight = api.GetMethod("SendLight", BindingFlags.Public | BindingFlags.Static);
            s_sendHeavy = api.GetMethod("SendHeavy", BindingFlags.Public | BindingFlags.Static);
            s_sendHeavyRelease = api.GetMethod("SendHeavyRelease", BindingFlags.Public | BindingFlags.Static);
            s_sendBlock = api.GetMethod("SendBlock", BindingFlags.Public | BindingFlags.Static);
            s_sendParry = api.GetMethod("SendParry", BindingFlags.Public | BindingFlags.Static);
            s_sendRoll = api.GetMethod("SendRoll", BindingFlags.Public | BindingFlags.Static);
            s_sendMove = api.GetMethod("SendMove", BindingFlags.Public | BindingFlags.Static);
            s_sendLockToggle = api.GetMethod("SendLockToggle", BindingFlags.Public | BindingFlags.Static);
            s_sendLeave = api.GetMethod("SendLeaveFight", BindingFlags.Public | BindingFlags.Static);

            s_available = s_active is not null && s_inFight is not null && s_sendLight is not null && s_sendRoll is not null;
            if (s_available) Log.Line("WASD Control: PZASoulsCombat linked (native Souls gamepad controls enabled).");
        }
        catch (Exception e) { s_resolved = true; Log.Exception("SoulsCombatLink.Resolve", e); }
    }

    public static void Reset()
    {
        s_blockSent = false;
        s_heavyHeld = false;
        s_moveSent = default;
    }

    /// <summary>
    /// Handles Soulsborne gamepad input. Returns true when in Fight Mode (consuming combat triggers/buttons).
    /// Out of combat (when FreeForm is on), still handles B roll, R3 lock-on, and RT free-form heavy while leaving LB/A dials intact.
    /// </summary>
    public static bool StepPad(object player, PadState pad, WorldSession ws, bool blocked)
    {
        if (!Active || blocked)
        {
            ReleaseHeld(ws, player);
            return false;
        }

        var id = Driver.ControlledId ?? Access.GetFollow(player);
        if (id is not { IsNone: false } cid) return false;

        float yaw = ws.Camera.Strategy.Yaw;
        var look = new Vector2(-MathF.Sin(yaw), -MathF.Cos(yaw));
        var moveDir = WorldMove(pad.Left, yaw);

        bool live = InFight;
        bool free = !live && FreeForm;
        if (!live && !free)
        {
            ReleaseHeld(ws, player);
            return false;
        }

        // --- Shared (both in-fight and free-form): B = Roll/Backstep, R3 = Lock-On, RT = Heavy/Charged ---
        bool lb = pad.Down(PadButton.LeftBumper);

        if (live && lb && Pad.WasPressed(PadButton.RightStick))
        {
            Invoke(s_sendLeave, ws, cid);
            return true;
        }

        if (Pad.WasPressed(PadButton.RightStick))
            Invoke(s_sendLockToggle, ws, cid, look);

        if (Pad.WasPressed(PadButton.East))
            Invoke(s_sendRoll, ws, cid, moveDir);

        // RT: Heavy / Charged Heavy (hold -> release) / Guard Counter / Jump Attack
        if (!CatsLink.Aiming)
        {
            if (Pad.WasPressed(PadButton.RightTrigger))
            {
                s_heavyHeld = true;
                Invoke(s_sendHeavy, ws, cid, look, true);
            }
            else if (s_heavyHeld && !pad.Down(PadButton.RightTrigger))
            {
                s_heavyHeld = false;
                Invoke(s_sendHeavyRelease, ws, cid);
            }
        }

        // RB: Light Attack / 3-Hit / Riposte / Rolling Attack / Jump Attack
        if (live && Pad.WasPressed(PadButton.RightBumper))
            Invoke(s_sendLight, ws, cid, look);

        if (!live)
        {
            if (s_blockSent)
            {
                s_blockSent = false;
                Invoke(s_sendBlock, ws, cid, false);
            }
            return false;
        }

        // --- In-Fight only: LB = Omnidirectional Block, LT = Timed Parry, LS = Fight Footwork ---
        if (lb != s_blockSent)
        {
            s_blockSent = lb;
            Invoke(s_sendBlock, ws, cid, lb);
        }

        if (Pad.WasPressed(PadButton.LeftTrigger))
            Invoke(s_sendParry, ws, cid);

        if (Vector2.DistanceSquared(moveDir, s_moveSent) > 1e-4f)
        {
            s_moveSent = moveDir;
            Invoke(s_sendMove, ws, cid, moveDir);
        }

        return true;
    }

    static void ReleaseHeld(WorldSession ws, object player)
    {
        if (!s_blockSent && !s_heavyHeld) return;
        var id = Driver.ControlledId ?? Access.GetFollow(player);
        if (id is not { IsNone: false } cid) { Reset(); return; }
        if (s_blockSent) { s_blockSent = false; Invoke(s_sendBlock, ws, cid, false); }
        if (s_heavyHeld) { s_heavyHeld = false; Invoke(s_sendHeavyRelease, ws, cid); }
    }

    static Vector2 WorldMove(Vector2 stick, float yaw)
    {
        if (stick.LengthSquared() < 0.04f) return default;
        var fwd = new Vector2(-MathF.Sin(yaw), -MathF.Cos(yaw));
        var right = new Vector2(-fwd.Y, fwd.X);
        var v = fwd * (-stick.Y) + right * stick.X;
        return v.LengthSquared() > 1e-4f ? Vector2.Normalize(v) : default;
    }

    static void Invoke(MethodInfo? m, params object[] args)
    {
        if (m is null) return;
        try { m.Invoke(null, args); }
        catch (Exception e) { Log.Exception("SoulsCombatLink." + m.Name, e); }
    }
}
