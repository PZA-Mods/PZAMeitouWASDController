// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The glider in the world (2026-11-23; rules: GlideRules).
// - The host (Driver) sends a GlideCommand: Open (the jump key in the air or at a lip) or Steer (the push's world direction, sent when it
//   changes). This system decides in its serial Inputs step: only the steered player character, conscious, not carried, not in a bed or
//   cage, not tumbling, one glide at a time, with GlideRules.OpenAir of air under the feet or the way ahead. A refusal is counted and logged
//   once per reason.
// - Each tick (serial SlowWorld) the next place comes from GlideRules.Step; a step whose body crosses a building, or whose ground rises more
//   than StepUp, slides down instead (glide.wall); feet within LandGap of the ground land.
// - Registered at SystemAnchor.End, as the leap: its Act writes the place and speed after Meitou's movement and the animation's root motion.
//   A glider takes no step (no path: TaskStart.Stand), so Meitou's movement never puts it back on the ground mid-air (F171).
// - The look: the jump's combat-move source holds pza_jump_forward at its apex (JumpSystem.Answer asks GlidePose), and the canopy mesh hangs
//   on Bip01 Spine2 through CharacterCold.SetBoneMesh (display only, not saved). The landing plays pza_land_soft (JumpSystem.Land).
// - Nothing is saved: a save made mid-glide loads with the character standing where it was, and Meitou's movement puts it on the ground at
//   its next step. Every value of the glide goes into the state hash.
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace PZA.WASDControl.Meitou;

public enum GlideAsk { Open, Steer, Release }

/// <summary>Open a glide for <see cref="Id"/>, or steer it toward <see cref="Steer"/> (world X / Z, length 0..1). <see cref="Lip"/>: opened at a
/// drop's lip (a hop outward along <see cref="Steer"/>), else in the air.</summary>
public sealed record GlideCommand(CharacterId Id, GlideAsk Ask, Vector2 Steer, bool Lip = false, bool Dive = false) : SimCommand
{
    public bool Steered { get; init; }
}

public sealed class GlideSystem : ITickSystem, IStateHashed
{
    /// <summary>The canopy's bone mesh: key, file (with the game's own cloth texture after the mark), bone, place and turn in the bone's frame.
    /// Measured from pza_jumps_male.skeleton at the hold (tools/glider/bone_frame.py): Spine2's +X is the body's up, -Z its back, +Y its
    /// side, so the mesh's (X, Y, Z) go to the bone's (Y, X, -Z): 180 degrees about (1, 1, 0).</summary>
    public const string MeshKey = "pza.glider", MeshFile = "pza_glider.mesh?Tiling_Cloth_diffuse.dds", MeshBone = "Bip01 Spine2";
    public static readonly Vector3 MeshOffset = new(4f, 0f, -3f);   // the grip 40 cm over Spine2 and 30 cm ahead (the held hands)
    public static readonly Quaternion MeshTurn = new(MathF.Sqrt(0.5f), MathF.Sqrt(0.5f), 0f, 0f);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, GlideSystem> s_byWorld = new();

    readonly global::Meitou.Simulation.Combat.CombatSystem? _combat;
    readonly List<Vector3> _triangles = [];
    World? _world;
    bool _active;
    CharacterId _id;
    GlideState _s;
    /// <summary>The feet's height when the glide opened (the take-off grace).</summary>
    float _openY;
    Vector2 _steer, _heading;
    bool _dive;
    /// <summary>The canopy's sway last set (degrees; display only, not hashed).</summary>
    (float Pitch, float Roll) _sway;
    /// <summary>The landing's place, written once by the next Act (then cleared).</summary>
    Vector3? _landAt;
    CharacterId _landId;
    long _started, _ended, _walls;
    string? _lastRefusal;
    long _lastRefusalTick;

