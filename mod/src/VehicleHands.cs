// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Hands on an air vehicle of deseven's VehicleFramework (user 2026-12-05: "can we not harmony patch to prove it then PR it later???": the
// pad should fly a helicopter up, down and sideways in real space, as WASD's own flight flies the character; the weapons of Stobe's Foundry
// are wired to these vehicles in the end).
// The framework's pilot (FlightPilot.Fly) works out three wishes each tick and its physics follows them: FlightState.Velocity (the flat speed
// and direction wanted), .Rise (the climb or sink wanted) and .Yaw (the nose wanted). A postfix on Fly writes them from the steer WASD sent,
// for the one vehicle held, and only while it hovers or cruises. No code of the framework is copied: it is found and written by name at run
// time, and a framework that moved any of it leaves this off with one log line.
// Deterministic like every other order: the host sends VehicleHandsCommand (a world command, with its tick), VehicleHands (a tick system, in
// the state hash) keeps it for HoldTicks, and the postfix reads only that, never the host's input. Let go (or a lapse): the pilot has the
// vehicle again, hovering where it is (Station is kept under it, so it does not fly back to an old spot).
// Meant to be proposed upstream later as a public drive command (the plan: handoff docs/wasd-vehicles-wiring-2026-12-05.md, Stage 2).
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

/// <summary>Hold vehicle <see cref="Vehicle"/> (a VehicleFramework id) with <see cref="Steer"/> (world X / Y / Z, length 0..1; zero lets go).</summary>
public sealed record VehicleHandsCommand(int Vehicle, Vector3 Steer) : SimCommand
{
    /// <summary>It came from a joined game (set as it is read off the wire): held longer, so a late packet does not drop the controls.</summary>
    public bool Remote { get; init; }
}

/// <summary>The hands' rules with no game attached (pure: the check and the fuzzer).</summary>
public static class HandsRules
{
    /// <summary>A command is kept this many ticks (the host sends one at least every Refresh ticks while pushing).</summary>
    public const int HoldTicks = 6, Refresh = 3;
    /// <summary>The same for a joined player's (half a second, as the framework holds its own flight steer); letting go is still sent at once.</summary>
    public const int RemoteHoldTicks = 15;
    /// <summary>A steer shorter than this counts as none (as FlightRules.DeadZone).</summary>
    public const float Dead = 0.05f;
    /// <summary>The nose turns to the way it flies once the flat speed is over this share of the top speed.</summary>
    public const float FaceShare = 0.25f;
    /// <summary>It sinks no lower than this share of its Clearance over the ground when asked to descend (landing is the Land mode's).</summary>
    public const float FloorShare = 0.5f;
    /// <summary>It climbs no higher than this many times its CruiseHeight over the ground.</summary>
    public const float CeilingTimes = 6f;

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>The steer held in range: length at most 1, zero for a broken or tiny one.</summary>
    public static Vector3 Clean(Vector3 steer)
    {
        if (!Finite(steer)) return Vector3.Zero;
        double len = Math.Sqrt((double)steer.X * steer.X + (double)steer.Y * steer.Y + (double)steer.Z * steer.Z);   // in double: a huge reading must not overflow to nothing (fuzz find)
        if (!(len >= Dead)) return Vector3.Zero;
        return len > 1 ? new Vector3((float)(steer.X / len), (float)(steer.Y / len), (float)(steer.Z / len)) : steer;
    }

    /// <summary>The flat velocity wanted: the steer's X / Z at the top speed (never past it; zero for broken input).</summary>
    public static Vector2 Velocity(Vector3 steer, float top)
    {
        var s = Clean(steer);
        if (!(top > 0) || !float.IsFinite(top)) return Vector2.Zero;
        var v = new Vector2(s.X, s.Z) * top;
        float len = v.Length();
        return len > top ? v / len * top : v;
    }

