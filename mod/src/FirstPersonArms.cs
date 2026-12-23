// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// First person at a full run: the arms swing low (2026-12-23, a player on the Workshop: "i still see my hands clipping constantly in the screen
// while running full sprint in first person (although it says the camera will raise 9cm or so)"). Headless pictures the same day: the run's
// hands swing past the eye's own height, so with the 9 cm lift a hand still covered a third of the view; an eye high enough to clear them
// would make the player 30 cm taller. So while the run lift applies (Views.RunLiftShare: first person, full run, looking ahead, setting
// "Clear") each arm of the steered character is turned down about its shoulder until the hand stays under the view.
// Drawing only: Meitou's pose modifiers for code mods (ModContext.AddPoseModifier, 0.33.0+), on the finished bone matrices of that one
// character. The simulation, the animation and everybody else are untouched. What hangs on a hand bone keeps the animation's place.
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Characters;
using Meitou.Modding;

namespace PZA.WASDControl.Meitou;

public static class ArmRules
{
    /// <summary>How far under the head bone a hand may rise (world units; 3 = 30 cm: fingers included it stays at the view's lower edge), and
    /// how much of the rest of its swing is kept, so the arms still move.</summary>
    public const float Below = 3f, Kept = 0.15f;

    /// <summary>The turn that lowers a hand (pure): about the shoulder, so the hand comes down to <see cref="Below"/> under <paramref name="headY"/>;
    /// identity when it is low enough. <paramref name="share"/> 0 to 1.</summary>
    public static Quaternion Lower(Vector3 shoulder, Vector3 hand, float headY, float share, Vector3 side)
    {
        var r = hand - shoulder;
        float reach = r.Length(), limit = headY - Below, over = hand.Y - limit;
        if (!(share > 0) || !(over > 0) || !(reach > 0.1f) || !float.IsFinite(over + reach + share)) return Quaternion.Identity;

        float want = Math.Clamp((limit + over * Kept - shoulder.Y) / reach, -1, 1);
        float angle = (MathF.Asin(Math.Clamp(r.Y / reach, -1, 1)) - MathF.Asin(want)) * MathF.Min(share, 1);
        if (!(angle > 0)) return Quaternion.Identity;
        // the axis: level, square to the way the hand points; a hand straight above the shoulder turns about the body's side axis
        var axis = Vector3.Cross(Vector3.UnitY, r with { Y = 0 });
        axis = axis.LengthSquared() > 0.01f ? Vector3.Normalize(axis) : side;
        return Quaternion.CreateFromAxisAngle(axis, angle);
    }
}

/// <summary>What the frame asks for (host thread) and the modifier reads (pose workers).</summary>
public static class FirstPersonArms
{
    sealed record Ask(long Key, float Share);
    static volatile Ask? s_ask;
    static long s_setAt;
    /// <summary>Frames an arm was lowered (the log and the headless test).</summary>
    public static long Fired;
    /// <summary>Headless runs only: off, for a before picture in the same run.</summary>
    public static bool TestOff;

    const long KeyMask = 0x00FFFFFFFFFFFFFFL;   // Meitou's draw key without its epoch byte

    /// <summary>Meitou's draw key of a character (CharacterFeed.DrawKey without the epoch byte).</summary>
    public static long KeyOf(global::Meitou.Simulation.CharacterId id) => ((((long)id.Slot << 32) | (uint)id.Generation) + 1) & KeyMask;

    public static void Frame(long? key, float share)
    {
        s_ask = key is { } k && share > 0.01f && !TestOff ? new Ask(k & KeyMask, share) : null;
        Interlocked.Exchange(ref s_setAt, Environment.TickCount64);
    }

    /// <summary>The share for the character <paramref name="key"/> now; 0 for everyone else, and once the frames stop asking.</summary>
    public static float ShareOf(long key) => s_ask is { } a && (key & KeyMask) == a.Key
        && FirstPersonHead.Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64) ? a.Share : 0;

    /// <summary>Registers the modifier; without the API (before Meitou 0.33.0) the view keeps the lift alone.</summary>
    public static string Register(ModContext context)
    {
        try { return Add(context); }
        catch (Exception e) { return "first person arms: OFF (" + e.GetType().Name + "): the run lift alone"; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Add(ModContext context)
    {
        context.AddPoseModifier(new ArmsLow());
        return "first person arms: lowered at a full run";
    }
}

public sealed class ArmsLow : IPoseModifier
{
    sealed class Arms(int[][] chains, int[] hands)
    {
        public readonly int[][] Chains = chains;   // each arm's bones, the upper arm first
        public readonly int[] Hands = hands;
    }

    static readonly ConditionalWeakTable<SkeletonRig, Arms> s_arms = [];

    /// <summary>After the others (a ragdoll's or a mod's pose is the one turned).</summary>
    public int Priority => 50;

    public bool NeedsRepose(long characterKey) => FirstPersonArms.ShareOf(characterKey) > 0;

    public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
    {
        float share = context.IsPortrait ? 0 : FirstPersonArms.ShareOf(context.CharacterKey);
        if (share <= 0) return;

        var rig = context.Rig;
        int head = rig.HeadBone, count = rig.BoneCount;
        if (head < 0 || palette.Length < count) return;

        var arms = s_arms.GetValue(rig, Find);
        float headY = At(rig, palette, head).Y;
        for (int a = 0; a < arms.Chains.Length; a++)
        {
            var chain = arms.Chains[a];
            var shoulder = At(rig, palette, chain[0]);
            var turn = ArmRules.Lower(shoulder, At(rig, palette, arms.Hands[a]), headY, share, rig.SideAxis);
            if (turn.IsIdentity) continue;

            var m = Matrix4x4.CreateTranslation(-shoulder) * Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(shoulder);
            // a worn backpack's second copy of the bones (Meitou's sway palette) follows
            for (int first = 0; first + count <= palette.Length; first += count)
                foreach (int b in chain) palette[first + b] *= m;
            Interlocked.Increment(ref FirstPersonArms.Fired);
        }
    }

    /// <summary>A bone's place now, model space: its binding place through its skin matrix.</summary>
    static Vector3 At(SkeletonRig rig, Span<Matrix4x4> palette, int bone) => Vector3.Transform(rig.BindPosition[bone], palette[bone]);

    static Arms Find(SkeletonRig rig)
    {
        var chains = new List<int[]>();
        var hands = new List<int>();
        foreach (string s in new[] { "L", "R" })
        {
            if (rig.Handle($"Bip01 {s} UpperArm") is not { } upper || rig.Handle($"Bip01 {s} Hand") is not { } hand) continue;
            chains.Add([upper, .. Enumerable.Range(0, rig.BoneCount).Where(b => b != upper && Under(rig, b, upper))]);
            hands.Add(hand);
        }
        return new Arms([.. chains], [.. hands]);
    }

    static bool Under(SkeletonRig rig, int bone, int top)
    {
        for (int b = bone, n = 0; b >= 0 && n < rig.BoneCount; b = rig.Parent[b], n++)
            if (b == top) return true;
        return false;
    }
}
