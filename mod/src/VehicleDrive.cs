// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Vehicles of deseven's VehicleFramework (the base of MadBeep's cars, boats and helicopters; AGPL-3.0, github.com/deseven/MeitouVehicleFramework).
// User 2026-12-05: "We also want WASD/CONTROLLER SUPPORT to figure out how it can wire up to the vehicles framework"; plan in handoff
// docs/wasd-vehicles-wiring-2026-12-05.md. Found at run time by type name: nothing of the framework is linked into this DLL, and without it
// nothing here runs.
// What the framework offers a driver (read in its source, clone 9d90216): no manual throttle or steering (DriveInput is internal); the
// engine's MoveOrder to a character in a driving seat sends that vehicle there by a planned route (VehicleOrders.Take), a StopCommand clears
// the route; a MoveOrder to a passenger takes them out of the vehicle. Each MoveOrder starts a route search, so orders are rationed.
// So, while the steered character rides:
// - driver: W A S D / the left stick set a point ahead of the vehicle (carrot steering, VehicleRules.Target), sent again only when the push
//   turns, changes strength or the point is nearly reached, never sooner than half a second after the last; let go: stop. A light push sets
//   a nearer point, so the driver slows for it: the stick's push is the speed, roughly;
// - driver of an air vehicle: on the ground the jump key (pad A) or a push takes off in Hover mode (the pilot spins up 3 s, a release meanwhile
//   does not stop it); in the air the jump key switches Hover and Land (FlightModeOrder);
// - passenger: the walk keys do nothing (no order would put them out);
// - Shift+Enter or the Orders dial's VEHICLE page: get out (LeaveVehicleOrder); on foot the same boards the nearest vehicle with a free seat.
// Read from the published snapshot (WorldSnapshot.Extra<VehicleViews>), commands through the world's command queue, as every other order.
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace PZA.WASDControl.Meitou;

/// <summary>Who the steered character is in a vehicle.</summary>
public enum RideRole { None, Driver, Passenger }

/// <summary>The carrot steering's rules with no game attached (pure: the check and the fuzzer).</summary>
public static class VehicleRules
{
    /// <summary>The nearest point ever set, in body lengths.</summary>
    public const float MinLengths = 1.5f;
    /// <summary>
    /// The point at full push is this far (units, 10 to the metre: 60 m): the framework's own "flown by hand" steering asks for the top speed
    /// from 600 units out and none under 25 (FlightPilot ManualFull / ManualNear), so the push sets the speed.
    /// </summary>
    public const float FullAhead = 600f;
    /// <summary>A body length is read inside this range (units): a broken definition cannot make a point at zero or across the map.</summary>
    public const float MinLength = 10f, MaxLength = 2000f;   // 0.15.5: was 400; MadBeep's Cetus is 900 long, and a point inside its hull stopped it
    /// <summary>
    /// How the framework tells steering from a click (0.4.0, PlayerMoves): orders that keep coming, none missing for 0.15 s, are direct control
    /// after 0.5 s; anything rarer is a click each, waited for and then driven by a planned route. So a point goes every tick while pushing, as
    /// the game's own held right button does. (Until 0.15.4 one went every 0.25 s: enough before 0.4.0, a string of clicks since.)
    /// </summary>
    public const float ClickSeconds = 0.15f;
    /// <summary>A push under this counts as none.</summary>
    public const float DeadPush = 0.05f;
    /// <summary>A vehicle within this of an on-foot character (units, past half its length) can be boarded with Shift+Enter.</summary>
    public const float BoardReach = 60f;

    static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>The character's place in a vehicle: the rider at <paramref name="driverSeat"/> drives, and so does one in a seat of
    /// <paramref name="team"/> (MadBeep's rickshaw: any of its pullers leads it); any other rider is a passenger.</summary>
    public static RideRole Role(IReadOnlyList<CharacterId>? riders, int driverSeat, CharacterId me, IReadOnlyList<bool>? team = null)
    {
        if (riders is null || me.IsNone) return RideRole.None;
        for (int i = 0; i < riders.Count; i++)
            if (riders[i] == me) return i == driverSeat || team is not null && i < team.Count && team[i] ? RideRole.Driver : RideRole.Passenger;
        return RideRole.None;
    }

    /// <summary>The push's strength 0..1 (0 for a broken push).</summary>
    public static float Push(Vector2 dir) => Finite(dir) ? Math.Min(1, dir.Length()) : 0;

    /// <summary>The body length used for distances, held in range (MinLength for a broken one).</summary>
    public static float Length(float length) => float.IsFinite(length) ? Math.Clamp(length, MinLength, MaxLength) : MinLength;

    /// <summary>
    /// A ground or water vehicle's point (0.12.3, play test 2026-12-13: "S doesn't seem to reverse a vehicle"): VehicleFramework's hand-steered
    /// driver (VehicleDriver.Direct) measures the point from the body's edge, stops within 10 units, gives its full speed from 100, and BACKS UP
    /// only to a point behind it within those 100; a farther one behind is turned round to going ahead. The 600-unit flight point made every S a
    /// U-turn. So on the ground the point is GroundStop + push x (GroundFull - GroundStop) past the body: the push is the speed, and a pull
    /// backs the vehicle.
    /// </summary>
    public const float GroundStop = 12f, GroundFull = 85f;
    /// <summary>
    /// The same for a point ahead (0.15.5): the push's share up to FullPush runs to the framework's 100 (its speed is the push), a full push goes
    /// far past it. The driver gives full throttle only with room to stop before the point (VehicleDriver.Direct, StopSpeed): a point 11 m off
    /// eased the engine off, felt most up a hill; the held right mouse button's point is as far as the cursor.
    /// </summary>
    public const float AheadBand = 100f, FullPush = 0.95f, AheadFar = 800f;

    /// <summary>How far past the body the point goes for a push ahead.</summary>
    public static float Ahead(float push) => push >= FullPush ? s_testAhead ?? AheadFar : GroundStop + push / FullPush * (AheadBand - GroundStop);

    /// <summary>Test harness only: the older point (85) and the older gap between points in ticks, to compare the drives in one game.</summary>
    internal static float? s_testAhead;
    internal static long s_testGap;

    /// <summary>
    /// How long after the push ends the vehicle is braked by points on its own body instead of the stop order (seconds): the framework keeps it
    /// under direct control, so the next push drives at once; after a stop each push waits its half second to be told from a click.
    /// </summary>
    public const float BrakeHold = 3f;

