// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Roofs indoors (2026-11-29; a player, MM-0211 on Discord: "can you make the buildings fully render when in wasd mode? That way I can't see the sky
// from inside a building"; the user: "Yes, build the roof fix"). Meitou's interior view (InteriorView.UpdateInteriorView, every frame) shows a
// building that holds a player character at the followed character's floor and drops every part above it, the roof included, so the top-down
// camera can see in. From WASD's Shoulder and First person views that is sky where the ceiling should be. While one of those views is on, the
// renderer gets a copy of the interior floors with every floor shown (3), the characters above the shown floor are drawn, and the ground items are
// sorted again against every floor. Meitou's own numbers (InteriorView.InteriorFloors, the viewed floor, the camera's pivot height, PageUp /
// PageDown) are never changed: the next frame is Meitou's own again. Off in the Normal view, with WASD off, or with the setting "Roofs indoors" on
// Hidden; while a Kit shot, Photo Mode, a conversation or the free camera has the camera, only with the eye inside the building (DrawAll). Patch (found by name, optional, logged): InteriorView.UpdateInteriorView postfix.
using System.Collections;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace PZA.WASDControl.Meitou;

public static class RoofsIndoors
{
    /// <summary>Meitou's "every floor" (InteriorView: 3 shows each floor of a building in the view).</summary>
    public const int AllFloors = 3;
    /// <summary>A mark not renewed for this long (ms) is ignored, so a frame that returned before Frame shows Meitou's view again at once.</summary>
    public const long HoldMs = 1000;

    static volatile object? s_host;
    static long s_setAt;
    static volatile bool s_aside, s_lastInside;
    /// <summary>Headless test runs only (TestHook "roofs aside off"): the rule dropped while something else has the camera (0.13.7's picture).</summary>
    public static bool AsideInside = true;
    static FieldInfo? s_floors, s_hiddenIndoors, s_interiors, s_groundSync;
    static PropertyInfo? s_activeObjects, s_rendererView;
    static MethodInfo? s_groundVisibility, s_hiddenClear;
    static readonly Dictionary<string, int> s_copy = new(StringComparer.Ordinal);

    /// <summary>Headless test runs only (TestHook "roofs off"): the rule off, for a before picture in the same run.</summary>
    public static bool TestOff;
    /// <summary>Headless test runs only (TestHook "roofs raw"): skip upper-floor indoor lighting, reproducing pre-fix AllFloors.</summary>
    public static bool LitUpper = true;
    /// <summary>Headless test runs only (TestHook "roofs under off"): the viewed building's shell keeps the game's culling (0.13.6's picture).</summary>
    public static bool Undersides = true;
    /// <summary>
    /// How every floor is drawn. AllFloors (default): the renderer's own AllFloors switch, set around its Draw (Meitou sets it the same way for the
    /// water reflection): every floor drawn, the room lighting as Meitou chose it. Copy (headless comparison only): the renderer gets every floor as
    /// the viewed one, which also lights the whole outer shell as the room (a black wall seen from outside, headless 2026-11-30).
    /// </summary>
    public static string Mode = "AllFloors";
    static PropertyInfo? s_allFloors;
    [ThreadStatic] static bool? t_prevAllFloors;
    [ThreadStatic] static bool t_eyeIndoors;
    [ThreadStatic] static IReadOnlyDictionary<string, int>? t_interiorView;
    static Func<object, IReadOnlyDictionary<string, int>?>? s_getRendererView;
    static Func<object, Vector3, bool>? s_eyeIndoors;
    static Func<object, object?>? s_getInstPlaced;
    static Func<object, string?>? s_shellPlacementId;
    static Func<object, string?>? s_meshPath;
    static MethodInfo? s_mIndoor, s_mShell, s_mBackCulled;
    static int s_emitIndoorSites, s_emitShellSites, s_emitCullSites;

    /// <summary>Whether every floor is drawn now: WASD on in Shoulder or First person, the setting on Drawn (pure: the check).</summary>
    public static bool Wanted(bool on, View view, string setting) =>
        on && (view == View.Shoulder || view == View.First) && setting != "Hidden";

