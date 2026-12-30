// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The game controller (docs/controller-design.md). Read straight from GLFW (Meitou's own glfw3.dll through its Silk.NET.GLFW), once a control
// tick on the game's main thread, where Meitou made its window: Meitou pumps window events only (GameLoop: DoEvents), so Silk's gamepad objects
// are never updated; glfwGetGamepadState reads the pad now. GLFW maps every pad it knows (Xbox, PlayStation, Switch Pro...) by position onto one
// Xbox-style layout, so the buttons below are positions: South = bottom face button (Xbox A, Switch B).
using System.Diagnostics;
using System.Numerics;
using Silk.NET.GLFW;

namespace PZA.WASDControl.Meitou;

/// <summary>GLFW's gamepad buttons, in its order (GLFW_GAMEPAD_BUTTON_*), named by position.</summary>
public enum PadButton
{
    South, East, West, North, LeftBumper, RightBumper, View, Menu, Guide, LeftStick, RightStick, DPadUp, DPadRight, DPadDown, DPadLeft,
    LeftTrigger, RightTrigger,   // not GLFW buttons: the triggers past half way (axes 4 and 5)
}

/// <summary>One reading of a pad: sticks with the dead zone applied (y up), triggers 0..1, buttons as bits of PadButton.</summary>
public readonly record struct PadState(bool Connected, Vector2 Left, Vector2 Right, float LeftTrigger, float RightTrigger, uint Buttons)
{
    public bool Down(PadButton b) => (Buttons & (1u << (int)b)) != 0;

    public static PadState None => new(false, Vector2.Zero, Vector2.Zero, 0, 0, 0);
}

public static class Pad
{
    /// <summary>A stick inside this radius reads as centred; outside it the reading is rescaled to start at 0 (no jump at the edge).</summary>
    public const float DeadZone = 0.2f;
    /// <summary>A trigger counts as pressed past this (0..1).</summary>
    public const float TriggerPress = 0.5f;
    /// <summary>Seconds between searches for a pad while none is connected (a search asks GLFW about all 16 slots).</summary>
    public const double SearchGapSeconds = 1;

    /// <summary>Seconds a newly found pad gets to read idle once before the next candidate is tried.</summary>
    public const double ArmTimeoutSeconds = 3;

    static Glfw? s_glfw;
    static bool s_mappingsLoaded;
    static int s_slot = -1;
    static long s_lastSearch;
    static long s_slotSince;
    static uint s_previous;
    static string s_name = "";
    static PadGate s_gate = new();
    static bool s_neverIdleLogged;
    /// <summary>The mod's folder, for an optional user-supplied gamecontrollerdb.txt next to the DLL.</summary>
    public static string ModFolder = "";
    /// <summary>Slots dropped this session (noise, or on Steam's ignore list), until the pad is unplugged.</summary>
    static readonly HashSet<int> s_dropped = [];
    /// <summary>Slots that timed out waiting for idle while another pad was present (deprioritised, never permanently blacklisted).</summary>
    static readonly HashSet<int> s_busy = [];
    /// <summary>Unmapped joystick GUIDs already logged this session (once per GUID).</summary>
    static readonly HashSet<string> s_unmappedLogged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Extra SDL_GameControllerDB (zlib licence) mappings fed to GLFW on startup for controllers newer than Meitou's bundled GLFW database.
    /// Players can also add mappings via the SDL_GAMECONTROLLERCONFIG environment variable or a gamecontrollerdb.txt file in the mod folder.
    /// </summary>
    public static readonly string[] BuiltInMappings =
    [
        // 8BitDo Ultimate 2 Wireless (USB dongle, 2dc8:310b) on Linux (issue #1, SDL_GameControllerDB).
        "03000000c82d00000b31000014010000,8BitDo Ultimate 2,a:b0,b:b1,back:b6,dpdown:h0.4,dpleft:h0.8,dpright:h0.2,dpup:h0.1,guide:b8,leftshoulder:b4,leftstick:b9,lefttrigger:a2,leftx:a0,lefty:a1,rightshoulder:b5,rightstick:b10,righttrigger:a5,rightx:a3,righty:a4,start:b7,x:b2,y:b3,platform:Linux,",
    ];

    /// <summary>The buttons that went down this reading (edges), as bits of PadButton.</summary>
    public static uint Pressed { get; private set; }

