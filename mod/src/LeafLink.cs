// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// The glider canopy in the wind (2026-11-30; the user via Mission Control: "the glider should be effected by LEAF. something very light that
// makes it look like it's picking up some wind"). LEAF on Meitou (09d7efc+) has a public door found by type name,
// PZA.LEAF.Meitou.Cloth.LeafApi (Version >= 1): SailSway(CharacterId, float airMps, Vector3 worldPos, out pitchDeg, out rollDeg, out edgeDeg),
// false with zeros when LEAF is off, read-only, never throws. WASD binds it by reflection, looking again at most every 10 seconds until it is found (neither mod needs the other), and tilts the
// canopy about the grip each glide tick: pitch about the sail's span (mesh X), roll about its chord (mesh Z). Without LEAF the canopy stays
// rigid, exactly as before. edgeDeg is not used: the canopy is one rigid mesh (no trailing-edge strip).
using System.Numerics;
using System.Reflection;

namespace PZA.WASDControl.Meitou;

public static class LeafLink
{
    /// <summary>LEAF's documented ranges (pitch at most 4 degrees, roll at most 3): anything past them, or not a number, is clamped / zeroed.</summary>
    public const float MaxPitchDeg = 4f, MaxRollDeg = 3f;
    /// <summary>The canopy is set again only when the sway moved this much (degrees), to keep SetBoneMesh calls few.</summary>
    public const float ResendDeg = 0.15f;

    delegate bool Sway(global::Meitou.Simulation.CharacterId id, float airMps, Vector3 worldPos, out float pitch, out float roll, out float edge);
    static Sway? s_sway;
    static Relook s_look;
    static bool s_failed;

    /// <summary>Whether LEAF's SailSway door was found (for the log and the test hook).</summary>
    public static bool Bound => Bind();

    static bool Bind()
    {
        if (s_sway is not null) return true;
        if (s_failed || !s_look.Due()) return false;
        try
        {
            var api = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("PZA.LEAF.Meitou.Cloth.LeafApi", false)).FirstOrDefault(t => t is not null);
            if (api?.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not int v || v < 1) return false;
            var m = api.GetMethod("SailSway", BindingFlags.Public | BindingFlags.Static);
            if (m is null) return false;
            s_sway = (Sway)Delegate.CreateDelegate(typeof(Sway), m);
            Log.Line("WASD Control: glider: LEAF's SailSway found (LeafApi v" + v + "): the canopy sways in the wind");
            return true;
        }
        catch (Exception e)
        {
            Log.Exception("LEAF SailSway bind", e);
            s_sway = null;
            s_failed = true;   // found but not usable: it will not get better, and it is said once
            return false;
        }
    }

    /// <summary>LEAF's sway for the glider of <paramref name="id"/> now (degrees, clamped), or zeros without LEAF.</summary>
    public static (float Pitch, float Roll) SailSway(global::Meitou.Simulation.CharacterId id, float airMps, Vector3 worldPos)
    {
        if (!Bind()) return (0, 0);
        try
        {
            return s_sway!(id, airMps, worldPos, out float p, out float r, out _) ? Clamp(p, r) : (0, 0);
        }
        catch (Exception e)
        {
            Log.Exception("LEAF SailSway", e);
            return (0, 0);
        }
    }

    /// <summary>The angles held to LEAF's documented ranges; not a number -> 0 (pure: the check and the fuzzer).</summary>
    public static (float Pitch, float Roll) Clamp(float pitch, float roll) =>
        (float.IsFinite(pitch) ? Math.Clamp(pitch, -MaxPitchDeg, MaxPitchDeg) : 0, float.IsFinite(roll) ? Math.Clamp(roll, -MaxRollDeg, MaxRollDeg) : 0);

    /// <summary>The canopy's turn with the sway: the sail first pitched about its span (mesh X) and rolled about its chord (mesh Z), then the
    /// canopy's own turn (pure: the check and the fuzzer).</summary>
    public static Quaternion SailTurn(Quaternion meshTurn, float pitchDeg, float rollDeg)
    {
        var (p, r) = Clamp(pitchDeg, rollDeg);
        const float rad = MathF.PI / 180f;
        return Quaternion.Normalize(meshTurn * Quaternion.CreateFromAxisAngle(Vector3.UnitX, p * rad) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, r * rad));
    }

    /// <summary>Whether the canopy should be set again (the sway moved at least ResendDeg since it was last set).</summary>
    public static bool Resend((float Pitch, float Roll) last, (float Pitch, float Roll) now) =>
        MathF.Abs(now.Pitch - last.Pitch) >= ResendDeg || MathF.Abs(now.Roll - last.Roll) >= ResendDeg;
}
