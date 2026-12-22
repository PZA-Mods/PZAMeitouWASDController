// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Controlled 3D flight in the world (Tier 2; rules: FlightRules).
// - Registered at SystemAnchor.End (after GlideSystem): writes Position and Yaw with Velocity = Vector3.Zero so Meitou's movement never snaps
//   the flyer back to the ground mid-air (F171, F177).
// - Commands from Driver: Toggle (Shift+T / pad double-A in air), Steer (camera-relative 3D push + boost), Bail (mid-air ragdoll handoff).
// - Collision: queries both IRagdollEnvironment.Buildings (walls) and Roofs (ceilings/overhangs); caps speed to StreamCapSpeed while an
//   unloaded zone's collision is still gathering. Clamps X/Z inside WorldLayout.HalfWorldSize and Y under ground + MaxAltitude.
// - Landing: gentle touchdown snaps to walkable navmesh, moves CentreOfMovement and HoldPoint (F178), and plays pza_land_soft; hard impact or
//   mid-air bailout/KO hands off velocity to TumbleSystem / Meitou's ragdoll.
// - Transient: nothing is saved; every state value goes into the state hash.
using System.Numerics;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace PZA.WASDControl.Meitou;

public enum FlightAsk { Toggle, Steer, Bail }

/// <summary>Toggle controlled flight for <see cref="Id"/>, steer it in 3D, or bail out into a fall.</summary>
public sealed record FlightCommand(CharacterId Id, FlightAsk Ask, Vector3 Steer = default, bool Boost = false) : SimCommand
{
    public bool Steered { get; init; }
}

