// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// The Orders dial (0.10), on the dial engine (Dials.cs). Hold LB + RB together (user 2026-11-18, play test: holding A kept the right thumb off
// the stick that aims; it was "Hold A: Orders dial" before), outside windows and menus; the D-pad left / right turns the page while it is open.
// A is now only a tap: the safe extra option for what the crosshair is on.
// - Stances page: Kenshi's eight character orders (CharacterOrders), each shown on / off from the controlled character's orders and flipped for
//   everyone selected through the interface's own action "order.<Name>" (the orders panel's buttons; Meitou's OrdersCommand). Lighting each
//   stance from the character's own orders is an idea from BeatTheCount's Gamepad mod (their LT stance layer); our code is our own.
// - Tasks page: Stop, Medic, Rescue, Prospect, Put down, Clear jobs, Rest, Select all. Put down and Clear jobs moved here from the screens
//   dial (user 2026-11-18) and stay in place, dimmed, when they don't apply.
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Player;

namespace PZA.WASDControl.Meitou;

public static class OrdersDial
{
    /// <summary>The stances clockwise from the top (the plan's mock-up).</summary>
    public static readonly CharacterOrders[] Stances =
        [CharacterOrders.Hold, CharacterOrders.Block, CharacterOrders.Passive, CharacterOrders.Ranged, CharacterOrders.Jobs, CharacterOrders.Taunt,
         CharacterOrders.Sneak, CharacterOrders.Chase];

    public static readonly Slice[] StancePage = [.. Stances.Select(Stance)];

    public static readonly Slice[] TaskPage =
    [
        new("task.stop", p => Access.UiAction(p, "stop")),
        new("task.medic", p => Access.UiAction(p, "medic")),
        new("task.rescue", p => Access.UiAction(p, "rescue")),
        new("task.prospect", p => Access.UiAction(p, "prospect"),
            Expect: p => { bool was = Access.OpenScreens(p).Contains("prospect"); return q => Access.OpenScreens(q).Contains("prospect") != was; }, World: false),
        new("screen.put_down", _ => Driver.Press(Act.PutDown), Available: p => Me(p) is { } me && !me.Carrying.IsNone,
            Expect: _ => p => Me(p) is not { } me || me.Carrying.IsNone),
        new("screen.clear_jobs", ClearJobs, Available: p => Me(p) is { } me && me.Jobs.Count > 0,
            Expect: _ => p => Me(p) is not { } me || me.Jobs.Count == 0),
        new("task.rest", _ => Driver.Press(Act.Rest)),
        new("task.select_all", _ => Driver.Press(Act.SelectAll)),
    ];

    /// <summary>
    /// Weapons page (user 2026-11-20: "Manual weapon switching", on the Orders dial): AUTO (Meitou's own pick: the back weapon whenever the arms
    /// can hold it), HIP (the hip weapon in its place), FISTS; the chosen one lit, HIP dimmed without a hip weapon (WeaponChoiceSystem).
    /// </summary>
    public static readonly Slice[] WeaponPage =
    [
        Weapon(WeaponPick.Auto),
        Weapon(WeaponPick.Hip),
        Weapon(WeaponPick.Fists),
    ];

    /// <summary>
    /// Vehicles page (2026-12-05, deseven's VehicleFramework through VehicleDrive): BOARD the nearest vehicle with a free seat, LEAVE it, HOVER /
    /// LAND an air vehicle you drive; each dimmed when it cannot apply (the same asks as Shift+Enter and the jump key). Last, only with Stobe's
    /// Foundry 0.30.0 or newer: DETONATE IEDs, picked twice (IedDial).
    /// </summary>
    public static readonly Slice[] VehiclePage =
    [
        new("vehicle.board", _ => VehicleDrive.BoardOrLeavePressed = true, Available: _ => VehicleDrive.CanBoard && !VehicleDrive.Riding),
        new("vehicle.leave", _ => VehicleDrive.BoardOrLeavePressed = true, Available: _ => VehicleDrive.Riding),
        new("vehicle.flight", _ => VehicleDrive.Asked = VehicleAsk.Flight, Available: _ => VehicleDrive.Drives && VehicleDrive.InAir),
        Vehicle("vehicle.anchor", VehicleAsk.Anchor, v => v.Anchors > 0, v => v.AnchorOut),
        Vehicle("vehicle.ramp", VehicleAsk.Ramp, v => v.Ramps > 0, v => v.RampDown),
        IedDial.Slice,
    ];

