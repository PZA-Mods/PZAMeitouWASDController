// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// DETONATE IEDs on the dial's VEHICLE page (0.15.6, 2026-12-24), with Stobe's Foundry 0.30.0 or newer (FoundryApi version 10, through
// AirCombatLink): the player's own charges on command (planted, strapped to an animal, car bombs) go off together; never a worn vest, never
// another faction's (the Foundry decides which count). Without the Foundry, or with an older one, the entry is not on the page.
// - "DETONATE IEDs (n)", dimmed at 0. The first pick only arms it: a note says to pick it again, the dial opens on this page for the next
//   3 seconds, and the entry reads "AGAIN: DETONATE (n)", with "YOUR VEHICLE TOO" when the vehicle the player sits in carries one.
// - The second pick within ArmMs sets them off. One that would set off more than the first pick showed (another charge planted meanwhile, or
//   the player got into a rigged car) arms again instead.
namespace PZA.WASDControl.Meitou;

/// <summary>The player's charges on command now, and whether the vehicle they sit in carries one.</summary>
public readonly record struct IedSeen(int Planted, int CarBombs, bool Mine)
{
    public int Count => Math.Max(0, Planted) + Math.Max(0, CarBombs);
}

public enum IedPick { Nothing, Arm, Detonate }

/// <summary>The two-press rule with no game attached (pure: the check and the fuzzer).</summary>
public static class IedRules
{
    /// <summary>How long the first pick stays armed, ms.</summary>
    public const long ArmMs = 3000;

    /// <summary>The pick at <paramref name="now"/> would be the second one: armed at <paramref name="at"/> (null: not), and nothing goes off that
    /// the first pick did not show.</summary>
    public static bool Armed(long? at, long now, IedSeen shown, IedSeen seen) =>
        at is { } t && now >= t && now - t <= ArmMs && seen.Count > 0
        && seen.Planted <= shown.Planted && seen.CarBombs <= shown.CarBombs && (shown.Mine || !seen.Mine);

    public static IedPick Pick(long? at, long now, IedSeen shown, IedSeen seen) =>
        seen.Count == 0 ? IedPick.Nothing : Armed(at, now, shown, seen) ? IedPick.Detonate : IedPick.Arm;
}

public static class IedDial
{
    static long? s_at;
    static IedSeen s_shown;

    /// <summary>The offline check's vehicle id (null: the one the steered character rides).</summary>
    internal static int? VehicleOverride;

    static int Vehicle => VehicleOverride ?? (VehicleDrive.Riding && VehicleDrive.Mine is { } v ? v.Id : 0);

    static IedSeen Seen()
    {
        if (!AirCombatLink.CommandCharges(out int planted, out int carBombs)) return default;
        int vehicle = Vehicle;
        return new(planted, carBombs, vehicle > 0 && AirCombatLink.CarBombIn(vehicle));
    }

    /// <summary>The next pick sets them off (the dial opens on this page meanwhile).</summary>
    public static bool IsArmed => s_at is not null && IedRules.Armed(s_at, Dial.Clock(), s_shown, Seen());

    public static readonly Slice Slice = new("vehicle.detonate", Pick, Available: _ => Seen().Count > 0, Expect: Expect)
    {
        Shown = () => AirCombatLink.HasCommandCharges,
        Label = _ => Label(Seen()),
        Sub = _ => !IsArmed ? null : Strings.Get(Seen().Mine ? "vehicle.detonate_mine" : "vehicle.detonate_sub"),
        Armed = () => IsArmed,
    };

    static string Label(IedSeen seen) => $"{Strings.Get(IsArmed ? "vehicle.detonate_again" : "vehicle.detonate")} ({seen.Count})";

    static void Pick(object player)
    {
        var seen = Seen();
        switch (IedRules.Pick(s_at, Dial.Clock(), s_shown, seen))
        {
            case IedPick.Arm:
                (s_at, s_shown) = (Dial.Clock(), seen);
                Counters.Add("ied.armed");
                // composed: a text with a placeholder is never translated (Strings.Get)
                Dial.Notify(player, $"{Label(seen)}. {Strings.Get("notice.ied_again")}{(seen.Mine ? " " + Strings.Get("notice.ied_mine") : "")}");
                break;
            case IedPick.Detonate:
                Forget();
                bool ok = AirCombatLink.DetonateCommandCharges();
                Counters.Add(ok ? "ied.detonated" : "ied.refused");
                Log.Line(Strings.Format(ok ? "log.ieds_detonated" : "log.ieds_refused", seen.Planted, seen.CarBombs, seen.Mine));
                break;
        }
    }

    /// <summary>Only the second pick can be checked: a moment later fewer charges wait for the command.</summary>
    static Func<object, bool>? Expect(object player)
    {
        if (!IsArmed) return null;
        int was = Seen().Count;
        return _ => Seen().Count < was;
    }

    /// <summary>Nothing is armed (it went off, WASD Control off, a new world).</summary>
    public static void Forget() => (s_at, s_shown) = (null, default);
}
