// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The pull-up in the world (2026-12-27; rules: ClimbRules, look: ClimbPose; the idea comes from Xecular's climbing, with their OK).
// - The host (Driver) looks for a wall when the jump key is pressed (Look) and sends a ClimbCommand; this system looks again in its serial
//   Inputs step and decides: only the steered player character, conscious, on its legs, both arms working, not carried, in no bed or cage, in
//   no jump, glide, flight or tumble. A refusal is counted, and logged once per reason.
// - Registered at SystemAnchor.End, as the glider: its Act writes the place after Meitou's movement and the animation's root motion. The speed
//   stays zero, so Meitou's movement never takes the climber for a walker and puts it back on the ground (GlideSystem.WriteVelocity).
// - A hit before the body is over the edge lets go: the climber drops back to where it began. A knockout ends it: Meitou's ragdoll falls.
// - Nothing is saved: a save made mid-climb loads with the character at that place, and Meitou's movement puts it on the ground at its next step.
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace PZA.WASDControl.Meitou;

/// <summary>Climb what stands in front of <see cref="Id"/> along <see cref="Facing"/> (X / Z).</summary>
public sealed record ClimbCommand(CharacterId Id, Vector2 Facing) : SimCommand
{
    public bool Steered { get; init; }
    /// <summary>Asked from a joined game, which cannot see the walls: the server looks, and does <see cref="Else"/> when there is none.</summary>
    public bool Remote { get; init; }
    /// <summary>The jump the player gets without a wall (None: no jump), its quick start and, for a planned leap, its landing.</summary>
    public JumpClip Else { get; init; } = JumpClip.None;
    public bool ElseQuick { get; init; }
    public Vector3? ElseLand { get; init; }
}

/// <summary>A climb as a joined game draws it.</summary>
public readonly record struct ClimbView(CharacterId Id, ClimbPlan Plan, float Time, float LetGoAt);

public sealed class ClimbSystem : ITickSystem, IStateHashed
{
    sealed class Climb(ClimbPlan plan, float yaw)
    {
        public readonly ClimbPlan Plan = plan;
        public readonly float FromYaw = yaw;
        public readonly ClimbPose.Drawn Drawn = new(plan);
        public float Time, Yaw = yaw;
        public Vector3 At = plan.From;
        /// <summary>Let go at this place and time (falling back), or NaN.</summary>
        public Vector3 LetGo;
        public float LetGoTime = float.NaN;
        /// <summary>Asked from a joined game: its walk orders may have come in during the climb.</summary>
        public bool Remote;
        /// <summary>The way is over: Act writes the last place once more, then it is gone.</summary>
        public bool Last;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ClimbSystem> s_byWorld = new();

    readonly global::Meitou.Simulation.Combat.CombatSystem? _combat;
    readonly Dictionary<CharacterId, Climb> _climbs = [];
    readonly List<Vector3> _triangles = [];
    /// <summary>Asks of joined games whose walls are still being read, and the tick each stops waiting.</summary>
    readonly List<(ClimbCommand Ask, long Until)> _waiting = [];
    const int WaitMost = 15;
    World? _world;
    long _started, _ended;
    string? _lastRefusal;
    long _lastRefusalTick;

    public ClimbSystem(global::Meitou.Simulation.Combat.CombatSystem? combat) => _combat = combat;

    void Bind(World world)
    {
        if (ReferenceEquals(_world, world)) return;
        _world = world;
        s_byWorld.AddOrUpdate(world, this);
        ClimbPose.Clear();
    }

    static ClimbSystem? Of(object? world) => world is not null && s_byWorld.TryGetValue(world, out var s) ? s : null;

    public static bool Climbing(object world, CharacterId id) => Of(world) is { } s && s._climbs.Count > 0 && s._climbs.ContainsKey(id);
    public static CharacterId[] ActiveIds(World world) => Of(world) is { _climbs.Count: > 0 } s ? [.. s._climbs.Keys] : [];
    public static void ResetWorld(World world)
    {
        if (Of(world) is not { } s) return;
        foreach (var id in s._climbs.Keys) ClimbPose.Hide(id);
        s._climbs.Clear();
        s._waiting.Clear();
    }

    /// <summary>The climbs under way, for the joined games' drawing.</summary>
    public static ClimbView[] Views(World world) => Of(world) is { _climbs.Count: > 0 } s
        ? [.. s._climbs.OrderBy(kv => kv.Key.Slot).Take(Wire.MaxIds).Select(kv => new ClimbView(kv.Key, kv.Value.Plan, kv.Value.Time, kv.Value.LetGoTime))] : [];

    /// <summary>The climb's phase now, for the test hook.</summary>
    public static string Say(object world, CharacterId id) => Of(world) is { } s && s._climbs.TryGetValue(id, out var c)
        ? $"{ClimbRules.PhaseAt(c.Plan, c.Time).Phase} {c.Time:0.00} s{(float.IsNaN(c.LetGoTime) ? "" : " let go")}" : "not climbing";

