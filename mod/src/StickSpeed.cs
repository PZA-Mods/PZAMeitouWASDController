// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Walk, jog or run by how far the left stick is pushed (user, 2026-11-17: "Can walk/run speed be controlled by how much tilt is on the L3
// joystick?", then "does it have jog too? ... Does that free up ZR"). Meitou keeps a speed mode per character (SpeedMode: walk, run = the
// HUD's jog, capped at RunCap; free = full run; group = squad pace; CharacterSnapshot.RunSpeed), stepped by a RunSpeedCommand. While the
// stick steers:
// - a light push walks, a medium push jogs, a full push runs (thresholds with a margin either side, so the edge does not flicker);
// - squad pace on (the squad dial's bottom slice, or X): the full push is squad pace (everyone at the slowest), lighter pushes walk / jog the
//   steered character alone; letting go forms squad pace again for the whole squad (0.9.17);
// - let go, the speed the character had before the stick took over is put back (or one the player set meanwhile, with X).
// Only the controlled character is stepped (the command names it). W A S D on the keyboard are all-or-nothing and keep the chosen speed.
// ZR no longer steps the speed: it is free (0.9.8).
// The put-back always happens (2026-12-04, the user: "it NEVER runs full speed it seems stuck at the JOG speed ... When I disable it ... STILL
// only run at a jog pace"): before, it was skipped when the control moved to another character, when WASD Control was turned off (V) with the
// stick still pushed, or when the steered character went down, was flown, glided or put in a bed; the character kept the stick's walk or jog,
// the save kept it, and the next take-over took that jog for the chosen speed. Now the character is found by its id in the snapshot and put
// back in every one of those cases (Off, and a take-over of another character); only one the game no longer has is lost (speed.restore_lost).
using Meitou.Game.Host;
using Meitou.Simulation;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace PZA.WASDControl.Meitou;

public static class StickSpeed
{
    /// <summary>The zone edges (push 0..1 after the dead zone): walk below JogAt, jog below RunAt, run above; each edge has Margin either side.</summary>
    public const float JogAt = 0.40f, RunAt = 0.78f, Margin = 0.05f;
    /// <summary>A sent change is waited for this many ticks before it is sent again (the snapshot shows it a tick or two later).</summary>
    public const int Settle = 8;

    /// <summary>One speed change to send: <paramref name="Id"/> from <paramref name="From"/> to <paramref name="To"/>.</summary>
    public readonly record struct Change(CharacterId Id, byte From, byte To);

    /// <summary>
    /// The stick's speed rule with no game attached (pure: the game's wrapper below, the check and the fuzzer). Each call appends the changes
    /// to send and the counters to add; <c>modeOf</c> gives a character's mode now, null for one the game no longer has.
    /// </summary>
    public sealed class Machine
    {
        byte? _sent;
        long _sentTick;

        /// <summary>The character whose speed the stick set (null: none, nothing to put back).</summary>
        public CharacterId? Who { get; private set; }
        /// <summary>The speed to put back when the stick lets go of <see cref="Who"/>.</summary>
        public byte Chosen { get; private set; }
        /// <summary>The stick's zone now (0 walk, 1 jog, 2 run; -1 none).</summary>
        public int ZoneNow { get; private set; } = -1;

