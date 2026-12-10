// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Working with PZA's CATS for Meitou (user, 2026-11-20: "ok but what about with WASD Controller?"). CATS's door is CatsApi (contract version 1,
// found by type name "PZA.Cats.Meitou.CatsApi"; neither mod needs the other):
//   - while CATS's picking is open the mouse does not turn the view: the cursor is free to click the plaques, as in a game window
//     (Look.WindowOpen), and on the pad the right stick moves the pointer and A clicks (PadPointer, as in trade or inventory);
//   - the pad's B closes picking (CatsApi.Close) instead of the game's Esc;
//   - LT + RB opens picking on the target nearest the crosshair (CatsApi.Toggle, as CATS's Shift+N); while picking, LT + RB plays the plan
//     (the user, 2026-11-20: "LT + RB works", next to the Fallout pad's RB). The press never reaches RB's squad switch or squad wheel.
//     Not on the Orders dial: its pages are fixed at eight slices, nothing comes and goes (0.10's dial rule).
// Without CATS every answer is "no" and nothing changes. The type is looked up again at most every 10 seconds until found.
using System.Reflection;

namespace PZA.WASDControl.Meitou;

public static class CatsLink
{
    public const string TypeName = "PZA.Cats.Meitou.CatsApi";
    public const string Caller = "pza.wasdcontrol";

    static Type? s_type;
    static long s_lookedAt = -1;
    static PropertyInfo? s_picking, s_available;
    static MethodInfo? s_toggle, s_close;

    /// <summary>For the offline check: a stand-in (null: look it up again).</summary>
    public static Type? Override;

    static Type? Find()
    {
        if (Override is not null) return Bind(Override);
        if (s_type is not null) return s_type;
        long now = Environment.TickCount64;
        if (s_lookedAt >= 0 && now - s_lookedAt < 10000) return null;
        s_lookedAt = now;
        var t = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(TypeName, false)).FirstOrDefault(x => x is not null);
        if (t is null) return null;
        if (t.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not int v || v < 1)
        {
            Log.Line("PZA's CATS found without a usable CatsApi version; not linked");
            return null;
        }
        s_type = Bind(t);
        Log.Line($"PZA's CATS linked (CatsApi v{v}): free cursor while picking, B closes, LT + RB opens / plays{(s_pad is not null ? ", D-pad / A / X / Y pick on the pad" : "")}");
        return s_type;
    }

    static Type Bind(Type t)
    {
        const BindingFlags F = BindingFlags.Public | BindingFlags.Static;
        s_picking = t.GetProperty("Picking", F);
        s_available = t.GetProperty("Available", F);
        s_toggle = t.GetMethod("Toggle", F, [typeof(string)]);
        s_close = t.GetMethod("Close", F, [typeof(string)]);
        s_pad = t.GetMethod("Pad", F, [typeof(string), typeof(string)]);   // CatsApi v2: picking on the pad (absent before v2)
        return t;
    }

    public static void Reset() { s_type = null; s_lookedAt = -1; s_picking = s_available = null; s_toggle = s_close = s_pad = null; }

    static MethodInfo? s_pad;

    /// <summary>CATS takes pad picking (CatsApi v2's Pad): the D-pad moves between body parts, A queues, X undoes, Y next target.</summary>
    public static bool HasPad => Find() is not null && s_pad is not null;

    /// <summary>One pad input for CATS's picking ("up" / "down" / "left" / "right" / "a" / "x" / "y"); true when picking took it.</summary>
    public static bool Pad(string input)
    {
        if (Find() is null || s_pad is null) return false;
        try { return s_pad.Invoke(null, [Caller, input]) is true; }
        catch (Exception e) { Log.Exception("CATS Pad", e); return false; }
    }

    /// <summary>CATS is loaded and its overlay is installed on this Meitou.</summary>
    public static bool Available => Find() is not null && Get(s_available);

    /// <summary>CATS's picking is open now.</summary>
    public static bool Picking => Find() is not null && Get(s_picking);

    /// <summary>As CATS's Shift+N (open on the target nearest the pointer; when open: play or close).</summary>
    public static bool Toggle() => Find() is not null && Call(s_toggle);

    /// <summary>Closes CATS's picking without playing.</summary>
    public static bool Close() => Find() is not null && Call(s_close);

    static bool Get(PropertyInfo? p)
    {
        try { return p?.GetValue(null) is true; }
        catch (Exception e) { Log.Exception("CATS " + p?.Name, e); return false; }
    }

    static bool Call(MethodInfo? m)
    {
        if (m is null) return false;
        try { return m.Invoke(null, [Caller]) is true; }
        catch (Exception e) { Log.Exception("CATS " + m.Name, e); return false; }
    }
}

/// <summary>The pad's CATS combo (pure: the offline check drives it).</summary>
public static class CatsRules
{
    /// <summary>LT held and RB pressed this tick, with no squad wheel, Orders dial or bumper chord in the way.</summary>
    public static bool Opens(bool ltDown, bool rbPressed, bool dialInTheWay) => ltDown && rbPressed && !dialInTheWay;

    /// <summary>The pad's picking input this tick for CatsApi v2 (the CATS session's contract, 2026-11-21), or null: the D-pad first, then A,
    /// X, Y. LT + RB (play) and B (close) stay as before and are not inputs here.</summary>
    public static string? PadInput(bool up, bool down, bool left, bool right, bool a, bool x, bool y) =>
        up ? "up" : down ? "down" : left ? "left" : right ? "right" : a ? "a" : x ? "x" : y ? "y" : null;
}
