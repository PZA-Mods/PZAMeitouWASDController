// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// First person draws no head of its own (user 2026-11-29: "First person, particularly when shek but other races too, when jogging or running is
// STILL making it look like you're in the characters skull or helmet"). The eye sits at the drawn head bone (the skull's base, at the neck) plus
// Views.FaceAhead, about 10 cm out; a jog or a run pitches the head forward, and the face, a helmet and a Shek's head and horns reach past that.
// No eye offset holds for every race, lean and helmet, so, as first-person games do, the steered character's head and what it wears there are
// not drawn while the view is first person. It is Meitou's own headless drawing (CharacterRenderer): the Headless instance flag on the body
// and the worn items skinned to it (their head-bone vertices), and the parts hung on a head bone (OnHead) not shown. The character's look is
// never changed: only this character's draw, only while first person is on, never during a Director's Kit shot or in Photo Mode.
// Patches (found by reflection, optional, logged): CharacterRenderer.HiddenFlags (Meitou 0.20.1+) and CharacterRenderer.ShowsNow (0.22+; without
// it a rigid hat stays drawn on older builds).
using System.Collections;
using System.Reflection;
using HarmonyLib;

namespace PZA.WASDControl.Meitou;

public static class FirstPersonHead
{
    /// <summary>The renderer's Headless instance flag (CharacterShaders.Headless, 1 &lt;&lt; 28); read by name at start, this value without it.</summary>
    static uint s_headlessFlag = 1u << 28;
    /// <summary>The steered character's CharacterAsset while its head is hidden, else null (set on the host thread, read on the render threads).</summary>
    static volatile object? s_asset;
    /// <summary>When s_asset was last set (Environment.TickCount64): a mark not renewed for HoldMs is ignored, so a frame that returned before
    /// Frame (first person left, a Kit shot, WASD off, no character) shows the head again at once.</summary>
    static long s_setAt;
    public const long HoldMs = 200;

    /// <summary>The asset whose head is hidden now (null: none), with the mark's age checked.</summary>
    static object? Hidden => s_asset is { } a && Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64) ? a : null;

    /// <summary>Whether a mark set at <paramref name="setAt"/> still holds at <paramref name="now"/> (pure: the check and the fuzzer).</summary>
    public static bool Fresh(long setAt, long now) => now - setAt >= 0 && now - setAt < HoldMs;
    static FieldInfo? s_partShared, s_partIsBody, s_partOnHead, s_liveAsset, s_states, s_stateAsset;
    static MethodInfo? s_drawKey;

    /// <summary>Headless test runs only (TestHook "fphead off"): the hiding off, for a before picture in the same run.</summary>
    public static bool TestOff;

    /// <summary>Whether the head is hidden now: first person on and drawn by WASD, no Kit shot, no Photo Mode (pure: the check).</summary>
    public static bool Wanted(bool on, View view, bool kitShot, bool photoMode) => on && view == View.First && !kitShot && !photoMode;

    /// <summary>The installed patches, for the log.</summary>
    public static string Apply(Harmony harmony)
    {
        var renderer = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterRenderer");
        var part = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.AssetPart");
        var shaders = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterShaders");
        if (renderer is null || part is null) return "first person head: OFF (CharacterRenderer / AssetPart not found): the head stays drawn";
        if (shaders?.GetField("Headless", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is uint flag) s_headlessFlag = flag;
        s_partShared = AccessTools.Field(part, "Shared");
        s_partIsBody = AccessTools.Field(part, "IsBody");
        s_partOnHead = AccessTools.Field(part, "OnHead");
        s_states = AccessTools.Field(renderer, "_states");
        var live = AccessTools.Inner(renderer, "Live");
        s_liveAsset = live is null ? null : AccessTools.Field(live, "Asset");
        var state = AccessTools.Inner(renderer, "CharState");
        s_stateAsset = state is null ? null : AccessTools.Field(state, "Asset");

        var parts = new List<string>();
        if (AccessTools.Method(renderer, "HiddenFlags") is { } flags && s_partShared is not null && s_partIsBody is not null)
        {
            harmony.Patch(flags, postfix: new HarmonyMethod(typeof(FirstPersonHead), nameof(FlagsPostfix)));
            parts.Add("skinned head and gear (HiddenFlags)");
        }
        if (AccessTools.Method(renderer, "ShowsNow") is { } shows && s_partOnHead is not null && s_liveAsset is not null)
        {
            harmony.Patch(shows, postfix: new HarmonyMethod(typeof(FirstPersonHead), nameof(ShowsPostfix)));
            parts.Add("hats and helmets on a head bone (ShowsNow)");
        }
        return parts.Count == 0 || s_states is null || s_stateAsset is null
            ? "first person head: OFF (the renderer's members not found): the head stays drawn"
            : "first person head: hides " + string.Join(" + ", parts);
    }

    /// <summary>Driver.OnFrame (host thread): the steered character's asset while the head should be hidden, else nothing.</summary>
    internal static void Frame(object host, bool wanted, global::Meitou.Simulation.CharacterId lead)
    {
        if (!wanted)
        {
            s_asset = null;
            return;
        }
        var asset = AssetOf(host, lead);
        s_asset = asset;
        Interlocked.Exchange(ref s_setAt, Environment.TickCount64);
        Counters.Add(asset is null ? "fp.head_no_asset" : "fp.head_hidden");
    }

    static object? AssetOf(object host, global::Meitou.Simulation.CharacterId lead)
    {
        try
        {
            var ht = host.GetType();
            var gpu = AccessTools.Field(ht, "Gpu")?.GetValue(host);
            var chars = gpu is null ? null : AccessTools.Field(gpu.GetType(), "Characters")?.GetValue(gpu);
            s_drawKey ??= AccessTools.Method(ht, "DrawKey", [typeof(global::Meitou.Simulation.CharacterId)]);
            if (chars is null || s_drawKey is null || s_states?.GetValue(chars) is not IDictionary states) return null;
            object key = s_drawKey.Invoke(host, [lead])!;
            return states.Contains(key) && states[key] is { } state ? s_stateAsset?.GetValue(state) : null;
        }
        catch (Exception e)
        {
            Log.Exception("first person head", e);
            return null;
        }
    }

    /// <summary>HiddenFlags postfix: the steered character's body and skinned gear drawn headless.</summary>
    static void FlagsPostfix(object part, object asset, ref uint __result)
    {
        if (Hidden is not { } hidden || !ReferenceEquals(asset, hidden)) return;
        if (s_partIsBody!.GetValue(part) is true || s_partShared!.GetValue(part) is true) __result |= s_headlessFlag;
    }

    /// <summary>ShowsNow postfix: the steered character's hats and helmets on a head bone not shown.</summary>
    static void ShowsPostfix(object part, object[] __args, ref bool __result)
    {
        if (!__result || Hidden is not { } hidden || __args.Length < 2 || __args[1] is not { } live) return;
        if (!ReferenceEquals(s_liveAsset!.GetValue(live), hidden)) return;
        if (s_partOnHead!.GetValue(part) is true && s_partShared!.GetValue(part) is not true && s_partIsBody!.GetValue(part) is not true) __result = false;
    }
}