    /// <summary>Test switch (TestHook "glidevel"): write the glide's speed into the table, or zero (default). Headless runs 2026-11-23: with
    /// the speed written, Meitou's movement took the glider for a walker and put it on the ground under it inside every tick (glide.pinned on
    /// 251 of 683 ticks, up to 26.9 m), before this system's write at the end put it back; with zero it never moved it (0 of 690 ticks) and
    /// the drawn glide is the same.</summary>
    public static bool WriteVelocity;
    /// <summary>The largest height and sideways difference a "pinned" tick found (the test hook reads and clears them).</summary>
    public static float s_pinY, s_pinXZ;

    public GlideSystem(global::Meitou.Simulation.Combat.CombatSystem? combat) => _combat = combat;

    void Bind(World world)
    {
        if (ReferenceEquals(_world, world)) return;
        _world = world;
        s_byWorld.AddOrUpdate(world, this);
    }

    static GlideSystem? Of(object? world) => world is not null && s_byWorld.TryGetValue(world, out var s) ? s : null;

    /// <summary>Whether <paramref name="id"/> glides now in <paramref name="world"/> (the host stops steering it on the ground).</summary>
    public static bool Gliding(object world, CharacterId id) => Of(world) is { _active: true } s && s._id == id;

    public static CharacterId[] ActiveIds(World world) => Of(world) is { _active: true } s ? [s._id] : [];
    public static void ResetWorld(World world) { if (Of(world) is { _active: true } s) s._active = false; }