    /// <summary>The buttons that went up this reading (edges), as bits of PadButton.</summary>
    public static uint Released { get; private set; }

    /// <summary>The last reading (Read).</summary>
    public static PadState Last { get; private set; } = PadState.None;

    /// <summary>The pad now, once it has proved itself (PadGate), or None; also updates <see cref="Pressed"/>.</summary>
    public static PadState Read() => Feed(TestHook.FakePad() ?? ReadRaw());   // headless tests drive a fake pad (TestHook "pad ...")

    /// <summary>Takes one reading as if it came from the pad: edges against the previous one (Read; the fuzzer feeds made-up readings).</summary>
    internal static PadState Feed(PadState state)
    {
        Last = state;
        Pressed = state.Buttons & ~s_previous;
        Released = s_previous & ~state.Buttons;
        // every button that arrives, by name (play test 2026-11-20: "L3 no longer seems to put me into Sneak mode"; the log had no L3 press
        // at all), so the log shows whether a button reaches the mod before any rule looks at it
        for (int b = 0; Pressed != 0 && b < 32; b++)
            if ((Pressed & (1u << b)) != 0 && Enum.IsDefined(typeof(PadButton), b)) Counters.Add("pad.btn." + (PadButton)b);
        s_previous = state.Buttons;
        return state;
    }

    public static bool WasPressed(PadButton b) => (Pressed & (1u << (int)b)) != 0;

    public static bool WasReleased(PadButton b) => (Released & (1u << (int)b)) != 0;

    static PadState ReadRaw()
    {
        var glfw = s_glfw ??= Glfw.GetApi();
        if (!s_mappingsLoaded)
        {
            s_mappingsLoaded = true;
            LoadMappings(glfw);
        }
        ForgetUnplugged(glfw);
        if (s_slot < 0 && !Search(glfw)) return PadState.None;

        if (!TryState(glfw, s_slot, out var raw))
        {
            Log.Line(Strings.Format("log.pad_lost", s_name));
            Counters.Add("pad.lost");
            s_slot = -1;
            return PadState.None;
        }

        double now = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var used = s_gate.Feed(raw, now);
        if (s_gate.JustMasked != 0 && !s_gate.Noisy)
        {
            string names = Names(s_gate.JustMasked);
            Log.Line(Strings.Format("log.pad_masked", s_name, s_slot, names)
                + $" [masked 0x{s_gate.Masked:X}; raw btn=0x{raw.Buttons:X} L=({raw.Left.X:0.00},{raw.Left.Y:0.00}) R=({raw.Right.X:0.00},{raw.Right.Y:0.00}) LT={raw.LeftTrigger:0.00} RT={raw.RightTrigger:0.00}]");
            Counters.Add("pad.masked_noise");
            for (uint m = s_gate.JustMasked; m != 0; m &= m - 1) Counters.Add("pad.masked." + Name(System.Numerics.BitOperations.TrailingZeroCount(m)));
            if (!s_maskNoticeShown) Driver.ShowNotice(Strings.Format("notice.pad_masked", names));   // on screen once a pad; the log has every one
            s_maskNoticeShown = true;
            WarnSteamDesktop();
        }
        if (s_gate.JustUnmasked != 0)
        {
            // a masked button quiet again for PadGate.QuietToUnmask (2026-12-13: the mask only ever grew, 0x9 -> 0x83F, until little was left)
            Log.Line(Strings.Format("log.pad_unmasked", s_name, Names(s_gate.JustUnmasked), PadGate.QuietToUnmask) + $" [masked 0x{s_gate.Masked:X}]");
            for (uint m = s_gate.JustUnmasked; m != 0; m &= m - 1) Counters.Add("pad.unmasked." + Name(System.Numerics.BitOperations.TrailingZeroCount(m)));
        }
        if (s_gate.Noisy)
        {
            Log.Line($"WASD Control: controller noise, last masked set: {Names(s_gate.Masked)} [raw btn=0x{raw.Buttons:X}]");
            Drop("log.pad_noise", "pad.dropped_noise");
            Driver.ShowNotice(Strings.Format("notice.pad_dropped", s_name));
        }
        else if (!s_gate.Armed && s_gate.ActiveSeconds > ArmTimeoutSeconds)
        {
            if (!s_neverIdleLogged)
            {
                s_neverIdleLogged = true;
                Log.Line(Strings.Format("log.pad_never_idle", s_name, s_slot) + $" [btn=0x{raw.Buttons:X} L=({raw.Left.X:0.00},{raw.Left.Y:0.00}) R=({raw.Right.X:0.00},{raw.Right.Y:0.00})]");
                Counters.Add("pad.wait_never_idle");
                // on screen too (2026-12-13: "my controller is being completely ignored, why is that": the reason was in the log only)
                Driver.ShowNotice(Strings.Format("notice.pad_never_idle", s_name, NotIdle(raw with { Buttons = raw.Buttons & ~s_gate.Masked })));
                WarnSteamDesktop();
            }
            if (HasOtherCandidate(glfw, s_slot))
            {
                s_busy.Add(s_slot);
                s_slot = -1;
            }
        }
        else if (s_gate.JustArmed)
        {
            s_busy.Remove(s_slot);
            s_neverIdleLogged = false;
            Log.Line(Strings.Format("log.pad_ready", s_name));
            Counters.Add("pad.armed");
        }
        return used;
    }

