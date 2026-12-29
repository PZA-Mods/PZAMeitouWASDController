// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// WasdApi: the public door for other mods. Found by type name "PZA.WASDControl.Meitou.WasdApi" (static class); neither mod needs the other.
// Members are only ever added, never renamed or removed; read Version first. Every member is safe to call from any thread and never throws.
//
// Version 1 (2026-11-21, PZA's Director's Kit): On, ViewActive, ViewName, SetNormalView.
// Version 2 (2026-11-22, for combat mods that fight the steered character by hand): Steered, Intent, WorldDirection, HoldSteering,
//   ReleaseSteering, SteeringHeld, Keys. A combat mod reads who WASD steers and where the player pushes (keys or stick, the same numbers),
//   and holds WASD's move / stop orders while that character fights (a move order or a stop ends a Meitou fight), instead of patching the
//   command queue or reading WASD's internals. Contract and examples: docs/api.md.
// Version 3 (2026-11-29, for LEAF / VFX): Flyer, Flying, FlightModeName, FlightSpeed, FlightVelocity, FlightAttitude, and
//   Flight(id, out mode, out speedMps, out pitchRad) for LEAF on Meitou's flight wings (per character, allocation-free).
// Version 4 (2026-12-12, PZA's procedural animation framework step 1): Landings, LastLanding: the "Landed" event (a glider or flight
//   touch-down, its velocity and PZA's Motion's tier), for any mod to poll by sequence number.
//
// Camera ownership agreed with the Kit (2026-11-21): a Kit shot owns the camera while its CameraApi.Holding (Busy on older Kits); outside
// shots the latest player choice wins: picking a Kit camera calls SetNormalView, and the Kit stands its cameras down while ViewActive.
using System.Numerics;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public static class WasdApi
{
    /// <summary>The contract version (3: adds Flyer, Flying, FlightModeName, FlightSpeed, FlightVelocity, FlightAttitude and Flight(id, ...) for LEAF/VFX interop).</summary>
    public const int Version = 4;

    /// <summary>WASD Control is on (W A S D / the pad steer the first selected character).</summary>
    public static bool On => Driver.On;

    /// <summary>One of WASD's own views (over the shoulder, first person) places the camera and owns the lens now.</summary>
    public static bool ViewActive => Driver.On && Views.Current != View.Normal;

    /// <summary>The view now: "Normal", "Shoulder" or "First".</summary>
    public static string ViewName => Views.Current.ToString();

    /// <summary>
    /// Back to the normal camera (another mod's camera was just chosen by the player). Done on WASD's next frame.
    /// True when a view was on and is being left; false when none was.
    /// </summary>
    public static bool SetNormalView(string caller)
    {
        if (!ViewActive) return false;
        s_normalFor = Clean(caller);
        return true;
    }

    // ------------------------------------------------------------------------------------------------ version 2

    /// <summary>v2: the character WASD steers now (the first selected player character that can walk), or null (WASD off, nobody selected,
    /// down, carried, in a bed or cage). Updated every control tick.</summary>
    public static CharacterId? Steered => On ? s_steered : null;

    /// <summary>v2: the player's push now, relative to the camera: X right, Y forward, length 0 to 1 (W A S D or the left stick, the same
    /// numbers). Zero when nothing is pushed or WASD is off. Read it for footwork or a swing's direction; it is reported while the steering
    /// is held too.</summary>
    public static Vector2 Intent => On ? s_intent : Vector2.Zero;

    /// <summary>v2: <see cref="Intent"/> turned into the world's ground plane (X, Z of a world position; length 0 to 1), as WASD would walk.</summary>
    public static Vector2 WorldDirection => On ? s_world : Vector2.Zero;

    /// <summary>
    /// v2: WASD sends no move or stop order for the steered character for the next <paramref name="ticks"/> world ticks (1 to 600; 30 is about
    /// a second at speed 1). Call it again every tick or so to keep the hold: a hold that is not renewed ends by itself, so a mod that stops
    /// calling (turned off, crashed) never leaves the player stuck. Several callers may hold at once; the steering comes back when every hold has
    /// ended or been released. The walk under way when the hold starts is left to the caller (no stop is sent: a stop ends a fight). Ended
    /// on a new world and when WASD is turned off. True when the hold is taken.
    /// </summary>
    public static bool HoldSteering(string caller, int ticks = 30)
    {
        if (!On) return false;
        string who = Clean(caller);
        lock (s_holds)
        {
            bool fresh = !s_holds.ContainsKey(who);
            s_holds[who] = Math.Clamp(ticks, 1, 600);
            if (fresh) s_heldLog = who;
        }
        return true;
    }

    /// <summary>v2: ends this caller's hold now. True when it had one.</summary>
    public static bool ReleaseSteering(string caller)
    {
        lock (s_holds) return s_holds.Remove(Clean(caller));
    }

    /// <summary>v2: some mod holds WASD's steering now.</summary>
    public static bool SteeringHeld
    {
        get { lock (s_holds) return s_holds.Count > 0; }
    }

    /// <summary>v2: the keys WASD uses now, as "name=key" ("toggle=V", "jump=Shift+I", ...), so another mod can stay off them or say where
    /// they clash. The pad's layout is fixed and listed in docs/api.md.</summary>
    public static string[] Keys
    {
        get
        {
            var list = new List<string>();
            foreach (var a in Enum.GetValues<KeyAction>()) list.Add(a.ToString().ToLowerInvariant() + "=" + global::PZA.WASDControl.Meitou.Keys.Of(a));
            list.Add("jump=" + Driver.JumpKeyName);
            list.Add("move=W,A,S,D");
            return [.. list];
        }
    }

    // ------------------------------------------------------------------------------------------------ version 3 (flight interop for LEAF / VFX)

    /// <summary>v3: the character currently in controlled 3D flight, or null when nobody is flying.</summary>
    public static CharacterId? Flyer => On ? s_flyer : null;

    /// <summary>v3: whether the steered character is currently in controlled 3D flight.</summary>
    public static bool Flying => On && s_flyer.HasValue;

    /// <summary>v3: current flight regime: "None", "Hover", "Cruise", or "Dive" (string so callers need no reference to WASD types).</summary>
    public static string FlightModeName => Flying ? s_flightMode : "None";

    /// <summary>v3: current 3D flight speed in world units/s (10 u = 1 m/s; cruise 90, boost 220; 0 when not flying).</summary>
    public static float FlightSpeed => Flying ? s_flightSpeed : 0f;

    /// <summary>v3: true 3D flight velocity in world units/s (CharacterHot.Velocity is intentionally zeroed per F177; LEAF reads this for real slipstream wind).</summary>
    public static Vector3 FlightVelocity => Flying ? s_flightVel : Vector3.Zero;

    /// <summary>v3: current 3D visual attitude (X = Yaw, Y = Pitch, Z = Roll) in radians; zero when not flying.</summary>
    public static Vector3 FlightAttitude => Flying ? s_flightAtt : Vector3.Zero;

    /// <summary>
    /// v3 (2026-11-29, LEAF on Meitou's flight wings): whether <paramref name="id"/> is
    /// in controlled 3D flight now, and if so its regime ("Hover" / "Cruise" / "Dive"), speed in m/s and pitch in radians (FlightState.Pitch: 0 upright in a hover,
    /// positive leans the body forward / nose down, up to 1.40; a steep climb can take it below 0, to -1.35 at most).
    /// While <paramref name="id"/> glides under the glider (GlideSystem) it also answers true, with mode "Glide", the glide speed (its whole
    /// 3D velocity, sink included) and pitch 0 (added 2026-11-29 for Valkyrie's wings, still Version 3: a caller that does not know "Glide"
    /// treats it as an unknown mode). Flying, Flyer and the Flight* properties stay flight only.
    /// Asked for any character: only one character flies at a time, so every other one answers false with "None", 0, 0. Read-only, no
    /// allocation, never throws; meant to be called once per cloth tick per wearer.
    /// </summary>
    public static bool Flight(CharacterId id, out string mode, out float speedMps, out float pitchRad)
    {
        if (On && s_flyer is { } flyer && flyer == id)
        {
            (mode, speedMps, pitchRad) = (s_flightMode, s_flightSpeed / UnitsPerMetre, s_flightAtt.Y);
            return true;
        }
        if (On && s_glider is { } glider && glider == id)
        {
            (mode, speedMps, pitchRad) = ("Glide", s_glideSpeed / UnitsPerMetre, 0f);   // the glider has no pitch of its own: the body hangs upright
            return true;
        }
        (mode, speedMps, pitchRad) = ("None", 0f, 0f);
        return false;
    }

    // ------------------------------------------------------------------------------------------------ version 4 (the "Landed" event)

    /// <summary>v4: how many landings WASD has reported since the game started (a glider or flight touch-down); poll it and read
    /// <see cref="LastLanding"/> when it grows.</summary>
    public static long Landings => Interlocked.Read(ref s_landings);

    /// <summary>
    /// v4: the latest landing: who, the touch-down velocity (world units/s, Y up: a fall has Y below 0; the drop skipped to the ground included)
    /// and PZA's Motion's tier ("None", "Absorb", "Stumble", "Brace", "Knockdown"). False with defaults before the first landing.
    /// </summary>
    public static bool LastLanding(out CharacterId id, out Vector3 velocity, out string tier)
    {
        lock (s_landLock)
        {
            (id, velocity, tier) = (s_landId, s_landVel, s_landTier);
            return Interlocked.Read(ref s_landings) > 0;
        }
    }

    static readonly object s_landLock = new();
    static long s_landings;
    static CharacterId s_landId;
    static Vector3 s_landVel;
    static string s_landTier = "None";

    /// <summary>Landings.Report: a landing happened.</summary>
    internal static void PublishLanding(CharacterId id, Vector3 velocity, string tier)
    {
        lock (s_landLock)
        {
            (s_landId, s_landVel, s_landTier) = (id, velocity, tier);
            Interlocked.Increment(ref s_landings);
        }
    }

    /// <summary>World units in a metre (Kenshi: 10).</summary>
    const float UnitsPerMetre = 10f;

    /// <summary>The regime names, made once (PublishFlight runs every frame and Flight per cloth tick: no string is built there).</summary>
    public static string ModeName(FlightMode m) => m switch { FlightMode.Hover => "Hover", FlightMode.Cruise => "Cruise", FlightMode.Dive => "Dive", _ => "None" };

    // ------------------------------------------------------------------------------------------------ WASD's side

    static volatile string? s_normalFor;
    static CharacterId? s_steered, s_flyer;
    static Vector2 s_intent, s_world;
    static volatile string s_flightMode = "None";
    static float s_flightSpeed, s_glideSpeed;
    static CharacterId? s_glider;
    static Vector3 s_flightVel, s_flightAtt;
    static readonly Dictionary<string, int> s_holds = new(StringComparer.Ordinal);
    static volatile string? s_heldLog;

    static string Clean(string? caller) => string.IsNullOrWhiteSpace(caller) ? "?" : caller.Length > 64 ? caller[..64] : caller;

    /// <summary>Driver.OnFrame: a SetNormalView asked for since the last frame is done here, on the host thread.</summary>
    internal static void Apply()
    {
        if (s_normalFor is not { } who) return;
        s_normalFor = null;
        if (Views.Current == View.Normal) return;
        Views.Set(View.Normal, Driver.ShowNotice);
        Counters.Add("api.normal_view");
        Log.Line(Strings.Format("log.api_normal_view", who));
    }

    /// <summary>Driver.OnTick, every control tick: who is steered and the push, published; one tick off every hold. Returns whether the
    /// steering is held this tick.</summary>
    internal static bool Tick(CharacterId? steered, Vector2 intent, Vector2 world)
    {
        (s_steered, s_intent, s_world) = (steered, intent, world);
        if (s_heldLog is { } who)
        {
            s_heldLog = null;
            Counters.Add("api.steering_held");
            Log.Line(Strings.Format("log.api_steering_held", who));
        }
        lock (s_holds)
        {
            if (s_holds.Count == 0) return false;
            foreach (var key in s_holds.Keys.ToList())
                if (--s_holds[key] <= 0) s_holds.Remove(key);
            return true;   // this tick was held (the last tick of a hold included)
        }
    }

    /// <summary>FlightVisual.Sync, every frame: publishes the live 3D flight state for LEAF and other mods.</summary>
    internal static void PublishFlight(CharacterId? flyer, FlightState? state)
    {
        if (flyer is not { } id || state is not { } fs)
        {
            s_flyer = null;
            s_flightMode = "None";
            s_flightSpeed = 0f;
            s_flightVel = Vector3.Zero;
            s_flightAtt = Vector3.Zero;
            return;
        }
        s_flyer = id;
        s_flightMode = ModeName(fs.Mode);
        s_flightSpeed = fs.Velocity.Length();
        s_flightVel = fs.Velocity;
        s_flightAtt = new Vector3(fs.Yaw, fs.Pitch, fs.Roll);
    }

    /// <summary>Driver.OnFrame in a joined game, every frame: what the server says of <paramref name="id"/>'s flight and glide (nobody without its word).</summary>
    internal static void PublishJoined(CharacterId? id, WasdView? view)
    {
        bool flies = id is { } f && view is { Flight: not null } && view.IsFlying(f), glides = id is { } g && view is { GlideVelocity: not null } && view.IsGliding(g);
        PublishFlight(flies ? id : null, flies ? view!.Flight : null);
        PublishGlide(glides ? id : null, glides ? new GlideState(Vector3.Zero, view!.GlideVelocity!.Value, 0f) : null);
    }

    /// <summary>Driver.OnFrame, every frame: the character under the glider and its speed (world units/s), or nobody.</summary>
    internal static void PublishGlide(CharacterId? glider, GlideState? state)
    {
        if (glider is not { } id || state is not { } gs || !float.IsFinite(gs.Velocity.LengthSquared()))
        {
            (s_glider, s_glideSpeed) = (null, 0f);
            return;
        }
        (s_glider, s_glideSpeed) = (id, gs.Velocity.Length());
    }

    /// <summary>A new world, or WASD turned off: every hold ends, nothing is reported.</summary>
    internal static void Clear()
    {
        lock (s_holds) s_holds.Clear();
        (s_steered, s_intent, s_world) = (null, Vector2.Zero, Vector2.Zero);
        PublishFlight(null, null);
        PublishGlide(null, null);
    }
}