public sealed class FlightSystem : ITickSystem, IStateHashed
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, FlightSystem> s_byWorld = new();

    readonly global::Meitou.Simulation.Combat.CombatSystem? _combat;
    readonly List<Vector3> _triangles = [];
    readonly List<Vector3> _roofs = [];
    World? _world;
    bool _active;
    CharacterId _id;
    FlightState _s;
    float _openY;
    Vector3 _steer;
    bool _boost;
    Vector3? _landAt;
    CharacterId _landId;
    long _started, _ended, _walls, _ceilings;
    string? _lastRefusal;
    long _lastRefusalTick;

    /// <summary>Largest height and sideways pin deltas observed before Act wrote the flyer's position (falsifier for ground snapping).</summary>
    public static float s_pinY, s_pinXZ;

    public FlightSystem(global::Meitou.Simulation.Combat.CombatSystem? combat) => _combat = combat;

    void Bind(World world)
    {
        if (ReferenceEquals(_world, world)) return;
        _world = world;
        s_byWorld.AddOrUpdate(world, this);
    }

    static FlightSystem? Of(object? world) => world is not null && s_byWorld.TryGetValue(world, out var s) ? s : null;

    /// <summary>Whether <paramref name="id"/> is in controlled flight in <paramref name="world"/>.</summary>
    public static bool Flying(object world, CharacterId id) => Of(world) is { _active: true } s && s._id == id;

    public static CharacterId[] ActiveIds(World world) => Of(world) is { _active: true } s ? [s._id] : [];
    public static void ResetWorld(World world) { if (Of(world) is { _active: true } s) s._active = false; }

    /// <summary>Current flight state in <paramref name="world"/>, or null when nobody is flying.</summary>
    public static FlightState? Now(object world) => Of(world) is { _active: true } s ? s._s : null;

    float _above = float.NaN;
    bool _fromGround;
    /// <summary>Seconds since a take-off from the ground (the take-off clip's clock); NaN when flight started in the air or is not on.</summary>
    public static float TakeoffAge(object world, CharacterId id) =>
        Of(world) is { _active: true, _fromGround: true } s && s._id == id ? s._s.Age : float.NaN;
    /// <summary>The flyer's height above the ground under it (world units, 10 per metre) at its last tick; NaN when unknown or not flying.</summary>
    public static float AboveGround(object world, CharacterId id) => Of(world) is { _active: true } s && s._id == id ? s._above : float.NaN;

    /// <summary>Current 3D attitude (Yaw, Pitch, Roll) for <paramref name="id"/>, or null when not flying (consumed by FlightVisual in Phase 3).</summary>
    public static FlightAttitude? Attitude(object world, CharacterId id) =>
        Of(world) is { _active: true } s && s._id == id ? new FlightAttitude(s._s.Yaw, s._s.Pitch, s._s.Roll) : null;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        Bind(world);
        foreach (var c in commands)
        {
            if (c is not FlightCommand f) continue;
            switch (f.Ask)
            {
                case FlightAsk.Steer:
                    if (_active && f.Id == _id)
                    {
                        _steer = FlightRules.Push(f.Steer);
                        _boost = f.Boost;
                    }
                    break;
                case FlightAsk.Bail:
                    if (_active && f.Id == _id) Bail(world, "bail");
                    break;
                case FlightAsk.Toggle:
                    if (_active && f.Id == _id) ToggleOff(world);
                    else Start(world, f);
                    break;
            }
        }
    }

    public void SlowWorld(World world)
    {
        Bind(world);
        if (!_active) return;
        var table = world.Characters;
        if (!table.TryResolveNext(_id, out int slot) || table.Cold(slot) is not { } cold)
        {
            End("gone");
            return;
        }
        if (!cold.CarriedBy.IsNone || cold.InSomething != default || cold.Medical is not { Dead: false, Incapacitated: false })
        {
            cold.Launch = _s.Velocity;   // let Meitou's ragdoll inherit flight momentum on mid-air KO/death
            End("down");
            return;
        }

        // Probe whether building/roof collision is gathered for the move area; cap speed if a zone is still loading
        bool streamCap = !CollisionReady(_s.At, _s.At + _s.Velocity * world.TickSeconds);
        if (streamCap) Counters.Add("flight.stream_cap");

        var next = FlightRules.Step(_s, new FlightInput(_steer, _boost, streamCap), world.TickSeconds);
        if (Wall(_s.At, next.At))
        {
            next = FlightRules.OffWall(_s, next);
            _walls++;
            Counters.Add("flight.wall");
        }
        if (Ceiling(_s.At, next.At))
        {
            next = FlightRules.OffCeiling(_s, next);
            _ceilings++;
            Counters.Add("flight.ceiling");
        }

        float ground = GroundUnder(world, next.At, next.At.Y + 12f);
        next = FlightRules.ClampBounds(next, WorldLayout.HalfWorldSize, ground);
        _above = float.IsFinite(ground) ? next.At.Y - ground : float.NaN;   // the flight clips' landing reach reads it (2026-12-11)

        if (FlightRules.Landed(next.At.Y, ground) && !FlightRules.MayLand(next.Age, _openY, ground))
        {
            // Keep feet above ground during takeoff grace
            next = next with { At = next.At with { Y = MathF.Max(next.At.Y, ground + FlightRules.LandGap + 0.5f) } };
            Counters.Add("flight.takeoff_grace");
        }
        else if (FlightRules.Landed(next.At.Y, ground))
        {
            if (FlightRules.IsSoftLanding(next.Velocity.Y))
            {
                Land(world, cold, next.At with { Y = ground });
            }
            else
            {
                Counters.Add("flight.hard_land");
                Bail(world, "hard_land", next.Velocity);
            }
            return;
        }

        _s = next;
        Counters.Add("flight.ticks");
    }

    public void Act(World world, Partition partition, EffectBuffer effects)
    {
        var table = world.Characters;
        if (_landAt is { } land)
        {
            if (table.TryResolveNext(_landId, out int ls) && ls >= partition.Start && ls < partition.End)
            {
                ref var n = ref table.Next[ls];
                n.Position = land;
                n.Velocity = Vector3.Zero;
                _landAt = null;
            }
            return;
        }
        if (!_active || !table.TryResolveNext(_id, out int slot) || slot < partition.Start || slot >= partition.End) return;
        ref var m = ref table.Next[slot];
        if (_s.Age > 0 && Vector3.DistanceSquared(m.Position, _s.At) > 4f + Vector3.DistanceSquared(Vector3.Zero, _s.Velocity * world.TickSeconds) * 4)
        {
            Counters.Add("flight.pinned");
            var d = m.Position - _s.At;
            s_pinY = MathF.Max(s_pinY, MathF.Abs(d.Y));
            s_pinXZ = MathF.Max(s_pinXZ, new Vector2(d.X, d.Z).Length());
        }
        m.Position = _s.At;
        m.Velocity = Vector3.Zero;   // F177: non-zero velocity causes MovementSystem to snap the character to the ground
        m.Yaw = _s.Yaw;
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_active);
        hasher.Add(_id);
        hasher.Add(_s.At.X); hasher.Add(_s.At.Y); hasher.Add(_s.At.Z);
        hasher.Add(_s.Velocity.X); hasher.Add(_s.Velocity.Y); hasher.Add(_s.Velocity.Z);
        hasher.Add(_s.Yaw); hasher.Add(_s.Pitch); hasher.Add(_s.Roll);
        hasher.Add(_s.Age); hasher.Add((int)_s.Mode);
        hasher.Add(_openY);
        hasher.Add(_steer.X); hasher.Add(_steer.Y); hasher.Add(_steer.Z);
        hasher.Add(_boost);
        hasher.Add(_landAt.HasValue);
        hasher.Add(_started); hasher.Add(_ended); hasher.Add(_walls); hasher.Add(_ceilings);
    }

    #region Start / Stop

    void Start(World world, FlightCommand f)
    {
        var table = world.Characters;
        string? why = null;
        int slot = -1;
        CharacterCold? cold = null;
        if (_active) why = _id == f.Id ? "already" : "other";
        else if (Admin.IsWorldOff(world)) why = "world_off";
        else if (!table.TryResolveNext(f.Id, out slot) || (cold = table.Cold(slot)) is null) why = "gone";
        else if (!cold.IsPlayer) why = "not_player";
        else if (!f.Steered && !TumbleSystem.SteeredIs(f.Id)) why = "not_steered";
        else if (!cold.CarriedBy.IsNone || cold.InSomething != default) why = "not_free";
        else if (cold.Medical is not { Dead: false, Incapacitated: false }) why = "down";

        if (why is null)
        {
            bool recovered = TumbleSystem.Cancel(world, f.Id);
            if (recovered) Counters.Add("flight.recover_tumble");
            ref var n = ref table.Next[slot];
            var feet = n.Position;
            float ground = GroundUnder(world, feet, feet.Y + 5f);
            bool fromGround = !float.IsFinite(ground) || feet.Y - ground <= 5f;
            var initVel = GlideSystem.Now(world) is { } gs && GlideSystem.Gliding(world, f.Id) ? gs.Velocity : n.Velocity;

            JumpSystem.Cancel(world, f.Id);
            GlideSystem.Cancel(world, f.Id);
            global::Meitou.Simulation.Ai.TaskStart.Stand(table, slot);

            _s = FlightRules.Takeoff(feet, initVel, n.Yaw, fromGround);
            (_active, _id, _openY, _steer, _boost, _landAt) = (true, f.Id, feet.Y, Vector3.Zero, false, null);
            _fromGround = fromGround;
            _started++;
            if (float.IsFinite(ground) && feet.Y - ground <= 35f)
                FlightVisual.QueueDust(new Vector3(feet.X, ground, feet.Z), takeoff: true, wet: ground <= WorldWater.Height + 4f);
            Counters.Add(fromGround ? "flight.start_ground" : "flight.start_air");
            Log.Line(Strings.Format("log.flight_start", f.Id.Slot, fromGround ? "ground" : "air"));
            return;
        }

        Counters.Add("flight.refused." + why);
        if (why != _lastRefusal || world.Tick - _lastRefusalTick >= 150)
        {
            Log.Line(Strings.Format("log.flight_refused", f.Id.Slot, why!));
            (_lastRefusal, _lastRefusalTick) = (why, world.Tick);
        }
    }

    void ToggleOff(World world)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(_id, out int slot) || table.Cold(slot) is not { } cold)
        {
            End("gone");
            return;
        }
        float ground = GroundUnder(world, _s.At, _s.At.Y + 5f);
        if (float.IsFinite(ground) && _s.At.Y - ground <= FlightRules.OpenAir)
        {
            Land(world, cold, _s.At with { Y = ground });
            return;
        }
        Bail(world, "toggle_air");
    }

    void Bail(World world, string why, Vector3? velocity = null)
    {
        var id = _id;
        var vel = velocity ?? _s.Velocity;
        var at = _s.At;
        var cold = world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null;
        float ground = GroundUnder(world, at, at.Y + 5f);
        bool known = cold is not null && float.IsFinite(ground);
        string? refusal = LedgePatch.Installed ? TumbleSystem.WouldRefuse(world, id, vel) : null;
        // a hard landing is at the ground already: it tumbles when it can, else lands on the spot (never flies on); a bail-out close to the
        // ground lands, as Shift+T does
        bool near = known && (why == "hard_land" ? refusal is not null : at.Y - ground <= FlightRules.OpenAir);
        switch (GlideRules.LetGoOutcome(near, known, LedgePatch.Installed, refusal))
        {
            case GlideRules.LetGo.Tumble:
                End(why);
                world.Commands.Enqueue(new TumbleCommand(id, vel) { Tick = world.Tick + 1, Steered = true });
                Counters.Add("flight.bail_tumble");
                return;
            case GlideRules.LetGo.Land:
            case GlideRules.LetGo.Drop:
                Counters.Add("flight.bail_land");
                Land(world, cold!, at with { Y = ground });
                return;
            default:
                // no tumble would catch the body now (its cooldown, no ragdoll, a blocked throw): flight keeps it (2026-11-30, the same hole
                // as the glider's let-go: ended first, the tumble refused, the body left standing in mid-air)
                Counters.Add("flight.bail_kept." + refusal);
                Log.Line(Strings.Format("log.flight_bail_kept", id.Slot, refusal ?? "no_ground"));
                return;
        }
    }

    void Land(World world, CharacterCold cold, Vector3 at)
    {
        var walk = world.Walkability;
        var spot = at;
        if (!(walk.IsWalkable(at.X, at.Z, at.Y) && walk.IsOnSurface(at.X, at.Z, at.Y)))
        {
            if (Snap(walk, at) is { } near)
            {
                spot = near;
                Counters.Add("flight.land_snapped");
            }
            else Counters.Add("flight.land_off_mesh");
        }
        if (cold.CentreOfMovement is not null) cold.CentreOfMovement = spot;
        if (cold.HoldPoint is not null) cold.HoldPoint = spot;
        if (world.Characters.TryResolveNext(_id, out int slot)) global::Meitou.Simulation.Ai.TaskStart.Stand(world.Characters, slot);
        Counters.Add("flight.centre_moved");
        float secs = _s.Age;
        var vel = _s.Velocity;
        float skipped = _s.At.Y - at.Y;
        var id = _id;
        End("landed");
        (_landAt, _landId) = (spot, id);
        FlightVisual.QueueDust(spot, takeoff: false, wet: spot.Y <= WorldWater.Height + 4f);
        Landings.Report(world, id, vel, skipped, spot, "flight");   // the clip (soft / hard) or a knockdown tumble, by impact speed
        Log.Line(Strings.Format("log.flight_land", id.Slot, secs, Vector3.Distance(at, spot) / 10f));
    }

    /// <summary>Ends <paramref name="id"/>'s flight in <paramref name="world"/> now (e.g. when switching mid-air into Glider), returning its velocity. Serial phases only.</summary>
    public static Vector3? Cancel(World world, CharacterId id)
    {
        if (Of(world) is not { _active: true } s || s._id != id) return null;
        var vel = s._s.Velocity;
        s.End("glide");
        return vel;
    }

    void End(string why)
    {
        _active = false;
        _ended++;
        Counters.Add("flight.end." + why);
        if (why != "landed") Log.Line(Strings.Format("log.flight_end", _id.Slot, why, _s.Age));
    }

    #endregion

    #region Ground, Walls, Roofs

    float GroundUnder(World world, Vector3 at, float nearY)
    {
        float ground = float.NaN;
        if (_combat?.Buildings is { } env && env.GroundHeight(at.X, at.Z, nearY) is var g && float.IsFinite(g) && g <= nearY + 1) ground = g;
        float walk = world.Walkability.GroundHeight(at.X, at.Z, nearY);
        if (float.IsFinite(walk) && walk <= nearY + 1) ground = float.IsNaN(ground) ? walk : MathF.Max(ground, walk);
        return ground;
    }

    bool CollisionReady(Vector3 a, Vector3 b)
    {
        if (_combat?.Buildings is not { } env) return true;
        float top = FlightRules.CeilingClear + 4f;
        var min = Vector3.Min(a, b) - new Vector3(4, 2, 4);
        var max = Vector3.Max(a, b) + new Vector3(4, top, 4);
        _triangles.Clear();
        return env.Buildings(min, max, _triangles);
    }

    bool Wall(Vector3 a, Vector3 b)
    {
        if (_combat?.Buildings is not { } env) return false;
        float top = FlightRules.BodyHeights.Max() + 2f;
        _triangles.Clear();
        if (!env.Buildings(Vector3.Min(a, b) - new Vector3(2, 2, 2), Vector3.Max(a, b) + new Vector3(2, top, 2), _triangles)) return false;
        return FlightRules.BodyHits(a, b, _triangles);
    }

    bool Ceiling(Vector3 a, Vector3 b)
    {
        if (b.Y <= a.Y || _combat?.Buildings is not { } env) return false;
        var min = Vector3.Min(a, b) - new Vector3(2, 0, 2);
        var max = Vector3.Max(a, b) + new Vector3(2, FlightRules.CeilingClear + 4f, 2);
        _roofs.Clear();
        if (env.Roofs(min, max, _roofs) && FlightRules.CeilingHits(a, b, _roofs)) return true;
        _triangles.Clear();
        return env.Buildings(min, max, _triangles) && FlightRules.CeilingHits(a, b, _triangles);
    }

    static Vector3? Snap(IWalkability walk, Vector3 at)
    {
        for (float r = 5f; r <= GlideRules.SnapReach + 1e-3f; r += 5f)
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.PI / 4;
                float x = at.X + MathF.Sin(a) * r, z = at.Z + MathF.Cos(a) * r;
                float y = walk.GroundHeight(x, z, at.Y + GlideRules.StepUp);
                if (!float.IsFinite(y) || MathF.Abs(y - at.Y) > GlideRules.SnapReach) continue;
                if (walk.IsWalkable(x, z, y) && walk.IsOnSurface(x, z, y)) return new Vector3(x, y, z);
            }
        return null;
    }

    #endregion
}
