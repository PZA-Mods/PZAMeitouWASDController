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
// Meitou 0.47 copies what the drawing reads of each part into CharacterAsset.Rows (PartRow) once a look is built; HiddenFlags runs only then and
// ShowsNow no longer gets the part. There nothing on the drawing path is patched: the look's rows are marked (Hidden |= Headless on the body and
// skinned gear, Traits |= Severed on what hangs on a head bone: Meitou's own marks for a headless body) and unmarked again, from a prefix on
// CharacterRenderer.Update, which runs once a frame before any part is placed (HeadRows).
using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;

namespace PZA.WASDControl.Meitou;

public static class FirstPersonHead
{
    /// <summary>The renderer's Headless instance flag (CharacterShaders.Headless, 1 &lt;&lt; 28); read by name at start, this value without it.</summary>
    static uint s_headlessFlag = 1u << 28;
    /// <summary>The steered character's CharacterAsset while its head or backpack is hidden, else null (set on the host thread, read on the render threads).</summary>
    static volatile object? s_asset;
    static volatile bool s_hideHead = true, s_hideBackpack;
    /// <summary>When s_asset was last set (Environment.TickCount64): a mark not renewed for HoldMs is ignored, so a frame that returned before
    /// Frame (first person left, a Kit shot, WASD off, no character) shows the head again at once.</summary>
    static long s_setAt;
    public const long HoldMs = 200;

