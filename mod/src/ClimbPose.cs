// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// How the climber looks (2026-12-27): our own pose, worked out every frame from the edge's place in front of the body, so the hands stay on
// the edge while the body moves under them. Drawing only (Meitou's pose modifiers, 0.33.0+): nothing here reaches the simulation.
// The look follows what Xecular's climbing taught us (their OK; no code or numbers taken): the hands hold the edge the whole way, the chest
// goes over them, one knee comes up first, the other foot pushes off and follows, the hands press down and let go last.
// Model space: +Y up, +Z ahead, +X the left side. Bones are turned from the binding pose (standing, arms down).
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;

namespace PZA.WASDControl.Meitou;

/// <summary>What the climb asks of the body at one moment, model space.</summary>
public struct ClimbShape
{
    /// <summary>The hips' drop from standing, the chest's lean ahead and the head's nod (degrees).</summary>
    public float Crouch, Lean, Nod;
    /// <summary>0: the hands hang free, 1: they hold <see cref="LeftHand"/> / <see cref="RightHand"/> (wrists).</summary>
    public float Hold;
    /// <summary>0: fingers hooked up over the edge, 1: palms flat on top.</summary>
    public float Flat;
    public Vector3 LeftHand, RightHand, LeftFoot, RightFoot;
    /// <summary>How far the knees open out to the sides (0: straight ahead), so they pass beside the wall, not into it.</summary>
    public float KneeOut;
    /// <summary>The feet's pitch in degrees (toes up is negative).</summary>
    public float LeftToe, RightToe;
    /// <summary>The share of this pose over the game's own (eased in and out).</summary>
    public float Weight;
}

public static class ClimbPose
{
    const float Hip = 9.96f, Ankle = 0.95f, FootSide = 1.0f, HandSide = 2.3f;

    static float S(float x) => ClimbRules.Smooth(x);
    static float Mix(float a, float b, float s) => a + (b - a) * s;
    static float Span(float u, float from, float to) => S((u - from) / (to - from));