    /// <summary>The nose wanted: toward the way it flies (as the pilot's Atan2(x, z)) once fast enough, else where it is.</summary>
    public static float Yaw(Vector2 velocity, float top, float current)
    {
        if (!float.IsFinite(current)) current = 0;
        if (!(top > 0) || !float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y)) return current;
        return velocity.Length() > FaceShare * top ? MathF.Atan2(velocity.X, velocity.Y) : current;
    }

    /// <summary>The height to hold when the steer asks for no climb: the height it was let go at.</summary>
    public static float Hold(Vector3 steer, float y, float held) => MathF.Abs(Clean(steer).Y) >= Dead ? y : held;

    /// <summary>
    /// The climb wanted (units per second, up positive): the steer's Y at the climb rate up or the descent rate down; with none, back to the
    /// held height within the sink rate and the climb rate. Then kept off the ground (not under FloorShare of Clearance over it when sinking),
    /// under the ceiling a vehicle above sets, and under CeilingTimes of the cruise height.
    /// </summary>
    public static float Rise(Vector3 steer, float y, float held, float climb, float descent, float sink, float above, float clearance,
        float cruise, float ceiling)
    {
        var s = Clean(steer);
        float rise = MathF.Abs(s.Y) >= Dead
            ? s.Y > 0 ? s.Y * climb : s.Y * descent
            : Math.Clamp(held - y, -Math.Abs(sink), Math.Abs(climb));
        if (!float.IsFinite(rise)) return 0;
        if (rise < 0 && float.IsFinite(above) && above <= FloorShare * clearance) rise = 0;
        if (rise > 0 && float.IsFinite(above) && above >= CeilingTimes * cruise) rise = 0;
        if (float.IsFinite(ceiling)) rise = MathF.Min(rise, MathF.Max(0, ceiling - y));
        return rise;
    }
}

/// <summary>Keeps the steer of every vehicle held (several players can fly at once), per world (serial Inputs, read by the postfix in the vehicle step).</summary>
public sealed class VehicleHands : ITickSystem, IStateHashed
{
    static readonly ConditionalWeakTable<object, VehicleHands> s_byWorld = new();

    sealed class Hands
    {
        public Vector3 Steer;
        public long Until;
        public float Height;
        /// <summary>A new hold: the height is taken from where it is.</summary>
        public bool Fresh = true;
    }

    /// <summary>By vehicle id, in order (the state hash).</summary>
    readonly SortedDictionary<int, Hands> _held = [];

    public static VehicleHands? Of(object? world) => world is not null && s_byWorld.TryGetValue(world, out var h) ? h : null;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        s_byWorld.AddOrUpdate(world, this);
        foreach (var c in commands)
        {
            if (c is not VehicleHandsCommand h) continue;
            var steer = HandsRules.Clean(h.Steer);
            if (steer == Vector3.Zero) _held.Remove(h.Vehicle);
            else Hold(h.Vehicle, steer, world.Tick, world.Tick + (h.Remote ? HandsRules.RemoteHoldTicks : HandsRules.HoldTicks));
        }
        if (_held.Count > 0)
            foreach (int gone in _held.Where(kv => kv.Value.Until < world.Tick).Select(kv => kv.Key).ToList()) _held.Remove(gone);
    }

    /// <summary>Holds a vehicle from <paramref name="now"/> (the offline check calls it without a world).</summary>
    internal void Hold(int vehicle, Vector3 steer, long now, long until)
    {
        if (!_held.TryGetValue(vehicle, out var h) || h.Until < now) _held[vehicle] = h = new Hands();
        (h.Steer, h.Until) = (HandsRules.Clean(steer), until);
    }

    /// <summary>The held steer for this vehicle on this tick (zero: not held).</summary>
    public Vector3 Held(int vehicle, long tick) => _held.TryGetValue(vehicle, out var h) && tick <= h.Until ? h.Steer : Vector3.Zero;

    /// <summary>The height to hold, and whether this tick began a hold (the height is then the vehicle's own).</summary>
    public float HeldHeight(int vehicle, float y, Vector3 steer)
    {
        if (!_held.TryGetValue(vehicle, out var h)) return y;
        h.Height = h.Fresh ? y : HandsRules.Hold(steer, y, h.Height);
        h.Fresh = false;
        return h.Height;
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_held.Count);
        foreach (var (vehicle, h) in _held)
        {
            hasher.Add(vehicle);
            hasher.Add(h.Steer.X); hasher.Add(h.Steer.Y); hasher.Add(h.Steer.Z);
            hasher.Add(h.Until);
            hasher.Add(h.Height);
            hasher.Add(h.Fresh ? 1 : 0);
        }
    }
}