    /// <summary>The asset whose head or backpack is hidden now (null: none), with the mark's age checked.</summary>
    static object? Hidden => s_asset is { } a && Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64) ? a : null;

    /// <summary>Whether a mark set at <paramref name="setAt"/> still holds at <paramref name="now"/> (pure: the check and the fuzzer).</summary>
    public static bool Fresh(long setAt, long now) => now - setAt >= 0 && now - setAt < HoldMs;
    static FieldInfo? s_states, s_stateAsset;
    static Func<object, bool>? s_getShared, s_getIsBody, s_getOnHead, s_getIsBackpack;
    static MethodInfo? s_drawKey;
    static MemberInfo? s_drawKeyVia;

    /// <summary>True once DrawKey resolved on GameHost (or GameHost.Characters on Meitou 0.26.3+).</summary>
    public static bool DrawKeyBound => s_drawKey is not null;

    /// <summary>Optional render passes where head/backpack hiding is temporarily suspended (portraits, shadow cascades).</summary>
    public static bool PortraitHookBound { get; private set; }
    public static bool ShadowHookBound { get; private set; }

    static int s_suspendDepth;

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
        var fSlot = AccessTools.Field(part, "Slot");
        s_getShared = fShared is null ? null : CompileBoolField(part, fShared);
        s_getIsBody = fIsBody is null ? null : CompileBoolField(part, fIsBody);
        s_getOnHead = fOnHead is null ? null : CompileBoolField(part, fOnHead);
        s_getIsBackpack = fSlot is null ? null : CompileSlotEquals(part, fSlot, "Backpack");
        s_states = AccessTools.Field(renderer, "_states");
        var live = AccessTools.Inner(renderer, "Live");
        var fLiveAsset = live is null ? null : AccessTools.Field(live, "Asset");
        var state = AccessTools.Inner(renderer, "CharState");
        s_stateAsset = state is null ? null : AccessTools.Field(state, "Asset");
        if (AccessTools.TypeByName("Meitou.Game.GameHost") is { } hostType)
            s_drawKey = PZA.MeitouUi.PzaHostShape.Find(hostType, "DrawKey", [typeof(global::Meitou.Simulation.CharacterId)], out s_drawKeyVia);

        var parts = new List<string>();
        if (HeadRows.Bind(AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterAsset"), part) is { } rowsMissing)
        {
            // Rows is there but not as this code knows it: patch nothing (the older hooks take other arguments there), the head stays drawn
            if (rowsMissing.Length > 0) return "first person head: OFF (CharacterAsset.Rows is not as expected: " + rowsMissing + "): the head stays drawn";
        }
        else
        {
            if (s_getShared is null || s_getIsBody is null || s_getOnHead is null || s_states is null || s_stateAsset is null
                || AccessTools.Method(renderer, "Update", [typeof(System.Numerics.Vector3)]) is not { } update)
                return "first person head: OFF (CharacterRenderer.Update / AssetPart members not found): the head stays drawn";
            harmony.Patch(update, prefix: new HarmonyMethod(typeof(FirstPersonHead), nameof(UpdatePrefix)));
            string passNote = PatchPassSuspends(harmony, renderer);
            return (s_getIsBackpack is not null
                ? "first person head: hides skinned head and gear + hats and helmets on a head bone + backpacks (CharacterAsset.Rows, Meitou 0.47+)"
                : "first person head: hides skinned head and gear + hats and helmets on a head bone (CharacterAsset.Rows, Meitou 0.47+)") + passNote;
        }
        if (AccessTools.Method(renderer, "HiddenFlags") is { } flags && s_getShared is not null && s_getIsBody is not null)
        {
            harmony.Patch(flags, postfix: new HarmonyMethod(typeof(FirstPersonHead), nameof(FlagsPostfix)));
            parts.Add("skinned head and gear (HiddenFlags)");
        }
        // (the first argument's type is checked: another one would be boxed for every part drawn and fail the cast, which 0.47 did, 2026-12-24)
        if (AccessTools.Method(renderer, "ShowsNow") is { } shows && shows.GetParameters() is { Length: 2 } sp && sp[0].ParameterType == part && s_getOnHead is not null && live is not null && fLiveAsset is not null)
        {
            var holder = typeof(ShowsHook<>).MakeGenericType(live);
            holder.GetMethod("Init")!.Invoke(null, [fLiveAsset]);
            harmony.Patch(shows, postfix: new HarmonyMethod(holder.GetMethod("Postfix")!));
            parts.Add("hats and helmets on a head bone (ShowsNow)");
        }
        if (parts.Count > 0) PatchPassSuspends(harmony, renderer);
        return parts.Count == 0 || s_states is null || s_stateAsset is null
            ? "first person head: OFF (the renderer's members not found): the head stays drawn"
            : "first person head: hides " + string.Join(" + ", parts);
    }

    /// <summary>Hooks DrawPortraits and shadow-cascade passes (PrepareDepth / DrawDepth) so portraits and ground shadows keep the head.</summary>
    static string PatchPassSuspends(Harmony harmony, Type renderer)
    {
        var kept = new List<string>();
        var portraits = AccessTools.Method(renderer, "DrawPortraits", Type.EmptyTypes);
        if (portraits is not null)
        {
            harmony.Patch(portraits,
                prefix: new HarmonyMethod(typeof(FirstPersonHead), nameof(SuspendPrefix)),
                finalizer: new HarmonyMethod(typeof(FirstPersonHead), nameof(ResumeFinalizer)));
            PortraitHookBound = true;
            kept.Add("portraits");
        }
        bool shadow = false;
        var prepDepth = AccessTools.Method(renderer, "PrepareDepth");
        if (prepDepth is not null)
        {
            harmony.Patch(prepDepth,
                prefix: new HarmonyMethod(typeof(FirstPersonHead), nameof(SuspendPrefix)),
                finalizer: new HarmonyMethod(typeof(FirstPersonHead), nameof(ResumeFinalizer)));
            shadow = true;
        }
        var drawDepth = AccessTools.Method(renderer, "DrawDepth");
        if (drawDepth is not null && drawDepth.GetParameters().Any(p => p.Name == "cascade" && p.ParameterType == typeof(int)))
        {
            harmony.Patch(drawDepth,
                prefix: new HarmonyMethod(typeof(FirstPersonHead), nameof(DrawDepthPrefix)),
                finalizer: new HarmonyMethod(typeof(FirstPersonHead), nameof(DrawDepthFinalizer)));
            shadow = true;
        }
        ShadowHookBound = shadow;
        if (shadow) kept.Add("shadows");
        return kept.Count > 0 ? "; kept in " + string.Join(" & ", kept) : "";
    }

    static void SuspendPrefix()
    {
        try
        {
            if (s_suspendDepth++ == 0) HeadRows.Suspend();
        }
        catch (Exception e) { Log.Exception("first person head suspend", e); }
    }

    static Exception? ResumeFinalizer(Exception? __exception)
    {
        try
        {
            if (s_suspendDepth > 0 && --s_suspendDepth == 0) HeadRows.Resume();
        }
        catch (Exception e) { Log.Exception("first person head resume", e); }
        return __exception;
    }

    static void DrawDepthPrefix(int cascade, out bool __state)
    {
        __state = cascade >= 0;
        if (!__state) return;
        SuspendPrefix();
    }

    static Exception? DrawDepthFinalizer(bool __state, Exception? __exception)
    {
        if (__state) ResumeFinalizer(null);
        return __exception;
    }

    /// <summary>CharacterRenderer.Update prefix (Meitou 0.47+): the marks follow the look hidden now, its age checked, before parts are placed.</summary>
    static void UpdatePrefix()
    {
        try { HeadRows.Sync(Hidden, s_hideHead, s_hideBackpack); }
        catch (Exception e)
        {
            s_asset = null;
            Log.Exception("first person head rows", e);
        }
    }

    /// <summary>Meitou 0.47+: the marks on one look's rows (CharacterAsset.Rows, PartRow[]). Reflection only when the look hidden changes.</summary>
    internal static class HeadRows
    {
        static FieldInfo? s_rows, s_part, s_hidden, s_traits;
        static uint s_severed;
        static object? s_on;                  // the look marked now
        static Array? s_marked;               // its rows as marked: a look sealed again gets new ones
        static bool s_onHead, s_onBackpack;   // which hides produced s_added
        static readonly List<(int Row, uint Hidden, uint Traits)> s_added = [];   // only the bits this mod set, to take the same ones off again

        /// <summary>Null: ready. "": this Meitou has no Rows (before 0.47). Else what is not as expected.</summary>
        internal static string? Bind(Type? asset, Type part)
        {
            const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            s_rows = asset?.GetField("Rows", f);
            if (s_rows is null) return AccessTools.TypeByName("Meitou.Game.Rendering.Characters.PartRow") is null ? "" : "CharacterAsset.Rows";
            var row = s_rows.FieldType.GetElementType();
            s_part = row?.GetField("Part", f);
            s_hidden = row?.GetField("Hidden", f);
            s_traits = row?.GetField("Traits", f);
            if (s_part?.FieldType != part) return "PartRow.Part";
            if (s_hidden?.FieldType != typeof(uint)) return "PartRow.Hidden";
            if (s_traits is null || !s_traits.FieldType.IsEnum || Enum.GetUnderlyingType(s_traits.FieldType) != typeof(uint)) return "PartRow.Traits";
            if (!Enum.TryParse(s_traits.FieldType, "Severed", out object? severed)) return "PartTraits.Severed";
            s_severed = Convert.ToUInt32(severed);
            return null;
        }

        /// <summary>Marks <paramref name="asset"/>'s rows (null: none) and unmarks the ones marked before.</summary>
        internal static void Sync(object? asset, bool hideHead = true, bool hideBackpack = false)
        {
            if (asset is not null && !hideHead && !hideBackpack) asset = null;
            if (asset is null && s_on is null) return;
            var rows = asset is null ? null : s_rows!.GetValue(asset) as Array;
            if (ReferenceEquals(asset, s_on) && ReferenceEquals(rows, s_marked) && hideHead == s_onHead && hideBackpack == s_onBackpack) return;

            if (s_marked is { } old)
                foreach (var (i, hidden, traits) in s_added) Change(old, i, hidden, traits, on: false);
            s_added.Clear();
            (s_on, s_marked, s_onHead, s_onBackpack) = (asset, rows, hideHead, hideBackpack);
            if (rows is null) return;

            for (int i = 0; i < rows.Length; i++)
            {
                object row = rows.GetValue(i)!;
                if (s_part!.GetValue(row) is not { } part) continue;
                uint hidden = 0, traits = 0;
                if (hideBackpack && s_getIsBackpack is not null && s_getIsBackpack(part))
                    traits = s_severed & ~Convert.ToUInt32(s_traits!.GetValue(row));
                else if (hideHead)
                {
                    if (s_getIsBody!(part) || s_getShared!(part)) hidden = s_headlessFlag & ~(uint)s_hidden!.GetValue(row)!;
                    else if (s_getOnHead!(part)) traits = s_severed & ~Convert.ToUInt32(s_traits!.GetValue(row));
                }
                if ((hidden | traits) == 0) continue;
                Change(rows, i, hidden, traits, on: true);
                s_added.Add((i, hidden, traits));
            }
        }

        /// <summary>Temporarily unmarks the active rows during portrait / shadow-cascade passes so the head renders there.</summary>
        internal static void Suspend()
        {
            if (s_marked is { } cur && s_added.Count > 0)
                foreach (var (i, hidden, traits) in s_added) Change(cur, i, hidden, traits, on: false);
        }

        /// <summary>Restores the active marks after a portrait / shadow-cascade pass finishes.</summary>
        internal static void Resume()
        {
            if (s_marked is { } cur && s_added.Count > 0)
                foreach (var (i, hidden, traits) in s_added) Change(cur, i, hidden, traits, on: true);
        }

        static void Change(Array rows, int i, uint hidden, uint traits, bool on)
        {
            object row = rows.GetValue(i)!;
            uint h = (uint)s_hidden!.GetValue(row)!, t = Convert.ToUInt32(s_traits!.GetValue(row));
            s_hidden.SetValue(row, on ? h | hidden : h & ~hidden);
            s_traits.SetValue(row, Enum.ToObject(s_traits.FieldType, on ? t | traits : t & ~traits));
            rows.SetValue(row, i);
        }
    }

    static Func<object, bool> CompileBoolField(Type owner, FieldInfo field)
    {
        var p = Expression.Parameter(typeof(object), "o");
        return Expression.Lambda<Func<object, bool>>(Expression.Field(Expression.Convert(p, owner), field), p).Compile();
    }

    static Func<object, bool>? CompileSlotEquals(Type owner, FieldInfo field, string enumName)
    {
        var ft = field.FieldType;
        var enumType = Nullable.GetUnderlyingType(ft) ?? ft;
        if (!enumType.IsEnum || !Enum.TryParse(enumType, enumName, out object? value)) return null;
        var p = Expression.Parameter(typeof(object), "o");
        var access = Expression.Field(Expression.Convert(p, owner), field);
        Expression body;
        if (Nullable.GetUnderlyingType(ft) is not null)
        {
            var hasVal = Expression.Property(access, "HasValue");
            var val = Expression.Property(access, "Value");
            body = Expression.AndAlso(hasVal, Expression.Equal(val, Expression.Constant(value, enumType)));
        }
        else body = Expression.Equal(access, Expression.Constant(value, enumType));
        return Expression.Lambda<Func<object, bool>>(body, p).Compile();
    }

    /// <summary>Clears any active head/backpack hide immediately (leaving first person, entering dialogue, build mode, Kit shot).</summary>
    internal static void Clear()
    {
        s_asset = null;
        s_hideHead = s_hideBackpack = false;
    }

    /// <summary>Driver.OnFrame (host thread): the steered character's asset while its head or backpack should be hidden, else nothing.</summary>
    internal static void Frame(object host, bool wanted, global::Meitou.Simulation.CharacterId lead) => Frame(host, wanted, false, lead);

    internal static void Frame(object host, bool hideHead, bool hideBackpack, global::Meitou.Simulation.CharacterId lead)
    {
        if (!hideHead && !hideBackpack)
        {
            Clear();
            return;
        }
        var asset = AssetOf(host, lead);
        s_hideHead = hideHead;
        s_hideBackpack = hideBackpack;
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
        if (s_suspendDepth > 0 || !s_hideHead || s_asset is null || !ReferenceEquals(asset, s_asset)) return;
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
            if (s_suspendDepth > 0 || !__result || s_asset is null) return;
            if (!ReferenceEquals(s_getAsset!(in __1), s_asset)) return;
            if (!Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64)) return;
            if (s_hideBackpack && s_getIsBackpack is not null && s_getIsBackpack(__0)) { __result = false; return; }
            if (s_hideHead && s_getOnHead!(__0) && !s_getShared!(__0) && !s_getIsBody!(__0)) __result = false;
        }
    }
}
