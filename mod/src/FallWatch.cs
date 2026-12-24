// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Fall damage for everyone else (user 2026-12-23: "build the NPC fall damage now"; Discord, Vinty: unconscious bandits thrown off a watchtower
// took no damage). Meitou has no fall damage of its own and TumbleSystem only hurts the one character it tumbles.
// - Each tick, after Meitou's animation and ragdolls, every character whose whole body is a ragdoll and dropped faster than
//   LedgeRules.FallingSpeed (4 m/s) since the last tick gets a TumbleTracker of its own: the same measuring as a steered fall, so the same
//   height and, through FallDamage, the same damage. Bodies lying still cost one comparison, so there is no range limit.
// - It only reads the body: no throw, no nudge, no ragdoll mark. The character TumbleSystem tumbles is left to TumbleSystem (never twice).
// - A body picked up, put in a bed or cage, gone or moved in one jump (Teleport) ends its fall with no damage; so does a player's own dead.
// - An NPC's or animal's corpse is hurt too (2026-12-24, Discord, Vinty: "the mod stopped counting fall damage once the character is dead"):
//   Meitou's own hit does nothing to the dead, so the parts take the blow directly (FallDamage.Apply, corpse).
// - Only where the world is simulated: a joined game's shadow of a character (CharacterCold.Remote) is never hurt here.
// - "Falling NPCs can explode" (user 2026-12-23, off by default): an NPC, alive or dead, that drops about 12 m or more (LedgeRules.BurstHeight)
//   dies and bursts as it lands, by Meitou's own burst (CharacterCold.Burst, Lucky Ren mode's: its things drop round the spot, the body is
//   gone). Never a player's character. It works with "Fall damage for everyone" off too.
// Nothing is saved: a save made mid-fall loads with the fall forgotten.
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Population;
using Meitou.Simulation.Ragdolls;

namespace PZA.WASDControl.Meitou;

/// <summary>What a fall of a height does to a body: one rule for the steered character and everyone else.</summary>
public static class FallDamage
{
    /// <summary>
    /// The legs (LedgeRules.LegBlunt, capped so a leg breaks), the torso and the head, through MedicalState.ApplyHit. With
    /// <paramref name="limbLoss"/>, a fall of LedgeRules.LimbLossHeight or more also takes the worse leg off where the game's own Dismemberment
    /// setting lets a blow do it (MedicalState.BlowSevers). With <paramref name="corpse"/> a dead body is hurt as well: Meitou's ApplyHit leaves
    /// the dead alone, so each part takes the same blow here, split as Meitou splits it, and nothing else happens (no blood, no knockout, no
    /// death); the legs' cap, there to keep them on, is not needed. Returns a summary for the log. Serial phases only.
    /// </summary>
    public static string Apply(World world, PopulationData data, CharacterCold cold, int slot, float height, bool limbLoss, bool corpse = false)
    {
        float blunt = LedgeRules.LegBlunt(height), torso = LedgeRules.TorsoBlunt(height), head = LedgeRules.HeadBlunt(height);
        if (blunt <= 0)
        {
            Counters.Add("ledge.safe_drop");
            return "none";
        }

        if (cold.Medical is not { } medical || medical.Dead && !corpse || cold.Race is not { } race) return "no_body";
        bool dead = medical.Dead;
        var ctx = new MedicalContext(data.Bodies.Constants, data.Bodies.Options, race)
        {
            Toughness = cold.Stats?.ScaledToughness ?? 0,
            Strength = cold.Stats?.Strength ?? 50,
            HasStats = cold.Stats is not null,
            Seed = world.Seed,
            CharacterKey = Rng.Key(world.Characters.IdOf(slot)),
        };

        var events = new List<MedicalEvent>();
        var parts = new List<string>();

        // The leg first: Sever leaves the collapse to its caller, and the blows below run it (ApplyHit). Blunt alone never gets a leg to the
        // point where Meitou cuts it off (at most BluntCap, a share of it on the flesh), so lifting the cap would do nothing.
        int cut = -1;
        if (limbLoss && LedgeRules.CostsLimb(height))
        {
            for (int i = 0; i < medical.Parts.Count; i++)
            {
                var p = medical.Parts[i];
                if (p.IsLeg && medical.BlowSevers(p, data.Bodies.Options.Dismemberment, ctx.HasStats) && (cut < 0 || p.Flesh < medical.Parts[cut].Flesh)) cut = i;
            }
            if (cut >= 0)
            {
                medical.Sever(cut, ctx, events);
                parts.Add(medical.Parts[cut].Template.StringId + " lost");
                Counters.Add("ledge.leg_lost");
            }
            else Counters.Add("ledge.leg_loss_refused");   // Dismemberment off, an animal, a robotic or already lost leg
        }

        for (int i = 0; i < medical.Parts.Count && (dead || !medical.Dead); i++)
        {
            if (i == cut) continue;
            var p = medical.Parts[i];
            float b;
            if (p.IsLeg)
            {
                // a leg breaks, never comes off by the blow. Meitou cuts a limb off by flesh minus stun, and all of a blunt hit goes to the two
                // together (share 1). Until 2026-12-23 only the flesh was capped, so a second fall on broken legs took them off (headless run)
                b = dead ? blunt : LedgeRules.CapForLeg(blunt, p.Flesh - p.Stun, p.MaxHp, 1);
                if (b < blunt) Counters.Add("ledge.leg_capped");
            }
            // the torso and the head (2026-11-20): no cap, a high enough fall kills as any blow to a vital part does
            else if (p.Template.Type == global::Meitou.Data.Gameplay.Bodies.BodyPartType.Torso) b = torso;
            else if (p.Template.Type == global::Meitou.Data.Gameplay.Bodies.BodyPartType.Head) b = head;
            else continue;
            if (b <= 0) continue;

            if (dead)
            {
                float perm = data.Bodies.Constants.BluntPermanentOrganDamage;
                p.Flesh -= b * perm;
                p.Stun += b * (1 - perm);
            }
            else medical.ApplyHit(i, new HitDamage(0, b, 0), ctx, events);
            parts.Add($"{p.Template.StringId} {b:0}");
        }
        if (dead) Counters.Add("fall.corpse_hurt");
        else if (medical.Dead) Counters.Add("ledge.fall_death");

        Counters.Add("ledge.legs_hurt");
        foreach (var e in events)
        {
            Counters.Add("ledge.event." + e.Kind.ToString().ToLowerInvariant());
            // the look loses the leg and its item drops, as after any cut (Meitou's LimbCut, which is internal)
            if (e.Kind == MedicalEventKind.PartSevered) world.Characters.LimbsChanged.Enqueue((slot, medical.Parts[e.Part].Template.LimbSlot, true));
        }
        string ev = events.Count == 0 ? "" : " (" + string.Join(", ", events.Select(e => e.Kind)) + ")";
        return string.Join("; ", parts) + ev;
    }
}