    /// <summary>The shape at <paramref name="t"/>; <paramref name="edge"/>: the edge's point in the body's own space (its X is not used: the
    /// hands hold on either side of the body).</summary>
    public static ClimbShape At(in ClimbPlan plan, float t, Vector3 edge)
    {
        var (phase, u) = ClimbRules.PhaseAt(plan, t);
        float ey = edge.Y, ez = edge.Z;
        // the edge in body space; heights over it and lengths past it become model space by these two
        Vector3 E(float side, float up, float along) => new(side, ey + up, ez + along);
        float hang = ClimbRules.HangY(plan) - plan.Edge.Y, pull = MathF.Max(hang, -ClimbRules.PullTo);   // the feet, from the edge

        // the wrists on the edge: hooked (a little under it), then flat on top
        float flat = phase switch { ClimbPhase.Reach => 0, ClimbPhase.Pull => Span(u, 0.35f, 1), _ => 1 };
        var s = new ClimbShape
        {
            Flat = flat,
            Hold = 1,
            Weight = 1,
            LeftHand = E(HandSide, Mix(-0.6f, 0.7f, flat), Mix(-0.7f, 0.6f, flat)),
            RightHand = E(-HandSide, Mix(-0.6f, 0.7f, flat), Mix(-0.7f, 0.6f, flat)),
        };
        var standL = new Vector3(FootSide, Ankle, -0.23f);
        var standR = standL with { X = -FootSide };
        // the feet against the wall, each a step up in turn, the one that comes up first last at rest
        float rise = pull - hang;
        Vector3 Wall(float side, float share) => E(side, hang + 2f + share * rise * 0.9f, -1.7f);
        var kneeUp = E(FootSide * 1.1f, Ankle, 2.2f);      // the leading foot, on top
        var follow = E(-FootSide * 1.1f, Ankle, 0.6f);     // the other one
        switch (phase)
        {
            case ClimbPhase.Reach:
                s.Weight = S(u / 0.35f);
                s.Crouch = 2.2f * MathF.Sin(MathF.PI * Math.Clamp(u / 0.7f, 0, 1));
                s.Lean = 12 * MathF.Sin(MathF.PI * Math.Clamp(u / 0.7f, 0, 1));
                s.Nod = Mix(0, -22, S(u));
                s.KneeOut = 1.6f * Span(u, 0.5f, 1);
                s.Hold = S(u / 0.85f);
                s.LeftFoot = Vector3.Lerp(standL, Wall(FootSide, 0), Span(u, 0.5f, 1));
                s.RightFoot = Vector3.Lerp(standR, Wall(-FootSide, 0), Span(u, 0.6f, 1));
                s.LeftToe = Mix(0, -45, Span(u, 0.5f, 1));
                s.RightToe = Mix(0, -45, Span(u, 0.6f, 1));
                break;
            case ClimbPhase.Pull:
                s.Lean = Mix(0, 26, S(u));
                s.KneeOut = 1.6f;
                s.Nod = Mix(-22, -8, S(u));
                s.LeftFoot = Wall(FootSide, 0.5f * Span(u, 0.08f, 0.38f) + 0.5f * Span(u, 0.6f, 0.95f));
                s.RightFoot = Wall(-FootSide, 0.65f * Span(u, 0.25f, 0.6f) + 0.25f * Span(u, 0.8f, 1));
                s.LeftToe = s.RightToe = -45;
                break;
            case ClimbPhase.Mantle:
            {
                s.KneeOut = 1.6f * (1 - Span(u, 0.3f, 0.9f));
                s.Crouch = Mix(0, 6f, Span(u, 0.05f, 0.75f));   // the hips stay low while the chest goes over the hands
                s.Lean = Mix(26, 62, Span(u, 0, 0.5f)) - 30 * Span(u, 0.6f, 1);
                s.Nod = Mix(-8, 12, Span(u, 0, 0.5f));
                s.Hold = 1 - Span(u, 0.62f, 0.95f);
                float up = Span(u, 0.05f, 0.55f), over = Span(u, 0.42f, 0.97f);
                // around the edge, never through it: out from the wall and up before in
                s.LeftFoot = Bend(Wall(FootSide, 1), E(FootSide * 1.5f, 3.0f, -2.6f), kneeUp, up);
                s.LeftToe = Mix(-45, 0, up);
                s.RightFoot = Bend(Wall(-FootSide, 0.9f), E(-FootSide * 1.6f, 3.6f, -3.8f), follow, over);
                s.RightToe = Mix(-45, 0, over) + 40 * MathF.Sin(MathF.PI * over);   // the push off
                break;
            }
            case ClimbPhase.Stand:
                s.Crouch = Mix(6f, plan.Over ? 2.5f : 0, S(u));
                s.Lean = Mix(32, plan.Over ? 10 : 0, S(u));
                s.Nod = Mix(12, 0, S(u));
                s.Hold = 0;
                s.LeftFoot = Step(kneeUp, standL, Span(u, 0.45f, 1));
                s.RightFoot = Step(follow, standR, Span(u, 0, 0.55f));
                if (!plan.Over) s.Weight = 1 - Span(u, 0.55f, 1);
                break;
            default:
                s.Crouch = Mix(2.5f, 1f, u);
                s.Lean = Mix(10, 6, u);
                s.Hold = 0;
                s.LeftFoot = standL + new Vector3(0, 1.2f * MathF.Sin(MathF.PI * Math.Clamp(u, 0, 1)), 1f);
                s.RightFoot = standR + new Vector3(0, 0.8f * MathF.Sin(MathF.PI * Math.Clamp(u, 0, 1)), -0.6f);
                s.Weight = phase == ClimbPhase.Done ? 0 : 1 - Span(u, 0.7f, 1);
                break;
        }
        return s;
    }

    static Vector3 Bend(Vector3 a, Vector3 by, Vector3 b, float s) => Vector3.Lerp(Vector3.Lerp(a, by, s), Vector3.Lerp(by, b, s), s);
    static Vector3 Step(Vector3 a, Vector3 b, float s) => Vector3.Lerp(a, b, s) + new Vector3(0, 1.2f * MathF.Sin(MathF.PI * s), 0);

    #region The skeleton

    /// <summary>The bones the pose turns, by handle, of one skeleton; null when it is no person's.</summary>
    public sealed class Bones
    {
        public required int Root, Pelvis, Spine, Spine1, Spine2, Neck, Head;
        public required int[] Clavicle, Upper, Fore, Hand, Thigh, Calf, Foot;   // left, right
    }

    static readonly ConditionalWeakTable<SkeletonRig, Bones[]> s_bones = [];

    public static Bones? Of(SkeletonRig rig) => s_bones.GetValue(rig, static r => Find(r) is { } b ? [b] : []) is [var one] ? one : null;