    /// <summary>
    /// A ground or water vehicle's point: along <paramref name="dir"/>, half the body's length plus the push's share of GroundStop..GroundFull
    /// (AheadFull for a push not behind the nose). A hull pulled back (<paramref name="hull"/>, 0.15.5) gets it straight in the wedge behind its
    /// stern: 0.4.0 backs a boat only to a point there (HelmZones: farther astern than it is to the side), and on a long hull a point half a length
    /// off in a slanting direction lay beside it, so it came about instead. How far to the side it lies turns the stern that way.
    /// </summary>
    public static Vector3? GroundTarget(Vector3 pos, Vector2 dir, float length, Vector2? forward = null, float width = 0, bool hull = false)
    {
        if (!Finite(pos) || !Finite(dir)) return null;
        float push = Push(dir);
        if (push < DeadPush) return null;
        var u = Vector2.Normalize(dir);
        bool behind = Behind(forward, dir);
        if (!hull && behind && !Astern(forward!.Value, dir))
        {
            // a push beside the car, or a little behind that, turns it ahead: the point goes just before abeam on that side (0.15.5, seen in the
            // game: D from a standstill backed the car round and left its nose looking the other way; only a real pull backs it)
            var f = Vector2.Normalize(forward.Value);
            var side = new Vector2(f.Y, -f.X);
            u = Vector2.Normalize(side * (Vector2.Dot(u, side) < 0 ? -1 : 1) + f * AbeamAhead);
            behind = false;
        }
        float past = forward is null || behind ? GroundStop + push * (GroundFull - GroundStop) : Ahead(push), half = Length(length) / 2;
        if (hull && behind && Astern(forward!.Value, dir))
        {
            var f = Vector2.Normalize(forward.Value);
            var side = new Vector2(f.Y, -f.X);
            float beam = float.IsFinite(width) ? Math.Clamp(width, 0, 2 * half) / 2 : 0;
            // the wedge is no wider than 1.5 beams past the side (HelmZones.StrafeBeams): a narrow boat came about instead (seen in the game)
            float most = beam + MathF.Min(AsternSlant * past, AsternBeams * 2 * beam);
            float across = Vector2.Dot(u, side), slant = Math.Clamp(across * (half + past), -most, most);
            var p = -f * (half + past) + side * slant;
            return new Vector3(pos.X + p.X, pos.Y, pos.Z + p.Y);
        }
        // past the body's own edge that way: near a corner that lies farther out than half the length (a slanting light push aimed at a point on a
        // wide body, which stops it: fuzz find, 0.15.5)
        float wide = float.IsFinite(width) ? Math.Clamp(width, 0, 2 * half) / 2 : 0, edge = half;
        if (forward is { } nose && Finite(nose) && nose.LengthSquared() > 1e-6f)
        {
            var n = Vector2.Normalize(nose);
            float c = MathF.Abs(Vector2.Dot(u, n)), si = MathF.Abs(u.X * n.Y - u.Y * n.X);
            edge = MathF.Min(half / MathF.Max(c, 1e-4f), wide / MathF.Max(si, 1e-4f));
            // a car backs up to a point behind it only within 100 of its body: measured from the edge itself, so a pull just behind abeam backs too
            if (!behind || hull) edge = MathF.Max(half, edge);
        }
        float d = edge + past;
        return new Vector3(pos.X + u.X * d, pos.Y, pos.Z + u.Y * d);
    }

    /// <summary>How far to the side of the stern a backing hull's point goes, as a share of how far behind it lies (under 1: the astern wedge).</summary>
    public const float AsternSlant = 0.7f;
    /// <summary>How far past the hull's side that point may lie, in beams (the framework's wedge ends at 1.5).</summary>
    public const float AsternBeams = 1.4f;

    /// <summary>How far before abeam a sideways push's point lies for a car, as a share of how far to the side.</summary>
    public const float AbeamAhead = 0.1f;

    /// <summary>Whether a vehicle backs for this push: more than about 110 degrees off its nose (nearer to abeam it turns).</summary>
    public static bool Astern(Vector2 forward, Vector2 dir) =>
        Finite(forward) && Finite(dir) && forward.LengthSquared() > 1e-6f && Push(dir) >= DeadPush
        && Vector2.Dot(Vector2.Normalize(dir), Vector2.Normalize(forward)) < -0.35f;

    /// <summary>Whether the push points behind the vehicle (more than a right angle off its nose): the framework then backs up.</summary>
    public static bool Behind(Vector2? forward, Vector2 dir) =>
        forward is { } f && Finite(f) && Finite(dir) && f.LengthSquared() > 1e-6f && Push(dir) >= DeadPush && Vector2.Dot(Vector2.Normalize(dir), Vector2.Normalize(f)) < 0;

    /// <summary>How far ahead the point goes for this push and body length: the push's share of FullAhead, never nearer than MinLengths bodies.</summary>
    public static float Distance(float push, float length)
    {
        float near = MinLengths * Length(length);
        float p = float.IsFinite(push) ? Math.Clamp(push, 0, 1) : 0;
        return Math.Clamp(p * FullAhead, MathF.Min(near, FullAhead), FullAhead);
    }

    /// <summary>
    /// The point the driver is sent to: <paramref name="dir"/> (world X / Z, length 0..1, turned by the camera as the walk is) from the vehicle's
    /// position, Distance away, at the vehicle's own height (an air vehicle's pilot chooses its height). Null for no push or broken input.
    /// </summary>
    public static Vector3? Target(Vector3 pos, Vector2 dir, float length)
    {
        if (!Finite(pos) || !Finite(dir)) return null;
        float push = Push(dir);
        if (push < DeadPush) return null;
        var u = Vector2.Normalize(dir);
        float d = Distance(push, length);
        return new Vector3(pos.X + u.X * d, pos.Y, pos.Z + u.Y * d);
    }

    /// <summary>Whether a point goes now: with a push, once a tick (a clock that went back, a new world, lets one through).</summary>
    public static bool Resend(long now, long last, Vector2 dir) => Push(dir) >= DeadPush && now != last && (s_testGap <= 1 || now < last || last == long.MinValue || now - last >= s_testGap);

    /// <summary>An anchor or a ramp is let down by the jump key / pad A only slower than this (units per second, 1.5 m/s): dropped at speed, an
    /// anchor stops the ship hard enough to throw people off (the framework's own rule), and no thumb should do that by accident.</summary>
    public const float StillSpeed = 15f;

    /// <summary>
    /// A steer for the framework's own flight order (0.4.0), which has no floor or ceiling of its own: no lower than FloorShare of the clearance
    /// over the ground, no higher than CeilingTimes of the set height. A steer left empty by that holds the height (a zero would let go).
    /// </summary>
    public static Vector3 FlightSteer(Vector3 steer, float above, float clearance, float cruise)
    {
        var s = HandsRules.Clean(steer);
        if (s == Vector3.Zero) return s;
        if (s.Y < 0 && float.IsFinite(above) && above <= HandsRules.FloorShare * clearance) s.Y = 0;
        if (s.Y > 0 && float.IsFinite(above) && cruise > 0 && above >= HandsRules.CeilingTimes * cruise) s.Y = 0;
        return s == Vector3.Zero ? new Vector3(0, 0.001f, 0) : s;
    }

