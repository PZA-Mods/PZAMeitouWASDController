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
    public const float MinLength = 10f, MaxLength = 400f;
    /// <summary>
    /// A new point goes this often while pushing (seconds). The framework steers by hand when move orders follow each other within
    /// Route.SteerGap (0.5 s): the driver aims straight at the point, with no path search; one every 0.25 s keeps that on.
    /// </summary>
    public const float SteerEverySeconds = 0.25f;
    /// <summary>A push under this counts as none.</summary>
    public const float DeadPush = 0.05f;
    /// <summary>A vehicle within this of an on-foot character (units, past half its length) can be boarded with Shift+Enter.</summary>
    public const float BoardReach = 60f;

    static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>The character's place in a vehicle: the rider at <paramref name="driverSeat"/> drives, any other rider is a passenger.</summary>
    public static RideRole Role(IReadOnlyList<CharacterId>? riders, int driverSeat, CharacterId me)
    {
        if (riders is null || me.IsNone) return RideRole.None;
        for (int i = 0; i < riders.Count; i++)
            if (riders[i] == me) return i == driverSeat ? RideRole.Driver : RideRole.Passenger;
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

    /// <summary>A ground or water vehicle's point: along <paramref name="dir"/>, half the body's length plus the push's share of GroundStop..GroundFull.</summary>
    public static Vector3? GroundTarget(Vector3 pos, Vector2 dir, float length)
    {
        if (!Finite(pos) || !Finite(dir)) return null;
        float push = Push(dir);
        if (push < DeadPush) return null;
        var u = Vector2.Normalize(dir);
        float d = Length(length) / 2 + GroundStop + push * (GroundFull - GroundStop);
        return new Vector3(pos.X + u.X * d, pos.Y, pos.Z + u.Y * d);
    }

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

    /// <summary>
    /// Whether a new point goes now: only with a push, only with a working clock, the first at once and then one every SteerEverySeconds (a
    /// clock that went back, a new world, lets one through).
    /// </summary>
    public static bool Resend(long now, long last, float tickSeconds, Vector2 dir)
    {
        if (Push(dir) < DeadPush || !(tickSeconds > 0) || !float.IsFinite(tickSeconds)) return false;
        if (last == long.MinValue || now < last) return true;
        return (now - last) * (double)tickSeconds >= SteerEverySeconds;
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
    /// <summary>The ramp is down or on its way (a parked air vehicle waits for it before the rotor starts: FlightPilot.Parked).</summary>
    public bool RampDown { get; init; }
    /// <summary>For the take-off's log line: broken, held, stranded, the rotor's spin 0..1 (NaN: not read).</summary>
    public bool Broken { get; init; }
    public bool Held { get; init; }
    public bool Stranded { get; init; }
    public float Rotor { get; init; } = float.NaN;
    /// <summary>The nose's way on the ground (world x, z; null when the rotation was not read): for the reverse counter.</summary>
    public Vector2? Forward { get; init; }
}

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
    static ConstructorInfo? s_newId, s_board, s_leave, s_flightOrder, s_rampOrder;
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
        s_newId = s_board = s_leave = s_flightOrder = s_rampOrder = null;
        s_modeType = null;
    }

    /// <summary>The vehicles in <paramref name="snapshot"/> (empty without the framework or after a fault).</summary>
    public static List<VehicleSeen> Read(object snapshot)
    {
        var list = new List<VehicleSeen>();
        Resolve(snapshot.GetType());
        if (!Linked) return list;
        try
        {
            if (s_extra!.Invoke(snapshot, null) is not { } views || s_all!.GetValue(views) is not System.Collections.IEnumerable all) return list;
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
        return new VehicleSeen(id, pos, length, s_medium?.GetValue(def)?.ToString() == "Air", mode, phase, s_speed?.GetValue(v) is float sp ? sp : 0,
            s_usable?.GetValue(v) is not false, s_destroyed?.GetValue(v) is true, s_riders?.GetValue(v) as CharacterId[] ?? [],
            s_driverSeat?.GetValue(def) is int ds ? ds : 0, s_goal?.GetValue(v) is not null)
        {
            RampDown = s_rampDown?.GetValue(v) is true || s_rampLowered?.GetValue(v) is float rl && rl > 0,
            Broken = s_vBroken?.GetValue(v) is true, Held = s_held?.GetValue(v) is true, Stranded = s_stranded?.GetValue(v) is true, Rotor = rotor,
            // the framework's vehicle space has z forward: the nose's way is +z turned by the body's rotation
            Forward = s_rotation?.GetValue(v) is Quaternion q && Vector3.Transform(Vector3.UnitZ, q) is var f ? new Vector2(f.X, f.Z) : null,
        };
    }

    static bool Send(WorldSession session, Func<object> make, string what)
    {
        try
        {
            var cmd = (SimCommand)make();
            cmd.GetType().GetProperty("Tick")?.SetValue(cmd, session.World.Tick);
            session.World.Commands.Enqueue(cmd);
            Counters.Add("vehicle." + what);
            return true;
        }
        catch (Exception e)
        {
            Log.Exception("vehicles." + what, e);
            return false;
        }
    }

    public static bool Board(WorldSession session, CharacterId who, int vehicle) =>
        s_board is not null && Send(session, () => s_board.Invoke([new List<CharacterId> { who }, s_newId!.Invoke([vehicle])]), "board");

    public static bool Leave(WorldSession session, CharacterId who) =>
        s_leave is not null && Send(session, () => s_leave.Invoke([new List<CharacterId> { who }]), "leave");

    /// <summary>Whether the framework's pilot is patched for hands (VehicleHandsPatch), asked again every call until it is (the framework may load after us).</summary>
    public static bool HandsOn => VehicleHandsPatch.Installed || VehicleHandsPatch.TryApply();

    /// <summary>Raises (or lowers) the vehicle's ramp; false without the framework's RampOrder.</summary>
    public static bool Ramp(WorldSession session, int vehicle, bool lower) =>
        s_rampOrder is not null && Send(session, () => s_rampOrder.Invoke([s_newId!.Invoke([vehicle]), lower]), lower ? "ramp_down" : "ramp_up");

    public static bool FlightMode(WorldSession session, int vehicle, bool hover) =>
        s_flightOrder is not null && Send(session, () => s_flightOrder.Invoke([s_newId!.Invoke([vehicle]), Enum.Parse(s_modeType!, hover ? "Hover" : "Land")]),
            hover ? "hover" : "land");
}