    static bool s_steamWarned;
    /// <summary>The masked-buttons line went on screen for this pad (the next ones go to the log only).</summary>
    static bool s_maskNoticeShown;

    /// <summary>What keeps a reading from idle, in words: the buttons down and the sticks off centre (with where they rest).</summary>
    public static string NotIdle(PadState s)
    {
        var parts = new List<string>();
        if (s.Buttons != 0) parts.Add(Names(s.Buttons) + " down");
        if (s.Left != Vector2.Zero) parts.Add($"left stick at ({s.Left.X:0.00}, {s.Left.Y:0.00})");
        if (s.Right != Vector2.Zero) parts.Add($"right stick at ({s.Right.X:0.00}, {s.Right.Y:0.00})");
        return parts.Count == 0 ? "nothing" : string.Join(", ", parts);
    }

    /// <summary>
    /// Play test 2026-12-13 (Meitou started straight from its exe, Steam running, a Switch Pro controller plugged in: "WASD seemingly lost its
    /// cross hair entirely and I can't WASD?"): the pad never read idle, so the mod used none of it, yet a burst of presses was followed by
    /// ~25 s in which neither W A S D nor the mouse reached the game. Steam's Switch support was on: for a game Steam did not start, Steam's
    /// desktop layout turns the pad into keys and mouse clicks for whatever window is in front, and its handshake is what GLFW misreads as
    /// buttons pressing by themselves. Said once a session, in the log and on screen, when such a pad shows the symptom.
    /// </summary>
    static void WarnSteamDesktop()
    {
        if (s_steamWarned) return;

        bool steam;
        try { steam = Process.GetProcessesByName("steam").Length > 0; }
        catch { steam = false; }
        if (!SteamDesktop(steam, Environment.GetEnvironmentVariable("SDL_GAMECONTROLLER_IGNORE_DEVICES"))) return;

        s_steamWarned = true;
        Log.Line(Strings.Format("log.pad_steam_desktop", s_name));
        Counters.Add("pad.steam_desktop");
        Driver.ShowNotice(Strings.Get("notice.pad_steam_desktop"));
    }

    /// <summary>Steam runs but did not start the game (Steam sets SDL_GAMECONTROLLER_IGNORE_DEVICES for the games it starts): its desktop
    /// controller layout, not Steam Input for the game, has the pad.</summary>
    public static bool SteamDesktop(bool steamRunning, string? ignoreList) => steamRunning && string.IsNullOrWhiteSpace(ignoreList);

    static string Name(int bit) => Enum.IsDefined(typeof(PadButton), bit) ? ((PadButton)bit).ToString() : "button " + bit;

    /// <summary>The buttons of a PadButton bit set by name, comma separated.</summary>
    public static string Names(uint bits)
    {
        var list = new List<string>();
        for (uint m = bits; m != 0; m &= m - 1) list.Add(Name(System.Numerics.BitOperations.TrailingZeroCount(m)));
        return string.Join(", ", list);
    }

    static bool HasOtherCandidate(Glfw glfw, int current)
    {
        for (int jid = 0; jid <= 15; jid++)
            if (jid != current && !s_dropped.Contains(jid) && !s_busy.Contains(jid) && glfw.JoystickPresent(jid) && glfw.JoystickIsGamepad(jid))
                return true;
        return false;
    }