        /// <summary>One control tick with a steerable character <paramref name="lead"/> in <paramref name="leadMode"/>; <paramref name="tilt"/>
        /// is the stick's push while it steers, else 0.</summary>
        public void Tick(long tick, CharacterId lead, byte leadMode, float tilt, bool stickWalk, Func<CharacterId, byte?> modeOf,
            List<Change> sends, List<string> counters, bool jogCap = false, bool keys = false)
        {
            if (!stickWalk || !(tilt > 0) || !float.IsFinite(tilt))
            {
                Release(lead, leadMode, modeOf, sends, counters);
                return;
            }
            bool settled = _sent is null || tick - _sentTick >= Settle;

            if (Who != lead)
            {
                // the stick takes over (or the control moved): the one it held before gets its speed back, the speed now is the one to put back
                Release(lead, leadMode, modeOf, sends, counters);
                Who = lead;
                Chosen = leadMode;
                ZoneNow = -1;
                _sent = null;
                settled = true;
            }
            else if (settled && _sent is { } sent && leadMode != sent)
            {
                // changed by the player meanwhile (X / the HUD arrows / the dial's squad pace): the one to put back, and squad pace is left alone
                Chosen = leadMode;
                _sent = leadMode;
                counters.Add("speed.player_changed");
                return;
            }

            // Squad pace on (user, 2026-11-17: "Is there a way to handle that better"): the full push is squad pace itself, lighter pushes walk / jog.
            byte top = Chosen == SpeedMode.Group ? SpeedMode.Group : SpeedMode.Free;
            ZoneNow = Zone(tilt, ZoneNow);
            // the keys (strafe's jog cap with W A S D, 2026-12-06): no zone, the chosen speed itself; a strafe caps a full run at jog
            byte want = keys ? Chosen : ModeOf(ZoneNow, top);
            if (jogCap && want == SpeedMode.Free)
            {
                want = SpeedMode.Run;
                counters.Add("speed.strafe_cap");
            }
            if (!settled || leadMode == want) { _sent ??= leadMode; return; }

            if (Step(leadMode, want) == 0) return;
            sends.Add(new Change(lead, leadMode, want));
            _sent = want;
            _sentTick = tick;
            counters.Add(ZoneNow switch { 0 => "speed.walk", 1 => "speed.jog", _ => "speed.run" });
        }

        /// <summary>WASD Control off, no steerable character, or the stick setting off: the held character gets its speed back.</summary>
        public void Off(Func<CharacterId, byte?> modeOf, List<Change> sends, List<string> counters) =>
            Release(null, 0, modeOf, sends, counters);

        /// <summary>A new world: every id of the old one goes, nothing is sent (an old id can name another character here).</summary>
        public void Forget()
        {
            Who = null;
            _sent = null;
            ZoneNow = -1;
        }

        void Release(CharacterId? seen, byte seenMode, Func<CharacterId, byte?> modeOf, List<Change> sends, List<string> counters)
        {
            if (Who is not { } id) return;

            byte? now = seen == id ? seenMode : modeOf(id);
            if (now is not { } mode) counters.Add("speed.restore_lost");
            else if (RestoreWanted(mode, Chosen, _sent))   // ours only: a speed the player set meanwhile stays
            {
                sends.Add(new Change(id, mode, Chosen));
                counters.Add(seen == id ? "speed.restored" : "speed.restored_away");
            }
            Who = null;
            _sent = null;
            ZoneNow = -1;
        }
    }

    /// <summary>Whether the speed is put back: the character is still in the speed the stick last sent and that is not the chosen one (pure).</summary>
    public static bool RestoreWanted(byte now, byte chosen, byte? sent) => sent is { } ours && now == ours && now != chosen;

    /// <summary>The zone a push of <paramref name="tilt"/> is in (0 walk, 1 jog, 2 run), keeping <paramref name="previous"/> within the margins.</summary>
    public static int Zone(float tilt, int previous)
    {
        int raw = tilt < JogAt ? 0 : tilt < RunAt ? 1 : 2;
        if (previous < 0 || raw == previous) return raw;
        // stay in the previous zone until the push is past the edge by the margin
        float edge = Math.Max(raw, previous) == 1 ? JogAt : RunAt;
        if (Math.Abs(raw - previous) == 1 && Math.Abs(tilt - edge) < Margin) return previous;
        return raw;
    }

    /// <summary>The mode a zone wants: walk, jog (SpeedMode.Run), and for the full push <paramref name="top"/> (run = Free, or squad pace = Group).</summary>
    public static byte ModeOf(int zone, byte top = SpeedMode.Free) => zone switch { 0 => SpeedMode.Walk, 1 => SpeedMode.Run, _ => top };

    /// <summary>The RunSpeedCommand step that turns <paramref name="from"/> into <paramref name="to"/> (modes wrap, SpeedMode.Count).</summary>
    public static int Step(byte from, byte to) => ((to - from) % SpeedMode.Count + SpeedMode.Count) % SpeedMode.Count;

    static Machine s_machine = new();
    static readonly List<Change> s_sends = [];
    static readonly List<string> s_counters = [];

    /// <summary>Each control tick (after the pad): <paramref name="tilt"/> is the stick's push while it steers, else 0; <paramref
    /// name="jogCap"/>: a strafe holds (StrafeHost), so a full run is capped at jog; with the keys (or the stick setting off) the machine then
    /// holds the chosen speed itself, capped, and puts it back when the strafe ends.</summary>
    public static void Tick(WorldSession session, CharacterSnapshot lead, float tilt, bool jogCap = false, bool padSteering = false) =>
        Tick(SessionView.Of(session)!, lead, tilt, jogCap, padSteering);