/// <summary>The control tick's vehicle part.</summary>
public static class VehicleDrive
{
    /// <summary>The input step's ask: Shift+Enter or the dial's BOARD / LEAVE (board on foot, get out when riding); the dial's HOVER / LAND.</summary>
    public static bool BoardOrLeavePressed, FlightModePressed;

    /// <summary>What the frame and the dial read: the role now, whether the vehicle flies, whether a vehicle can be boarded.</summary>
    public static RideRole Role { get; private set; }
    public static bool InAir { get; private set; }
    public static bool CanBoard { get; private set; }
    public static bool Riding => Role != RideRole.None && Driver.On;

    static long s_lastSent = long.MinValue, s_handsSent = long.MinValue;
    static Vector3 s_lastSteer;
    static bool s_moving, s_handsHeld, s_reverseLogged;
    static int s_vehicle;

    public static void Reset()
    {
        BoardOrLeavePressed = FlightModePressed = false;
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
    public static bool Tick(WorldSession session, CharacterSnapshot lead, Vector2 dir, Vector3 steer3, ref bool jump)
    {
        bool boardOrLeave = BoardOrLeavePressed, modeAsk = FlightModePressed;
        BoardOrLeavePressed = FlightModePressed = false;
        var vehicles = VehicleLink.Read(session.CurrentSnapshot);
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
            role = VehicleRules.Role(v.Riders, v.DriverSeat, lead.Id);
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

        long now = session.World.Tick;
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
        if (mine.Air && mine.Phase is "Hover" or "Cruise" && VehicleLink.HandsOn)
        {
            var steer = HandsRules.Clean(steer3);
            if (steer != Vector3.Zero)
            {
                if (!s_handsHeld)
                {
                    // taking the controls: the route ends, and Hover is the mode, so it does not land at the end of an old one
                    session.World.Commands.Enqueue(new StopCommand([lead.Id]) { Tick = now });
                    if (mine.Mode != "Hover") VehicleLink.FlightMode(session, mine.Id, hover: true);
        // a parked air vehicle waits for its ramp to come up before the rotor starts (FlightPilot.Parked): raise it with the take-off
        if (mine.RampDown && VehicleLink.Ramp(session, mine.Id, lower: false)) Log.Line(Strings.Format("log.vehicle_ramp_up", mine.Id));
                    s_moving = false;
                    Counters.Add("vehicle.hands_take");
                    Log.Line(Strings.Format("log.hands_take", mine.Id));
                }
                s_handsHeld = true;
                if (s_handsSent == long.MinValue || now < s_handsSent || now - s_handsSent >= HandsRules.Refresh
                    || Vector3.DistanceSquared(steer, s_lastSteer) > 0.0025f)
                {
                    SendHands(session, mine.Id, steer);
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
                if (mine.Phase == "Parked" && s_lastSent != long.MinValue && (now - s_lastSent) * (double)session.World.TickSeconds > 2)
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
            if (s_moving)
            {
                session.World.Commands.Enqueue(new StopCommand([lead.Id]) { Tick = now });   // the driver's stop clears the vehicle's route
                Counters.Add("vehicle.stop");
                s_moving = false;
                s_lastSent = long.MinValue;
            }
            return true;
        }
        if (!VehicleRules.Resend(now, s_lastSent, session.World.TickSeconds, dir))
        {
            Counters.Add("vehicle.held");
            return true;
        }
        // an air vehicle's point stays far (its pilot flies at it); a ground or water vehicle's sits within the framework's direct-control
        // band, so a pull behind backs it up instead of turning it round (VehicleRules.GroundTarget)
        var target = mine.Air ? VehicleRules.Target(mine.Position, dir, mine.Length) : VehicleRules.GroundTarget(mine.Position, dir, mine.Length);
        if (target is null) return true;
        session.World.Commands.Enqueue(new MoveOrder([lead.Id], target.Value) { Tick = now });
        Counters.Add("vehicle.steer");
        if (!mine.Air && VehicleRules.Behind(mine.Forward, dir))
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
    static void TakeOff(WorldSession session, CharacterSnapshot lead, VehicleSeen mine, Vector2 dir, long now)
    {
        if (mine.Mode != "Hover") VehicleLink.FlightMode(session, mine.Id, hover: true);
        // a light push's point (60 m at most, 1.5 body lengths at least): the take-off, not a long leg
        var heading = VehicleRules.Push(dir) >= VehicleRules.DeadPush ? Vector2.Normalize(dir) * VehicleRules.TakeOffPush : new Vector2(0, -VehicleRules.TakeOffPush);
        if (VehicleRules.Target(mine.Position, heading, mine.Length) is { } target)
        {
            session.World.Commands.Enqueue(new MoveOrder([lead.Id], target) { Tick = now });
            s_lastSent = now;
            s_moving = true;
        }
        Counters.Add("vehicle.takeoff");
        Log.Line(Strings.Format("log.vehicle_takeoff", mine.Id));
        Driver.ShowNotice(Strings.Get("notice.vehicle_takeoff"));
    }

    static void SendHands(WorldSession session, int vehicle, Vector3 steer)
    {
        session.World.Commands.Enqueue(new VehicleHandsCommand(vehicle, steer) { Tick = session.World.Tick });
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