    /// <summary>Drops the pad in use (logged once, with why) and searches the others from the next second.</summary>
    static void Drop(string line, string counter)
    {
        Log.Line(Strings.Format(line, s_name, s_slot));
        Counters.Add(counter);
        s_dropped.Add(s_slot);
        s_busy.Remove(s_slot);
        s_slot = -1;
    }

    /// <summary>A dropped slot whose pad was unplugged may hold another pad later: it gets a fresh chance.</summary>
    static void ForgetUnplugged(Glfw glfw)
    {
        if (s_dropped.Count > 0) s_dropped.RemoveWhere(jid => !glfw.JoystickPresent(jid));
        if (s_busy.Count > 0) s_busy.RemoveWhere(jid => !glfw.JoystickPresent(jid));
    }

    static unsafe bool TryState(Glfw glfw, int jid, out PadState state)
    {
        state = PadState.None;
        if (!glfw.GetGamepadState(jid, out GamepadState raw)) return false;

        uint buttons = 0;
        for (int i = 0; i < 15; i++)
        {
            if (raw.Buttons[i] != 0) buttons |= 1u << i;
        }

        float lt = (raw.Axes[4] + 1) / 2, rt = (raw.Axes[5] + 1) / 2;   // GLFW triggers rest at -1
        if (lt > TriggerPress) buttons |= 1u << (int)PadButton.LeftTrigger;
        if (rt > TriggerPress) buttons |= 1u << (int)PadButton.RightTrigger;

        // GLFW's stick y is down-positive; ours is up-positive (push forward = +y).
        var left = Shape(new Vector2(raw.Axes[0], -raw.Axes[1]));
        var right = Shape(new Vector2(raw.Axes[2], -raw.Axes[3]));
        state = new PadState(true, left, right, lt, rt, buttons);
        return true;
    }

    /// <summary>The first slot GLFW maps as a gamepad that is not dropped and not on Steam's ignore list; searched at most once a second.</summary>
    static bool Search(Glfw glfw)
    {
        if (Stopwatch.GetElapsedTime(s_lastSearch).TotalSeconds < SearchGapSeconds) return false;

        s_lastSearch = Stopwatch.GetTimestamp();
        var ignored = SteamIgnored(Environment.GetEnvironmentVariable("SDL_GAMECONTROLLER_IGNORE_DEVICES"));
        for (int pass = 0; pass < 2; pass++)
        {
            for (int jid = 0; jid <= 15; jid++)
            {
                if (s_dropped.Contains(jid) || (pass == 0 && s_busy.Contains(jid)) || !glfw.JoystickPresent(jid)) continue;
                if (!glfw.JoystickIsGamepad(jid))
                {
                    if (pass == 0)
                    {
                        string guid = glfw.GetJoystickGUID(jid) ?? "";
                        string key = guid.Length > 0 ? guid : "slot:" + jid;
                        if (s_unmappedLogged.Add(key))
                        {
                            string jname = glfw.GetJoystickName(jid) ?? "?";
                            Log.Line($"WASD Control: joystick '{jname}' (slot {jid}, guid {guid}) has no GLFW gamepad mapping; set SDL_GAMECONTROLLERCONFIG or place gamecontrollerdb.txt in the mod folder.");
                            Counters.Add("pad.unmapped");
                        }
                    }
                    continue;
                }

                string name = glfw.GetGamepadName(jid) ?? "?";
                if (UsbIds(glfw.GetJoystickGUID(jid)) is { } ids && ignored.Contains(ids))
                {
                    Log.Line(Strings.Format("log.pad_steam_ignored", name, jid));
                    Counters.Add("pad.steam_ignored");
                    s_dropped.Add(jid);
                    continue;
                }

                (s_slot, s_name, s_gate, s_slotSince, s_neverIdleLogged, s_maskNoticeShown) = (jid, name, new PadGate(), Stopwatch.GetTimestamp(), false, false);
                Counters.Add("pad.found");
                Log.Line(Strings.Format("log.pad_found", name, jid));
                return true;
            }
            if (s_busy.Count == 0) break;
            s_busy.Clear();
        }

        Counters.Add("pad.search_none");
        return false;
    }