    public static void Tick(SessionView session, CharacterSnapshot lead, float tilt, bool jogCap = false, bool padSteering = false)
    {
        int was = s_machine.ZoneNow;
        bool keys = jogCap && (!padSteering || !Driver.Settings.StickWalk || !(tilt > 0));
        s_machine.Tick(session.Tick, lead.Id, lead.RunSpeed, keys ? 1 : tilt, keys || Driver.Settings.StickWalk, id => ModeNow(session, id),
            s_sends, s_counters, jogCap, keys);
        if (!keys && s_machine.Who == lead.Id && s_machine.ZoneNow >= 0) Trace(tilt, was, lead.RunSpeed);
        Flush(session);
    }

    /// <summary>WASD Control off or no steerable character (Driver.OnTick): the character the stick last set gets its speed back.</summary>
    public static void Off(WorldSession session) => Off(SessionView.Of(session)!);

    public static void Off(SessionView session)
    {
        if (s_machine.Who is null) return;
        s_machine.Off(id => ModeNow(session, id), s_sends, s_counters);
        Flush(session);
    }

    /// <summary>A new world (Driver.NewWorld): nothing of the old one is kept or sent.</summary>
    public static void Forget() => s_machine = new Machine();

    /// <summary>The mode of the player's character <paramref name="id"/> now, null when the game no longer has it as the player's.</summary>
    static byte? ModeNow(SessionView session, CharacterId id)
    {
        if (session.CurrentSnapshot is not { } snap) return null;
        foreach (var c in snap.Characters)
            if (c.Id == id) return c.IsPlayer ? c.RunSpeed : null;
        return null;
    }

    static long s_sentAt = long.MinValue / 2;

    /// <summary>Whether the stick sent a speed change in the last few ticks (the speed probe's "changed by").</summary>
    public static bool SentLately(long tick) => tick - s_sentAt <= Settle;

    static void Flush(SessionView session)
    {
        foreach (var c in s_sends)
        {
            int step = Step(c.From, c.To);
            if (step != 0) session.Enqueue(new RunSpeedCommand(Targets(c.Id, c.To), step) { Tick = session.Tick });
            if (step != 0) s_sentAt = session.Tick;
        }
        foreach (var name in s_counters) Counters.Add(name);
        s_sends.Clear();
        s_counters.Clear();
    }

    static long s_traceAt;

    /// <summary>
    /// Calibration trace (play test 2026-11-17: "the walk / jog / run is not calibrated correctly anymore"): the stick's push and the zone in
    /// the log, at every zone change and every 5 s (twice a second until 0.15.0) while the stick steers, so the thresholds can be set from the player's own pushes.
    /// </summary>
    static void Trace(float tilt, int was, byte mode)
    {
        long now = Environment.TickCount64;
        int zoneNow = s_machine.ZoneNow;
        if (zoneNow == was && now - s_traceAt < 5000) return;

        s_traceAt = now;
        string zone = zoneNow switch { 0 => "walk", 1 => "jog", _ => "run" };
        Log.Line(FormattableString.Invariant($"WASD stick speed: push {tilt:0.00} -> {zone}{(zoneNow != was ? " (changed)" : "")}; mode now {mode}; edges walk<{JogAt:0.00} jog<{RunAt:0.00} run"));
    }

    /// <summary>
    /// Who a speed change names. Walk / jog / run: the steered character alone. Squad pace: the whole squad bar with the steered one first, so
    /// Meitou forms one speed group again (Orders.cs, RunSpeedCommand: every one takes the first one's mode, the group keyed by the first one).
    /// Changing the steered one alone takes it out of the squad's group; without this the restore would leave it in a group of one.
    /// </summary>
    public static IReadOnlyList<CharacterId> Targets(CharacterId lead, byte want, IReadOnlyList<CharacterId>? squad = null)
    {
        if (want != SpeedMode.Group) return [lead];
        squad ??= Driver.Player is { } p ? [.. Access.SquadBarMembers(p).Select(c => c.Id)] : [];
        return [lead, .. squad.Where(i => i != lead)];
    }
}