    /// <summary>The push a take-off's point is set with (a tenth: 60 units out, or 1.5 body lengths when that is farther).</summary>
    public const float TakeOffPush = 0.1f;

    /// <summary>
    /// Whether letting go of the push sends the vehicle's stop. Not while an air vehicle spins up or climbs (play test 2026-12-09: taps of W on a
    /// parked Cicada each stopped the spin-up before the rotor was up, so it never left the ground): the take-off runs to the end, then it
    /// hovers or flies on as the push says. Parked counts too: the snapshot can still say Parked a tick after the take-off order.
    /// </summary>
    public static bool StopOnRelease(bool air, string phase) => !(air && phase is "Parked" or "Spool" or "Climb");

    /// <summary>Whether a vehicle at <paramref name="flatDistance"/> with this body length is within boarding reach.</summary>
    public static bool InReach(float flatDistance, float length) =>
        float.IsFinite(flatDistance) && flatDistance >= 0 && flatDistance <= Length(length) / 2 + BoardReach;
}

/// <summary>A framework vehicle as WASD sees it this frame.</summary>
public sealed record VehicleSeen(int Id, Vector3 Position, float Length, bool Air, string Mode, string Phase, float Speed, bool Usable, bool Destroyed,
    CharacterId[] Riders, int DriverSeat, bool HasGoal)
{
    /// <summary>Which seats drive beside the driver's (the framework's VehicleDefinition.Drives: a team that pulls); empty when it does not say.</summary>
    public bool[] Team { get; init; } = [];
    /// <summary>The ramp is down or on its way (a parked air vehicle waits for it before the rotor starts: FlightPilot.Parked).</summary>
    public bool RampDown { get; init; }
    /// <summary>For the take-off's log line: broken, held, stranded, the rotor's spin 0..1 (NaN: not read).</summary>
    public bool Broken { get; init; }
    public bool Held { get; init; }
    public bool Stranded { get; init; }
    public float Rotor { get; init; } = float.NaN;
    /// <summary>The nose's way on the ground (world x, z; null when the rotation was not read): for the reverse counter.</summary>
    public Vector2? Forward { get; init; }
    /// <summary>0.15.5: a boat; the body's width; how many ramps and anchors it has (0 on a framework that does not say).</summary>
    public bool Water { get; init; }
    public float Width { get; init; }
    public int Ramps { get; init; }
    public int Anchors { get; init; }
    /// <summary>An anchor is let go or down (the next order raises it), and one is on the bed (the framework then takes no move order).</summary>
    public bool AnchorOut { get; init; }
    public bool AnchorHolds { get; init; }
    public bool HasLights { get; init; }
    public bool LightsOff { get; init; }
    /// <summary>An air vehicle's height over the ground, its set height and its least clearance (units; NaN: not read), and the crew's stance ("" not read).</summary>
    public float Above { get; init; } = float.NaN;
    public float Cruise { get; init; } = float.NaN;
    public float Clearance { get; init; } = float.NaN;
    public string Stance { get; init; } = "";
}

/// <summary>What the player asks of the vehicle they drive (the dial's VEHICLE pages; the jump key / pad A gives the first that fits it).</summary>
public enum VehicleAsk { None, Flight, Anchor, Ramp, Lights, Higher, Lower, FightAuto, FightEvade, FightOff }

/// <summary>The run-time link to VehicleFramework: its published views and the orders WASD sends.</summary>
public static class VehicleLink
{
    const string Ns = "VehicleFramework.Vehicles.";
    static bool s_resolved;
    static long s_probeAt;
    static bool s_broken;
    static MethodInfo? s_extra;
    static PropertyInfo? s_all, s_id, s_idValue, s_def, s_size, s_medium, s_driverSeat, s_pos, s_riders, s_speed, s_usable, s_destroyed,
        s_flight, s_mode, s_phase, s_goal, s_rampDown, s_rampLowered, s_vBroken, s_held, s_stranded, s_rotor, s_rotation;
    static readonly Dictionary<(Type, string), PropertyInfo?> s_props = new();
    static ConstructorInfo? s_newId, s_board, s_leave, s_flightOrder, s_rampOrder, s_steerOrder, s_anchorOrder, s_lightsOrder, s_heightOrder, s_stanceOrder;
    static Type? s_modeType;

    /// <summary>The offline check's stand-in for the type lookup (null: the real one).</summary>
    internal static Func<string, Type?>? TypeOverride;

    public static bool Linked => s_extra is not null && !s_broken;

    static Type? Find(string name) => TypeOverride is not null ? TypeOverride(Ns + name) : AccessTools.TypeByName(Ns + name);

    /// <summary>Binds once the framework is loaded (looked for again every 10 seconds until then; mods load in any order).</summary>
    static void Resolve(Type snapshotType)
    {
        if (s_resolved) return;
        long now = Environment.TickCount64;
        if (s_probeAt != 0 && now - s_probeAt < 10_000) return;
        s_probeAt = now;
        var views = Find("VehicleViews");
        if (views is null) return;
        s_resolved = true;
        try
        {
            Type? id = Find("VehicleId"), board = Find("BoardOrder"), leave = Find("LeaveVehicleOrder"), fly = Find("FlightModeOrder"), ramp = Find("RampOrder");
            s_modeType = Find("FlightMode");
            var list = typeof(IReadOnlyList<CharacterId>);
            s_newId = id?.GetConstructor([typeof(int)]);
            s_idValue = id?.GetProperty("Value");
            s_board = id is null ? null : board?.GetConstructor([list, id]);
            s_leave = leave?.GetConstructor([list]);
            s_flightOrder = id is null || s_modeType is null ? null : fly?.GetConstructor([id, s_modeType]);
            s_rampOrder = id is null ? null : ramp?.GetConstructor([id, typeof(bool)]);   // optional: only to raise a ramp before a take-off
            // 0.15.5, all optional (VehicleFramework 0.4.0): what an older one lacks is dimmed on the dial and left out of the strip
            ConstructorInfo? Order(string name, Type arg) => id is null ? null : Find(name)?.GetConstructor([id, arg]);
            s_steerOrder = Order("FlightSteerOrder", typeof(Vector3));
            s_anchorOrder = Order("AnchorOrder", typeof(bool));
            s_lightsOrder = Order("VehicleLightsOrder", typeof(bool));
            s_heightOrder = Order("SetFlightHeight", typeof(float));
            s_stanceOrder = Find("CombatStance") is { IsEnum: true } st ? Order("SetCombatStance", st) : null;
            var extra = snapshotType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "Extra" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
            s_all = views.GetProperty("All");
            var miss = new List<string>();
            if (extra is null) miss.Add("WorldSnapshot.Extra");
            if (s_all is null) miss.Add("VehicleViews.All");
            if (s_newId is null || s_idValue is null) miss.Add("VehicleId");
            if (s_board is null) miss.Add("BoardOrder");
            if (s_leave is null) miss.Add("LeaveVehicleOrder");
            if (s_flightOrder is null) miss.Add("FlightModeOrder");
            s_extra = extra is null || s_all is null || s_idValue is null ? null : extra.MakeGenericMethod(views);
            VehicleHandsPatch.TryApply();
            Log.Line(miss.Count == 0
                ? Strings.Format("log.vehicles_linked", views.Assembly.GetName().Version?.ToString() ?? "?")
                : Strings.Format("log.vehicles_partial", string.Join(", ", miss)));
        }
        catch (Exception e)
        {
            Log.Exception("vehicles.bind", e);
            s_extra = null;
        }
    }