    /// <summary>Whether this draw shows every floor (pure: the check). While something else holds the camera (<paramref name="aside"/>: the free
    /// camera, a conversation's shot, a Director's Kit shot, Photo Mode, nobody steered) only with the eye inside a viewed building: until 0.13.8
    /// those frames dropped the rule, so the whole upper floor vanished and the sky stood in the ceiling (Outpost s-IV, a player's picture); an
    /// eye outside keeps the game's cut-away, so it can still look in from above.</summary>
    public static bool DrawAll(bool aside, bool eyeInside) => !aside || eyeInside;

    /// <summary>The floor the renderer gets for a building Meitou shows at <paramref name="shown"/> (pure: the check and the fuzzer).</summary>
    public static int ShownFloor(bool wanted, int shown) => wanted ? AllFloors : shown;

    /// <summary>Whether a mark set at <paramref name="setAt"/> still holds at <paramref name="now"/> (pure).</summary>
    public static bool Fresh(long setAt, long now) => now - setAt >= 0 && now - setAt < HoldMs;

    /// <summary>The installed patch, for the log.</summary>
    public static string Apply(Harmony harmony)
    {
        var view = AccessTools.TypeByName("Meitou.Game.Host.WorldSync.InteriorView");
        var host = AccessTools.TypeByName("Meitou.Game.GameHost");
        var renderer = AccessTools.TypeByName("Meitou.Game.Rendering.Objects.WorldObjectRenderer");
        var ground = AccessTools.TypeByName("Meitou.Game.Host.WorldSync.GroundItemSync");
        if (view is null || host is null || renderer is null) return "roofs indoors: OFF (InteriorView not found): Meitou hides the upper floors as before";
        s_floors = AccessTools.Field(view, "InteriorFloors");
        s_hiddenIndoors = AccessTools.Field(view, "HiddenIndoors");
        s_interiors = AccessTools.Field(host, "Interiors");
        s_groundSync = AccessTools.Field(host, "GroundItemSync");
        s_activeObjects = AccessTools.Property(host, "ActiveObjects");
        s_rendererView = AccessTools.Property(renderer, "InteriorView");
        s_groundVisibility = ground is null ? null : AccessTools.Method(ground, "UpdateGroundVisibility");
        s_hiddenClear = s_hiddenIndoors?.FieldType.GetMethod("Clear", Type.EmptyTypes);
        if (AccessTools.Method(view, "UpdateInteriorView") is not { } update || s_floors is null || s_interiors is null || s_activeObjects is null
            || s_rendererView?.SetMethod is null)
            return "roofs indoors: OFF (the interior view's members not found): Meitou hides the upper floors as before";
        harmony.Patch(update, postfix: new HarmonyMethod(typeof(RoofsIndoors), nameof(UpdatePostfix)));
        s_allFloors = AccessTools.Property(renderer, "AllFloors");
        bool litPatched = false, mipPatched = false;
        if (AccessTools.Method(renderer, "Draw") is { } draw && s_allFloors?.SetMethod is not null)
        {
            harmony.Patch(draw, prefix: new HarmonyMethod(typeof(RoofsIndoors), nameof(DrawPrefix)), postfix: new HarmonyMethod(typeof(RoofsIndoors), nameof(DrawPostfix)));
            if (AccessTools.Method(renderer, "MarkInRange") is { } mark)
            {
                harmony.Patch(mark, prefix: new HarmonyMethod(typeof(RoofsIndoors), nameof(DrawPrefix)), postfix: new HarmonyMethod(typeof(RoofsIndoors), nameof(DrawPostfix)));
                mipPatched = true;
            }
            var indoor = AccessTools.Method(renderer, "IndoorFurniture");
            var shell = AccessTools.Method(renderer, "ViewedShell");
            if (AccessTools.Method(renderer, "InteriorAt", [typeof(Vector3), typeof(float)]) is { } interiorAt)
            {
                var rP = Expression.Parameter(typeof(object), "r");
                var eP = Expression.Parameter(typeof(Vector3), "e");
                s_eyeIndoors = Expression.Lambda<Func<object, Vector3, bool>>(
                    Expression.NotEqual(
                        Expression.Call(Expression.Convert(rP, renderer), interiorAt, eP, Expression.Constant(0f)),
                        Expression.Constant(null, interiorAt.ReturnType)),
                    rP, eP).Compile();
            }
            else if (AccessTools.Method(renderer, "EyeIndoors", [typeof(Vector3)]) is { } eyeIndoors)
            {
                var rP = Expression.Parameter(typeof(object), "r");
                var eP = Expression.Parameter(typeof(Vector3), "e");
                s_eyeIndoors = Expression.Lambda<Func<object, Vector3, bool>>(
                    Expression.Call(Expression.Convert(rP, renderer), eyeIndoors, eP), rP, eP).Compile();
            }
            if (indoor is not null && shell is not null && BindPlaced(indoor, shell))
            {
                s_mIndoor = indoor;
                s_mShell = shell;
                s_mBackCulled = AccessTools.Method(renderer, "BackCulled");
                if (s_mBackCulled is not null && (s_mBackCulled.ReturnType != typeof(bool) || s_mBackCulled.GetParameters().Length != 1)) s_mBackCulled = null;
                s_emitIndoorSites = 0;
                s_emitShellSites = 0;
                s_emitCullSites = 0;
                // Patch WorldObjectRenderer.Emit via transpiler instead of postfixing private IndoorFurniture/ViewedShell directly:
                // Meitou runs without tiered compilation + JitWarmup, so .NET's JIT inlines small private helpers directly into Emit,
                // completely bypassing Harmony entry-point detours on IndoorFurniture (151 B IL) and ViewedShell (80 B IL).
                var emit = renderer.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                    .Where(m => m.Name == "Emit" && m.GetParameters().Length >= 4 && m.GetParameters()[0].ParameterType == indoor.GetParameters()[0].ParameterType)
                    .OrderByDescending(m => m.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0)
                    .FirstOrDefault();
                if (emit is not null)
                {
                    harmony.Patch(emit,
                        prefix: new HarmonyMethod(typeof(RoofsIndoors), nameof(EmitPrefix)),
                        transpiler: new HarmonyMethod(typeof(RoofsIndoors), nameof(EmitTranspiler)));
                    litPatched = s_emitIndoorSites > 0 && s_emitShellSites > 0;
                }
                if (!litPatched)
                {
                    harmony.Patch(indoor, postfix: new HarmonyMethod(typeof(RoofsIndoors), nameof(IndoorFurniturePostfix)));
                    harmony.Patch(shell, postfix: new HarmonyMethod(typeof(RoofsIndoors), nameof(ViewedShellPostfix)));
                    litPatched = true;
                }
            }
        }
        else Mode = "Copy";
        return "roofs indoors: InteriorView.UpdateInteriorView postfix (every floor drawn in the close views)"
            + (litPatched ? "; upper-floor lighting (" + (s_emitIndoorSites > 0 ? $"Emit transpiler {s_emitIndoorSites}i/{s_emitShellSites}s" : "IndoorFurniture/ViewedShell") + (s_eyeIndoors is not null ? "+InteriorAt)" : ", NO eye-indoors!)") : "")
            + (s_emitCullSites > 0 ? $"; the shell's inner side from inside ({s_emitCullSites} BackCulled sites)" : "; shell inside: BackCulled NOT found (a roof seen from below stays see-through)")
            + (mipPatched ? "; mip streaming (MarkInRange)" : "")
            + (s_groundVisibility is null || s_groundSync is null ? "; ground items keep Meitou's floor rule" : "");
    }

