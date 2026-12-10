// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Roofs indoors (2026-11-29; a player, MM-0211 on Discord: "can you make the buildings fully render when in wasd mode? That way I can't see the sky
// from inside a building"; the user: "Yes, build the roof fix"). Meitou's interior view (InteriorView.UpdateInteriorView, every frame) shows a
// building that holds a player character at the followed character's floor and drops every part above it, the roof included, so the top-down
// camera can see in. From WASD's Shoulder and First person views that is sky where the ceiling should be. While one of those views is on, the
// renderer gets a copy of the interior floors with every floor shown (3), the characters above the shown floor are drawn, and the ground items are
// sorted again against every floor. Meitou's own numbers (InteriorView.InteriorFloors, the viewed floor, the camera's pivot height, PageUp /
// PageDown) are never changed: the next frame is Meitou's own again. Off in the Normal view, with WASD off, during a Director's Kit shot, in Photo
// Mode, or with the setting "Roofs indoors" on Hidden. Patch (found by name, optional, logged): InteriorView.UpdateInteriorView postfix.
using System.Collections;
using System.Reflection;
using HarmonyLib;

namespace PZA.WASDControl.Meitou;

public static class RoofsIndoors
{
    /// <summary>Meitou's "every floor" (InteriorView: 3 shows each floor of a building in the view).</summary>
    public const int AllFloors = 3;
    /// <summary>A mark not renewed for this long (ms) is ignored, so a frame that returned before Frame shows Meitou's view again at once.</summary>
    public const long HoldMs = 200;

    static volatile object? s_host;
    static long s_setAt;
    static FieldInfo? s_floors, s_hiddenIndoors, s_interiors, s_groundSync;
    static PropertyInfo? s_activeObjects, s_rendererView;
    static MethodInfo? s_groundVisibility, s_hiddenClear;
    static readonly Dictionary<string, int> s_copy = new(StringComparer.Ordinal);

    /// <summary>Headless test runs only (TestHook "roofs off"): the rule off, for a before picture in the same run.</summary>
    public static bool TestOff;
    /// <summary>
    /// How every floor is drawn. AllFloors (default): the renderer's own AllFloors switch, set around its Draw (Meitou sets it the same way for the
    /// water reflection): every floor drawn, the room lighting as Meitou chose it. Copy (headless comparison only): the renderer gets every floor as
    /// the viewed one, which also lights the whole outer shell as the room (a black wall seen from outside, headless 2026-11-30).
    /// </summary>
    public static string Mode = "AllFloors";
    static PropertyInfo? s_allFloors;
    [ThreadStatic] static bool? t_prevAllFloors;

    /// <summary>Whether every floor is drawn now: WASD on in Shoulder or First person, no Kit shot, no Photo Mode, the setting on Drawn
    /// (pure: the check and the fuzzer).</summary>
    public static bool Wanted(bool on, View view, bool kitShot, bool photoMode, string setting) =>
        on && (view == View.Shoulder || view == View.First) && !kitShot && !photoMode && setting != "Hidden";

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
        if (AccessTools.Method(renderer, "Draw") is { } draw && s_allFloors?.SetMethod is not null)
            harmony.Patch(draw, prefix: new HarmonyMethod(typeof(RoofsIndoors), nameof(DrawPrefix)), postfix: new HarmonyMethod(typeof(RoofsIndoors), nameof(DrawPostfix)));
        else Mode = "Copy";
        return "roofs indoors: InteriorView.UpdateInteriorView postfix (every floor drawn in the close views)"
            + (s_groundVisibility is null || s_groundSync is null ? "; ground items keep Meitou's floor rule" : "");
    }

    /// <summary>Driver.OnFrame (host thread): the host while every floor should be drawn, else nothing.</summary>
    internal static void Frame(object host, bool wanted)
    {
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

    /// <summary>WorldObjectRenderer.Draw prefix: every floor drawn this draw (Mode AllFloors) while the rule holds; the old value kept.</summary>
    static void DrawPrefix(object __instance)
    {
        try
        {
            t_prevAllFloors = null;
            if (Mode != "AllFloors" || s_host is null || !Fresh(Interlocked.Read(ref s_setAt), Environment.TickCount64)) return;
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