    static Bones? Find(SkeletonRig rig)
    {
        bool all = true;
        int H(string name)
        {
            if (rig.Handle("Bip01" + name) is { } h && h >= 0 && h < rig.BoneCount) return h;
            all = false;
            return -1;
        }
        int[] Pair(string name) => [H(" L " + name), H(" R " + name)];
        var b = new Bones
        {
            Root = H(""), Pelvis = H(" Pelvis"), Spine = H(" Spine"), Spine1 = H(" Spine1"), Spine2 = H(" Spine2"), Neck = H(" Neck"), Head = H(" Head"),
            Clavicle = Pair("Clavicle"), Upper = Pair("UpperArm"), Fore = Pair("Forearm"), Hand = Pair("Hand"),
            Thigh = Pair("Thigh"), Calf = Pair("Calf"), Foot = Pair("Foot"),
        };
        return all ? b : null;
    }

    static Quaternion Pitch(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, degrees * MathF.PI / 180);

    /// <summary>The turn that takes the binding pose's limb (pointing down, its bend toward <paramref name="pole0"/>) to <paramref name="dir"/>
    /// bent toward <paramref name="pole"/>.</summary>
    static Quaternion Limb(Vector3 dir, Vector3 pole, Vector3 pole0)
    {
        static Quaternion Frame(Vector3 d, Vector3 p)
        {
            var x = Vector3.Cross(d, p);
            if (!(x.LengthSquared() > 1e-8f)) x = Vector3.Cross(d, MathF.Abs(d.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitZ);
            x = Vector3.Normalize(x);
            var z = Vector3.Cross(x, d);
            return Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, d.X, d.Y, d.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1));
        }
        return Frame(dir, pole) * Quaternion.Conjugate(Frame(-Vector3.UnitY, pole0));
    }

    /// <summary>A two-bone limb from <paramref name="root"/> toward <paramref name="target"/>: the turns of both bones from the binding pose.
    /// Out of reach it points at the target, straight.</summary>
    static (Quaternion Upper, Quaternion Lower) Reach(Vector3 root, Vector3 target, float upper, float lower, Vector3 pole, Vector3 pole0)
    {
        var to = target - root;
        float far = to.Length();
        var d = far > 1e-4f ? to / far : -Vector3.UnitY;
        far = Math.Clamp(far, MathF.Abs(upper - lower) + 0.05f, (upper + lower) * 0.999f);
        var side = pole - d * Vector3.Dot(pole, d);
        side = side.LengthSquared() > 1e-6f ? Vector3.Normalize(side) : Vector3.Normalize(Vector3.Cross(d, Vector3.UnitX) + new Vector3(0, 0, 1e-3f));
        float along = (upper * upper - lower * lower + far * far) / (2 * far);
        float outBy = MathF.Sqrt(MathF.Max(0, upper * upper - along * along));
        var joint = d * along + side * outBy;
        return (Limb(Vector3.Normalize(joint), side, pole0), Limb(Vector3.Normalize(d * far - joint), side, pole0));
    }

    /// <summary>The shape on a skeleton: every bone's model-space turn (and the root's place) into <paramref name="pose"/>. Gives the bones'
    /// places in <paramref name="place"/> (BoneCount long) for the check.</summary>
    public static bool Solve(SkeletonRig rig, in ClimbShape s, BonePose pose, Vector3[] place)
    {
        if (Of(rig) is not { } b) return false;
        int n = rig.BoneCount;
        var turn = new Quaternion[n];   // from the binding pose
        var own = new bool[n];
        void Set(int h, Quaternion q) { turn[h] = q; own[h] = true; }
        var bind = rig.BindPosition;

        Set(b.Root, Quaternion.Identity);
        Set(b.Pelvis, Pitch(s.Lean * 0.4f));
        Set(b.Spine, Pitch(s.Lean * 0.6f));
        Set(b.Spine1, Pitch(s.Lean * 0.8f));
        Set(b.Spine2, Pitch(s.Lean));
        Set(b.Neck, Pitch(Mix(s.Lean, s.Nod, 0.5f)));
        Set(b.Head, Pitch(s.Nod));

        foreach (int h in rig.Order)
        {
            int up = rig.Parent[h];
            if (up < 0)
            {
                if (!own[h]) turn[h] = Quaternion.Identity;
                place[h] = bind[h] - new Vector3(0, s.Crouch, 0);
                continue;
            }
            place[h] = place[up] + Vector3.Transform(bind[h] - bind[up], turn[up]);
            for (int i = 0; i < 2; i++)
            {
                float side = i == 0 ? 1 : -1;
                if (h == b.Clavicle[i])
                {
                    // the shoulders go up with the hands
                    float lift = Math.Clamp(((i == 0 ? s.LeftHand : s.RightHand).Y - place[h].Y) / 5f, 0, 1) * s.Hold;
                    Set(h, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * lift * 0.42f) * turn[up]);
                }
                else if (h == b.Upper[i])
                {
                    float l1 = Vector3.Distance(bind[b.Upper[i]], bind[b.Fore[i]]), l2 = Vector3.Distance(bind[b.Fore[i]], bind[b.Hand[i]]);
                    var free = place[h] + new Vector3(side * 0.7f, -5.4f, 1.2f);
                    var hold = i == 0 ? s.LeftHand : s.RightHand;
                    var hand = Vector3.Lerp(free, hold, s.Hold) + new Vector3(side * 0.4f, 0, 2.2f) * MathF.Sin(MathF.PI * s.Hold);   // the hand swings out in front
                    // hanging, the elbows point down and out; pressing down, up and back
                    var pole = Vector3.Lerp(new Vector3(side * 0.7f, -1, -0.4f), new Vector3(side * 0.5f, 0.5f, -1), s.Flat * s.Hold);
                    pole = Vector3.Lerp(new Vector3(side * 0.2f, 0, -1), pole, s.Hold);
                    var (u, f) = Reach(place[h], hand, l1, l2, pole, -Vector3.UnitZ);
                    Set(b.Upper[i], u);
                    Set(b.Fore[i], f);
                    Set(b.Hand[i], Quaternion.Slerp(f, HandTurn(rig, b.Hand[i], s.Flat), S(s.Hold)));
                }
                else if (h == b.Thigh[i])
                {
                    float l1 = Vector3.Distance(bind[b.Thigh[i]], bind[b.Calf[i]]), l2 = Vector3.Distance(bind[b.Calf[i]], bind[b.Foot[i]]);
                    var foot = i == 0 ? s.LeftFoot : s.RightFoot;
                    float tuck = Math.Clamp((foot.Y - place[h].Y + l1 + l2) / (l1 + l2), 0, 1);   // the more the knee bends, the more it opens out
                    var (u, f) = Reach(place[h], foot, l1, l2, new Vector3(side * (0.1f + 0.5f * tuck + s.KneeOut), 0.15f, 1), Vector3.UnitZ);
                    Set(b.Thigh[i], u);
                    Set(b.Calf[i], f);
                    Set(b.Foot[i], Pitch(i == 0 ? s.LeftToe : s.RightToe));
                }
            }
            if (!own[h]) turn[h] = turn[up];
        }

        for (int h = 0; h < n; h++)
        {
            pose.Set[h] = rig.ByHandle[h] is not null;
            pose.Rotation[h] = Quaternion.Normalize(turn[h] * Quaternion.Inverse(rig.BindRotationInverse[h]));
            pose.Position[h] = place[h];
        }
        pose.Weight = s.Weight;
        return true;
    }

    /// <summary>The hand on the edge, as a turn from the binding pose: the fingers ahead, up over the edge while hanging and level when flat,
    /// the palm to the stone (bone X along the fingers, -Z out of the palm).</summary>
    static Quaternion HandTurn(SkeletonRig rig, int hand, float flat)
    {
        float a = Mix(55, -5, flat) * MathF.PI / 180;
        var fingers = new Vector3(0, MathF.Sin(a), MathF.Cos(a));
        var back = new Vector3(0, MathF.Cos(a), -MathF.Sin(a));   // out of the hand's back
        var y = Vector3.Cross(back, fingers);
        var m = new Matrix4x4(fingers.X, fingers.Y, fingers.Z, 0, y.X, y.Y, y.Z, 0, back.X, back.Y, back.Z, 0, 0, 0, 0, 1);
        return Quaternion.CreateFromRotationMatrix(m) * rig.BindRotationInverse[hand];
    }

    #endregion

    #region Drawing

    /// <summary>One climber as the drawing knows it. Written by the simulation's serial step, read by the pose workers; the last three belong to
    /// the one worker that draws this character.</summary>
    public sealed class Drawn(ClimbPlan plan)
    {
        public readonly ClimbPlan Plan = plan;
        public volatile float Time;
        public float Dt = 1f / 30;
        /// <summary>Let go: the pose at this time is kept, fading out.</summary>
        public volatile float LetGoAt = float.NaN;
        internal float SeenTime = -1;
        internal double SeenAt;
        internal BonePose? Pose;
        internal Vector3[] Place = [];
    }

    static readonly ConcurrentDictionary<long, Drawn> s_drawn = new();
    /// <summary>Frames drawn in our pose (the log and the headless test).</summary>
    public static long Frames;

    public static void Show(global::Meitou.Simulation.CharacterId id, Drawn d) => s_drawn[FirstPersonArms.KeyOf(id)] = d;
    public static void Hide(global::Meitou.Simulation.CharacterId id) => s_drawn.TryRemove(FirstPersonArms.KeyOf(id), out _);
    public static void Clear() { s_drawn.Clear(); s_remote.Clear(); }

    /// <summary>The climbers of a joined game as drawn, by id: only the host thread's.</summary>
    static readonly Dictionary<global::Meitou.Simulation.CharacterId, Drawn> s_remote = [];
    /// <summary>The longest gap between two of the server's updates the pose runs through (seconds).</summary>
    const float GapMost = 0.25f;

    /// <summary>The frame's call: a joined game draws from the server's view, a single player world draws its own.</summary>
    public static void SyncFrame(SessionView? session)
    {
        if (session is { Joined: true }) Sync(session.ServerView?.Climbing);
        else if (s_remote.Count > 0) Sync(null);
    }

    /// <summary>Once a frame in a joined game: the climbs the server tells of are drawn, those it no longer names end. A single player
    /// world's own system draws its climbs itself (null).</summary>
    public static void Sync(ClimbView[]? climbs)
    {
        if (climbs is not { Length: > 0 })
        {
            if (s_remote.Count == 0) return;
            foreach (var id in s_remote.Keys) Hide(id);
            s_remote.Clear();
            return;
        }
        foreach (var id in s_remote.Keys.Where(k => !climbs.Any(c => c.Id == k)).ToList()) { Hide(id); s_remote.Remove(id); }
        foreach (var c in climbs)
        {
            if (!s_remote.TryGetValue(c.Id, out var d) || d.Plan != c.Plan)
            {
                d = new Drawn(c.Plan) { Time = c.Time, LetGoAt = c.LetGoAt };
                s_remote[c.Id] = d;
                Show(c.Id, d);
                Counters.Add("climb.remote_drawn");
                continue;
            }
            float step = c.Time - d.Time;
            if (step > 0) d.Dt = Math.Clamp(step, 1f / 60, GapMost);   // updates may skip ticks: the pose runs through the gap
            d.LetGoAt = c.LetGoAt;
            d.Time = c.Time;
        }
    }
    public static bool Shown(long key) => !s_drawn.IsEmpty && s_drawn.ContainsKey(key & 0x00FFFFFFFFFFFFFFL);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Add(ModContext context)
    {
        context.AddPoseModifier(new Modifier());
        return "climbing: the pose is on";
    }

    public static string Register(ModContext context)
    {
        try { return Add(context); }
        catch (Exception e) { return "climbing: no pose (" + e.GetType().Name + "): the body is carried without it"; }
    }

    sealed class Modifier : IPoseModifier
    {
        /// <summary>After Active Ragdoll's hit and foot poses (0), before the lowered arms (50).</summary>
        public int Priority => 40;

        public bool NeedsRepose(long characterKey) => Shown(characterKey);

        public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
        {
            if (context.IsPortrait || !s_drawn.TryGetValue(context.CharacterKey & 0x00FFFFFFFFFFFFFFL, out var d)) return current;

            // the drawn place runs from the tick before to this one: so does the pose's time
            float time = d.Time;
            if (time != d.SeenTime) (d.SeenTime, d.SeenAt) = (time, context.MotionSeconds);
            float t = MathF.Max(0, time - d.Dt + (float)Math.Clamp(context.MotionSeconds - d.SeenAt, 0, d.Dt));
            if (!Matrix4x4.Invert(context.World, out var toBody)) return current;

            var rig = context.Rig;
            float letGo = d.LetGoAt;
            var shape = At(d.Plan, float.IsNaN(letGo) ? t : MathF.Min(t, letGo), Vector3.Transform(d.Plan.Edge, toBody));
            if (!float.IsNaN(letGo))
            {
                float gone = MathF.Max(0, t - letGo);
                shape.Hold *= 1 - S(gone / 0.12f);
                shape.Weight *= 1 - S(gone / 0.3f);
            }
            if (!(shape.Weight > 0.001f)) return current;
            if (d.Place.Length != rig.BoneCount) (d.Pose, d.Place) = (new BonePose(rig.BoneCount), new Vector3[rig.BoneCount]);
            if (!Solve(rig, shape, d.Pose!, d.Place)) return current;
            Interlocked.Increment(ref Frames);
            return d.Pose;
        }
    }

    #endregion
}