    #region Looking

    /// <summary>The pull-up in front of <paramref name="feet"/> in <paramref name="world"/>, or null and why ("unread": the buildings there are
    /// still being read: ask again). The host asks this before it sends the command.</summary>
    public static ClimbPlan? Look(World world, Vector3 feet, Vector2 facing, out string why)
    {
        why = "no_buildings";
        return Of(world) is { } s ? s.Find(world, feet, facing, [], out why) : null;
    }

    ClimbPlan? Find(World world, Vector3 feet, Vector2 facing, List<Vector3> triangles, out string why)
    {
        why = "no_buildings";
        if (_combat?.Buildings is not { } env) return null;
        triangles.Clear();
        var (min, max) = ClimbRules.Box(feet);
        why = "unread";
        // buildings and the map's rocks; both are asked so both are being read
        if (!(env.Buildings(min, max, triangles) & env.Features(min, max, triangles))) return null;
        var walk = world.Walkability;
        return ClimbRules.Find(feet, facing, triangles, (x, z, y) => walk.GroundHeight(x, z, y),
            (x, z, y) => walk.IsWalkable(x, z, y) && walk.IsOnSurface(x, z, y) && Driver.OnFloor(walk, x, z, y), out why);
    }

    #endregion

    #region Steps

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        Bind(world);
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            var (ask, until) = _waiting[i];
            _waiting.RemoveAt(i);
            Start(world, ask, until);
        }
        foreach (var c in commands)
            if (c is ClimbCommand climb && !_waiting.Any(w => w.Ask.Id == climb.Id)) Start(world, climb, world.Tick + WaitMost);
    }

    /// <summary>A joined game's press with no wall to climb: the jump it asked for instead.</summary>
    static void Otherwise(World world, ClimbCommand c)
    {
        if (!c.Remote || c.Else == JumpClip.None) return;
        world.Commands.Enqueue(new JumpCommand(c.Id, c.Else, c.ElseQuick) { Tick = world.Tick + 1, Steered = true, Land = c.ElseLand });
        Counters.Add("climb.remote_jump");
    }

    void Start(World world, ClimbCommand c, long until)
    {
        var table = world.Characters;
        string? why = null;
        int slot = -1;
        CharacterCold? cold = null;
        if (_climbs.ContainsKey(c.Id)) why = "already";
        else if (Admin.IsWorldOff(world)) why = "world_off";
        else if (!table.TryResolveNext(c.Id, out slot) || (cold = table.Cold(slot)) is null) why = "gone";
        else if (!cold.IsPlayer) why = "not_player";
        else if (!c.Steered && !TumbleSystem.SteeredIs(c.Id)) why = "not_steered";
        else if (!cold.CarriedBy.IsNone || cold.InSomething != default) why = "not_free";
        else if (cold.Medical is not { Dead: false, Incapacitated: false, PlayingDead: false } m) why = "down";
        else if (m.Crawling) why = "legs";
        else if (!m.BothArmsWork) why = "arms";
        else if (JumpSystem.Jumping(world, c.Id, world.Tick) || GlideSystem.Gliding(world, c.Id) || FlightSystem.Flying(world, c.Id)
            || TumbleSystem.Falling(world, c.Id)) why = "in_the_air";
        else if (Struck(c.Id, world.Tick)) why = "fighting";

        if (why is null && Find(world, table.Next[slot].Position, c.Facing, _triangles, out why!) is { } plan)
        {
            global::Meitou.Simulation.Ai.TaskStart.Stand(table, slot);   // no walk goes on from the top
            var climb = new Climb(plan, table.Next[slot].Yaw) { Remote = c.Remote };
            climb.Drawn.Dt = world.TickSeconds;
            _climbs[c.Id] = climb;
            ClimbPose.Show(c.Id, climb.Drawn);
            _started++;
            Counters.Add(plan.Over ? "climb.started.over" : "climb.started.onto");
            Log.Line(Strings.Format("log.climb_start", c.Id.Slot, plan.Height / 10f, plan.Over ? "over" : "onto"));
            return;
        }

        if (c.Remote && why == "unread" && world.Tick < until)
        {
            _waiting.Add((c, until));
            Counters.Add("climb.wait_unread");
            return;
        }
        Counters.Add("climb.refused." + why);
        Otherwise(world, c);
        if (c.Remote && why == "no_wall") return;   // every plain jump of a joined player asks: not worth a line
        if (why != _lastRefusal || world.Tick - _lastRefusalTick >= 150)
        {
            Log.Line(Strings.Format("log.climb_refused", c.Id.Slot, why!));
            (_lastRefusal, _lastRefusalTick) = (why, world.Tick);
        }
    }

    /// <summary>In an attack, a hit reaction or a stagger.</summary>
    bool Struck(CharacterId id, long tick)
    {
        if (_combat is null) return false;
        var s = _combat.StateOf(id);
        return s.Down || s.AttackTech >= 0 || Hit(id, tick);
    }

    bool Hit(CharacterId id, long tick)
    {
        if (_combat is null) return false;
        var s = _combat.StateOf(id);
        return s.ReactTech >= 0 || tick < s.StunUntil;
    }

    public void SlowWorld(World world)
    {
        Bind(world);
        if (_climbs.Count == 0) return;
        var table = world.Characters;
        foreach (var (id, c) in _climbs.OrderBy(kv => kv.Key.Slot).ToList())
        {
            if (c.Last) { _climbs.Remove(id); ClimbPose.Hide(id); continue; }
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { } cold) { End(id, c, "gone"); continue; }
            if (!cold.CarriedBy.IsNone || cold.InSomething != default || cold.Medical is not { Dead: false, Incapacitated: false }) { End(id, c, "down"); continue; }

            c.Time += world.TickSeconds;
            c.Drawn.Time = c.Time;
            if (float.IsNaN(c.LetGoTime) && Hit(id, world.Tick) && ClimbRules.HitLetsGo(c.Plan, c.Time))
            {
                (c.LetGo, c.LetGoTime) = (c.At, c.Time);
                c.Drawn.LetGoAt = c.Time;
                Counters.Add("climb.hit_lets_go");
                Log.Line(Strings.Format("log.climb_letgo", id.Slot, (c.At.Y - c.Plan.From.Y) / 10f));
            }
            Counters.Add("climb.ticks");
            if (!float.IsNaN(c.LetGoTime))
            {
                c.At = ClimbRules.Fall(c.LetGo, c.Plan.From, c.Time - c.LetGoTime, out c.Last);
                if (c.Last) { Rest(table, slot, c); Finish(id, c, cold, "let_go"); }
                continue;
            }

            c.At = ClimbRules.At(c.Plan, c.Time);
            float to = JumpRules.YawOf(c.Plan.Dir.X, c.Plan.Dir.Y), turn = MathF.IEEERemainder(to - c.FromYaw, MathF.Tau);
            c.Yaw = c.FromYaw + turn * ClimbRules.Smooth(c.Time / (ClimbRules.ReachSeconds * 0.7f));
            if (c.Time < ClimbRules.Seconds(c.Plan)) continue;
            (c.At, c.Last) = (c.Plan.Land, true);
            Rest(table, slot, c);
            Finish(id, c, cold, c.Plan.Over ? "over" : "onto");
            if (c.Plan.Over) JumpSystem.Land(world, id, world.Tick + 1);   // the soft landing's bend of the knees
        }
    }

    /// <summary>A joined game steers on until it hears of the climb: those walk orders, meant for the ground below, end here.</summary>
    static void Rest(CharacterTable table, int slot, Climb c)
    {
        if (c.Remote) global::Meitou.Simulation.Ai.TaskStart.Stand(table, slot);
    }

    /// <summary>The feet are down: the place counts as where the player sent the character, else it walks back to its old one.</summary>
    void Finish(CharacterId id, Climb c, CharacterCold cold, string how)
    {
        if (cold.CentreOfMovement is not null) cold.CentreOfMovement = c.At;
        if (cold.HoldPoint is not null) cold.HoldPoint = c.At;
        _ended++;
        Counters.Add("climb.done." + how);
        Log.Line(Strings.Format("log.climb_done", id.Slot, how, (c.At.Y - c.Plan.From.Y) / 10f, c.Time));
    }

    void End(CharacterId id, Climb c, string why)
    {
        _climbs.Remove(id);
        ClimbPose.Hide(id);
        _ended++;
        Counters.Add("climb.end." + why);
        Log.Line(Strings.Format("log.climb_end", id.Slot, why, c.Time));
    }

    public void Act(World world, Partition partition, EffectBuffer effects)
    {
        if (_climbs.Count == 0) return;
        var table = world.Characters;
        foreach (var (id, c) in _climbs)
        {
            if (!table.TryResolveNext(id, out int slot) || slot < partition.Start || slot >= partition.End) continue;
            ref var n = ref table.Next[slot];
            if (Vector3.DistanceSquared(n.Position, c.At) > 25f) Counters.Add("climb.pinned");   // something moved it far (a snap to the ground)
            n.Position = c.At;
            n.Velocity = Vector3.Zero;
            n.Yaw = c.Yaw;
        }
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_climbs.Count);
        foreach (var (id, c) in _climbs.OrderBy(kv => kv.Key.Slot))
        {
            hasher.Add(id);
            hasher.Add(c.Time);
            hasher.Add(c.At.X); hasher.Add(c.At.Y); hasher.Add(c.At.Z);
            hasher.Add(c.Yaw);
            hasher.Add(c.Plan.Land.X); hasher.Add(c.Plan.Land.Y); hasher.Add(c.Plan.Land.Z);
            hasher.Add(c.LetGoTime);
        }
        hasher.Add(_waiting.Count);
        foreach (var (ask, until) in _waiting) { hasher.Add(ask.Id); hasher.Add(until); }
        hasher.Add(_started);
        hasher.Add(_ended);
    }

    #endregion
}
