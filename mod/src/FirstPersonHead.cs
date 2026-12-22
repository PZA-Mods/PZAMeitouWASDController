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
using System.Linq.Expressions;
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
    static FieldInfo? s_states, s_stateAsset;
    static Func<object, bool>? s_getShared, s_getIsBody, s_getOnHead;
    static MethodInfo? s_drawKey;
    static MemberInfo? s_drawKeyVia;

    /// <summary>True once DrawKey resolved on GameHost (or GameHost.Characters on Meitou 0.26.3+).</summary>
    public static bool DrawKeyBound => s_drawKey is not null;

    /// <summary>Headless test runs only (TestHook "fphead off"): the hiding off, for a before picture in the same run.</summary>
    public static bool TestOff;

    /// <summary>Whether the head is hidden now: first person on, setting On, drawn by WASD, no Kit shot, no Photo Mode (pure: the check).</summary>
    public static bool Wanted(bool on, View view, bool kitShot, bool photoMode, string setting = "On") =>
        on && view == View.First && !kitShot && !photoMode && !string.Equals(setting, "Off", StringComparison.OrdinalIgnoreCase);

    /// <summary>The installed patches, for the log.</summary>
    public static string Apply(Harmony harmony)
    {
        var renderer = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterRenderer");
        var part = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.AssetPart");
        var shaders = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterShaders");
        if (renderer is null || part is null) return "first person head: OFF (CharacterRenderer / AssetPart not found): the head stays drawn";
        if (shaders?.GetField("Headless", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is uint flag) s_headlessFlag = flag;
        var fShared = AccessTools.Field(part, "Shared");
        var fIsBody = AccessTools.Field(part, "IsBody");
        var fOnHead = AccessTools.Field(part, "OnHead");
        s_getShared = fShared is null ? null : CompileBoolField(part, fShared);
        s_getIsBody = fIsBody is null ? null : CompileBoolField(part, fIsBody);
        s_getOnHead = fOnHead is null ? null : CompileBoolField(part, fOnHead);
        s_states = AccessTools.Field(renderer, "_states");
        var live = AccessTools.Inner(renderer, "Live");
        var fLiveAsset = live is null ? null : AccessTools.Field(live, "Asset");
        var state = AccessTools.Inner(renderer, "CharState");
        s_stateAsset = state is null ? null : AccessTools.Field(state, "Asset");
        if (AccessTools.TypeByName("Meitou.Game.GameHost") is { } hostType)
            s_drawKey = PZA.MeitouUi.PzaHostShape.Find(hostType, "DrawKey", [typeof(global::Meitou.Simulation.CharacterId)], out s_drawKeyVia);

        var parts = new List<string>();
        if (AccessTools.Method(renderer, "HiddenFlags") is { } flags && s_getShared is not null && s_getIsBody is not null)
        {
            harmony.Patch(flags, postfix: new HarmonyMethod(typeof(FirstPersonHead), nameof(FlagsPostfix)));
            parts.Add("skinned head and gear (HiddenFlags)");
        }
        if (AccessTools.Method(renderer, "ShowsNow") is { } shows && s_getOnHead is not null && live is not null && fLiveAsset is not null)
        {
            var holder = typeof(ShowsHook<>).MakeGenericType(live);
            holder.GetMethod("Init")!.Invoke(null, [fLiveAsset]);
            harmony.Patch(shows, postfix: new HarmonyMethod(holder.GetMethod("Postfix")!));
            parts.Add("hats and helmets on a head bone (ShowsNow)");
        }
        return parts.Count == 0 || s_states is null || s_stateAsset is null
            ? "first person head: OFF (the renderer's members not found): the head stays drawn"
            : "first person head: hides " + string.Join(" + ", parts);
    }

    static Func<object, bool> CompileBoolField(Type owner, FieldInfo field)
    {
        var p = Expression.Parameter(typeof(object), "o");
        return Expression.Lambda<Func<object, bool>>(Expression.Field(Expression.Convert(p, owner), field), p).Compile();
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
            s_drawKey ??= PZA.MeitouUi.PzaHostShape.Find(ht, "DrawKey", [typeof(global::Meitou.Simulation.CharacterId)], out s_drawKeyVia);
            if (chars is null || s_drawKey is null || s_states?.GetValue(chars) is not IDictionary states) return null;
            if (PZA.MeitouUi.PzaHostShape.Owner(host, s_drawKeyVia) is not { } owner) return null;
            object key = s_drawKey.Invoke(owner, [lead])!;
            return states.Contains(key) && states[key] is { } state ? s_stateAsset?.GetValue(state) : null;
        }
        catch (Exception e)
        {
            Log.Exception("first person head", e);
            return null;
        }
    }

    /// <summary>HiddenFlags postfix: the steered character's body and skinned gear drawn headless (zero-alloc fast path when idle).</summary>
    static void FlagsPostfix(object part, object asset, ref uint __result)
    {
        if (s_asset is null || !ReferenceEquals(asset, s_asset)) return;
        if (!Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64)) return;
        if (s_getIsBody!(part) || s_getShared!(part)) __result |= s_headlessFlag;
    }

    /// <summary>Zero-allocation generic postfix for CharacterRenderer.ShowsNow(AssetPart, in Live): no object[] __args, no boxing of Live.</summary>
    static class ShowsHook<TLive>
    {
        delegate object? AssetGetter(in TLive live);
        static AssetGetter? s_getAsset;

        public static void Init(FieldInfo assetField)
        {
            var p = Expression.Parameter(typeof(TLive).MakeByRefType(), "l");
            s_getAsset = Expression.Lambda<AssetGetter>(Expression.Convert(Expression.Field(p, assetField), typeof(object)), p).Compile();
        }

        public static void Postfix(object __0, in TLive __1, ref bool __result)
        {
            if (!__result || s_asset is null) return;
            if (!ReferenceEquals(s_getAsset!(in __1), s_asset)) return;
            if (!Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64)) return;
            if (s_getOnHead!(__0) && !s_getShared!(__0) && !s_getIsBody!(__0)) __result = false;
        }
    }
}