    /// <summary>
    /// The pads Steam Input took over (it shows the game a clean virtual pad instead): Steam sets SDL_GAMECONTROLLER_IGNORE_DEVICES for the
    /// games it starts, "0xVVVV/0xPPPP" pairs, comma-separated. GLFW does not read it, so the mod does.
    /// </summary>
    public static HashSet<(int Vid, int Pid)> SteamIgnored(string? list)
    {
        var set = new HashSet<(int, int)>();
        if (string.IsNullOrWhiteSpace(list)) return set;

        foreach (string pair in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = pair.Split('/');
            if (parts.Length == 2 && Hex(parts[0]) is { } vid && Hex(parts[1]) is { } pid) set.Add((vid, pid));
        }
        return set;
    }

    /// <summary>USB vendor and product from GLFW's SDL-style joystick GUID (little-endian 16-bit words at bytes 4 and 8); null when not USB-shaped.</summary>
    public static (int Vid, int Pid)? UsbIds(string? guid)
    {
        if (guid is null || guid.Length != 32) return null;

        int? vid = Hex(guid.Substring(10, 2) + guid.Substring(8, 2));
        int? pid = Hex(guid.Substring(18, 2) + guid.Substring(16, 2));
        return vid is { } v && pid is { } p && v != 0 ? (v, p) : null;
    }

    static int? Hex(string text)
    {
        string t = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
        return int.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out int v) ? v : null;
    }

    /// <summary>Combines built-in, SDL_GAMECONTROLLERCONFIG and gamecontrollerdb.txt mapping lines (pure: check and fuzzer).</summary>
    public static string CollectMappings(string? envConfig, string? dbFileText, out int count)
    {
        var lines = new List<string>();
        static void AddLines(List<string> dst, string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                dst.Add(line);
            }
        }
        foreach (string builtIn in BuiltInMappings) AddLines(lines, builtIn);
        AddLines(lines, envConfig);
        AddLines(lines, dbFileText);
        count = lines.Count;
        return count == 0 ? "" : string.Join("\n", lines) + "\n";
    }

    static void LoadMappings(Glfw glfw)
    {
        try
        {
            string? env = Environment.GetEnvironmentVariable("SDL_GAMECONTROLLERCONFIG");
            string? db = null;
            string dbPath = string.IsNullOrEmpty(ModFolder) ? "" : Path.Combine(ModFolder, "gamecontrollerdb.txt");
            if (dbPath.Length > 0 && File.Exists(dbPath))
            {
                try { db = File.ReadAllText(dbPath); }
                catch (Exception e) { Log.Exception("pad gamecontrollerdb.txt", e); }
            }
            string combined = CollectMappings(env, db, out int count);
            if (count == 0) return;
            bool ok = glfw.UpdateGamepadMappings(combined);
            var sources = new List<string> { "built-in" };
            if (!string.IsNullOrWhiteSpace(env)) sources.Add("SDL_GAMECONTROLLERCONFIG");
            if (!string.IsNullOrWhiteSpace(db)) sources.Add("gamecontrollerdb.txt");
            Log.Line($"WASD Control: loaded {count} gamepad mapping(s) ({string.Join(" + ", sources)}): {(ok ? "ok" : "rejected by GLFW")}");
            Counters.Add(ok ? "pad.mappings_loaded" : "pad.mappings_failed");
        }
        catch (Exception e)
        {
            Log.Exception("pad mappings", e);
        }
    }

    /// <summary>The dead zone, then the rest rescaled to 0..1 and capped at length 1 (a square stick's corners read over 1).</summary>
    public static Vector2 Shape(Vector2 v)
    {
        float len = v.Length();
        if (len <= DeadZone) return Vector2.Zero;

        float scaled = MathF.Min((len - DeadZone) / (1 - DeadZone), 1);
        return v / len * scaled;
    }
}

/// <summary>
/// Whether a pad's readings can be trusted. A pad is used only after it has read idle (no buttons, sticks centred) for half a second. When its
/// buttons go down more than MaxEdgesPerSecond times a second, the buttons doing it (ChatterEdges or more in that second) are masked off and the
/// rest of the pad stays in use; only a pad with more than MaxMasked such buttons is dropped (Noisy). The Switch Pro controller over USB without
/// Nintendo's handshake (no Steam Input) streams a running timer GLFW reads as buttons (play test 2026-11-16: stop ~8/s, previous member ~7/s,
/// view ~7/s, untouched); 2026-12-13 the user, Meitou started without Steam: "the pad doesn't seem to be working at all" (the whole pad was
/// dropped for those three buttons).
/// </summary>
public sealed class PadGate
{
    public const double IdleToArm = 0.5;
    public const int MaxEdgesPerSecond = 12;
    /// <summary>Edges in the last second that mark one button as chattering once the pad as a whole is over MaxEdgesPerSecond.</summary>
    public const int ChatterEdges = 3;
    /// <summary>Seconds a masked button must stay quiet (up, no press of its own) before it is used again.</summary>
    public const double QuietToUnmask = 5;
    /// <summary>More masked buttons than this: the pad is dropped (Noisy) as before.</summary>
    public const int MaxMasked = 8;