    /// <summary>The glider's place and speed now, for the host and the test hook; null when none glides.</summary>
    public static GlideState? Now(object world) => Of(world) is { _active: true } s ? s._s : null;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        Bind(world);
        foreach (var c in commands)
        {
            if (c is not GlideCommand g) continue;
            if (g.Ask == GlideAsk.Steer)
            {
                if (_active && g.Id == _id) (_steer, _dive) = (GlideRules.Push(g.Steer), g.Dive);
                continue;
            }
            if (g.Ask == GlideAsk.Release)
            {
                if (_active && g.Id == _id && GlideRules.MayRelease(_s.Age)) Release(world);
                else Counters.Add("glide.release_refused");
                continue;
            }
            Start(world, g);
        }
    }

    public void SlowWorld(World world)
    {
        Bind(world);
        if (!_active) return;
        var table = world.Characters;
        if (!table.TryResolveNext(_id, out int slot) || table.Cold(slot) is not { } cold)
        {
            End(world, null, "gone");
            return;
        }
        if (!cold.CarriedBy.IsNone || cold.InSomething != default || cold.Medical is not { Dead: false, Incapacitated: false })
        {
            End(world, cold, "down");
            return;
        }
        if (_s.Age >= GlideRules.MaxSeconds)
        {
            End(world, cold, "timeout");
            return;
        }

        var next = GlideRules.Step(_s, _steer, _heading, world.TickSeconds, _dive);
        if (_dive) Counters.Add("glide.dive_ticks");
        if (Wall(_s.At, next.At))
        {
            next = GlideRules.OffWall(_s, next);
            _walls++;
            Counters.Add("glide.wall");
        }
        float ground = GroundUnder(world, next.At, next.At.Y + GlideRules.StepUp);
        if (GlideRules.GroundWall(_s.At.Y, ground))
        {
            next = GlideRules.OffWall(_s, next);
            ground = GroundUnder(world, next.At, next.At.Y + GlideRules.StepUp);
            Counters.Add("glide.ground_wall");
        }
        if (GlideRules.Landed(next.At.Y, ground) && !GlideRules.MayLand(next.Age, _openY, ground)) Counters.Add("glide.takeoff_grace");
        else if (GlideRules.Landed(next.At.Y, ground))
        {
            Land(world, cold, next.At with { Y = ground });
            return;
        }
        _s = next;
        _heading = GlideRules.Heading(next.Velocity, _heading);
        Counters.Add("glide.ticks");
        // the canopy in the wind (LEAF's SailSway, 2026-11-30): display only, never hashed or saved; rigid without LEAF
        var sway = LeafLink.SailSway(_id, next.Velocity.Length() / 10f, next.At);
        if (LeafLink.Resend(_sway, sway))
        {
            cold.SetBoneMesh(new global::Meitou.Simulation.BoneMesh(MeshKey, MeshFile, MeshBone, MeshOffset, LeafLink.SailTurn(MeshTurn, sway.Pitch, sway.Roll)));
            _sway = sway;
            Counters.Add("glide.sail_sway");
        }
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
            Counters.Add("glide.pinned");   // something moved it far from the last place (the falsifier for a snap to the ground)
            var d = m.Position - _s.At;
            s_pinY = MathF.Max(s_pinY, MathF.Abs(d.Y));
            s_pinXZ = MathF.Max(s_pinXZ, new Vector2(d.X, d.Z).Length());
        }
        m.Position = _s.At;
        m.Velocity = WriteVelocity ? _s.Velocity : Vector3.Zero;
        if (_heading != Vector2.Zero) m.Yaw = JumpRules.YawOf(_heading.X, _heading.Y);
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_active);
        hasher.Add(_id);
        hasher.Add(_s.At.X); hasher.Add(_s.At.Y); hasher.Add(_s.At.Z);
        hasher.Add(_s.Velocity.X); hasher.Add(_s.Velocity.Y); hasher.Add(_s.Velocity.Z);
        hasher.Add(_s.Age);
        hasher.Add(_openY);
        hasher.Add(_steer.X); hasher.Add(_steer.Y);
        hasher.Add(_dive);
        hasher.Add(_heading.X); hasher.Add(_heading.Y);
        hasher.Add(_landAt.HasValue);
        hasher.Add(_started);
        hasher.Add(_ended);
        hasher.Add(_walls);
    }

    #region Start

    void Start(World world, GlideCommand g)
    {
        var table = world.Characters;
        string? why = null;
        int slot = -1;
        CharacterCold? cold = null;
        if (_active) why = _id == g.Id ? "already" : "other";
        else if (Admin.IsWorldOff(world)) why = "world_off";
        else if (!table.TryResolveNext(g.Id, out slot) || (cold = table.Cold(slot)) is null) why = "gone";
        else if (!cold.IsPlayer) why = "not_player";
        else if (!g.Steered && !TumbleSystem.SteeredIs(g.Id)) why = "not_steered";
        else if (!cold.CarriedBy.IsNone || cold.InSomething != default) why = "not_free";
        else if (cold.Medical is not { Dead: false, Incapacitated: false }) why = "down";

        if (why is null)
        {
            ref var n = ref table.Next[slot];
            var heading = JumpRules.Facing(n.Yaw);
            var dir = g.Lip ? GlideRules.Unit(g.Steer) : heading;
            if (dir == Vector2.Zero) dir = heading;
            // the feet: a jump in place or a forward hop draws its rise in the clip only (the simulation's Y stays on the ground, F164), so
            // the glide opens at the clip's height; a leap is already carried along its arc; a lip opens from the feet
            var feet = n.Position;
            var clip = JumpSystem.PlayingClip(world, g.Id, world.Tick);
            bool leap = JumpSystem.LeapAt(world, g.Id, world.Tick) is not null;
            if (!g.Lip && clip is not null && !leap) feet.Y += LeapRules.FeetClear * 0.8f;
            float air = GlideRules.MostAir(GlideRules.OpenAhead.Select(r => AirBelow(world, feet + new Vector3(dir.X, 0, dir.Y) * r)));
            if (!GlideRules.CanOpen(air)) why = float.IsFinite(air) ? "low" : "no_ground";
            else
            {
                var handoffVel = FlightSystem.Cancel(world, g.Id);
                var v = g.Lip ? GlideRules.LipVelocity(dir) : GlideRules.OpenVelocity(handoffVel ?? n.Velocity);
                if (TumbleSystem.Cancel(world, g.Id)) Counters.Add("glide.recover_tumble");
                if (handoffVel.HasValue) Counters.Add("glide.from_flight");
                JumpSystem.Cancel(world, g.Id);   // the clip (and a leap's arc) ends here: the glide carries the character from now on
                global::Meitou.Simulation.Ai.TaskStart.Stand(table, slot);   // no walk survives the take-off (the leap's lesson, 2026-11-20)
                (_active, _id, _s, _steer, _heading, _landAt) = (true, g.Id, new GlideState(feet, v, 0), Vector2.Zero, dir, null);
                _dive = false;
                _openY = feet.Y;
                cold!.SetBoneMesh(new global::Meitou.Simulation.BoneMesh(MeshKey, MeshFile, MeshBone, MeshOffset, MeshTurn));
                _sway = (0, 0);
                _started++;
                Counters.Add(g.Lip ? "glide.open_lip" : clip is not null ? "glide.open_jump" : "glide.open_air");
                Log.Line(Strings.Format("log.glide_open", g.Id.Slot, air / 10f, g.Lip ? "lip" : leap ? "leap" : clip is not null ? "jump" : "air"));
                return;
            }
        }

        Counters.Add("glide.refused." + why);
        if (why != _lastRefusal || world.Tick - _lastRefusalTick >= 150)
        {
            Log.Line(Strings.Format("log.glide_refused", g.Id.Slot, why!));
            (_lastRefusal, _lastRefusalTick) = (why, world.Tick);
        }
    }

    #endregion

    #region The ground and the walls

    /// <summary>The highest ground at or below <paramref name="nearY"/> under (at.X, at.Z): Meitou's ragdoll ground (terrain, building floors)
    /// and the walkable floor; NaN when neither reads.</summary>
    float GroundUnder(World world, Vector3 at, float nearY)
    {
        float ground = float.NaN;
        if (_combat?.Buildings is { } env && env.GroundHeight(at.X, at.Z, nearY) is var g && float.IsFinite(g) && g <= nearY + 1) ground = g;
        float walk = world.Walkability.GroundHeight(at.X, at.Z, nearY);
        if (float.IsFinite(walk) && walk <= nearY + 1) ground = float.IsNaN(ground) ? walk : MathF.Max(ground, walk);
        return ground;
    }

    /// <summary>The air under <paramref name="at"/>: its height over the ground under it (NaN: no ground read).</summary>
    float AirBelow(World world, Vector3 at)
    {
        float g = GroundUnder(world, at, at.Y + 1);
        return float.IsFinite(g) ? at.Y - g : float.NaN;
    }

    /// <summary>Whether the body moving from <paramref name="a"/> to <paramref name="b"/> crosses a building (no collision source or none read
    /// yet: open air, the ground test still lands it).</summary>
    bool Wall(Vector3 a, Vector3 b)
    {
        if (_combat?.Buildings is not { } env) return false;
        float top = GlideRules.BodyHeights.Max() + 2;
        _triangles.Clear();
        if (!env.Buildings(Vector3.Min(a, b) - new Vector3(2, 2, 2), Vector3.Max(a, b) + new Vector3(2, top, 2), _triangles)) return false;
        return GlideRules.BodyHits(a, b, _triangles);
    }

    #endregion

    #region The landing

    void Land(World world, CharacterCold cold, Vector3 at)
    {
        var walk = world.Walkability;
        var spot = at;
        if (!(walk.IsWalkable(at.X, at.Z, at.Y) && walk.IsOnSurface(at.X, at.Z, at.Y)))
        {
            if (Snap(walk, at) is { } near)
            {
                spot = near;
                Counters.Add("glide.land_snapped");
            }
            else Counters.Add("glide.land_off_mesh");   // Meitou's own walk puts it back on the navmesh at its next step
        }
        // the player's last move order set the centre of movement (and a Hold point) at the take-off; an idle character walks back to it
        // (DecisionSystem's hold position when Away). Headless run 2026-11-23: after a 45 m glide the character ran back toward the lip.
        // Both move to the landing, as a new order there would set them; the walk stops as Meitou's teleport stops it.
        if (cold.CentreOfMovement is not null) cold.CentreOfMovement = spot;
        if (cold.HoldPoint is not null) cold.HoldPoint = spot;
        if (world.Characters.TryResolveNext(_id, out int slot)) global::Meitou.Simulation.Ai.TaskStart.Stand(world.Characters, slot);
        Counters.Add("glide.centre_moved");
        float secs = _s.Age;
        var vel = _s.Velocity;
        float skipped = _s.At.Y - at.Y;   // a let-go near the ground puts the feet down from up to OpenAir in one step
        End(world, cold, "landed");
        (_landAt, _landId) = (spot, _id);
        Landings.Report(world, _id, vel, skipped, spot, "glide");   // the clip (soft / hard) or a knockdown tumble, by impact speed
        Log.Line(Strings.Format("log.glide_land", _id.Slot, secs, Vector3.Distance(at, spot) / 10f, -_s.Velocity.Y / 10f));
    }

    /// <summary>The nearest walkable place on the navmesh within SnapReach of <paramref name="at"/> (rings of 8, every 5 world units), or null.</summary>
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

    /// <summary>Ends <paramref name="id"/>'s glide in <paramref name="world"/> now (e.g. when controlled flight takes over). Serial phases only.</summary>
    public static void Cancel(World world, CharacterId id)
    {
        if (Of(world) is not { _active: true } s || s._id != id) return;
        var cold = world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null;
        s.End(world, cold, "flight");
    }

    /// <summary>The glider let go in the air (user 2026-11-29: "you also cannot break out of the glider once it's initiated"): near the ground
    /// (OpenAir) the character lands on the spot; higher up it falls as a tumble (TumbleSystem, with the glide's speed) when the ledge fall is
    /// installed, else it lands on the ground under it.</summary>
    void Release(World world)
    {
        var id = _id;
        var at = _s.At;
        var vel = _s.Velocity;
        var cold = world.Characters.TryResolveNext(id, out int slot) ? world.Characters.Cold(slot) : null;
        float ground = GroundUnder(world, at, at.Y + GlideRules.StepUp);
        bool known = cold is not null && float.IsFinite(ground);
        string? refusal = LedgePatch.Installed ? TumbleSystem.WouldRefuse(world, id, vel) : null;
        switch (GlideRules.LetGoOutcome(known && at.Y - ground <= GlideRules.OpenAir, known, LedgePatch.Installed, refusal))
        {
            case GlideRules.LetGo.Land:
                Counters.Add("glide.release_land");
                Land(world, cold!, at with { Y = ground });
                return;
            case GlideRules.LetGo.Tumble:
                End(world, cold, "released");
                world.Commands.Enqueue(new TumbleCommand(id, vel) { Tick = world.Tick + 1, Steered = true });
                Counters.Add("glide.release_tumble");
                return;
            case GlideRules.LetGo.Drop:
                Counters.Add("glide.release_drop");   // no ragdoll hook on this Meitou: down to the ground under it
                Land(world, cold!, at with { Y = ground });
                return;
            default:
                // no tumble would catch the body now (its cooldown, no ragdoll, a blocked throw): the glider keeps it (2026-11-30)
                Counters.Add("glide.release_kept." + refusal);
                Log.Line(Strings.Format("log.glide_release_kept", id.Slot, refusal ?? "no_ground"));
                return;
        }
    }

    void End(World world, CharacterCold? cold, string why)
    {
        cold?.RemoveBoneMesh(MeshKey);
        _active = false;
        _ended++;
        Counters.Add("glide.end." + why);
        if (why != "landed") Log.Line(Strings.Format("log.glide_end", _id.Slot, why, _s.Age));
    }

    #endregion
}