    /// <summary>For the offline check and a new world: binds again on the next call.</summary>
    internal static void Unbind()
    {
        s_resolved = false;
        s_probeAt = 0;
        s_broken = false;
        s_extra = null;
        s_all = s_id = s_idValue = s_def = s_size = s_medium = s_driverSeat = s_pos = s_riders = s_speed = s_usable = s_destroyed = null;
        s_flight = s_mode = s_phase = s_goal = s_rampDown = s_rampLowered = s_vBroken = s_held = s_stranded = s_rotor = s_rotation = null;
        s_newId = s_board = s_leave = s_flightOrder = s_rampOrder = s_steerOrder = s_anchorOrder = s_lightsOrder = s_heightOrder = s_stanceOrder = null;
        s_props.Clear();
        s_modeType = null;
        s_systemOf = s_view = null;
        s_unsent = s_unsentTold = false;
        s_unsentReads = 0;
    }

    /// <summary>The vehicles in <paramref name="snapshot"/> (empty without the framework or after a fault).</summary>
    public static List<VehicleSeen> Read(object snapshot)
    {
        var list = new List<VehicleSeen>();
        Resolve(snapshot.GetType());
        if (!Linked) return list;
        try
        {
            var views = s_extra!.Invoke(snapshot, null);
            s_unsent = views is null;
            if (views is null || s_all!.GetValue(views) is not System.Collections.IEnumerable all) return list;
            foreach (var v in all)
            {
                if (list.Count >= 256) { Counters.Add("vehicle.cap"); break; }
                if (Of(v) is { } seen) list.Add(seen);
            }
        }
        catch (Exception e)
        {
            Log.Exception("vehicles.read", e);   // a framework that changed under us: off until a new world, the game runs on
            s_broken = true;
            list.Clear();
        }
        return list;
    }

    static bool s_unsent, s_unsentTold;
    static int s_unsentReads;

    /// <summary>In a joined game the vehicles come from the server's framework, which publishes its list every tick, empty or not. None for a
    /// while: that framework does not send them to players, so there is nothing to see or drive here (one log line).</summary>
    public static void TellIfUnsent()
    {
        if (!Linked || !s_unsent) { s_unsentReads = 0; return; }
        if (s_unsentTold || ++s_unsentReads < 300) return;
        s_unsentTold = true;
        Counters.Add("vehicle.unsent");
        Log.Line("vehicles: this server's VehicleFramework does not send its vehicles to joined players, so they cannot be driven here");
    }

    static MethodInfo? s_systemOf, s_view;

    /// <summary>
    /// Who drives vehicle <paramref name="vehicle"/> in this world (the server's check of a joined player's steer), read from the framework's own
    /// system; none when nobody does, there is no such vehicle or the framework cannot tell.
    /// </summary>
    public static CharacterId DriverOf(World world, int vehicle)
    {
        Resolve(typeof(WorldSnapshot));   // a server without a window has no frame that would link the framework and patch its pilot
        if (s_newId is null || s_idValue is null) return CharacterId.None;
        try
        {
            if (s_view is null)
            {
                if (Find("VehicleSystem") is not { } system) return CharacterId.None;
                s_systemOf = typeof(World).GetMethod("SystemOf", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes)?.MakeGenericMethod(system);
                s_view = system.GetMethod("View", BindingFlags.Public | BindingFlags.Instance, [typeof(World), s_newId.DeclaringType!]);
            }
            if (s_systemOf?.Invoke(world, null) is not { } vehicles || s_view?.Invoke(vehicles, [world, s_newId.Invoke([vehicle])]) is not { } view
                || Of(view) is not { Destroyed: false } seen || seen.DriverSeat < 0 || seen.DriverSeat >= seen.Riders.Length) return CharacterId.None;
            return seen.Riders[seen.DriverSeat];
        }
        catch (Exception e)
        {
            Log.Exception("vehicles.driver_of", e);
            return CharacterId.None;
        }
    }

    /// <summary>A property by name, looked up once per type (null when it has none).</summary>
    static object? Get(object? o, string name)
    {
        if (o is null) return null;
        var key = (o.GetType(), name);
        if (!s_props.TryGetValue(key, out var p)) s_props[key] = p = key.Item1.GetProperty(name);
        return p?.GetValue(o);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, bool[]> s_teams = new();

    /// <summary>The seats that drive, asked of the framework once per definition (none on one without VehicleDefinition.Drives).</summary>
    static bool[] TeamOf(object definition, int seats)
    {
        if (s_teams.TryGetValue(definition, out var known) && known.Length == seats) return known;
        var team = new bool[seats];
        if (definition.GetType().GetMethod("Drives", [typeof(int)]) is { } drives && drives.ReturnType == typeof(bool))
            for (int i = 0; i < seats; i++) team[i] = drives.Invoke(definition, [i]) is true;
        s_teams.AddOrUpdate(definition, team);
        return team;
    }

    static float Num(object? value) => value is float f ? f : float.NaN;