    readonly Queue<(double At, int Bit)> _edges = new();
    /// <summary>The buttons masked off as chattering (bits of PadButton); each used again once quiet for QuietToUnmask seconds.</summary>
    public uint Masked { get; private set; }
    /// <summary>The buttons masked by the last Feed (for the log and the on-screen line).</summary>
    public uint JustMasked { get; private set; }
    /// <summary>The buttons let back in by the last Feed (quiet again).</summary>
    public uint JustUnmasked { get; private set; }
    /// <summary>When each button last went down in the raw reading, masked or not (seconds; -inf: never).</summary>
    readonly double[] _rawDown = Enumerable.Repeat(double.NegativeInfinity, 32).ToArray();
    uint _rawPrevious;
    uint _previous;
    double _lastFeed = -1;
    double _idleTime;

    public bool Armed { get; private set; }
    public bool Noisy { get; private set; }
    /// <summary>Armed by the last Feed.</summary>
    public bool JustArmed { get; private set; }
    /// <summary>Elapsed active tick seconds while waiting to arm (each Feed clamped to 0.1 s so a world-load hitch never triggers timeout).</summary>
    public double ActiveSeconds { get; private set; }

    /// <summary>One reading at <paramref name="now"/> seconds; returns it when the pad is trusted, else None.</summary>
    public PadState Feed(PadState s, double now)
    {
        (JustArmed, JustMasked, JustUnmasked) = (false, 0, 0);
        double dt = _lastFeed < 0 ? 0 : Math.Clamp(now - _lastFeed, 0, 0.1);
        _lastFeed = now;
        for (uint e = s.Buttons & ~_rawPrevious; e != 0; e &= e - 1) _rawDown[System.Numerics.BitOperations.TrailingZeroCount(e)] = now;
        _rawPrevious = s.Buttons;
        // a masked button up and quiet for QuietToUnmask is used again (2026-12-13: a mask that only grew left little of the pad)
        for (uint m = Masked & ~s.Buttons; m != 0; m &= m - 1)
        {
            int b = System.Numerics.BitOperations.TrailingZeroCount(m);
            if (now - _rawDown[b] >= QuietToUnmask) JustUnmasked |= 1u << b;
        }
        Masked &= ~JustUnmasked;
        uint buttons = s.Buttons & ~Masked;
        uint edges = buttons & ~_previous;
        _previous = buttons;
        if (Noisy) return PadState.None;

        for (uint e = edges; e != 0; e &= e - 1) _edges.Enqueue((now, System.Numerics.BitOperations.TrailingZeroCount(e)));
        while (_edges.Count > 0 && now - _edges.Peek().At > 1) _edges.Dequeue();
        if (_edges.Count > MaxEdgesPerSecond)
        {
            var perBit = new int[32];
            foreach (var (_, bit) in _edges) perBit[bit]++;
            uint chatter = 0;
            for (int b = 0; b < 32; b++)
                if (perBit[b] >= ChatterEdges) chatter |= 1u << b;
            if (chatter == 0) chatter = 1u << Array.IndexOf(perBit, perBit.Max());   // spread thin: the busiest one goes first
            Masked |= chatter;
            JustMasked = chatter;
            _edges.Clear();
            buttons &= ~chatter;
            _previous &= ~chatter;
            if (System.Numerics.BitOperations.PopCount(Masked) > MaxMasked)
            {
                (Noisy, Armed) = (true, false);
                return PadState.None;
            }
            if (Armed) _idleTime = 0;
        }
        s = s with { Buttons = buttons };

        if (Armed) return s;

        ActiveSeconds += dt;
        bool idle = s.Buttons == 0 && s.Left == Vector2.Zero && s.Right == Vector2.Zero;
        if (!idle) _idleTime = 0;
        else
        {
            _idleTime += dt;
            if (_idleTime >= IdleToArm) (Armed, JustArmed) = (true, true);
        }
        return PadState.None;
    }
}
