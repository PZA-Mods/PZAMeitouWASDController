// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Landings by impact speed (0.12.3-landings, 2026-12-12; step 1 of PZA's procedural animation framework). Before, every glide and flight
// touch-down played the same soft clip, a 22 m/s boost landing like a 1 m hop. Now the touch-down velocity is graded by PZA's Motion
// (LandingRules, compiled in from the shared library): None / Absorb / Stumble -> pza_land_soft, Brace -> pza_land_hard, Knockdown -> a tumble
// (Meitou's own ragdoll, as a ledge fall) when the setting Hard Landings is "Knock down" and a tumble can start, else pza_land_hard.
// PZA's Active Ragdoll (ActiveRagdollApi v2, found by type name; neither mod needs the other) shows the body's side: the knee dip, the run-out
// steps, the hands. The landing is published as WasdApi v4 (Landings, LastLanding) for any mod to hear.
using System.Numerics;
using System.Reflection;
using Meitou.Simulation;
using PZA.Motion.Meitou;

namespace PZA.WASDControl.Meitou;

/// <summary>What WASD does with a landing.</summary>
public enum LandingAct { Soft, Hard, Tumble }

/// <summary>The pure part (no Meitou state): the touch-down velocity and the act for a tier.</summary>
public static class LandingChoice
{
    /// <summary>
    /// The velocity at touch-down: <paramref name="velocity"/> (the integrator's, world units/s) with its downward part raised by the drop the
    /// landing skipped (<paramref name="skippedDrop"/>: the glider or flight puts the feet on the ground from up to OpenAir, 2.5 m, in one step),
    /// sqrt(v^2 + 2 g h). A broken reading gives zero (no landing worth showing).
    /// </summary>
    public static Vector3 TouchDown(Vector3 velocity, float skippedDrop)
    {
        if (!float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(velocity.Z)) return Vector3.Zero;
        float down = LandingRules.ImpactSpeed(MathF.Max(0, -velocity.Y), float.IsFinite(skippedDrop) ? MathF.Max(0, skippedDrop) : 0);
        return new Vector3(velocity.X, -down, velocity.Z);
    }

    /// <summary>The act for <paramref name="tier"/>: a knockdown tumbles only when <paramref name="knockdown"/> (the setting) and
    /// <paramref name="tumbleReady"/> (a tumble can start now); otherwise the hard clip.</summary>
    public static LandingAct Act(LandingTier tier, bool knockdown, bool tumbleReady) => tier switch
    {
        LandingTier.Brace => LandingAct.Hard,
        LandingTier.Knockdown => knockdown && tumbleReady ? LandingAct.Tumble : LandingAct.Hard,
        _ => LandingAct.Soft,
    };

    /// <summary>A knockdown's throw: the ground speed carried on, with the ledge fall's small lift so the feet do not catch.</summary>
    public static Vector3 Throw(Vector3 touchDown) =>
        new(float.IsFinite(touchDown.X) ? touchDown.X : 0, LedgeRules.PushLift, float.IsFinite(touchDown.Z) ? touchDown.Z : 0);
}

/// <summary>The landing in the world: graded, logged, acted on, handed to PZA's Active Ragdoll, published. Serial phases only.</summary>
public static class Landings
{
    /// <summary>
    /// <paramref name="id"/> touches down at <paramref name="spot"/> from <paramref name="source"/> ("glide", "flight"); <paramref name="velocity"/>
    /// is the integrator's, <paramref name="skippedDrop"/> the height it skipped to the ground. Plays the clip or starts the tumble from the next
    /// tick, as the soft landing did.
    /// </summary>
    public static void Report(World world, CharacterId id, Vector3 velocity, float skippedDrop, Vector3 spot, string source)
    {
        var v = LandingChoice.TouchDown(velocity, skippedDrop);
        var plan = LandingRules.Plan(v);
        var tier = plan.Valid ? plan.Tier : LandingTier.None;
        bool knock = Driver.Settings.HardLandings != "Stay up";
        string? refusal = tier == LandingTier.Knockdown && knock
            ? (LedgePatch.Installed ? TumbleSystem.WouldRefuse(world, id, LandingChoice.Throw(v)) : "no_ragdoll_hook")
            : null;
        var act = LandingChoice.Act(tier, knock, refusal is null);

        switch (act)
        {
            case LandingAct.Tumble:
                world.Commands.Enqueue(new TumbleCommand(id, LandingChoice.Throw(v)) { Tick = world.Tick + 1, Steered = true });
                break;
            case LandingAct.Hard:
                JumpSystem.Land(world, id, world.Tick + 1, JumpClip.LandHard);
                break;
            default:
                JumpSystem.Land(world, id, world.Tick + 1);
                break;
        }
        string ar = ArLink.Land(id, v, spot);
        WasdApi.PublishLanding(id, v, tier.ToString());
        Counters.Add("landing." + source + "." + tier.ToString().ToLowerInvariant());
        Counters.Add("landing.act." + act.ToString().ToLowerInvariant());
        Log.Line(Strings.Format("log.landing", id.Slot, source, -v.Y / 10f, MathF.Sqrt(v.X * v.X + v.Z * v.Z) / 10f, tier,
            plan.Severity, plan.VerticalSeverity, plan.HorizontalSeverity, act, refusal ?? "-", ar));
    }
}

/// <summary>PZA's Active Ragdoll's door, ActiveRagdollApi v2 Land(CharacterId, Vector3, Vector3, float) -> tier name; bound once by reflection.</summary>
public static class ArLink
{
    delegate string LandFn(CharacterId id, Vector3 velocity, Vector3 position, float scale);
    static LandFn? s_land;
    static double s_nextTry;
    static bool s_said;

    static bool Bind()
    {
        if (s_land is not null) return true;
        double now = Environment.TickCount64 / 1000.0;
        if (now < s_nextTry) return false;
        s_nextTry = now + 10;   // the mod may load after WASD: look again every 10 s
        try
        {
            var api = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("PZA.ActiveRagdoll.Meitou.ActiveRagdollApi", false)).FirstOrDefault(t => t is not null);
            if (api is null) return false;
            int v = api.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is int i ? i : 0;
            var m = v >= 2 ? api.GetMethod("Land", BindingFlags.Public | BindingFlags.Static, [typeof(CharacterId), typeof(Vector3), typeof(Vector3), typeof(float)]) : null;
            if (m is null)
            {
                if (!s_said) { s_said = true; Log.Line(Strings.Format("log.landing_ar_old", v)); }
                s_nextTry = double.MaxValue;   // an older Active Ragdoll: it will not change while the game runs
                return false;
            }
            s_land = (LandFn)Delegate.CreateDelegate(typeof(LandFn), m);
            Log.Line(Strings.Format("log.landing_ar_bound", v));
            return true;
        }
        catch (Exception e)
        {
            Log.Exception("Active Ragdoll Land bind", e);
            s_nextTry = double.MaxValue;
            return false;
        }
    }

    /// <summary>Hands the landing to PZA's Active Ragdoll; its answer (the tier, "Off", "Invalid"), or "absent" without it.</summary>
    public static string Land(CharacterId id, Vector3 velocity, Vector3 position)
    {
        if (!Bind()) return "absent";
        try { return s_land!(id, velocity, position, 1f); }
        catch (Exception e)
        {
            Log.Exception("Active Ragdoll Land", e);
            return "error";
        }
    }
}