    static VehicleSeen? Of(object v)
    {
        var t = v.GetType();
        s_id ??= t.GetProperty("Id"); s_def ??= t.GetProperty("Definition"); s_pos ??= t.GetProperty("Position"); s_riders ??= t.GetProperty("Riders");
        s_speed ??= t.GetProperty("Speed"); s_usable ??= t.GetProperty("Usable"); s_destroyed ??= t.GetProperty("Destroyed");
        s_flight ??= t.GetProperty("Flight"); s_goal ??= t.GetProperty("Goal");
        s_rampDown ??= t.GetProperty("RampDown"); s_rampLowered ??= t.GetProperty("RampLowered"); s_vBroken ??= t.GetProperty("Broken");
        s_held ??= t.GetProperty("Held"); s_stranded ??= t.GetProperty("Stranded"); s_rotation ??= t.GetProperty("Rotation");
        if (s_id?.GetValue(v) is not { } idBox || s_idValue!.GetValue(idBox) is not int id || s_def?.GetValue(v) is not { } def
            || s_pos?.GetValue(v) is not Vector3 pos) return null;
        var dt = def.GetType();
        s_size ??= dt.GetProperty("Size"); s_medium ??= dt.GetProperty("Medium"); s_driverSeat ??= dt.GetProperty("DriverSeat");
        float length = s_size?.GetValue(def) is Vector3 size ? size.Z : VehicleRules.MinLength;
        string mode = "", phase = "";
        float rotor = float.NaN;
        if (s_flight?.GetValue(v) is { } flight)
        {
            s_mode ??= flight.GetType().GetProperty("Mode");
            s_phase ??= flight.GetType().GetProperty("Phase");
            s_rotor ??= flight.GetType().GetProperty("Rotor");
            mode = s_mode?.GetValue(flight)?.ToString() ?? "";
            phase = s_phase?.GetValue(flight)?.ToString() ?? "";
            if (s_rotor?.GetValue(flight) is float r) rotor = r;
        }
        var flightView = s_flight?.GetValue(v);
        int ramps = 0, anchors = 0;
        bool rampDown = s_rampDown?.GetValue(v) is true || s_rampLowered?.GetValue(v) is float rl && rl > 0, anchorOut = false, anchorHolds = false;
        if (Get(v, "Ramps") is System.Collections.IEnumerable rs)
            foreach (var r in rs) { ramps++; rampDown |= Get(r, "Down") is true || Get(r, "Lowered") is float low && low > 0; }
        if (Get(v, "Anchors") is System.Collections.IEnumerable ans)
            foreach (var an in ans)
            {
                anchors++;
                string at = Get(an, "Phase")?.ToString() ?? "";
                anchorOut |= at is "Waiting" or "Falling" or "Down";
                anchorHolds |= at is "Down" or "Heaving";
            }
        var riders = s_riders?.GetValue(v) as CharacterId[] ?? [];
        return new VehicleSeen(id, pos, length, s_medium?.GetValue(def)?.ToString() == "Air", mode, phase, s_speed?.GetValue(v) is float sp ? sp : 0,
            s_usable?.GetValue(v) is not false, s_destroyed?.GetValue(v) is true, riders,
            s_driverSeat?.GetValue(def) is int ds ? ds : 0, s_goal?.GetValue(v) is not null)
        {
            Team = TeamOf(def, riders.Length), RampDown = rampDown, Ramps = ramps, Anchors = anchors, AnchorOut = anchorOut, AnchorHolds = anchorHolds,
            Water = s_medium?.GetValue(def)?.ToString() == "Water", Width = s_size?.GetValue(def) is Vector3 body ? body.X : 0,
            HasLights = s_lightsOrder is not null && Get(def, "Lights") is System.Collections.ICollection { Count: > 0 }, LightsOff = Get(v, "LightsOff") is true,
            Above = Num(Get(flightView, "Above")), Cruise = Num(Get(flightView, "CruiseHeight")), Clearance = Num(Get(Get(def, "Flight"), "Clearance")),
            Stance = s_stanceOrder is null ? "" : Get(v, "CombatStance")?.ToString() ?? "",
            Broken = s_vBroken?.GetValue(v) is true, Held = s_held?.GetValue(v) is true, Stranded = s_stranded?.GetValue(v) is true, Rotor = rotor,
            // the framework's vehicle space has z forward: the nose's way is +z turned by the body's rotation
            Forward = s_rotation?.GetValue(v) is Quaternion q && Vector3.Transform(Vector3.UnitZ, q) is var f ? new Vector2(f.X, f.Z) : null,
        };
    }

    static bool Send(SessionView session, Func<object> make, string what)
    {
        try
        {
            var cmd = (SimCommand)make();
            cmd.GetType().GetProperty("Tick")?.SetValue(cmd, session.Tick);
            session.Enqueue(cmd);   // in a joined game it reaches the server when the framework there registers it (else Meitou drops it, one line)
            Counters.Add("vehicle." + what);
            return true;
        }
        catch (Exception e)
        {
            Log.Exception("vehicles." + what, e);
            return false;
        }
    }

    public static bool Board(SessionView session, CharacterId who, int vehicle) =>
        s_board is not null && Send(session, () => s_board.Invoke([new List<CharacterId> { who }, s_newId!.Invoke([vehicle])]), "board");

    public static bool Leave(SessionView session, CharacterId who) =>
        s_leave is not null && Send(session, () => s_leave.Invoke([new List<CharacterId> { who }]), "leave");

    /// <summary>Whether the framework's pilot is patched for hands (VehicleHandsPatch), asked again every call until it is (the framework may load after us).</summary>
    public static bool HandsOn => VehicleHandsPatch.Installed || VehicleHandsPatch.TryApply();

    /// <summary>Raises (or lowers) the vehicle's ramp; false without the framework's RampOrder.</summary>
    public static bool Ramp(SessionView session, int vehicle, bool lower) =>
        s_rampOrder is not null && Send(session, () =>
        {
            var o = s_rampOrder.Invoke([s_newId!.Invoke([vehicle]), lower]);
            // 0.4.0: ships with several ramps; -1 is every one of them (without it only the first moved, and one left down holds the vehicle)
            if (o.GetType().GetProperty("Ramp") is { } which && which.PropertyType == typeof(int)) which.SetValue(o, -1);
            return o;
        }, lower ? "ramp_down" : "ramp_up");

    static bool Give(SessionView session, ConstructorInfo? order, int vehicle, object arg, string what) =>
        order is not null && Send(session, () => order.Invoke([s_newId!.Invoke([vehicle]), arg]), what);

    /// <summary>Whether the framework has its own flight steering (0.4.0, our pull request there); without it the pilot is patched (VehicleHandsPatch).</summary>
    public static bool SteersFlight => s_steerOrder is not null;
    public static bool SteerFlight(SessionView session, int vehicle, Vector3 steer) =>
        Give(session, s_steerOrder, vehicle, steer, steer == Vector3.Zero ? "flight_release" : "flight_steer");
    public static bool Anchor(SessionView session, int vehicle, bool drop) => Give(session, s_anchorOrder, vehicle, drop, drop ? "anchor_drop" : "anchor_raise");
    public static bool Lights(SessionView session, int vehicle, bool off) => Give(session, s_lightsOrder, vehicle, off, "lights");
    public static bool Height(SessionView session, int vehicle, float metres) => Give(session, s_heightOrder, vehicle, metres, "height");
    public static bool Stance(SessionView session, int vehicle, string stance) =>
        s_stanceOrder is not null && Give(session, s_stanceOrder, vehicle, Enum.Parse(s_stanceOrder.GetParameters()[1].ParameterType, stance), "stance");

