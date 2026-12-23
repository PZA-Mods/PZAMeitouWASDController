// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Squad pace for the steered character (2026-12-23, a player on the Workshop: "Even when the speed says group, my character runs at full speed
// and leaves everyone else in the squad behind. Even with the full squad selected").
// Why it did nothing: steering is a move order for the steered character alone, and Meitou (as the original) gives a character ordered alone a
// speed group of its own, so it goes at its own pace (OrderGiver.AssignSpeedGroup). The HUD kept saying Group.
// Now the host asks for the pace while it steers someone in Group speed, and this tick system holds them at the lowest top speed of the squad
// members in Group speed near them, through Meitou's own speed caps for code mods (Movement.SpeedCaps): out of combat only, nobody else
// touched. Members down, carried, further than Near or in another speed do not count, as in Meitou's own groups. Released when the steering
// stops, the speed changes or WASD Control goes off. Caps are never saved.
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Movement;

namespace PZA.WASDControl.Meitou;

/// <summary>Keep <see cref="Id"/> at its squad's pace while it is in Group speed, or let go (<see cref="On"/> false).</summary>
public sealed record SquadPaceCommand(CharacterId Id, bool On) : SimCommand;

public static class PaceRules
{
    /// <summary>A member further than this (world units, 150 m) is left out: one at home must not slow the one who is away.</summary>
    public const float Near = 1500;
    /// <summary>A top speed under this (1 m/s) is no pace to hold anyone at (a member who cannot walk).</summary>
    public const float Least = 10;

    /// <summary>The pace (pure): <paramref name="own"/> lowered to the slowest of <paramref name="others"/>; null when none of them is slower.</summary>
    public static float? Pace(float own, IEnumerable<(float Top, float Distance)> others)
    {
        float slowest = own;
        foreach (var (top, distance) in others)
            if (float.IsFinite(top) && top >= Least && distance <= Near) slowest = MathF.Min(slowest, top);
        return slowest < own ? slowest : null;
    }
}

public sealed class SquadPaceSystem : ITickSystem, IStateHashed
{
    const string Key = "pza.wasdcontrol.squadpace";
    CharacterId? _id;
    readonly List<(float, float)> _others = [];
    float? _said;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var c in commands)
        {
            if (c is not SquadPaceCommand p) continue;
            if (p.On)
            {
                if (_id is { } before && before != p.Id) Cap(world, before, null);
                _id = p.Id;
            }
            else if (_id == p.Id)
            {
                Cap(world, p.Id, null);
                _id = null;
            }
        }
        if (_id is { } id) Cap(world, id, PaceOf(world, id));
    }

    float? PaceOf(World world, CharacterId id)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { IsPlayer: true, RunSpeed: SpeedMode.Group } cold) return null;

        _others.Clear();
        var at = table.Next[slot].Position;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (s == slot || !table.Next[s].Alive || table.Cold(s) is not { IsPlayer: true, RunSpeed: SpeedMode.Group } c) continue;
            if (c.SquadId != cold.SquadId || !c.CarriedBy.IsNone || c.Medical is { Incapacitated: true }) continue;
            _others.Add((table.Next[s].MaxSpeed, Vector3.Distance(at, table.Next[s].Position)));
        }
        return PaceRules.Pace(table.Next[slot].MaxSpeed, _others);
    }

    void Cap(World world, CharacterId id, float? pace)
    {
        if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot) is not { } cold) return;
        if (pace is { } p)
        {
            cold.SpeedCaps.Set(Key, p);
            Counters.Add("pace.held");
        }
        else cold.SpeedCaps.Remove(Key);
        if (pace is null == _said is null) return;   // one line when it starts or stops, not every tick
        _said = pace;
        Log.Line(pace is { } v
            ? FormattableString.Invariant($"WASD Control: squad pace: {id} held at {v / 10:0.0} m/s, the slowest of {_others.Count + 1} in Group speed")
            : "WASD Control: squad pace: let go");
    }

    public void Hash(ref StateHasher hasher) => hasher.Add(_id is { } id ? id : default);
}

/// <summary>Host side (control ticks): asks for the pace while the steered character is in Group speed, lets go otherwise.</summary>
public static class SquadPaceHost
{
    static CharacterId? s_sent;
    static long s_tick = -1;
    /// <summary>Headless runs only: off, as before 0.15.2.</summary>
    public static bool TestOff;

    public static void Tick(SessionView session, CharacterSnapshot lead, bool steering)
    {
        s_tick = session.Tick;
        bool want = !TestOff && steering && lead.RunSpeed == SpeedMode.Group;
        if (s_sent is { } id && (!want || id != lead.Id)) Send(session, id, false);
        if (want && s_sent is null) Send(session, lead.Id, true);
    }

    /// <summary>After each control tick: one that steered nobody on foot lets go.</summary>
    public static void EndTick(SessionView session)
    {
        if (session.Tick != s_tick && s_sent is { } id) Send(session, id, false);
    }

    public static void Forget() => s_sent = null;

    static void Send(SessionView session, CharacterId id, bool on)
    {
        session.Enqueue(new SquadPaceCommand(id, on) { Tick = session.Tick });
        s_sent = on ? id : null;
    }
}
