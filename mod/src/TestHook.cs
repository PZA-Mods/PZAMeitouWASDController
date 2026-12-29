// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The headless test hook (0.10.2, ledge-fall; tests\headless\ledge_run.py). Inert unless the environment variable PZA_WASD_TEST_DIR names a
// folder when the game starts: then, once a control tick, the driver reads <dir>\wasd.cmd (one command a line; the file is deleted once read)
// and writes what it did to <dir>\wasd.out. Meitou's agent channel gives orders, the camera, tp and step, but no keys, so this stands in for a
// held W: the real steering path (PlanStep, the lip trigger, the TumbleCommand) runs as it does for the player.
// Commands: on | off | fall on|off | hold <dx> <dz> (W held toward that world direction) | release | goto <x> <y> <z> (a move order with a
// height, so the character takes the stairs to an upper floor) | tumble <slot> <gen> (ask for a tumble for any character: the NPC guard's test)
// | trace on|off (a line every 3 ticks: tick, position, tumbling, postfix count) | follow on|off (the camera follow, for pictures) | probe <dx> <dz>
// (the navmesh surface along a push and the Fall plan) | sweep (the drops in 16 directions: lip distance, depth) | edgescan <radius> <step> (the deepest
// places a push would tumble, on a grid round the character) | where.
using System.Globalization;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Game.Host;
using Meitou.Simulation.Movement;

namespace PZA.WASDControl.Meitou;

public static class TestHook
{
    static readonly string? s_dir = Environment.GetEnvironmentVariable("PZA_WASD_TEST_DIR") is { Length: > 0 } d && Directory.Exists(d) ? d : null;
    static bool s_trace;

    /// <summary>The test holds W toward this world direction (X, Z); null: no test steering.</summary>
    public static Vector2? Hold { get; private set; }
    /// <summary>The climb held with it, for a vehicle in the air (0.15.5).</summary>
    public static float HoldUp;

    /// <summary>The held right mouse button forced by "rawright" (null: the real mouse): Look.Frame hands it to CarbineLink.RawRight.</summary>
    public static bool? ForceRight { get; private set; }

    static bool s_jump;
    /// <summary>The next jump counts as pushed without the character walking first ("jumppush": the leap's headless test).</summary>
    public static bool PushOnce;

    /// <summary>A "jump" line was read (once): the driver asks for a jump on its next control tick.</summary>
    public static bool TakeJump()
    {
        bool j = s_jump;
        s_jump = false;
        return j;
    }

    static bool s_flightToggle, s_flightBail;
    /// <summary>Forced 3D world steering vector for headless flight tests (null: normal input).</summary>
    public static Vector3? FlightSteer { get; private set; }
    /// <summary>Forced boost flag while <see cref="FlightSteer"/> is set.</summary>
    public static bool FlightBoost { get; private set; }
    public static bool TakeFlightToggle() { bool t = s_flightToggle; s_flightToggle = false; return t; }
    public static bool TakeFlightBail() { bool b = s_flightBail; s_flightBail = false; return b; }
    /// <summary>Headless: a glider let-go queued ("glidego"), and a forced dive ("glidedive on|off|auto").</summary>
    public static bool TakeGlideRelease() { bool b = s_glideRelease; s_glideRelease = false; return b; }
    public static bool? GlideDive { get; private set; }
    static bool s_glideRelease;

    /// <summary>The hook is live (the variable named a folder).</summary>
    public static bool Live => s_dir is not null;

    // ---------------------------------------------------------------- the fake controller (2026-11-20: headless tests of the pad)
    static bool s_fake;
    static Vector2 s_fakeLeft, s_fakeRight;
    static float s_fakeLt, s_fakeRt;
    static uint s_fakeHeld;
    /// <summary>Buttons pressed for a number of pad reads, then let go (a tap).</summary>
    static readonly Dictionary<PadButton, int> s_fakeTaps = [];

    /// <summary>The fake pad's reading this read (null: the real controller). Only in a test run ("pad on" turns it on).</summary>
    public static PadState? FakePad()
    {
        if (!Live || !s_fake) return null;
        uint buttons = s_fakeHeld;
        foreach (var b in s_fakeTaps.Keys.ToList())
        {
            buttons |= 1u << (int)b;
            if (--s_fakeTaps[b] <= 0) s_fakeTaps.Remove(b);
        }
        if (s_fakeLt >= 0.5f) buttons |= 1u << (int)PadButton.LeftTrigger;
        if (s_fakeRt >= 0.5f) buttons |= 1u << (int)PadButton.RightTrigger;
        return new PadState(true, s_fakeLeft, s_fakeRight, s_fakeLt, s_fakeRt, buttons);
    }

    /// <summary>"pad on|off", "pad tap B [reads]", "pad hold B", "pad release [B]", "pad stick left|right x y", "pad trigger l|r v", "pad state".</summary>
    static readonly string[] s_feet = ["Bip01 L Foot", "Bip01 R Foot", "Bip01 L Toe0", "Bip01 R Toe0"];

    /// <summary>pose: the lead's DRAWN pelvis and lowest foot / toe bone heights over its Position.Y, from the pose Meitou draws this frame
    /// (CharacterRenderer.BonePosition, as GameHost's own StealthView.DrawnHead reads the head). The sim's Y never leaves the ground (F164).</summary>
    static string PoseLine(WorldSession session, CharacterSnapshot? lead)
    {
        if (lead is null) return "no lead";
        if (Access.LastHost is not { } host) return "pose: no GameHost yet";
        var ht = host.GetType();
        var gpu = HarmonyLib.AccessTools.Field(ht, "Gpu")?.GetValue(host);
        var chars = gpu is null ? null : HarmonyLib.AccessTools.Field(gpu.GetType(), "Characters")?.GetValue(gpu);
        var drawKey = HarmonyLib.AccessTools.Method(ht, "DrawKey", [typeof(CharacterId)]);
        var bonePos = chars is null ? null : HarmonyLib.AccessTools.Method(chars.GetType(), "BonePosition", [typeof(long), typeof(string)]);
        if (chars is null || drawKey is null || bonePos is null) return $"pose: no read-out (gpu {gpu is not null}, characters {chars is not null}, DrawKey {drawKey is not null}, BonePosition {bonePos is not null})";
        long key = (long)drawKey.Invoke(host, [lead.Id])!;
        Vector3? Bone(string name) => (Vector3?)bonePos.Invoke(chars, [key, name]);
        float y = lead.Position.Y;
        string H(Vector3? v) => v is { } b ? (b.Y - y).ToString("0.00", CultureInfo.InvariantCulture) : "-";
        var pelvis = Bone("Bip01 Pelvis");
        Vector3? low = null; string lowName = "-";
        foreach (var f in s_feet)
            if (Bone(f) is { } b && (low is null || b.Y < low.Value.Y)) { low = b; lowName = f; }
        return $"pose tick {session.World.Tick} y {y.ToString("0.00", CultureInfo.InvariantCulture)} pelvis {H(pelvis)} lowfoot {H(low)} ({lowName}) head {H(Bone("Bip01 Head"))}";
    }