    public static bool FlightMode(SessionView session, int vehicle, bool hover) =>
        s_flightOrder is not null && Send(session, () => s_flightOrder.Invoke([s_newId!.Invoke([vehicle]), Enum.Parse(s_modeType!, hover ? "Hover" : "Land")]),
            hover ? "hover" : "land");
}

/// <summary>The control tick's vehicle part.</summary>
public static class VehicleDrive
{
    /// <summary>The input step's ask: Shift+Enter or the dial's BOARD / LEAVE (board on foot, get out when riding); get out when riding).</summary>
    public static bool BoardOrLeavePressed;
    /// <summary>0.15.5: the dial's asks of the vehicle driven.</summary>
    public static VehicleAsk Asked;
    /// <summary>The vehicle the steered character is in, as last seen (the strip and the dial read it; null on foot).</summary>
    public static VehicleSeen? Mine { get; private set; }
    public static bool Drives => Riding && Role == RideRole.Driver && Mine is not null;

    /// <summary>What the frame and the dial read: the role now, whether the vehicle flies, whether a vehicle can be boarded.</summary>
    public static RideRole Role { get; private set; }
    public static bool InAir { get; private set; }
    public static bool CanBoard { get; private set; }
    public static bool Riding => Role != RideRole.None && Driver.On;

    static long s_lastSent = long.MinValue, s_handsSent = long.MinValue;
    static Vector3 s_lastSteer;
    static bool s_moving, s_handsHeld, s_reverseLogged;
    static int s_vehicle;
    static long s_noticeAt = long.MinValue;
    static bool s_native;

    public static void Reset()
    {
        BoardOrLeavePressed = false;
        Asked = VehicleAsk.None;
        Mine = null;
        s_noticeAt = long.MinValue;
        Role = RideRole.None;
        InAir = CanBoard = false;
        s_lastSent = s_handsSent = long.MinValue;
        s_lastSteer = default;
        s_moving = s_handsHeld = s_reverseLogged = false;
        s_vehicle = 0;
    }

    /// <summary>A new world: the old one's ids and ticks go, and the link binds again (the framework may be in this one and not the last).</summary>
    public static void NewWorld()
    {
        Reset();
        VehicleLink.Unbind();
    }