/// <summary>The postfix on FlightPilot.Fly: finds the framework's members by name, and turns itself off (one log line) when any moved.</summary>
public static class VehicleHandsPatch
{
    const string Ns = "VehicleFramework.Vehicles.";
    public static HarmonyLib.Harmony? Harmony;
    public static bool Installed { get; private set; }
    static bool s_tried, s_broken;
    static PropertyInfo? s_vId, s_vIdValue, s_vFlight, s_vDef, s_dTop, s_dFlight, s_fClearance, s_fDescent, s_fSink, s_fCruise;
    static FieldInfo? s_fPhase, s_fVelocity, s_fRise, s_fYaw, s_fStation, s_fAbove, s_fCeiling;
    static PropertyInfo? s_vYaw;
    /// <summary>Vehicle.Position: a property up to the framework's 0.1.x, a public field from 0.2.1 (log 2026-12-09: "not as expected
    /// (Vehicle.Position)", so the stick never flew a helicopter in the air); read either way.</summary>
    static Func<object, object?>? s_vPos;
    static MethodInfo? s_climbRate;
    static Type? s_phaseType;
    static object? s_hover;

    /// <summary>For the offline check: forget the patch state (the harmony instance undoes its own patches).</summary>
    internal static void ResetForCheck()
    {
        Installed = false; s_tried = false; s_broken = false;
    }

    /// <summary>A getter for a member that is a property in one framework version and a field in another (null when neither, or not a Vector3).</summary>
    internal static Func<object, object?>? PropertyOrField(Type? t, string name, BindingFlags flags)
    {
        if (t?.GetProperty(name, flags) is { } p && p.PropertyType == typeof(Vector3) && p.GetMethod is not null) return p.GetValue;
        if (t?.GetField(name, flags) is { } f && f.FieldType == typeof(Vector3)) return f.GetValue;
        return null;
    }