    static string FakePadCommand(string[] a)
    {
        string what = a.Length > 1 ? a[1] : "state";
        PadButton Button(int i) => Enum.Parse<PadButton>(a[i], true);
        switch (what)
        {
            case "on": s_fake = true; break;
            case "off": s_fake = false; s_fakeHeld = 0; s_fakeTaps.Clear(); s_fakeLeft = s_fakeRight = Vector2.Zero; s_fakeLt = s_fakeRt = 0; break;
            case "tap": s_fake = true; s_fakeTaps[Button(2)] = a.Length > 3 ? Math.Max(1, (int)F(3)) : 2; break;
            case "hold": s_fake = true; s_fakeHeld |= 1u << (int)Button(2); break;
            case "release": s_fakeHeld = a.Length > 2 ? s_fakeHeld & ~(1u << (int)Button(2)) : 0; break;
            case "stick":
                s_fake = true;
                var v = new Vector2(F(3), F(4));
                if (a[2] == "left") s_fakeLeft = v; else s_fakeRight = v;
                break;
            case "trigger": s_fake = true; if (a[2] == "l") s_fakeLt = F(3); else s_fakeRt = F(3); break;
        }
        return $"pad {(s_fake ? "fake" : "real")}: held {s_fakeHeld:X}, taps [{string.Join(",", s_fakeTaps.Select(t => t.Key + "x" + t.Value))}], left {s_fakeLeft}, right {s_fakeRight}, lt {s_fakeLt} rt {s_fakeRt} | {Counters.Prefixed("pad.btn.")}";

        float F(int i) => float.Parse(a[i], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Once a control tick (Driver.OnTick), before the steering.</summary>
    public static void Tick(WorldSession session, CharacterSnapshot? lead)
    {
        if (s_dir is null) return;
        try
        {
            Commands(session, lead);
            if (s_trace && session.World.Tick % 3 == 0 && lead is not null) Out($"trace {session.World.Tick} {V(lead.Position)} tumbling {TumbleSystem.Tumbling?.Slot.ToString(CultureInfo.InvariantCulture) ?? "-"} fired {LedgePatch.Fired} down {lead.Down} glide {(GlideSystem.Now(session.World) is GlideState gs ? V(gs.At) + " v " + V(gs.Velocity) : "-")}");
        }
        catch (Exception e)
        {
            Out("error " + e.GetType().Name + ": " + e.Message);
        }
    }

    static void Commands(WorldSession session, CharacterSnapshot? lead)
    {
        string cmd = Path.Combine(s_dir!, "wasd.cmd");
        if (!File.Exists(cmd)) return;
        var lines = File.ReadAllLines(cmd);
        File.Delete(cmd);
        foreach (var raw in lines)
        {
            var a = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) continue;
            Out($"cmd {session.World.Tick} {raw.Trim()} -> {Run(session, lead, a)}");
        }
    }

    /// <summary>The Gun view's test inputs (headless joint run with Stobe's Foundry, 2026-12-04): an aim held until changed or "gun aim off"
    /// (gun angles: yaw F169, pitch above the horizon), fire held for N control ticks, one leave.</summary>
    public static (float Yaw, float Pitch)? GunAim;
    static int s_gunFireTicks;
    static bool s_gunLeave;
    public static bool TakeGunFire() { if (s_gunFireTicks <= 0) return false; s_gunFireTicks--; return true; }
    public static bool TakeGunLeave() { bool b = s_gunLeave; s_gunLeave = false; return b; }

    static string Run(WorldSession session, CharacterSnapshot? lead, string[] a)
    {
        float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
        switch (a[0])
        {
            case "pad": return FakePadCommand(a);
            case "gun":   // gun | gun aim <yawRad> <pitchRad> | gun aim off | gun fire <ticks> | gun leave: Stobe's Foundry's Gun view without keys
            {
                string what = a.Length > 1 ? a[1] : "info";
                if (what == "aim" && a.Length > 2 && a[2] == "off") GunAim = null;
                else if (what == "aim" && a.Length > 3) GunAim = (F(2), F(3));
                else if (what == "fire") s_gunFireTicks = a.Length > 2 ? Math.Clamp(int.Parse(a[2], CultureInfo.InvariantCulture), 0, 3000) : 1;
                else if (what == "leave") s_gunLeave = true;
                else if (what != "info") return "usage: gun | gun aim <yawRad> <pitchRad> | gun aim off | gun fire <ticks> | gun leave";
                return $"gun: linked {AirCombatLink.Available} missing [{AirCombatLink.Missing}] mount {AirCombatLink.Mount} view {Views.Current} aim {(GunAim is { } ga ? $"{ga.Yaw:0.000} {ga.Pitch:0.000}" : "player")} fire {s_gunFireTicks} chance {AirCombatLink.HitChance:0.00} reload {AirCombatLink.Reload:0.00} pivot {V(AirCombatLink.Pivot)} | {Counters.Prefixed("gun.")} {Counters.Prefixed("view.gun")} {Counters.Prefixed("view.skip")} {Counters.Prefixed("look.crosshair_gun")} controlled {Driver.ControlledId?.ToString() ?? "none"}";
            }
            case "weapon":   // weapon [auto|hip|fists]: the Orders dial's Weapons pick for the lead, then what its Fighter holds
            {
                if (lead is null) return "no lead";
                if (a.Length > 1) session.World.Commands.Enqueue(new WeaponPickCommand(lead.Id, Enum.Parse<WeaponPick>(a[1], true)) { Tick = session.World.Tick });
                var table = session.World.Characters;
                var f = table.TryResolveNext(lead.Id, out int slot) ? table.Cold(slot)?.Fighter : null;
                string W(global::Meitou.Simulation.Combat.WeaponInstance? w) => w is null ? "-" : w.Data.ToString() ?? "?";
                return f is null ? "no fighter" : $"pick {WeaponChoiceSystem.Of(lead.Id)} | in hand {W(f.Weapon)} | back {W(f.BackWeapon)} | hip {W(f.HipWeapon)} | patch {WeaponChoiceSystem.Installed} | {Counters.Prefixed("weapon.")}";
            }
            case "counters": return Counters.Prefixed(a.Length > 1 ? a[1] : "pad.");
            case "edittext": return Driver.Player is { } pl && MenuAccess.EditText(pl) is { } e ? $"box '{e.Text}' caret {e.Caret} keyboard {OnScreenKeyboard.Open}" : $"no box, keyboard {OnScreenKeyboard.Open}";
            case "kitshot":   // kitshot [seconds]: a PZA's Director's Kit shot (CameraApi.Shot) on the lead and the nearest other character
            {
                if (lead is null) return "no lead";
                var api = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("PZA.Camera.Meitou.CameraApi", false)).FirstOrDefault(x => x is not null);
                if (api is null) return "no CameraApi";
                var other = session.CurrentSnapshot.Characters.Where(ch => ch.Id != lead.Id)
                    .OrderBy(ch => Vector3.DistanceSquared(ch.Position, lead.Position)).FirstOrDefault();
                if (other is null) return "nobody else near";
                var shot = api.GetMethod("Shot");
                var busy = api.GetProperty("Busy");
                object? ok = shot?.Invoke(null, ["wasd.test", lead.Id, other.Id, "Auto", a.Length > 1 ? (double)F(1) : 3.0, false]);
                return $"kitshot -> {ok} busy {busy?.GetValue(null)} on {other.Id.Slot}.{other.Id.Generation}";
            }
            case "kitbusy":
            {
                var api = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetType("PZA.Camera.Meitou.CameraApi", false)).FirstOrDefault(x => x is not null);
                return api is null ? "no CameraApi" : $"busy {api.GetProperty("Busy")?.GetValue(null)} playing '{api.GetProperty("Playing")?.GetValue(null)}' available {api.GetProperty("Available")?.GetValue(null)}";
            }
            case "dials":return $"squad {SquadWheel.IsOpen} screens {ScreenWheel.IsOpen} orders {OrdersDial.IsOpen} chord {OrdersDial.Chord.Active} | {Counters.Prefixed("orders.")} {Counters.Prefixed("screens.")}";
            case "on": Driver.On = true; return "on";
            case "off": Driver.On = false; Hold = null; return "off";
            case "fall": Driver.Settings.Ledges = a.Length > 1 && a[1] == "on" ? "Fall" : "Stop"; return "ledges " + Driver.Settings.Ledges + (LedgePatch.Installed ? "" : " (no patch)");
            case "hold": Hold = new Vector2(F(1), F(2)) is var hv && hv != Vector2.Zero ? Vector2.Normalize(hv) : hv; HoldUp = a.Length > 3 ? F(3) : 0; return "hold " + Hold + " up " + HoldUp;
            case "release": Hold = null; HoldUp = 0; return "released";
            // 0.13.0-dev.8 proofs: the right mouse button held (the channel has no mouse buttons): rawright on|off|clear (clear: the real mouse)
            case "rawright":
                ForceRight = a.Length > 1 && a[1] == "on" ? true : a.Length > 1 && a[1] == "off" ? false : null;
                return $"rawright {(ForceRight is { } fr ? fr.ToString() : "mouse")} | {Counters.Prefixed("carbine.")} {Counters.Prefixed("strafe.aim")}";
            case "carbine": return $"held {CarbineLink.Held} active {CarbineLink.Active} aimhold {CarbineLink.AimHold} ads {CarbineLink.AdsShare:0.00} view {Views.Current} | {Counters.Prefixed("carbine.")}";
            case "fire": CarbineLink.Clicked(); return "fire asked";
            case "board": VehicleDrive.BoardOrLeavePressed = true; return "board / leave asked";
            case "vehicle": 
                if (a.Length > 1 && a[1] is ("old" or "new"))   // the 0.15.4 drive (a point 85 off every 0.25 s) against this one
                {
                    VehicleRules.s_testAhead = a[1] == "old" ? VehicleRules.GroundFull : null;
                    VehicleRules.s_testGap = a[1] == "old" ? (long)Math.Round(0.25 / session.World.TickSeconds) : 0;
                    return "vehicle drive " + a[1];
                }
                if (a.Length > 1 && Enum.TryParse<VehicleAsk>(a[1], true, out var va)) VehicleDrive.Asked = va;
                return $"{VehicleDrive.Mine} | strip pad [{string.Join(" ; ", Prompts.ForVehicle(VehicleDrive.Role, VehicleDrive.Mine, false))}] keys [{string.Join(" ; ", Prompts.ForVehicle(VehicleDrive.Role, VehicleDrive.Mine, true))}] | role {VehicleDrive.Role} riding {VehicleDrive.Riding} canboard {VehicleDrive.CanBoard} | {Counters.Prefixed("vehicle.")} {Counters.Prefixed("skip.")}";
            case "follow": Driver.Settings.CameraFollows = a.Length > 1 && a[1] == "on"; return "camera follows " + Driver.Settings.CameraFollows;
            case "trace": s_trace = a.Length > 1 && a[1] == "on"; return "trace " + s_trace;
            case "goto":
                if (lead is null) return "no lead";
                session.World.Commands.Enqueue(new MoveOrder([lead.Id], new Vector3(F(1), F(2), F(3))) { Tick = session.World.Tick });
                return "move order for " + lead.Id.Slot;
            case "jump":
                s_jump = true;
                return "jump asked";
            case "playjump":   // playjump <up|forward|down|landsoft|landhard|walk|run>: that clip as it is, past JumpRules.Choose (the jump test)
            {
                if (lead is null) return "no lead";
                if (a.Length < 2 || !Enum.TryParse<JumpClip>(a[1], true, out var clip) || clip == JumpClip.None) return "playjump: up|forward|down|landsoft|landhard|walk|run";
                session.World.Commands.Enqueue(new JumpCommand(lead.Id, clip) { Tick = session.World.Tick });
                return $"playjump {JumpRules.Name(clip)} asked at tick {session.World.Tick}; next tick: counters jump. (jump.started.<clip> or jump.refused.<why>)";
            }
            case "pose": return PoseLine(session, lead);
            case "climbset":   // climbset <On|Off>: the setting, this run only
                Driver.Settings.Climb = a.Length > 1 && a[1] == "On" ? "On" : "Off";
                return "climb setting " + Driver.Settings.Climb;
            case "climb":   // where the climb is: phase, place, frames drawn in our pose
                return lead is null ? "no lead" : $"climb {ClimbSystem.Say(session.World, lead.Id)} at {V(lead.Position)} yaw {lead.Yaw.ToString("0.00", CultureInfo.InvariantCulture)} frames {Interlocked.Read(ref ClimbPose.Frames)}";
            case "climbscan":   // climbscan <radius> <step> [over|onto]: spots with a wall to climb: feet, facing, height, landing
            {
                if (lead is null || Driver.Player is null) return "no lead";
                var cSurf = Access.SurfaceBelow(Driver.Player);
                if (cSurf is null) return "no surface lookup";
                float cr = F(1), cstep = F(2);
                string cWant = a.Length > 3 ? a[3] : "";
                return ClimbScan(session.World, lead.Position, cr, cstep, cWant, (x, z) => cSurf(new Vector3(x, lead.Position.Y + 300, z)));
            }
            case "jumppush":   // a pushed jump from standing (the leap test): no walk before it
                s_jump = true;
                PushOnce = true;
                return "pushed jump asked";
            case "tumble":
                var id = new CharacterId(int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture));
                session.World.Commands.Enqueue(new TumbleCommand(id, LedgeRules.Push(new Vector2(1, 0))) { Tick = session.World.Tick });
                return "tumble asked for " + id.Slot + "." + id.Generation;
            case "throw":   // throw <slot> <generation> <up m/s>: knocked out and thrown up, to fall (FallWatchSystem)
                var tid = new CharacterId(int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture));
                session.World.Commands.Enqueue(new TestThrowCommand(tid, F(3) * 10) { Tick = session.World.Tick });
                return "throw asked for " + tid;
            case "place":   // place <slot> <generation> <x> <y> <z> <yaw>: puts someone there (a roof's edge)
                var pid = new CharacterId(int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture));
                session.World.Commands.Enqueue(new TestPlaceCommand(pid, new Vector3(F(3), F(4), F(5)), F(6)) { Tick = session.World.Tick });
                return "place asked for " + pid;
            case "falls":   // falls [npc on|off] [limb on|off] [burst on|off]: the settings, the counters
                for (int i = 1; i + 1 < a.Length; i += 2)
                {
                    if (a[i] == "npc") Driver.Settings.NpcFalls = a[i + 1] == "on";
                    if (a[i] == "limb") Driver.Settings.FallLimbLoss = a[i + 1] == "on";
                    if (a[i] == "burst") Driver.Settings.NpcBurst = a[i + 1] == "on";
                }
                return $"falls npc {Driver.Settings.NpcFalls} limb {Driver.Settings.FallLimbLoss} burst {Driver.Settings.NpcBurst} | {Counters.Prefixed("fall.")} | {Counters.Prefixed("ledge.")}";
            case "logcost":   // logcost <n>: what n lines cost the thread that says them, straight to Meitou and through LogWriter
            {
                int n = int.Parse(a[1], CultureInfo.InvariantCulture);
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < n; i++) Log.Direct($"logcost direct {i}");
                double direct = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                for (int i = 0; i < n; i++) Log.Line($"logcost queued {i}");
                double queued = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                return string.Create(CultureInfo.InvariantCulture, $"logcost {n} lines: direct {direct:0.00} ms, queued {queued:0.000} ms");
            }
            case "body":    // body <slot> <generation>: where it is and every part's flesh, stun and state
            {
                var bid = new CharacterId(int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture));
                var bt = session.World.Characters;
                if (!bt.TryResolveNext(bid, out int bs) || bt.Cold(bs) is not { Medical: { } bm } bc) return "gone";
                return $"body {bid} player {bc.IsPlayer} at {V(bt.Next[bs].Position)} dead {bm.Dead} down {bm.Incapacitated} carried {!bc.CarriedBy.IsNone} carrying {!bc.Carrying.IsNone} | "
                    + string.Join(", ", bm.Parts.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Template.StringId} {p.Flesh:0}-{p.Stun:0}/{p.MaxHp:0} {p.Limb}")));
            }
            case "near":    // near [count]: the nearest living characters that are not the player's
            {
                if (lead is null) return "no lead";
                return string.Join(" ; ", session.CurrentSnapshot.Characters.Where(c => !c.IsPlayer && c.Body is not { Dead: true })
                    .OrderBy(c => Vector3.Distance(c.Position, lead.Position)).Take(a.Length > 1 ? int.Parse(a[1], CultureInfo.InvariantCulture) : 5)
                    .Select(c => $"{c.Id.Slot} {c.Id.Generation} {Vector3.Distance(c.Position, lead.Position) / 10:0} m"));
            }
            case "probe":
                if (lead is null || Driver.Player is null) return "no lead";
                var surf = Access.SurfaceBelow(Driver.Player);
                if (surf is null) return "no surface lookup";
                var d = Vector2.Normalize(new Vector2(F(1), F(2)));
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i <= 12; i++)
                {
                    var q = lead.Position + new Vector3(d.X, 0, d.Y) * (i * Driver.SampleStep);
                    float? hi = surf(new Vector3(q.X, lead.Position.Y + Driver.MaxStepUpPerSample, q.Z));
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $" {i * Driver.SampleStep:0.#}:{(hi is { } h ? h.ToString("0.0", CultureInfo.InvariantCulture) : "null")}"));
                }
                var wk = session.World.Walkability;
                var plan = Driver.PlanStep(lead.Position, d, Driver.Settings.SteerDistance, surf, 0, out string how, out bool dropped, out var lip,
                    out float depth, p => wk.GroundHeight(p.X, p.Z, p.Y));
                sb.Append(" | ground");
                for (int i = 0; i <= 8; i++)
                {
                    var q = lead.Position + new Vector3(d.X, 0, d.Y) * (i * Driver.SampleStep);
                    sb.Append(string.Create(CultureInfo.InvariantCulture, $" {wk.GroundHeight(q.X, q.Z, lead.Position.Y):0.0}"));
                }
                return $"surface{sb} | plan {how} {V(plan)} dropped {dropped} depth {depth:0.0} lip {(lip is { } l ? V(l) : "-")}";
            case "sweep":
                if (lead is null || Driver.Player is null) return "no lead";
                var sf = Access.SurfaceBelow(Driver.Player);
                if (sf is null) return "no surface lookup";
                var rows = new System.Text.StringBuilder();
                for (int k = 0; k < 16; k++)
                {
                    float ang = k * MathF.Tau / 16;
                    var dd = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                    var wk2 = session.World.Walkability;
                    Driver.PlanStep(lead.Position, dd, 80, sf, 0, out string hw, out bool dr, out var lp, out float dep, p => wk2.GroundHeight(p.X, p.Z, p.Y));
                    if (!dr) continue;
                    float far = lp is { } q ? new Vector2(q.X - lead.Position.X, q.Z - lead.Position.Z).Length() : 0;
                    rows.Append(string.Create(CultureInfo.InvariantCulture, $" [{dd.X:0.00} {dd.Y:0.00}: lip {far / 10:0.0} m, down {dep / 10:0.0} m{(dep >= LedgeRules.MinFall ? " FALL" : "")}]"));
                }
                return rows.Length == 0 ? "no drops within 8 m" : "drops" + rows;
            case "edgescan":
                if (lead is null || Driver.Player is null) return "no lead";
                var es = Access.SurfaceBelow(Driver.Player);
                if (es is null) return "no surface lookup";
                var wg = session.World.Walkability;
                float radius = F(1), stepXZ = F(2);
                var found = new List<(float Depth, Vector3 At, Vector2 Dir, string Clear)>();
                for (float gx = -radius; gx <= radius; gx += stepXZ)
                    for (float gz = -radius; gz <= radius; gz += stepXZ)
                    {
                        var probe = lead.Position + new Vector3(gx, 300, gz);
                        if (es(probe) is not { } top) continue;
                        var at = new Vector3(probe.X, top, probe.Z);
                        for (int k = 0; k < 8; k++)
                        {
                            float an = k * MathF.Tau / 8;
                            var dv = new Vector2(MathF.Cos(an), MathF.Sin(an));
                            Driver.PlanStep(at, dv, 10, es, 0, out _, out bool dd, out var lp2, out float dp, p => wg.GroundHeight(p.X, p.Z, p.Y));
                            if (dd && LedgeRules.AtLip(true, dd, at, lp2, dp)) found.Add((dp, at, dv, ""));
                        }
                    }
                var best = new List<(float Depth, Vector3 At, Vector2 Dir, string Clear)>();
                foreach (var f in found.OrderByDescending(f => f.Depth))
                    if (best.All(b => Vector3.Distance(b.At, f.At) > 150) && best.Count < 12) best.Add(f);
                return $"{found.Count} fall spots; deepest:" + string.Concat(best.Select(b => string.Create(CultureInfo.InvariantCulture,
                    $" [{b.At.X:0} {b.At.Y:0} {b.At.Z:0} dir {b.Dir.X:0.0} {b.Dir.Y:0.0} down {b.Depth / 10:0.0} m]")));
            case "leapscan":   // leapscan <radius> <step>: spots where the walk ahead stops but a planned leap lands (prototype)
            {
                if (lead is null || Driver.Player is null) return "no lead";
                var ls = Access.SurfaceBelow(Driver.Player);
                if (ls is null) return "no surface lookup";
                var lw = session.World.Walkability;
                float lr = F(1), lstep = F(2);
                var spots = new List<string>();
                for (float gx = -lr; gx <= lr && spots.Count < 12; gx += lstep)
                    for (float gz = -lr; gz <= lr && spots.Count < 12; gz += lstep)
                    {
                        var top = lead.Position + new Vector3(gx, 300, gz);
                        if (ls(top) is not { } ty) continue;
                        var at = new Vector3(top.X, ty, top.Z);
                        for (int k = 0; k < 8; k++)
                        {
                            float an = k * MathF.Tau / 8;
                            var dv = new Vector2(MathF.Cos(an), MathF.Sin(an));
                            var end = Driver.PlanTarget(at, dv, JumpRules.ClearAhead, ls, out string lhow);
                            float walked = new Vector2(end.X - at.X, end.Z - at.Z).Length();
                            if (JumpRules.Clear(lhow, walked, at.Y, end.Y)) continue;
                            if (LeapRules.Plan(at, dv, walked, (x, z, y) => lw.GroundHeight(x, z, y), (x, z, y) => lw.IsWalkable(x, z, y) && lw.IsOnSurface(x, z, y) && lw.FloorNear(x, z, y, 2f) is { } fl && MathF.Abs(fl.X - x) < 0.5f && MathF.Abs(fl.Z - z) < 0.5f, out _) is not { } lp) continue;
                            spots.Add(string.Create(CultureInfo.InvariantCulture,
                                $" [{at.X:0} {at.Y:0} {at.Z:0} dir {dv.X:0.00} {dv.Y:0.00} {lhow} at {walked / 10:0.0} m -> {Vector2.Distance(new(at.X, at.Z), new(lp.To.X, lp.To.Z)) / 10:0.0} m, {(lp.To.Y - at.Y) / 10:0.0} m up]"));
                            break;
                        }
                    }
                return spots.Count == 0 ? "no leap spots" : "leap spots" + string.Concat(spots);
            }
            case "leapplan":   // leapplan <dx> <dz>: the leap the jump would plan that way from where the lead stands
            {
                if (lead is null || Driver.Player is null) return "no lead";
                var ls = Access.SurfaceBelow(Driver.Player);
                if (ls is null) return "no surface lookup";
                var lw = session.World.Walkability;
                var dv = Vector2.Normalize(new Vector2(F(1), F(2)));
                var end = Driver.PlanTarget(lead.Position, dv, JumpRules.ClearAhead, ls, out string lhow);
                float walked = new Vector2(end.X - lead.Position.X, end.Z - lead.Position.Z).Length();
                var lp = LeapRules.Plan(lead.Position, dv, walked, (x, z, y) => lw.GroundHeight(x, z, y), (x, z, y) => lw.IsWalkable(x, z, y) && lw.IsOnSurface(x, z, y) && lw.FloorNear(x, z, y, 2f) is { } fl && MathF.Abs(fl.X - x) < 0.5f && MathF.Abs(fl.Z - z) < 0.5f, out string lwhy);
                return $"walk {lhow} {walked / 10:0.0} m clear {JumpRules.Clear(lhow, walked, lead.Position.Y, end.Y)} | leap " +
                    (lp is { } p ? $"{V(p.From)} -> {V(p.To)}" : "none (" + lwhy + ")");
            }
            case "talk":   // talk info | down | up | say: the conversation's replies through ConversationPad (the pad's D-pad / A)
            {
                if (session.CurrentSnapshot.Conversation is not { } talk) return "no conversation";
                string what = a.Length > 1 ? a[1] : "info";
                if (what == "down" || what == "up") ConversationPad.Choose(talk, what == "down" ? 1 : -1, _ => { });
                else if (what == "say") ConversationPad.Say(session, talk);
                return $"conversation with {talk.SpeakerName}: {talk.Choices.Count} replies, chosen {ConversationPad.Index} ({(talk.Choices.Count > 0 ? talk.Choices[ConversationPad.Move(ConversationPad.Index, talk.Choices.Count, 0)] : "-")}) | {Counters.Prefixed("talk.")} {Counters.Prefixed("view.skip_conversation")}";
            }
            case "view":   // view normal | shoulder | first
                Views.Set(a.Length > 1 && a[1] == "first" ? View.First : a.Length > 1 && a[1] == "shoulder" ? View.Shoulder : View.Normal, _ => { });
                return "view " + Views.Current;
            case "jumpinfo":
                return lead is null ? "no lead" : $"lead at {V(lead.Position)} yaw {lead.Yaw.ToString("0.00", CultureInfo.InvariantCulture)} jumping {JumpSystem.PlayingClip(session.World, lead.Id, session.World.Tick)?.ToString() ?? "-"} speed {Driver.MeasuredSpeed / 10:0.0} m/s mode {lead.RunSpeed} combat [{(JumpSystem.CombatOf(session.World) is { } cs ? $"own {cs.Playing(lead.Id, session.World.Tick) is not null} pose {cs.RangedPoseOf(lead.Id, session.World.Tick, session.World.TickSeconds)?.Pose.ToString() ?? "-"} stumble {cs.StateOf(lead.Id).StumbleClip} stun {cs.StateOf(lead.Id).StunUntil}" : "-")}] over {JumpOverPatch.Fired} stale {StaleStumblePatch.Fired} registered {JumpSystem.Registered} | {Counters.Prefixed("jump.")} | {Counters.Prefixed("leap.")}";
            case "squadpace":   // squadpace on|off|who: every character of the player's to Group speed, or to full run (what X does for a selection)
                var mine = session.CurrentSnapshot?.Characters.Where(c => c.IsPlayer).ToList() ?? [];
                if (lead is null) return "no lead";
                if (a.Length > 1 && a[1] != "who") SquadPaceHost.TestOff = a[1] == "before";
                if (a.Length > 1 && a[1] != "who")
                {
                    byte to = a[1] is "on" or "before" ? global::Meitou.Simulation.Movement.SpeedMode.Group : global::Meitou.Simulation.Movement.SpeedMode.Free;
                    session.World.Commands.Enqueue(new global::Meitou.Simulation.Player.RunSpeedCommand([lead.Id, .. mine.Where(c => c.Id != lead.Id).Select(c => c.Id)], StickSpeed.Step(lead.RunSpeed, to)) { Tick = session.World.Tick });
                }
                return $"speed {Driver.MeasuredSpeed / 10:0.0} m/s | " + string.Join(" ; ", mine.Select(c => session.World.Characters.TryResolveNext(c.Id, out int ps)
                    ? $"{c.Id} mode {c.RunSpeed} top {session.World.Characters.Next[ps].MaxSpeed / 10:0.0} cap {session.World.Characters.Cold(ps)?.SpeedCaps.Lowest / 10:0.0}" : "?")) + " | " + Counters.Prefixed("pace.");
            case "pace":   // pace walk | jog | run: the steered character's speed mode (the stride jumps' test)
                if (lead is null) return "no lead";
                byte want = (a.Length > 1 ? a[1] : "") switch { "walk" => global::Meitou.Simulation.Movement.SpeedMode.Walk, "jog" => global::Meitou.Simulation.Movement.SpeedMode.Run, _ => global::Meitou.Simulation.Movement.SpeedMode.Free };
                int step = StickSpeed.Step(lead.RunSpeed, want);
                if (step != 0) session.World.Commands.Enqueue(new global::Meitou.Simulation.Player.RunSpeedCommand([lead.Id], step) { Tick = session.World.Tick });
                return $"pace {want} (step {step})";
            case "face":
                if (lead is null) return "no lead";
                session.World.Commands.Enqueue(new TurnCommand(lead.Id, JumpRules.YawOf(F(1), F(2))) { Tick = session.World.Tick });
                return "turn asked";
            case "glide":   // glide: the glider now and its counters
                return (GlideSystem.Now(session.World) is { } g ? $"gliding at {V(g.At)} v {V(g.Velocity)} {g.Age:0.0} s" : "not gliding") + " | " + Counters.Prefixed("glide.");
            case "glidevel":   // glidevel on|off: write the glide speed into the table, or zero (the pinned test)
                GlideSystem.WriteVelocity = !(a.Length > 1 && a[1] == "off"); return "glide velocity written " + GlideSystem.WriteVelocity;
            case "pin":   // pin: the largest pinned differences since the last read
            {
                var r = $"pinned dy {GlideSystem.s_pinY:0.0} dxz {GlideSystem.s_pinXZ:0.0}";
                GlideSystem.s_pinY = GlideSystem.s_pinXZ = 0;
                return r;
            }
            case "glider":   // glider on|off: the setting
                Driver.Settings.Glider = a.Length > 1 && a[1] == "off" ? "Off" : "On"; return "glider " + Driver.Settings.Glider;
            case "runview":   // runview clear | asis: the first-person run lift setting (a before / after in one run); the measured speed either way
                if (a.Length > 1) FirstPersonArms.TestOff = a[1] == "liftonly";   // liftonly: 0.15.1's view, the lift without the arms
                if (a.Length > 1) Driver.Settings.FirstRunView = a[1] == "asis" ? "As is" : "Clear";
                return $"run view {Driver.Settings.FirstRunView} | speed {Driver.MeasuredSpeed / 10:0.0} m/s | {Counters.Prefixed("view.run_lift")} arms lowered {Interlocked.Read(ref FirstPersonArms.Fired)}";
            case "roofs":   // roofs on | off | copy | allfloors | raw: every floor drawn in the close views (before / after in one run)
                if (a.Length > 1 && a[1] is "copy" or "allfloors" or "raw")
                {
                    RoofsIndoors.Mode = a[1] == "copy" ? "Copy" : "AllFloors";
                    RoofsIndoors.LitUpper = a[1] != "raw";
                }
                else if (a.Length > 2 && a[1] == "under") RoofsIndoors.Undersides = a[2] != "off";   // 0.13.7: the viewed shell drawn from both sides
                else if (a.Length > 2 && a[1] == "liners") { RoofsIndoors.Liners = a[2] == "raw" ? "Raw" : a[2] == "skip" ? "Skip" : "Push"; if (a.Length > 3) RoofsIndoors.LinerPush = F(3); }   // 0.13.8
                else if (a.Length > 2 && a[1] == "aside") RoofsIndoors.AsideInside = a[2] != "off";   // 0.13.8: free camera, conversation, Kit shot
                else if (a.Length > 1) RoofsIndoors.TestOff = a[1] == "off";
                return $"roofs indoors {(RoofsIndoors.TestOff ? "OFF" : "on")} mode {RoofsIndoors.Mode} litUpper {RoofsIndoors.LitUpper} undersides {RoofsIndoors.Undersides} liners {RoofsIndoors.Liners} x{RoofsIndoors.LinerPush} | {Counters.Prefixed("roofs.")}";
            case "fphead":   // fphead on | off: the first-person head hiding (a before / after picture in one run); the counters either way
                if (a.Length > 1) FirstPersonHead.TestOff = a[1] == "off";
                return $"first person head hiding {(FirstPersonHead.TestOff ? "OFF" : "on")} | {Counters.Prefixed("fp.")}";
            case "water":   // the lead's water state as Meitou's movement found it (0 dry, 1 shallows, 2 waist, 3 deep: Speed.WaterState)
            {
                if (lead is null) return "no lead";
                var wt = session.World.Characters;
                var wc = wt.TryResolveNext(lead.Id, out int ws) ? wt.Cold(ws) : null;
                return wc is null ? "no cold" : $"water {wc.WaterState} at {V(lead.Position)} swims {wc.Race?.Swims} jumping {JumpSystem.PlayingClip(session.World, lead.Id, session.World.Tick)?.ToString() ?? "-"}";
            }
            case "flight":   // flight: current controlled-flight state and counters
                return (FlightSystem.Now(session.World) is { } fs ? $"flying {fs.Mode} at {V(fs.At)} v {V(fs.Velocity)} yaw {fs.Yaw:0.00} pitch {fs.Pitch:0.00} roll {fs.Roll:0.00} {fs.Age:0.0} s" : "not flying")
                    + $" | visual {FlightVisual.Installed} fired {FlightVisual.Fired} dust {FlightVisual.DustFired} wind {FlightVisual.WindFired} fov +{FlightVisual.FovKickDeg:0.0} | pin dy {FlightSystem.s_pinY:0.0} dxz {FlightSystem.s_pinXZ:0.0} | " + Counters.Prefixed("flight.");
            case "flighttoggle":
                s_flightToggle = true; return "flight toggle queued";
            case "flightbail":
                s_flightBail = true; return "flight bail queued";
            case "glidego":
                s_glideRelease = true; return "glide let-go queued";
            case "glidedive":
                GlideDive = a.Length > 1 && a[1] == "on" ? true : a.Length > 1 && a[1] == "off" ? false : null;
                return $"glide dive {(GlideDive?.ToString() ?? "auto")}";
            case "flightsteer":   // flightsteer x y z [boost] | flightsteer off
                if (a.Length > 1 && a[1] == "off") { FlightSteer = null; FlightBoost = false; return "flight steer off"; }
                FlightSteer = new Vector3(F(1), F(2), F(3));
                FlightBoost = a.Length > 4 && a[4] == "boost";
                return $"flight steer {V(FlightSteer.Value)} boost {FlightBoost}";
            case "flighton":
                Driver.Settings.Flight = a.Length > 1 && a[1] == "off" ? "Off" : "On"; return "flight " + Driver.Settings.Flight;
            case "parts":   // parts <text>: loaded building parts whose mesh name holds that text: place, floor, building (one a building)
            {
                if (Access.LastHost is not { } ph) return "no host";
                var found2 = new SortedDictionary<string, string>();
                var renderer = RoofsIndoors.LastRenderer;
                if (renderer is null) return "no renderer yet (roofs on, a close view)";
                var stream = HarmonyLib.AccessTools.Field(renderer.GetType(), "_streamer")!.GetValue(renderer)!;
                foreach (object zone in (System.Collections.IEnumerable)HarmonyLib.AccessTools.Property(stream.GetType(), "AllZones")!.GetValue(stream)!)
                    foreach (object inst in (System.Collections.IEnumerable)HarmonyLib.AccessTools.Property(zone.GetType(), "Real")!.GetValue(zone)!)
                        if ((HarmonyLib.AccessTools.Property(inst.GetType(), "Placed")?.GetValue(inst) ?? HarmonyLib.AccessTools.Field(inst.GetType(), "Placed")!.GetValue(inst)) is global::Meitou.Data.World.PlacedMesh part
                            && part.MeshPath.Contains(a[1], StringComparison.OrdinalIgnoreCase))
                            found2[part.PlacementId + Path.GetFileName(part.MeshPath)] = $"{part.Owner.Name} {Path.GetFileName(part.MeshPath)} f{part.Floor} {(part.IsBottomFloor ? "bottom" : "")} at {V(part.Transform.Translation)}";
                return $"{found2.Count} | " + string.Join(" ; ", found2.Values.Take(80));
            }
            case "freecam":   // freecam [x y z yawDeg up]: the free camera at that eye (or the drawn one, looking the same way); again: back to the game's
                if (session.Camera.IsFree) session.Camera.TakeOver(session.Camera.Current, true);
                else if (Access.LastHost is { } fh) session.Camera.TakeOver(a.Length > 5
                    ? session.Camera.Current with { Eye = new Vector3(F(1), F(2), F(3)), EyeResidual = default, Yaw = F(4) * MathF.PI / 180, Forward = new Vector3(0, F(5), 0) }
                    : session.Camera.Current with { Eye = Access.HostCamera(fh).Eye, EyeResidual = default }, false);
                return $"free camera {session.Camera.IsFree}";
            case "put":   // put <x> <y> <z>: the lead on the floor nearest that height
                if (lead is null) return "no lead";
                session.World.Commands.Enqueue(new global::Meitou.Simulation.DebugTeleport([lead.Id], new Vector3(F(1), F(2), F(3))) { Tick = session.World.Tick });
                return "put asked";
            case "cap": CameraCap.TestOff = a.Length > 1 && a[1] == "off"; return "cap " + (CameraCap.TestOff ? "OFF" : "on");
            case "eye":   // eye: the drawn camera eye over the lead's feet, after Meitou's own clearance (0.13.8's gate proof)
            {
                if (lead is null || Access.LastHost is not { } eh) return "no lead / host";
                var eye = Access.HostCamera(eh).Eye;
                return $"view {Views.Current} cap {(CameraCap.TestOff ? "OFF" : "on")} eye over feet {(eye.Y - lead.Position.Y).ToString("0.0", CultureInfo.InvariantCulture)} at {V(lead.Position)} | {Counters.Prefixed("view.cap")} {Counters.Prefixed("view.overhead")}";
            }
            case "ground":   // ground: each source of the eye's ground, uncapped, at the feet and under the eye
            {
                if (lead is null || Access.LastHost is not { } gh) return "no lead / host";
                bool gwas = CameraCap.TestOff;
                CameraCap.TestOff = true;
                try
                {
                    var rig = session.Camera;
                    var terrainOf = HarmonyLib.AccessTools.Field(rig.GetType(), "_ground")?.GetValue(rig) as Func<float, float, float>;
                    string At(Vector3 q) => string.Create(CultureInfo.InvariantCulture, $"{V(q)}: terrain {terrainOf?.Invoke(q.X, q.Z):0.0} floors {rig.Floors?.Invoke(q.X, q.Z):0.0} basement {rig.BasementFloors?.Invoke(q.X, q.Z):0.0} feature {rig.Features?.Invoke(q.X, q.Z, lead.Position.Y + 200):0.0}");
                    return "feet " + At(lead.Position) + " | eye " + At(Access.HostCamera(gh).Eye);
                }
                finally { CameraCap.TestOff = gwas; }
            }
            case "capscan":   // capscan <radius> <step>: spots near the lead where something over the walker counts as ground for Meitou's eye clearance
            {
                if (lead is null || session.World.Walkability is not { } walk) return "no lead / navmesh";
                bool was = CameraCap.TestOff;
                CameraCap.TestOff = true;
                var hits = new List<string>();
                try
                {
                    for (float x = -F(1); x <= F(1); x += F(2))
                        for (float z = -F(1); z <= F(1); z += F(2))
                        {
                            var q = lead.Position + new Vector3(x, 0, z);
                            float h = walk.GroundHeight(q.X, q.Z, q.Y);
                            float up = session.Camera.EyeGroundAt(q.X, q.Z, h + 16) - h;
                            if (MathF.Abs(h - lead.Position.Y) < 40 && up > 20) hits.Add($"{V(q with { Y = h })} +{up:0}");
                        }
                }
                finally { CameraCap.TestOff = was; }
                return $"{hits.Count} spots: " + string.Join("; ", hits.Take(40));
            }
            case "held":   // held | held on|off | held bed | held cage [open] | held playdead | held out: puts the lead there, or says how it is held
            {
                if (lead is null) return "no lead";
                var w = session.World;
                if (a.Length > 1 && a[1] is "on" or "off") HeldExit.TestOff = a[1] == "off";
                string did = "";
                if (!w.Characters.TryResolveNext(lead.Id, out int slot) || w.Characters.Cold(slot) is not { } cold) return "no slot";
                if (a.Length > 1 && a[1] == "usebed")   // the game's own order: walk to the nearest free bed and lie down
                {
                    var bed = w.Fixtures.All.Where(f => f.Kind == global::Meitou.Simulation.Locks.FixtureKind.Bed && f.Occupant.IsNone).MinBy(f => Vector3.DistanceSquared(f.Position, lead.Position));
                    if (bed is not null) w.Commands.Enqueue(new global::Meitou.Simulation.Locks.UseBedOrder([lead.Id], bed.Id) { Tick = w.Tick });
                    did = $"use bed {bed?.Id} at {(bed is null ? "-" : V(bed.Position))} | ";
                }
                if (a.Length > 1 && a[1] is "bed" or "cage")
                {
                    var kind = a[1] == "bed" ? global::Meitou.Simulation.Locks.FixtureKind.Bed : global::Meitou.Simulation.Locks.FixtureKind.Cage;
                    foreach (var f in w.Fixtures.All.Where(f => f.Kind == kind && f.Occupant.IsNone).OrderBy(f => Vector3.DistanceSquared(f.Position, lead.Position)).Take(20))
                    {
                        if (!(a[1] == "bed" ? w.Fixtures.EnterBed(w, lead.Id, f) : w.Fixtures.Imprison(w, lead.Id, f))) continue;
                        if (a.Length > 2 && f.Lock is { } cageLock) HarmonyLib.AccessTools.Property(cageLock.GetType(), "Locked")?.SetValue(cageLock, false);
                        did = $"put in {f.Id} locked {f.Lock?.EffectivelyLocked} | ";
                        break;
                    }
                    if (did == "") did = $"no free {a[1]} of {w.Fixtures.All.Count(f => f.Kind == kind)} | ";
                }
                if (a.Length > 1 && a[1] == "playdead" && cold.Medical is { } med)
                {
                    HarmonyLib.AccessTools.Property(med.GetType(), "KnockoutOver")?.SetValue(med, true);
                    HarmonyLib.AccessTools.Property(med.GetType(), "PlayingDead")?.SetValue(med, true);
                    did = $"playing dead {med.PlayingDead} | ";
                }
                return $"{did}held {HeldExit.Now} off {HeldExit.TestOff} inSomething {cold.InSomething} down {lead.Down} playingDead {cold.Medical?.PlayingDead} prison {lead.Prison?.Locked.ToString() ?? "-"} at {V(lead.Position)} | {Counters.Prefixed("held.")} {Counters.Prefixed("skip.")}";
            }
            case "where":
                return lead is null ? "no lead" : $"lead {lead.Id.Slot}.{lead.Id.Generation} at {V(lead.Position)} down {lead.Down} counters {Counters.Get("ledge.tumble_started")}";
            default: return "unknown";
        }
    }

    /// <summary>Spots round <paramref name="from"/> with a wall to climb: feet, facing, height, landing; then why the others have none.</summary>
    static string ClimbScan(World world, Vector3 from, float radius, float step, string want, Func<float, float, float?> ground)
    {
        var found = new List<string>();
        var whys = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (float gx = -radius; gx <= radius && found.Count < 10; gx += step)
            for (float gz = -radius; gz <= radius && found.Count < 10; gz += step)
            {
                float x = from.X + gx, z = from.Z + gz;
                if (ground(x, z) is not { } y || !float.IsFinite(y) || MathF.Abs(y - from.Y) > 60) continue;
                var at = new Vector3(x, y, z);
                if (!Driver.OnFloor(world.Walkability, x, z, y)) continue;
                for (int k = 0; k < 8; k++)
                {
                    var dir = new Vector2(MathF.Sin(k * MathF.Tau / 8), MathF.Cos(k * MathF.Tau / 8));
                    if (ClimbSystem.Look(world, at, dir, out string why) is not { } plan) { whys[why] = whys.GetValueOrDefault(why) + 1; continue; }
                    if (want.Length > 0 && want != (plan.Over ? "over" : "onto")) continue;
                    found.Add(string.Create(CultureInfo.InvariantCulture, $" [{at.X:0.0} {at.Y:0.0} {at.Z:0.0} yaw {JumpRules.YawOf(dir.X, dir.Y):0.00} {(plan.Over ? "over" : "onto")} {plan.Height / 10:0.00} m land {plan.Land.X:0.0} {plan.Land.Y:0.0} {plan.Land.Z:0.0}]"));
                    break;
                }
            }
        return "climb spots " + found.Count + string.Concat(found) + " | " + string.Join(" ", whys.Select(w => w.Key + "=" + w.Value));
    }

    #region A server and those who joined it (0.16.0-mp.2)

    /// <summary>The commands of a game that joined a server ("wasd.cmd"): only what a player there can do, sent the way their keys send it.</summary>
    public static void TickJoined(SessionView session, CharacterSnapshot? lead) =>
        Answer("wasd", session.Tick, a => RunJoined(session, lead, a));

    /// <summary>The commands of the world itself ("server.cmd"), for a server without a window: finding a wall, putting someone in front of it.</summary>
    public static void TickServer(World world) => Answer("server", world.Tick, a => RunServer(world, a));

    static void Answer(string name, long tick, Func<string[], string> run)
    {
        if (s_dir is null) return;
        string cmd = Path.Combine(s_dir, name + ".cmd");
        if (!File.Exists(cmd)) return;
        string[] lines;
        try
        {
            lines = File.ReadAllLines(cmd);
            File.Delete(cmd);
        }
        catch (IOException) { return; }   // still being written: the next tick has it
        foreach (var raw in lines)
        {
            var a = raw.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (a.Length == 0) continue;
            string said;
            try { said = run(a); }
            catch (Exception e) { said = "error " + e.GetType().Name + ": " + e.Message; }
            Out($"cmd {tick} {raw.Trim()} -> {said}", name + ".out");
        }
    }

    static string RunJoined(SessionView session, CharacterSnapshot? lead, string[] a)
    {
        float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
        switch (a[0])
        {
            case "on": Driver.On = true; return "on, joined " + session.Joined + ", net " + NetLink.Active;
            case "off": Driver.On = false; Hold = null; return "off";
            case "hold":
                Hold = new Vector2(F(1), F(2)) is var hv && hv != Vector2.Zero ? Vector2.Normalize(hv) : hv;
                HoldUp = a.Length > 3 ? F(3) : 0;
                return "hold " + Hold + " up " + HoldUp;
            case "release": Hold = null; HoldUp = 0; return "released";
            case "jump": s_jump = true; return "jump asked";
            case "board": VehicleDrive.BoardOrLeavePressed = true; return "board / leave asked";
            case "climbset": Driver.Settings.Climb = a.Length > 1 && a[1] == "On" ? "On" : "Off"; return "climb setting " + Driver.Settings.Climb;
            case "where":
                return lead is null ? "no lead" : $"lead {lead.Id.Slot} {lead.Id.Generation} at {V(lead.Position)} yaw {lead.Yaw.ToString("0.00", CultureInfo.InvariantCulture)} down {lead.Down} climbing {session.IsClimbing(lead.Id)}";
            case "vehicle":
                if (a.Length > 1 && Enum.TryParse<VehicleAsk>(a[1], true, out var ask)) VehicleDrive.Asked = ask;
                return $"{VehicleDrive.Mine} | role {VehicleDrive.Role} riding {VehicleDrive.Riding} canboard {VehicleDrive.CanBoard}";
            case "hands":   // hands <vehicle> <x> <y> <z>: a flight steer for a vehicle that may be somebody else's (the server must refuse that)
                session.Enqueue(new VehicleHandsCommand(int.Parse(a[1], CultureInfo.InvariantCulture), new Vector3(F(2), F(3), F(4))) { Tick = session.Tick });
                return "hands sent";
            case "spawnat":   // spawnat <definition> <x> <y> <z> <yaw>: the framework's own spawn order, at a spot instead of the camera's middle
            {
                if (HarmonyLib.AccessTools.TypeByName("VehicleFramework.Vehicles.SpawnVehicle")?.GetConstructor([typeof(string), typeof(Vector3), typeof(float)]) is not { } make) return "no framework";
                var order = (SimCommand)make.Invoke([a[1], new Vector3(F(2), F(3), F(4)), F(5)]);
                order.GetType().GetProperty("Tick")?.SetValue(order, session.Tick);
                session.Enqueue(order);
                return "spawn sent";
            }
            case "climbers": return "climbers " + string.Join(" ", (session.ServerView?.Climbing ?? []).Select(c => $"{c.Id.Slot}.{c.Id.Generation}"));   // whoever climbs, as this game is shown it
            case "counters": return Counters.Prefixed(a.Length > 1 ? a[1] : "climb.");
            case "confirm":   // a new player's character, confirmed as it is: until then the server keeps it out of the world (OfflineProtection.Held)
            {
                const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                if (Driver.Player is not { } player) return "no interface";
                object? editor = player.GetType().GetProperty("CharacterEditor", any)?.GetValue(player) ?? player.GetType().GetField("CharacterEditor", any)?.GetValue(player);
                if (editor is null) return "no editor on this Meitou";
                if (editor.GetType().GetProperty("EditorOpen", any)?.GetValue(editor) is not true)
                {
                    var view = session.CurrentSnapshot?.Viewer;   // no editor without a window yet: its edit (one character) and its end (a squad), sent as CONFIRM would
                    if (view is null || view.Starter.IsNone) return "nothing to confirm";
                    var mine = session.CurrentSnapshot!.Characters.FirstOrDefault(c => c.Id == view.Starter);
                    if (mine is null) return "waiting for the character";
                    session.Enqueue(new global::Meitou.Simulation.Editing.EditCharacter(view.Starter, null, mine.Name, global::Meitou.Simulation.Editing.EditKind.Creation) { Tick = session.Tick });
                    session.Enqueue(new global::Meitou.Simulation.Editing.FinishCreation { Tick = session.Tick });
                    return "creation sent";
                }
                if (editor.GetType().GetMethod("ConfirmEditor", any) is not { } confirm) return "no confirm on this Meitou";
                confirm.Invoke(editor, [true]);
                return "editor confirmed";
            }
            default: return "unknown";
        }
    }

    static string RunServer(World world, string[] a)
    {
        float F(int i) => float.Parse(a[i], CultureInfo.InvariantCulture);
        if (a[0] == "counters") return Counters.Prefixed(a.Length > 1 ? a[1] : "climb.");
        if (a.Length < 3) return "unknown";
        var id = new CharacterId(int.Parse(a[1], CultureInfo.InvariantCulture), int.Parse(a[2], CultureInfo.InvariantCulture));
        if (!world.Characters.TryResolveNext(id, out int slot)) return "gone";
        ref var next = ref world.Characters.Next[slot];
        switch (a[0])
        {
            case "at": return $"at {V(next.Position)} yaw {next.Yaw.ToString("0.00", CultureInfo.InvariantCulture)} ground {world.Walkability.GroundHeight(next.Position.X, next.Position.Z, next.Position.Y).ToString("0.0", CultureInfo.InvariantCulture)} climb {ClimbSystem.Say(world, id)}";
            case "climbscan":   // climbscan <slot> <generation> <radius> <step> [over|onto] [x and z from the character]
            {
                var from = next.Position;
                if (a.Length > 7)
                {
                    from += new Vector3(F(6), 0, F(7));
                    from.Y = world.Walkability.GroundHeight(from.X, from.Z, from.Y);
                    if (!float.IsFinite(from.Y)) return "climb spots 0 | no ground there";
                }
                return ClimbScan(world, from, F(3), F(4), a.Length > 5 ? a[5] : "", (x, z) => world.Walkability.GroundHeight(x, z, from.Y));
            }
            case "open":   // open <slot> <generation> <clear> <reach>: the nearest level ground with nothing in the way for <clear> units round it
            {
                var walk = world.Walkability;
                var from = next.Position;
                float clear = F(3), reach = F(4);
                var tried = new List<(float Far, Vector3 At)>();
                for (float gx = -reach; gx <= reach; gx += 100)
                    for (float gz = -reach; gz <= reach; gz += 100)
                    {
                        float x = from.X + gx, z = from.Z + gz, y = walk.GroundHeight(x, z, from.Y);
                        if (float.IsFinite(y)) tried.Add((gx * gx + gz * gz, new Vector3(x, y, z)));
                    }
                foreach (var (_, at) in tried.OrderBy(t => t.Far))
                {
                    if (!Driver.OnFloor(walk, at.X, at.Z, at.Y)) continue;
                    bool good = true;
                    for (int k = 0; k < 12 && good; k++)
                    {
                        float before = at.Y;
                        for (float r = 25; r <= clear && good; r += 25)
                        {
                            float x = at.X + MathF.Sin(k * MathF.Tau / 12) * r, z = at.Z + MathF.Cos(k * MathF.Tau / 12) * r, y = walk.GroundHeight(x, z, before);
                            good = float.IsFinite(y) && MathF.Abs(y - before) < 5 && walk.IsWalkable(x, z, y) && walk.IsOnSurface(x, z, y);
                            before = y;
                        }
                    }
                    if (good) return "open " + V(at);
                }
                return $"no open ground of {clear} within {reach}";
            }
            case "place":   // place <slot> <generation> <x> <y> <z> <yaw>
                (next.Position, next.Velocity, next.Yaw) = (new Vector3(F(3), F(4), F(5)), Vector3.Zero, F(6));
                global::Meitou.Simulation.Ai.TaskStart.Stand(world.Characters, slot);   // no walk goes on from there
                return "placed";
            default: return "unknown";
        }
    }

    #endregion

    static string V(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:0.0} {v.Y:0.0} {v.Z:0.0}");

    static void Out(string line, string file = "wasd.out")
    {
        try
        {
            File.AppendAllText(Path.Combine(s_dir!, file), line + Environment.NewLine);
        }
        catch (IOException)
        {
            // the harness reads the file; a clash drops one line
        }
    }
}