    /// <summary>
    /// One control tick for the steered character. True while it rides (the driver then sends no walk, jump or tumble of its own this tick);
    /// <paramref name="jump"/> is taken when riding (Hover / Land for an air driver, nothing otherwise). <paramref name="steer3"/> is the push in
    /// space, as WASD's own flight makes it (camera-relative stick, the camera's pitch, RT / LT).
    /// </summary>
    public static bool Tick(SessionView session, CharacterSnapshot lead, Vector2 dir, Vector3 steer3, ref bool jump)
    {
        bool boardOrLeave = BoardOrLeavePressed, modeAsk = Asked == VehicleAsk.Flight;
        var ask = Asked;
        BoardOrLeavePressed = false;
        Asked = VehicleAsk.None;
        if (session.CurrentSnapshot is not { } shown) return false;
        var vehicles = VehicleLink.Read(shown);
        if (session.Joined) VehicleLink.TellIfUnsent();
        if (vehicles.Count == 0)
        {
            if (Role != RideRole.None) Counters.Add("vehicle.left_seen");
            Reset();
            return false;
        }

        VehicleSeen? mine = null;
        var role = RideRole.None;
        foreach (var v in vehicles)
        {
            role = VehicleRules.Role(v.Riders, v.DriverSeat, lead.Id, v.Team);
            if (role != RideRole.None) { mine = v; break; }
        }
        if (mine is null)
        {
            if (Role != RideRole.None)
            {
                Counters.Add("vehicle.left_seen");
                Log.Line(Strings.Format("log.vehicle_left", s_vehicle));
            }
            Role = RideRole.None;
            Mine = null;
            InAir = false;
            s_moving = s_handsHeld = false; s_lastSent = s_handsSent = long.MinValue; s_vehicle = 0;
            var near = Nearest(vehicles, lead.Position);
            CanBoard = near is not null;
            if (boardOrLeave)
            {
                if (near is not null && VehicleLink.Board(session, lead.Id, near.Id)) Log.Line(Strings.Format("log.vehicle_board", near.Id));
                else { Counters.Add("vehicle.board_none"); Driver.ShowNotice(Strings.Get("notice.vehicle_none")); }
            }
            return false;
        }

        if (Role == RideRole.None || s_vehicle != mine.Id)
        {
            Log.Line(Strings.Format("log.vehicle_in", mine.Id, role == RideRole.Driver ? "driver" : "passenger"));
            s_moving = s_handsHeld = false; s_lastSent = s_handsSent = long.MinValue;
        }
        Role = role;
        Mine = mine;
        InAir = mine.Air;
        CanBoard = false;
        s_vehicle = mine.Id;

        if (boardOrLeave)
        {
            if (s_handsHeld) { SendHands(session, mine.Id, Vector3.Zero); s_handsHeld = false; }
            if (VehicleLink.Leave(session, lead.Id)) Log.Line(Strings.Format("log.vehicle_leave", mine.Id));
            return true;
        }
        bool jumped = jump;
        jump = false;
        if (role == RideRole.Passenger)
        {
            Counters.Add("vehicle.passenger_held");   // no move order: it would take them out of the vehicle
            return true;
        }

        long now = session.Tick;
        // 0.15.5: on a boat the jump key / pad A is the anchor, on a ground vehicle with a ramp the ramp (in the air: take off, hover, land)
        if (jumped && !mine.Air) ask = mine.Anchors > 0 ? VehicleAsk.Anchor : mine.Ramps > 0 ? VehicleAsk.Ramp : ask;
        if (ask is not (VehicleAsk.None or VehicleAsk.Flight) && !mine.Destroyed) { s_weigh = -1; Do(session, mine, ask); }
        Weigh(session, mine);
        bool pushing = VehicleRules.Push(dir) >= VehicleRules.DeadPush;
        if ((jumped || modeAsk) && mine.Air && !mine.Destroyed)
        {
            if (mine.Phase == "Parked")
            {
                // On the ground the mode alone does nothing (the pilot only starts with a goal): the key takes off, straight ahead of the
                // push (or the camera) by the nearest point, and it hovers there
                TakeOff(session, lead, mine, pushing ? dir : Driver.CameraForward(session), now);
            }
            else
            {
                bool hover = mine.Mode != "Hover";
                VehicleLink.FlightMode(session, mine.Id, hover);
                Driver.ShowNotice(Strings.Get(hover ? "notice.vehicle_hover" : "notice.vehicle_land"));
            }
        }
        else if (pushing && mine.Air && !mine.Destroyed && mine.Phase == "Parked" && !s_moving)
        {
            // a push on the ground: the same take-off, in Hover mode, so a hand-flown stretch that ends does not land it at once (in Land mode
            // the framework's pilot lands at the end of every leg, FlightPilot.Arrive)
            TakeOff(session, lead, mine, dir, now);
        }

        // an air vehicle that hovers or cruises: hands in space (VehicleHandsPatch); on the ground, taking off or landing the framework's pilot
        // flies it by the points below
        if (mine.Air && mine.Phase is "Hover" or "Cruise" && (Native || VehicleLink.HandsOn))
        {
            var steer = HandsRules.Clean(steer3);
            if (steer != Vector3.Zero)
            {
                if (!s_handsHeld)
                {
                    // taking the controls: the route ends, and Hover is the mode, so it does not land at the end of an old one
                    session.Enqueue(new StopCommand([lead.Id]) { Tick = now });
                    if (mine.Mode != "Hover") VehicleLink.FlightMode(session, mine.Id, hover: true);
                    s_moving = false;
                    Counters.Add("vehicle.hands_take");
                    Log.Line(Strings.Format("log.hands_take", mine.Id));
                }
                s_handsHeld = true;
                if (s_handsSent == long.MinValue || now < s_handsSent || now - s_handsSent >= HandsRules.Refresh
                    || Vector3.DistanceSquared(steer, s_lastSteer) > 0.0025f)
                {
                    if (Native) { s_native = true; VehicleLink.SteerFlight(session, mine.Id, VehicleRules.FlightSteer(steer, mine.Above, mine.Clearance, mine.Cruise)); }
                    else SendHands(session, mine.Id, steer);
                    s_handsSent = now;
                    s_lastSteer = steer;
                }
            }
            else if (s_handsHeld)
            {
                SendHands(session, mine.Id, Vector3.Zero);   // let go: the pilot hovers it where it is
                s_handsHeld = false;
                s_handsSent = long.MinValue;
                s_lastSteer = default;
                Counters.Add("vehicle.hands_let_go");
            }
            return true;
        }
        if (s_handsHeld)
        {
            SendHands(session, mine.Id, Vector3.Zero);   // the pilot has it again (landing, say)
            s_handsHeld = false;
        }

        if (!pushing)
        {
            if (s_moving && !VehicleRules.StopOnRelease(mine.Air, mine.Phase))
            {
                Counters.Add("vehicle.lifting_kept");   // the take-off goes on: a stop now would park it again
                if (mine.Phase == "Parked" && s_lastSent != long.MinValue && (now - s_lastSent) * (double)session.TickSeconds > 2)
                {
                    // the pilot never started: say what the framework shows (2026-12-10 play test: "It shows text that we're taking off but
                    // never does"), once per take-off
                    Counters.Add("vehicle.takeoff_stuck");
                    Log.Line(Strings.Format("log.vehicle_still_parked", mine.Id, mine.HasGoal, mine.RampDown, mine.Broken, mine.Held, mine.Stranded,
                        float.IsNaN(mine.Rotor) ? "?" : mine.Rotor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), mine.Mode, mine.Usable));
                    s_moving = false;   // still parked 2 s after the order (too heavy, ramp down): nothing to stop, the next push starts afresh
                    s_lastSent = long.MinValue;
                }
                return true;
            }
            if (s_moving && !mine.Air && VehicleRules.s_testGap == 0)
            {
                if (s_brakeFrom == long.MinValue || now < s_brakeFrom) s_brakeFrom = now;
                if ((now - s_brakeFrom) * (double)session.TickSeconds < VehicleRules.BrakeHold)
                {
                    if (now == s_lastSent) return true;
                    session.Enqueue(new MoveOrder([lead.Id], mine.Position) { Tick = now });   // on the body: the brakes
                    s_lastSent = now;
                    Counters.Add("vehicle.brake");
                    return true;
                }
            }
            s_brakeFrom = long.MinValue;
            if (s_moving)
            {
                session.Enqueue(new StopCommand([lead.Id]) { Tick = now });   // the driver's stop clears the vehicle's route
                Counters.Add("vehicle.stop");
                s_moving = false;
                s_lastSent = long.MinValue;
            }
            return true;
        }
        s_brakeFrom = long.MinValue;
        if (mine.AnchorHolds)
        {
            Tell(session, "notice.vehicle_anchored");   // the framework takes no move order now: say how to raise it, and send none
            Counters.Add("vehicle.anchored_push");
            return true;
        }
        if (mine.RampDown && !mine.Air) Tell(session, "notice.vehicle_ramp_down");   // it drives once the ramp is up
        if (!VehicleRules.Resend(now, s_lastSent, dir))
        {
            Counters.Add("vehicle.held");
            return true;
        }
        // an air vehicle's point stays far (its pilot flies at it); a ground or water vehicle's sits within the framework's direct-control
        // band, so a pull behind backs it up instead of turning it round (VehicleRules.GroundTarget)
        var target = mine.Air ? VehicleRules.Target(mine.Position, dir, mine.Length) : VehicleRules.GroundTarget(mine.Position, dir, mine.Length, mine.Forward, mine.Width, mine.Water);
        if (target is null) return true;
        session.Enqueue(new MoveOrder([lead.Id], target.Value) { Tick = now });
        Counters.Add("vehicle.steer");
        if (!mine.Air && mine.Forward is { } nose && VehicleRules.Astern(nose, dir))
        {
            Counters.Add("vehicle.reverse");
            if (!s_reverseLogged) { s_reverseLogged = true; Log.Line(Strings.Format("log.vehicle_reverse", mine.Id)); }
        }
        s_lastSent = now;
        s_moving = true;
        return true;
    }