    /// <summary>
    /// Vehicle settings (0.15.5, VehicleFramework 0.4.0's toolbar for the pad): lights, the flying height a step up or down, and what the crew does
    /// when attacked (the one set is lit). Dimmed where the vehicle or the framework has none.
    /// </summary>
    public static readonly Slice[] VehicleSettingsPage =
    [
        Vehicle("vehicle.higher", VehicleAsk.Higher, v => v.Air && v.Cruise < 499),
        Vehicle("vehicle.fight_auto", VehicleAsk.FightAuto, v => v.Stance.Length > 0, v => v.Stance == "Auto"),
        Vehicle("vehicle.fight_evade", VehicleAsk.FightEvade, v => v.Stance.Length > 0, v => v.Stance == "Evade"),
        Vehicle("vehicle.lower", VehicleAsk.Lower, v => v.Air && v.Cruise > 101),
        Vehicle("vehicle.fight_off", VehicleAsk.FightOff, v => v.Stance.Length > 0, v => v.Stance == "Off"),
        Vehicle("vehicle.lights", VehicleAsk.Lights, v => v.HasLights, v => !v.LightsOff),
    ];

    static Slice Vehicle(string key, VehicleAsk ask, Func<VehicleSeen, bool> fits, Func<VehicleSeen, bool>? lit = null) => new(key,
        _ => VehicleDrive.Asked = ask, Available: _ => VehicleDrive.Drives && fits(VehicleDrive.Mine!),
        State: lit is null ? null : _ => VehicleDrive.Drives && fits(VehicleDrive.Mine!) ? lit(VehicleDrive.Mine!) : null);

    public static readonly Dial Dial = new("orders", [PadButton.LeftBumper, PadButton.RightBumper], "orders.title", [StancePage, TaskPage, WeaponPage, VehiclePage, VehicleSettingsPage],
        ["orders.stances", "orders.tasks", "orders.weapons", "orders.vehicle", "orders.vehicle_settings"]);

    static Slice Weapon(WeaponPick pick) => new("weapon." + pick.ToString().ToLowerInvariant(), p => PickWeapon(p, pick),
        Available: pick == WeaponPick.Hip ? p => Fighter(p)?.HipWeapon is not null : null,
        State: p => Me(p) is { } me ? WeaponChoiceSystem.Of(me.Id) == pick : null,
        Expect: _ => p => Me(p) is not { } me || WeaponChoiceSystem.Of(me.Id) == pick);

    /// <summary>Sets the steered character's weapon choice (the dial's Weapons page and the window's Weapon row).</summary>
    public static void PickWeapon(object player, WeaponPick pick)
    {
        if (Me(player) is not { } me || Access.View(player) is not { } sv) return;
        sv.Enqueue(new WeaponPickCommand(me.Id, pick) { Tick = sv.Tick });
        Counters.Add("weapon.asked");
    }

    /// <summary>Whether the steered character has a hip weapon (HIP can be picked).</summary>
    public static bool HasHipWeapon(object player) => Fighter(player)?.HipWeapon is not null;

    /// <summary>The controlled character's Fighter (its back and hip weapons), or null.</summary>
    static global::Meitou.Simulation.Combat.Fighter? Fighter(object player)
    {
        if (Me(player) is not { } me || Access.View(player)?.LocalWorld is not { } world) return null;
        var table = world.Characters;
        return table.TryResolveNext(me.Id, out int slot) ? table.Cold(slot)?.Fighter : null;
    }

    /// <summary>LB + RB pressed together (BumperChord).</summary>
    public static readonly BumperChord Chord = new();

    public static bool IsOpen => Dial.IsOpen;

    /// <summary>The pad's LB + RB chord this tick (the caller only asks while the chord is on).</summary>
    public static WheelResult Pad(object player, PadState pad, bool mayOpen) => Dial.Pad(player, pad, mayOpen);

    public static void EachFrame() => Dial.EachFrame();

    static Slice Stance(CharacterOrders o) => new("stance." + o.ToString().ToLowerInvariant(), p => Access.UiAction(p, "order." + o),
        State: p => Me(p) is { } me ? me.Orders.HasFlag(o) : null,
        Expect: p => Me(p) is { } me ? Flipped(me.Id, o, me.Orders.HasFlag(o)) : null);

    static Func<object, bool> Flipped(CharacterId id, CharacterOrders o, bool was) =>
        p => Access.View(p)?.CurrentSnapshot?.Characters.FirstOrDefault(c => c.Id == id) is { } c && c.Orders.HasFlag(o) != was;

    /// <summary>The controlled character now (null without one).</summary>
    public static CharacterSnapshot? Me(object player) =>
        Driver.ControlledId is { } id ? Access.View(player)?.CurrentSnapshot?.Characters.FirstOrDefault(c => c.Id == id) : null;

    /// <summary>The RemoveJob commands that clear a list of <paramref name="count"/> jobs: the last index first (0.9.24).</summary>
    public static IEnumerable<global::Meitou.Simulation.Production.RemoveJob> ClearCommands(CharacterId who, int count, long tick)
    {
        for (int i = count - 1; i >= 0; i--) yield return new(who, i) { Tick = tick };
    }

    static void ClearJobs(object player)
    {
        if (Me(player) is not { } me || Access.View(player) is not { } sv) return;
        int n = 0;
        foreach (var c in ClearCommands(me.Id, me.Jobs.Count, sv.Tick)) { sv.Enqueue(c); n++; }
        Log.Line(Strings.Format("log.jobs_cleared", n));
    }
}