    /// <summary>The offline check: on this Meitou, the call sites in WorldObjectRenderer.Emit that the transpiler hooks, found as Apply finds
    /// them (IndoorFurniture, ViewedShell, BackCulled), without patching anything; -1 each when Emit is not found.</summary>
    public static (int Indoor, int Shell, int BackCulled, int Transform) EmitSites()
    {
        var renderer = AccessTools.TypeByName("Meitou.Game.Rendering.Objects.WorldObjectRenderer");
        var indoor = renderer is null ? null : AccessTools.Method(renderer, "IndoorFurniture");
        var shell = renderer is null ? null : AccessTools.Method(renderer, "ViewedShell");
        var back = renderer is null ? null : AccessTools.Method(renderer, "BackCulled");
        if (renderer is null || indoor is null) return (-1, -1, -1, -1);
        var emit = renderer.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(m => m.Name == "Emit" && m.GetParameters().Length >= 4 && m.GetParameters()[0].ParameterType == indoor.GetParameters()[0].ParameterType)
            .OrderByDescending(m => m.GetMethodBody()?.GetILAsByteArray()?.Length ?? 0)
            .FirstOrDefault();
        if (emit is null) return (-1, -1, -1, -1);
        int i = 0, s = 0, b = 0, t = 0;
        foreach (var ci in PatchProcessor.GetOriginalInstructions(emit))
        {
            if (IsTransformLoad(ci)) t++;
            if (ci.operand is not MethodInfo mi) continue;
            if (mi == indoor) i++;
            else if (mi == shell) s++;
            else if (back is not null && mi == back) b++;
        }
        return (i, s, b, t);
    }