/// <summary>Headless tests only (TestHook "throw"): knocks <see cref="Id"/> out and throws the body up at <see cref="Up"/> world units/s.</summary>
public sealed record TestThrowCommand(CharacterId Id, float Up) : SimCommand;

/// <summary>Headless tests only (TestHook "place"): puts <see cref="Id"/> at <see cref="At"/>, standing still, facing <see cref="Yaw"/>.</summary>
public sealed record TestPlaceCommand(CharacterId Id, Vector3 At, float Yaw) : SimCommand;

/// <summary>The falls of every limp body TumbleSystem does not tumble.</summary>
public sealed class FallWatchSystem(PopulationData data, IRagdollState? ragdolls, global::Meitou.Simulation.Combat.CombatSystem? combat) : ITickSystem, IStateHashed
{
    /// <summary>One body's fall: its tracker and whose it is (a slot is used again after its character is gone).</summary>
    sealed class Fall(CharacterId id)
    {
        public readonly CharacterId Id = id;
        public readonly TumbleTracker Tracker = new();
    }

    readonly SortedDictionary<int, Fall> _falls = [];   // by slot, so the order never depends on hashing
    readonly List<int> _done = [];
    long _hurt;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (!TestHook.Live) return;
        foreach (var c in commands)
        {
            if (c is TestPlaceCommand p && world.Characters.TryResolveNext(p.Id, out int ps))
            {
                ref var pn = ref world.Characters.Next[ps];
                (pn.Position, pn.Velocity, pn.Yaw) = (p.At, Vector3.Zero, p.Yaw);
            }
            if (c is not TestThrowCommand t || !world.Characters.TryResolveNext(t.Id, out int slot) || world.Characters.Cold(slot) is not { Medical: { } medical } cold) continue;
            medical.KnockOut(120);
            cold.Launch = new Vector3(20, t.Up, 0);
        }
    }

    public void SlowWorld(World world)
    {
        if (!Driver.Settings.NpcFalls && !Driver.Settings.NpcBurst || Admin.IsWorldOff(world) || ragdolls is null)
        {
            _falls.Clear();
            return;
        }

        float dt = world.TickSeconds;
        var table = world.Characters;
        var prev = table.Previous;
        var next = table.Next;
        int n = Math.Min(prev.Length, next.Length);
        for (int i = 0; i < n; i++)
        {
            if (!prev[i].Alive || !next[i].Alive || !FallRules.Drops(prev[i].Position, next[i].Position, dt) || _falls.ContainsKey(i)) continue;
            var id = table.IdOf(i);
            if (table.Cold(i) is not { } cold || !ragdolls.WasWhole(id) || !Mine(cold, id)) continue;

            var fall = new Fall(id);
            if (!fall.Tracker.TryStart(prev[i].Position, out _)) continue;
            _falls[i] = fall;   // stepped below with this tick's place
            Counters.Add("fall.started");
        }

        _done.Clear();
        foreach (var (slot, fall) in _falls)
            if (Step(world, slot, fall, slot < n ? prev[slot].Position : default, dt)) _done.Add(slot);
        foreach (int slot in _done) _falls.Remove(slot);
    }

    /// <summary>One tick of one fall; true when it is over and its cooldown has run out.</summary>
    bool Step(World world, int slot, Fall fall, Vector3 from, float dt)
    {
        var table = world.Characters;
        var tracker = fall.Tracker;
        if (!tracker.Active)
        {
            tracker.Step(dt, default, false);   // the cooldown
            return tracker.CooldownLeft <= 0;
        }

        if (!table.TryResolveNext(fall.Id, out int at) || at != slot || table.Cold(slot) is not { } cold || !Mine(cold, fall.Id))
        {
            Counters.Add("fall.aborted");   // gone, a player's own dead, picked up, in a bed or cage, or taken over by TumbleSystem
            return true;
        }

        var now = table.Next[slot].Position;
        if (FallRules.Teleported(from, now, dt))
        {
            Counters.Add("fall.teleport");
            return true;
        }

        float above = TumbleSystem.AboveGround(world, combat, now);
        var (end, drop) = tracker.Step(dt, now, ragdolls!.WasWhole(fall.Id), above);
        bool ended = end is TumbleEnd.Rest or TumbleEnd.Timeout;
        if (Driver.Settings.NpcBurst && !cold.IsPlayer && tracker.AirDrop >= LedgeRules.BurstHeight && (ended || end == TumbleEnd.None))
        {
            float fell = LedgeRules.DamageHeight(TumbleSystem.GroundDrop(combat, tracker.StartY, now, MathF.Max(0, tracker.StartY - now.Y)), tracker.AirDrop);
            if (LedgeRules.Bursts(fell, (from.Y - now.Y) / dt, above, ended))
            {
                Burst(cold, fall.Id, fell);
                return true;
            }
        }
        if (tracker.WantsNudge) tracker.Nudged();   // waits, never pushes: these bodies are Meitou's
        if (end == TumbleEnd.None) return false;

        Counters.Add("fall.end." + end.ToString().ToLowerInvariant());
        if (!ended || !Driver.Settings.NpcFalls) return false;
        float height = LedgeRules.DamageHeight(TumbleSystem.GroundDrop(combat, tracker.StartY, now, drop), tracker.AirDrop);
        if (height <= LedgeRules.SafeDrop)
        {
            Counters.Add("fall.safe");
            return false;
        }

        string hurt = FallDamage.Apply(world, data, cold, slot, height, Driver.Settings.FallLimbLoss, corpse: !cold.IsPlayer);
        _hurt++;
        Counters.Add("fall.hurt");
        Log.Line(Strings.Format("log.fall_hurt", fall.Id.Slot, height / 10f, hurt, tracker.MaxDownSpeed / 10f));
        return false;   // kept for the cooldown
    }

    /// <summary>Kills an NPC and marks its body to burst: Meitou's body step does the rest on the next tick. Only a dead body is looked at there
    /// outside Lucky Ren mode, so the death comes first.</summary>
    static void Burst(CharacterCold cold, CharacterId id, float height)
    {
        if (cold.Medical is not { } medical) return;
        if (!medical.Dead) medical.Kill();
        cold.Burst = Vector2.Zero;   // no direction: the pieces fly all round
        Counters.Add("fall.burst");
        Log.Line(Strings.Format("log.fall_burst", id.Slot, height / 10f));
    }

    /// <summary>A body this system may act on: simulated here, free (not carried, no bed or cage), not TumbleSystem's; alive, or an NPC's
    /// corpse.</summary>
    static bool Mine(CharacterCold cold, CharacterId id) =>
        cold.Remote is null && cold.CarriedBy.IsNone && cold.InSomething == default && cold.Medical is { } medical
        && (!medical.Dead || !cold.IsPlayer) && TumbleSystem.Tumbling != id;

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_hurt);
        hasher.Add(_falls.Count);
        foreach (var (slot, fall) in _falls)
        {
            hasher.Add(slot);
            hasher.Add(fall.Id);
            hasher.Add(fall.Tracker.Active);
            hasher.Add(fall.Tracker.Elapsed);
            hasher.Add(fall.Tracker.CooldownLeft);
            hasher.Add(fall.Tracker.AirDrop);
        }
    }
}

/// <summary>The watcher's own small rules (pure: the check and the fuzzer).</summary>
public static class FallRules
{
    /// <summary>World units a second no falling body reaches (60 m/s; Meitou's ragdolls are damped to about 20): the game moved it.</summary>
    public const float TeleportSpeed = 600f;

    /// <summary>The body went down at LedgeRules.FallingSpeed or faster this tick, and was not simply moved.</summary>
    public static bool Drops(Vector3 from, Vector3 to, float dt) =>
        dt > 0 && float.IsFinite(dt) && (from.Y - to.Y) / dt is var down && float.IsFinite(down) && down >= LedgeRules.FallingSpeed && !Teleported(from, to, dt);

    /// <summary>The body moved further in <paramref name="dt"/> than any fall or throw carries it (or the reading is broken).</summary>
    public static bool Teleported(Vector3 from, Vector3 to, float dt) =>
        !(dt > 0) || !(Vector3.Distance(from, to) / dt <= TeleportSpeed);
}