    /// <summary>Patches FlightPilot.Fly once the framework is loaded (called again when the link finds it); true when installed.</summary>
    public static bool TryApply()
    {
        if (Installed || s_tried || Harmony is null) return Installed;
        var pilot = AccessTools.TypeByName(Ns + "FlightPilot");
        if (pilot is null) return false;   // not loaded yet: asked again by the link
        s_tried = true;
        try
        {
            var fly = pilot.GetMethod("Fly", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var asm = pilot.Assembly;
            Type? vehicle = asm.GetType(Ns + "Vehicle"), state = asm.GetType(Ns + "FlightState"), def = asm.GetType(Ns + "VehicleDefinition"),
                flightDef = asm.GetType(Ns + "FlightDefinition");
            s_phaseType = asm.GetType(Ns + "FlightPhase");
            const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            s_vId = vehicle?.GetProperty("Id", all); s_vFlight = vehicle?.GetProperty("Flight", all); s_vPos = PropertyOrField(vehicle, "Position", all);
            s_vDef = vehicle?.GetProperty("Definition", all); s_vYaw = vehicle?.GetProperty("Yaw", all);
            s_vIdValue = s_vId?.PropertyType.GetProperty("Value");
            s_dTop = def?.GetProperty("TopSpeed", all); s_dFlight = def?.GetProperty("Flight", all);
            s_fClearance = flightDef?.GetProperty("Clearance", all); s_fDescent = flightDef?.GetProperty("DescentRate", all);
            s_fSink = flightDef?.GetProperty("SinkRate", all); s_fCruise = flightDef?.GetProperty("CruiseHeight", all);
            s_fPhase = state?.GetField("Phase", all); s_fVelocity = state?.GetField("Velocity", all); s_fRise = state?.GetField("Rise", all);
            s_fYaw = state?.GetField("Yaw", all); s_fStation = state?.GetField("Station", all); s_fAbove = state?.GetField("Above", all);
            s_fCeiling = state?.GetField("Ceiling", all);
            s_climbRate = pilot.GetMethod("ClimbRate", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            var miss = new List<string>();
            void Need(object? o, string n) { if (o is null) miss.Add(n); }
            Need(fly, "FlightPilot.Fly"); Need(s_vIdValue, "Vehicle.Id"); Need(s_vFlight, "Vehicle.Flight"); Need(s_vPos, "Vehicle.Position");
            Need(s_vDef, "Vehicle.Definition"); Need(s_vYaw, "Vehicle.Yaw"); Need(s_dTop, "TopSpeed"); Need(s_dFlight, "Definition.Flight");
            Need(s_fClearance, "Clearance"); Need(s_fDescent, "DescentRate"); Need(s_fSink, "SinkRate"); Need(s_fCruise, "CruiseHeight");
            Need(s_fPhase, "FlightState.Phase"); Need(s_fVelocity, "Velocity"); Need(s_fRise, "Rise"); Need(s_fYaw, "Yaw"); Need(s_fStation, "Station");
            Need(s_fAbove, "Above"); Need(s_fCeiling, "Ceiling"); Need(s_climbRate, "ClimbRate"); Need(s_phaseType, "FlightPhase");
            if (miss.Count == 0 && (s_fVelocity!.FieldType != typeof(Vector2) || s_fRise!.FieldType != typeof(float) || s_fYaw!.FieldType != typeof(float)
                || s_fStation!.FieldType != typeof(Vector3))) miss.Add("FlightState field types");
            if (miss.Count > 0)
            {
                Log.Line(Strings.Format("log.hands_missing", string.Join(", ", miss)));
                return false;
            }
            s_hover = Enum.Parse(s_phaseType!, "Hover");
            Harmony!.Patch(fly, postfix: new HarmonyMethod(typeof(VehicleHandsPatch).GetMethod(nameof(Postfix), BindingFlags.Public | BindingFlags.Static)));
            Installed = true;
            Log.Line(Strings.Get("log.hands_on"));
        }
        catch (Exception e)
        {
            Log.Exception("vehicles.hands.patch", e);
            Log.Line(Strings.Format("log.hands_failed", e.Message));
        }
        return Installed;
    }

    /// <summary>FlightPilot.Fly(World world, ..., Vehicle v, float dt) postfix: the held vehicle's three wishes come from the steer.</summary>
    public static void Postfix(World world, object v)
    {
        if (s_broken || VehicleHands.Of(world) is not { } hands) return;
        Apply(hands, world.Tick, v);
    }

    /// <summary>The postfix's work on vehicle <paramref name="v"/> at <paramref name="tick"/> (the offline check calls it on stand-in types).</summary>
    internal static void Apply(VehicleHands hands, long tick, object v)
    {
        if (s_broken) return;
        try
        {
            int id = (int)s_vIdValue!.GetValue(s_vId!.GetValue(v))!;
            var steer = hands.Held(id, tick);
            if (steer == Vector3.Zero) return;
            var f = s_vFlight!.GetValue(v);
            if (f is null) return;
            string phase = s_fPhase!.GetValue(f)!.ToString()!;
            if (phase is not ("Hover" or "Cruise")) return;   // taking off, landing or parked: the pilot's own

            var pos = (Vector3)s_vPos!(v)!;
            var def = s_vDef!.GetValue(v)!;
            var fd = s_dFlight!.GetValue(def)!;
            float top = (float)s_dTop!.GetValue(def)!;
            float climb = (float)s_climbRate!.Invoke(null, [v])!;
            float yaw = (float)s_vYaw!.GetValue(v)!;
            var velocity = HandsRules.Velocity(steer, top);
            float held = hands.HeldHeight(id, pos.Y, steer);
            float rise = HandsRules.Rise(steer, pos.Y, held, climb, (float)s_fDescent!.GetValue(fd)!, (float)s_fSink!.GetValue(fd)!,
                (float)s_fAbove!.GetValue(f)!, (float)s_fClearance!.GetValue(fd)!, (float)s_fCruise!.GetValue(fd)!, (float)s_fCeiling!.GetValue(f)!);
            s_fVelocity!.SetValue(f, velocity);
            s_fRise!.SetValue(f, rise);
            s_fYaw!.SetValue(f, HandsRules.Yaw(velocity, top, yaw));
            s_fStation!.SetValue(f, pos);   // so a let go hovers here, not at the spot it held before
            s_fPhase.SetValue(f, s_hover);
            Counters.Add("vehicle.hands_ticks");
        }
        catch (Exception e)
        {
            s_broken = true;   // a framework that changed under us: off for good, the pilot flies on
            Log.Exception("vehicles.hands.postfix", e);
        }
    }
}