    static bool BindPlaced(MethodInfo indoor, MethodInfo shell)
    {
        var ip = indoor.GetParameters();
        var sp = shell.GetParameters();
        if (ip.Length != 1 || sp.Length != 1 || s_rendererView is null) return false;
        var instType = ip[0].ParameterType;
        var fPlaced = AccessTools.Field(instType, "Placed");
        var pt = sp[0].ParameterType;
        var pKind = AccessTools.Property(pt, "Kind");
        var pInterior = AccessTools.Property(pt, "Interior");
        var pParent = AccessTools.Property(pt, "ParentPlacementId");
        var pPlacement = AccessTools.Property(pt, "PlacementId");
        var pFloor = AccessTools.Property(pt, "Floor");
        var pMeshPath = AccessTools.Property(pt, "MeshPath");
        if (fPlaced is null || pKind is null || !pKind.PropertyType.IsEnum || pInterior is null || pParent is null || pPlacement is null || pFloor is null)
            return false;
        object? buildingPartKind;
        try { buildingPartKind = Enum.Parse(pKind.PropertyType, "BuildingPart"); } catch { return false; }

        // Compile fast delegates (zero reflection & zero enum/int boxing per object in WorldObjectRenderer.Draw)
        var rParam = Expression.Parameter(typeof(object), "r");
        s_getRendererView = Expression.Lambda<Func<object, IReadOnlyDictionary<string, int>?>>(
            Expression.TypeAs(Expression.Property(Expression.Convert(rParam, s_rendererView.DeclaringType!), s_rendererView), typeof(IReadOnlyDictionary<string, int>)),
            rParam).Compile();

        var iParam = Expression.Parameter(typeof(object), "i");
        s_getInstPlaced = Expression.Lambda<Func<object, object?>>(
            Expression.Convert(Expression.Field(Expression.Convert(iParam, instType), fPlaced), typeof(object)),
            iParam).Compile();

        var pParam = Expression.Parameter(typeof(object), "o");
        var typed = Expression.Variable(pt, "p");
        var cond = Expression.AndAlso(
            Expression.Equal(Expression.Property(typed, pKind), Expression.Constant(buildingPartKind, pKind.PropertyType)),
            Expression.AndAlso(
                Expression.Not(Expression.Property(typed, pInterior)),
                Expression.AndAlso(
                    Expression.Equal(Expression.Property(typed, pParent), Expression.Constant(null, pParent.PropertyType)),
                    Expression.GreaterThanOrEqual(Expression.Property(typed, pFloor), Expression.Constant(0)))));
        var body = Expression.Block([typed],
            Expression.Assign(typed, Expression.Convert(pParam, pt)),
            Expression.Condition(cond, Expression.Property(typed, pPlacement), Expression.Constant(null, typeof(string))));
        s_shellPlacementId = Expression.Lambda<Func<object, string?>>(body, pParam).Compile();
        if (pMeshPath is not null)
        {
            var mpParam = Expression.Parameter(typeof(object), "o");
            s_meshPath = Expression.Lambda<Func<object, string?>>(
                Expression.Property(Expression.Convert(mpParam, pt), pMeshPath), mpParam).Compile();
        }
        return true;
    }