    /// <summary>
    /// Starts a parked air vehicle: Hover mode (it stays up when the orders end), and a move order to the nearest point along
    /// <paramref name="dir"/> (the goal the pilot needs to spin up and rise). The release rule then keeps it going until it is in the air.
    /// </summary>
    static void TakeOff(SessionView session, CharacterSnapshot lead, VehicleSeen mine, Vector2 dir, long now)
    {
        // a parked air vehicle waits for its ramps to come up before the rotor starts (FlightPilot.Parked): raise them with the take-off (0.15.5:
        // this stood in the part that runs only in the air, so it never helped)
        if (mine.RampDown && VehicleLink.Ramp(session, mine.Id, lower: false)) Log.Line(Strings.Format("log.vehicle_ramp_up", mine.Id));
        if (mine.Mode != "Hover") VehicleLink.FlightMode(session, mine.Id, hover: true);
        // a light push's point (60 m at most, 1.5 body lengths at least): the take-off, not a long leg
        var heading = VehicleRules.Push(dir) >= VehicleRules.DeadPush ? Vector2.Normalize(dir) * VehicleRules.TakeOffPush : new Vector2(0, -VehicleRules.TakeOffPush);
        if (VehicleRules.Target(mine.Position, heading, mine.Length) is { } target)
        {
            session.Enqueue(new MoveOrder([lead.Id], target) { Tick = now });
            s_lastSent = now;
            s_moving = true;
        }
        Counters.Add("vehicle.takeoff");
        Log.Line(Strings.Format("log.vehicle_takeoff", mine.Id));
        Driver.ShowNotice(Strings.Get("notice.vehicle_takeoff"));
    }

    /// <summary>
    /// The framework's own flight steering where it has it. Not in multiplayer: its orders are not sent to the host there, ours are
    /// (vehicle_hands, NetHook), so the patched pilot stays for that.
    /// </summary>
    static bool Native => VehicleLink.SteersFlight && !NetLink.Active;

    /// <summary>A notice at most every four seconds (a held push would show it each tick).</summary>
    static void Tell(SessionView session, string key)
    {
        long now = session.Tick;
        if (s_noticeAt != long.MinValue && now >= s_noticeAt && (now - s_noticeAt) * (double)session.TickSeconds < 4) return;
        s_noticeAt = now;
        Driver.ShowNotice(Strings.Get(key + (Prompts.PadInUse ? "" : "_kb")));
    }

    /// <summary>One of the dial's asks (or the jump key's): the framework tells the player itself when it refuses one.</summary>
    static void Do(SessionView session, VehicleSeen mine, VehicleAsk ask)
    {
        bool moving = MathF.Abs(mine.Speed) > VehicleRules.StillSpeed;
        string? told = null;
        switch (ask)
        {
            case VehicleAsk.Anchor when mine.Anchors > 0:
                if (!mine.AnchorOut && moving) told = "notice.vehicle_too_fast";
                else if (mine.AnchorOut && mine.RampDown)
                {
                    // the framework weighs no anchor while a ramp is down (seen in the game, 0.15.5: MadBeep's landing craft starts with both
                    // down): the ramp first, the anchor once it is up (Weigh)
                    if (!VehicleLink.Ramp(session, mine.Id, lower: false)) break;
                    (s_weigh, s_weighAt) = (mine.Id, session.Tick);
                    told = "notice.vehicle_ramp_then_anchor";
                }
                else if (VehicleLink.Anchor(session, mine.Id, drop: !mine.AnchorOut)) told = mine.AnchorOut ? "notice.vehicle_anchor_up" : "notice.vehicle_anchor_down";
                break;
            case VehicleAsk.Ramp when mine.Ramps > 0:
                if (!mine.RampDown && moving) told = "notice.vehicle_too_fast";
                else if (VehicleLink.Ramp(session, mine.Id, lower: !mine.RampDown)) told = mine.RampDown ? "notice.vehicle_ramp_raise" : "notice.vehicle_ramp_lower";
                break;
            case VehicleAsk.Lights when mine.HasLights:
                if (VehicleLink.Lights(session, mine.Id, off: !mine.LightsOff)) told = mine.LightsOff ? "notice.vehicle_lights_on" : "notice.vehicle_lights_off";
                break;
            case VehicleAsk.Higher or VehicleAsk.Lower when float.IsFinite(mine.Cruise):
                float metres = Math.Clamp(MathF.Round(mine.Cruise / 100) * 10 + (ask == VehicleAsk.Higher ? 10 : -10), 10, 50);   // the framework's own steps
                if (VehicleLink.Height(session, mine.Id, metres)) Driver.ShowNotice(Strings.Format("notice.vehicle_height", metres));
                break;
            case VehicleAsk.FightAuto or VehicleAsk.FightEvade or VehicleAsk.FightOff when mine.Stance.Length > 0:
                string stance = ask == VehicleAsk.FightAuto ? "Auto" : ask == VehicleAsk.FightEvade ? "Evade" : "Off";
                if (VehicleLink.Stance(session, mine.Id, stance)) told = "notice.vehicle_fight_" + stance.ToLowerInvariant();
                break;
        }
        if (told is not null) Driver.ShowNotice(Strings.Get(told));
    }

    static long s_brakeFrom = long.MinValue;
    static int s_weigh = -1;
    static long s_weighAt;

    /// <summary>The second half of raising the anchor with a ramp down: once the ramp is up, within 40 seconds of the press.</summary>
    static void Weigh(SessionView session, VehicleSeen mine)
    {
        if (s_weigh < 0) return;
        double waited = (session.Tick - s_weighAt) * (double)session.TickSeconds;
        bool ours = s_weigh == mine.Id && mine.AnchorOut && !mine.Destroyed && waited is >= 0 and < 40;
        if (ours && mine.RampDown) return;
        s_weigh = -1;
        if (!ours || !VehicleLink.Anchor(session, mine.Id, drop: false)) return;
        Counters.Add("vehicle.weigh_after_ramp");
        Driver.ShowNotice(Strings.Get("notice.vehicle_anchor_up"));
    }

    static void SendHands(SessionView session, int vehicle, Vector3 steer)
    {
        if (steer == Vector3.Zero && s_native)   // the hold was the framework's: let that go
        {
            s_native = false;
            VehicleLink.SteerFlight(session, vehicle, Vector3.Zero);
            return;
        }
        session.Enqueue(new VehicleHandsCommand(vehicle, steer) { Tick = session.Tick });
        Counters.Add(steer == Vector3.Zero ? "vehicle.hands_release" : "vehicle.hands_sent");
    }

    /// <summary>The nearest usable vehicle with a free seat within boarding reach of <paramref name="at"/>; null when none.</summary>
    static VehicleSeen? Nearest(List<VehicleSeen> vehicles, Vector3 at)
    {
        VehicleSeen? best = null;
        float bestD = float.MaxValue;
        foreach (var v in vehicles)
        {
            if (!v.Usable || v.Destroyed || !v.Riders.Any(r => r.IsNone)) continue;
            float d = new Vector2(v.Position.X - at.X, v.Position.Z - at.Z).Length();
            if (VehicleRules.InReach(d, v.Length) && d < bestD) (best, bestD) = (v, d);
        }
        return best;
    }
}
