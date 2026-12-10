// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Speed probe (2026-12-05, the user: "ya WASD needs to know even the HUD option doesnt change my speed so wtf"; earlier X did not help either).
// While the steered character walks, a line every 2 seconds, and at once whenever its run speed mode changes, says what decides its speed:
// - mode: the character's own run speed (CharacterSnapshot.RunSpeed, the HUD's / X's choice; Meitou moves a player's character in it) and the
//   mover's mode now, any sandbox override (ModeOverride / SpeedOverride beat the choice);
// - top: the mover's top speed S (the character panel's run speed: athletics, load, injuries, sneaking), the walk speed, and the mode's cap
//   (walk = the walk speed, jog = 55, run / squad = none): Meitou walks at min(top, cap), so a top at or under 55 makes jog and run the same;
// - now: the speed measured from the drawn position, and the distance to the step's goal;
// - by: who changed the mode last: "stick" (WASD's left stick, StickSpeed) or "not WASD" (the HUD, X, the game).
// Members newer than the build's Meitou are read by name; a missing one shows "?".
using System.Globalization;
using System.Numerics;
using System.Reflection;
using Meitou.Game.Host;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public static class SpeedProbe
{
    /// <summary>Milliseconds between two lines while the character walks.</summary>
    public const long Every = 2000;
    /// <summary>The jog's cap (Meitou's SpeedMode.RunCap, world units a second).</summary>
    public const float JogCap = 55;

    static long s_lineAt;
    static CharacterId? s_who;
    static byte s_mode;
    static string s_by = "-";

    /// <summary>A new world: nothing of the old one.</summary>
    public static void Forget() => (s_who, s_lineAt, s_by) = (null, 0, "-");

    /// <summary>
    /// The speed Meitou wants for mode <paramref name="mode"/> with top speed <paramref name="top"/> and walk speed <paramref name="walk"/>
    /// (pure: min(top, cap); walk 0, jog 1 = 55, run 2 / squad 3 = no cap). NaN for a non-finite top.
    /// </summary>
    public static float Wanted(byte mode, float top, float walk)
    {
        if (!float.IsFinite(top)) return float.NaN;
        float cap = mode switch { 0 => float.IsFinite(walk) ? walk : top, 1 => JogCap, _ => float.PositiveInfinity };
        return MathF.Min(top, cap);
    }

    /// <summary>Whether jog and full run give the same speed for a character of top speed <paramref name="top"/> (pure).</summary>
    public static bool RunIsJog(float top) => float.IsFinite(top) && top <= JogCap + 0.5f;

    /// <summary>Each control tick while WASD steers <paramref name="lead"/> (<paramref name="walking"/>: a move order this tick).</summary>
    public static void Tick(WorldSession session, CharacterSnapshot lead, bool walking, Vector3? goal)
    {
        try
        {
            bool changed = s_who == lead.Id && lead.RunSpeed != s_mode;
            if (changed)
            {
                s_by = StickSpeed.SentLately(session.World.Tick) ? "stick" : "not WASD";
                Counters.Add("probe.mode_changed");
            }
            if (s_who != lead.Id) s_by = "-";
            (s_who, s_mode) = (lead.Id, lead.RunSpeed);

            long now = Environment.TickCount64;
            if (!changed && (!walking || now - s_lineAt < Every)) return;
            s_lineAt = now;
            Log.Line(Line(session, lead, goal, changed));
            Counters.Add("probe.line");
        }
        catch (Exception e)
        {
            Log.Exception("speed probe", e);
        }
    }

    static string Line(WorldSession session, CharacterSnapshot lead, Vector3? goal, bool changed)
    {
        var table = session.World.Characters;
        string hot = "mover ?";
        float top = float.NaN, walk = float.NaN;
        byte moverMode = lead.RunSpeed;
        object? cold = null;
        if (table.TryResolveNext(lead.Id, out int slot))
        {
            var h = table.Previous[slot];
            (moverMode, top, walk) = (h.Mode, h.MaxSpeed, h.WalkSpeed);
            hot = F($"mover mode {h.Mode}");
            cold = table.Cold(slot);
        }
        string Get(string name)
        {
            var p = cold?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
            object? v = p?.GetValue(cold);
            return p is null ? "?" : v is null ? "none" : v is float f ? f.ToString("0.#", CultureInfo.InvariantCulture) : v.ToString() ?? "?";
        }
        float wanted = Wanted(moverMode, top, walk);
        string goalText = goal is { } g ? F($"{Vector2.Distance(new(g.X, g.Z), new(lead.Position.X, lead.Position.Z)) / 10:0.0} m") : "-";
        return F($"WASD speed{(changed ? " (mode changed)" : "")}: {lead.Id} run speed {Name(lead.RunSpeed)} ({lead.RunSpeed}), {hot}, override mode {Get("ModeOverride")} speed {Get("SpeedOverride")}; top {top / 10:0.0} m/s (stats {Get("StatsTopSpeed")}, mover {Get("MoverTopSpeed")}), walk {walk / 10:0.0} m/s, wanted {wanted / 10:0.0} m/s{(RunIsJog(top) ? " (top at or under the jog cap: jog and run are the same speed)" : "")}; now {Driver.MeasuredSpeed / 10:0.0} m/s, goal {goalText}; changed by {s_by}");
    }

    static string Name(byte mode) => mode switch { 0 => "walk", 1 => "jog", 2 => "run", 3 => "squad pace", _ => "?" };

    static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