    /// <summary>Whether a placed part's back faces are culled while every floor is drawn: false (both sides drawn) for every outer-shell part
    /// of the building the eye is inside, black liners excepted. Kenshi's outer shells face only outwards, and where a building has no inner
    /// ceiling of its own the only faces seen from below were the black liners skipped above: the Ancient Lab's concrete roof, Outpost s-IV's
    /// top (bravo-upper_TOP over the ring of bravo-floor_LEVEL01; the opening was covered only by bravo-Lev00 HighWall interiorBLACK), so
    /// without this the sky shows through (Discord, 2026-12-20: "Outpost 4 has no roof at all now"). The object shader turns a back face's
    /// normal (gl_FrontFacing), so the inner side lights as a ceiling; an inner ceiling, where there is one, is nearer and hides it (pure: the check).</summary>
    public static bool ShellBackCull(bool orig, bool eyeIndoors, bool inViewedBuilding, bool blackLiner) =>
        orig && !(eyeIndoors && inViewedBuilding && !blackLiner);

    /// <summary>True when a BuildingPart mesh filename is one of Kenshi's cut-away black wall/ceiling liner meshes
    /// (e.g. Storm_House_05_Interior_BLACK_UPPER.mesh, Outpost01_InteriorBLACK_02.mesh, bravo_LEVEL002_BLACK.mesh).
    /// Checks only the filename so folders like blackmarket\ are never matched.</summary>
    public static bool IsBlackLinerMesh(string? meshPath)
    {
        if (string.IsNullOrEmpty(meshPath)) return false;
        int slash = meshPath.LastIndexOfAny(['\\', '/']);
        return meshPath.AsSpan(slash + 1).Contains("black", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Test runs only: the renderer of the last draw (TestHook "parts").</summary>
    public static object? LastRenderer;

    /// <summary>What becomes of the black liners: "Push" (drawn behind everything in the room), "Skip" (0.13.6 / 0.13.7: not drawn) or "Raw"
    /// (as they are). Test runs switch it ("roofs liners push|skip|raw").</summary>
    public static string Liners = "Push";
    /// <summary>How many times farther from the eye a pushed liner lies.</summary>
    public static float LinerPush = 3f;
    static int s_emitPushSites;
    [ThreadStatic] static Vector3 t_eye;

    /// <summary>A matrix scaled about the eye: every point stays at the same place on the screen and only its depth grows, times
    /// <paramref name="k"/> (pure: the check). The black liners close the rooms (Outpost s-IV's ceiling, the ring under a Y-House's dome) but lie
    /// on or in front of the real walls, so drawn as they are they black those out, and left out they open the room to the sky. Pushed back,
    /// a real wall, ceiling or beam wins wherever there is one and black fills only what would be a hole.</summary>
    public static Matrix4x4 PushBack(Matrix4x4 m, Vector3 eye, float k) => m * Matrix4x4.CreateScale(k, eye);

    /// <summary>Emit transpiler hook for the instance's transform.</summary>
    public static Matrix4x4 AdjustTransform(Matrix4x4 m, object inst)
    {
        if (t_interiorView is null || !t_eyeIndoors || Liners != "Push" || !IsViewedLiner(inst)) return m;
        Counters.Add("roofs.black_liner_behind");
        return PushBack(m, t_eye, LinerPush);
    }

    static bool IsViewedLiner(object inst) =>
        s_getInstPlaced!(inst) is { } placed && s_shellPlacementId!(placed) is { } id && t_interiorView!.ContainsKey(id) && IsBlackLinerMesh(s_meshPath?.Invoke(placed));

    /// <summary>Emit prefix: while RoofsIndoors draws every floor of a viewed building (AllFloors), skip Kenshi's cut-away
    /// BLACKWALL liner meshes on that building — otherwise they sit coplanar with the real upper walls and ceiling, turning
    /// them solid black and Z-fighting even with GI off (2026-12-20, Longhouse / Ancient Lab). These liners are one-texel black (black vertex colours)
    /// and on the Outpost they are the only downward faces under the roof: there <see cref="AdjustBackCulled"/> draws the roof's underside instead.</summary>
    static bool EmitPrefix(object __0)
    {
        if (t_interiorView is null || s_meshPath is null || Liners == "Raw") return true;
        if (Liners == "Push" && t_eyeIndoors && s_emitPushSites > 0) return true;   // drawn, behind the room (AdjustTransform)
        try
        {
            if (!IsViewedLiner(__0)) return true;
            Counters.Add("roofs.black_liner_skipped");
            return false;
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (black liner)", e);
        }
        return true;
    }

    static bool IsTransformLoad(CodeInstruction ci) =>
        ci.opcode == OpCodes.Ldfld && ci.operand is FieldInfo { Name: "Transform" } f && f.FieldType == typeof(Matrix4x4);

    static IEnumerable<CodeInstruction> EmitTranspiler(IEnumerable<CodeInstruction> instructions)
    {
        var adjIndoor = AccessTools.Method(typeof(RoofsIndoors), nameof(AdjustIndoorFurniture));
        var adjShell = AccessTools.Method(typeof(RoofsIndoors), nameof(AdjustViewedShell));
        foreach (var ci in instructions)
        {
            yield return ci;
            if (IsTransformLoad(ci))
            {
                s_emitPushSites++;
                yield return new CodeInstruction(OpCodes.Ldarg_1);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RoofsIndoors), nameof(AdjustTransform)));
                continue;
            }
            if ((ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt) && ci.operand is MethodInfo mi)
            {
                if (mi == s_mIndoor)
                {
                    s_emitIndoorSites++;
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, adjIndoor);
                }
                else if (mi == s_mShell)
                {
                    s_emitShellSites++;
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, adjShell);
                }
                else if (s_mBackCulled is not null && mi == s_mBackCulled)
                {
                    s_emitCullSites++;
                    yield return new CodeInstruction(OpCodes.Ldarg_1);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(RoofsIndoors), nameof(AdjustBackCulled)));
                }
            }
        }
    }

    /// <summary>Emit transpiler hook for BackCulled (inlined by the JIT, so patched at its two call sites in Emit): the viewed building's
    /// outer shell drawn from both sides while the eye is inside it (<see cref="ShellBackCull"/>).</summary>
    public static bool AdjustBackCulled(bool orig, object inst)
    {
        if (!orig || t_interiorView is null || !LitUpper || !Undersides) return orig;
        try
        {
            if (s_getInstPlaced!(inst) is { } placed && s_shellPlacementId!(placed) is { } id && t_interiorView.ContainsKey(id))
            {
                if (!t_eyeIndoors)
                {
                    Counters.Add("roofs.shell_eye_outside");   // the rule's log: a viewed building's shell, the eye not counted as inside
                    return orig;
                }
                if (!ShellBackCull(orig, true, true, IsBlackLinerMesh(s_meshPath?.Invoke(placed))))
                {
                    Counters.Add("roofs.shell_inside");
                    return false;
                }
            }
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (shell inside)", e);
        }
        return orig;
    }

    /// <summary>Emit transpiler hook for IndoorFurniture: while RoofsIndoors draws upper floors, treat the viewed building's upper shell/roof as indoor-lit so ceilings are not pitch black.</summary>
    public static bool AdjustIndoorFurniture(bool orig, object inst)
    {
        if (orig || t_interiorView is null || !LitUpper) return orig;
        try
        {
            if (s_getInstPlaced!(inst) is { } placed && s_shellPlacementId!(placed) is { } id && t_interiorView.ContainsKey(id))
            {
                Counters.Add("roofs.upper_lit");
                return true;
            }
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (indoor)", e);
        }
        return orig;
    }

    /// <summary>Emit transpiler hook for ViewedShell: while eye is indoors, suppress atmoStreet on all shell floors of the viewed building so curved/sloped indoor walls and slabs stay on room GI; while eye is outdoors, enable atmoStreet on upper floors so street-facing walls keep outdoor lighting.</summary>
    public static bool AdjustViewedShell(bool orig, object inst)
    {
        if (t_interiorView is null || !LitUpper) return orig;
        try
        {
            if (s_getInstPlaced!(inst) is { } placed && s_shellPlacementId!(placed) is { } id && t_interiorView.ContainsKey(id))
                return !t_eyeIndoors;
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (shell)", e);
        }
        return orig;
    }

    /// <summary>Fallback IndoorFurniture postfix if Emit transpiler did not match.</summary>
    static void IndoorFurniturePostfix(object __0, ref bool __result) => __result = AdjustIndoorFurniture(__result, __0);

    /// <summary>Fallback ViewedShell postfix if Emit transpiler did not match.</summary>
    static void ViewedShellPostfix(object __0, ref bool __result)
    {
        if (t_interiorView is null || !LitUpper) return;
        try
        {
            if (__0 is not null && s_shellPlacementId!(__0) is { } id && t_interiorView.ContainsKey(id)) __result = !t_eyeIndoors;
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (shell)", e);
        }
    }

    /// <summary>Driver.OnFrame (host thread): the host while every floor should be drawn, else nothing.</summary>
    internal static void Frame(object host, bool wanted, bool aside = false)
    {
        s_aside = aside;
        if (!wanted)
        {
            s_host = null;
            return;
        }
        s_host = host;
        Interlocked.Exchange(ref s_setAt, Environment.TickCount64);
    }

    /// <summary>UpdateInteriorView postfix: the renderer gets every floor; the characters and ground items over the shown floor are shown.</summary>
    static void UpdatePostfix(object __instance)
    {
        try
        {
            if (s_host is not { } host || !Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64)) return;
            if (!ReferenceEquals(s_interiors!.GetValue(host), __instance)) return;
            if (s_floors!.GetValue(__instance) is not Dictionary<string, int> floors || floors.Count == 0) return;
            if (s_activeObjects!.GetValue(host) is not { } objects) return;
            if (!DrawAll(s_aside, s_lastInside && AsideInside)) return;

            if (Mode == "Copy")
            {
                s_copy.Clear();
                foreach (var (id, shown) in floors) s_copy[id] = ShownFloor(true, shown);
                s_rendererView!.SetValue(objects, s_copy);
            }
            if (s_hiddenIndoors?.GetValue(__instance) is ICollection { Count: > 0 } hidden)
            {
                s_hiddenClear?.Invoke(hidden, null);
                Counters.Add("roofs.characters_shown");
            }
            if (Mode == "Copy") GroundItemsOnEveryFloor(host, floors);   // AllFloors draws the items of every floor itself
            Counters.Add("roofs.drawn");
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors", e);
        }
    }

    /// <summary>WorldObjectRenderer.Draw / MarkInRange prefix: every floor drawn this draw (Mode AllFloors) while the rule holds; the old value kept.</summary>
    static void DrawPrefix(object __instance, Vector3 eye)
    {
        try
        {
            if (TestHook.Live) LastRenderer = __instance;
            t_prevAllFloors = null;
            t_interiorView = null;
            t_eyeIndoors = false;
            if (Mode != "AllFloors" || s_host is null || !Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64)) return;
            var iv = s_getRendererView?.Invoke(__instance);
            t_interiorView = iv is { Count: > 0 } ? iv : null;
            var viewEye = float.IsFinite(eye.X) ? eye : AirCombatLink.ViewEye;
            t_eye = viewEye;
            t_eyeIndoors = t_interiorView is not null && s_eyeIndoors is not null && float.IsFinite(viewEye.X) && s_eyeIndoors(__instance, viewEye);
            s_lastInside = t_eyeIndoors;
            if (!DrawAll(s_aside, t_eyeIndoors && AsideInside))
            {
                t_interiorView = null;
                Counters.Add("roofs.aside_outside");
                return;
            }
            if (s_aside) Counters.Add("roofs.aside_inside");
            t_prevAllFloors = (bool)s_allFloors!.GetValue(__instance)!;
            s_allFloors.SetValue(__instance, true);
            Counters.Add("roofs.all_floors_draws");
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (draw)", e);
        }
    }

    /// <summary>WorldObjectRenderer.Draw postfix: the renderer's AllFloors put back as it was.</summary>
    static void DrawPostfix(object __instance)
    {
        t_interiorView = null;
        t_eyeIndoors = false;
        if (t_prevAllFloors is not { } prev) return;
        t_prevAllFloors = null;
        try
        {
            s_allFloors!.SetValue(__instance, prev);
        }
        catch (Exception e)
        {
            Log.Exception("roofs indoors (draw end)", e);
        }
    }

    /// <summary>The ground items sorted again with every floor shown, then Meitou's floors put back (same thread, the same frame).</summary>
    static void GroundItemsOnEveryFloor(object host, Dictionary<string, int> floors)
    {
        if (s_groundVisibility is null || s_groundSync?.GetValue(host) is not { } sync) return;
        var saved = floors.ToArray();
        try
        {
            foreach (var (id, _) in saved) floors[id] = AllFloors;
            s_groundVisibility.Invoke(sync, null);
        }
        finally
        {
            foreach (var (id, shown) in saved) floors[id] = shown;
        }
    }
}
