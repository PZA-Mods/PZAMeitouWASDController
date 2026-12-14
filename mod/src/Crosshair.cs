// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The views' crosshair (user, 2026-11-17: the native arrow as the crosshair, "which I HATE"): while mouse-look is on, the plain arrow pointer
// is drawn as a small cross at the pinned point instead. The game's action pointers (talk, loot, attack, door, ...) still show there, since
// they say what a click does. A prefix on UiPainter.DrawPointer (the software pointer, drawn last in the frame, GameLoop.DrawPointer); with
// Windows' hardware cursor Meitou draws no software pointer and this does nothing.
using System.Numerics;
using System.Reflection;
using HarmonyLib;

namespace PZA.WASDControl.Meitou;

public static class Crosshair
{
    /// <summary>Kenshi's main ink (#afa68b) over a dark edge, as the game's own text.</summary>
    static readonly Vector4 Ink = new(175 / 255f, 166 / 255f, 139 / 255f, 0.95f), Edge = new(0.06f, 0.03f, 0.02f, 0.85f);

    /// <summary>The type whose DrawPointer got the prefix (UiTextureStore on 0.27.1-nightly.20261211+, else UiPainter); empty when none.</summary>
    public static string Patched { get; private set; } = "";

    static FieldInfo? s_overlay;
    static MethodInfo? s_rect, s_flush;

    /// <summary>Patches UiPainter.DrawPointer when every member is there; a line saying what happened. Optional: without it the arrow stays.</summary>
    public static string Apply(Harmony h)
    {
        // Meitou 0.27.1-nightly.20261211+ ("Extract UiTextureStore"): the game draws the pointer through UiTextureStore.DrawPointer
        // (PointerView -> player.UiTextures), no longer through UiPainter.DrawPointer, so a prefix on the painter never ran and the views lost
        // the crosshair (2026-12-13, user: "I do not see a crosshair anymore"). The store when it has the method, else the painter.
        var store = AccessTools.TypeByName("Meitou.Game.Rendering.Ui.UiTextureStore");
        var painter = store is not null && AccessTools.Method(store, "DrawPointer") is not null && AccessTools.Field(store, "_overlay") is not null
            ? store : AccessTools.TypeByName("Meitou.Game.Rendering.Ui.UiPainter");
        var draw = painter is null ? null : AccessTools.Method(painter, "DrawPointer");
        s_overlay = painter is null ? null : AccessTools.Field(painter, "_overlay");
        var overlayType = s_overlay?.FieldType;
        s_rect = overlayType is null ? null : AccessTools.Method(overlayType, "Rect", [typeof(float), typeof(float), typeof(float), typeof(float), typeof(Vector4)]);
        s_flush = overlayType?.GetMethods().FirstOrDefault(m => m.Name == "Flush" && m.GetParameters().Length == 4);
        if (draw is null || s_overlay is null || s_rect is null || s_flush is null) return "crosshair: UiPainter members missing, the arrow stays";

        h.Patch(draw, prefix: new HarmonyMethod(AccessTools.Method(typeof(Crosshair), nameof(DrawPointerPrefix))));
        Patched = painter!.Name;
        return "patched " + painter.Name + ".DrawPointer prefix (crosshair)";
    }

    static bool DrawPointerPrefix(object __instance, string name, Vector2 mouse, int width, int height, object? pass)
    {
        try
        {
            if (!Look.On || name != "arrow" || s_overlay?.GetValue(__instance) is not { } overlay) return true;

            float s = Math.Max(1, height / 1080f);
            var rects = Arms(mouse, s);
            s_flush!.Invoke(overlay, [width, height, null, pass]);
            // on a flak gun (AirCombatLink): the hit chance's colour, and a bar under the crosshair that shrinks as the gun reloads
            bool gun = AirCombatLink.GunActive;
            var ink = gun ? GunRules.Tint(Ink, AirCombatLink.HitChance) : Ink;
            if (gun && ReloadBar(mouse, s, AirCombatLink.Reload) is { } bar) rects = [.. rects, bar];
            foreach (var r in rects) Rect(overlay, Grow(r, s), Edge);
            foreach (var r in rects) Rect(overlay, r, ink);
            if (gun) Counters.Add("look.crosshair_gun");
            s_flush.Invoke(overlay, [width, height, null, pass]);
            Counters.Add("look.crosshair");
            return false;
        }
        catch (Exception e)
        {
            Log.Exception("crosshair", e);
            return true;
        }
    }

    /// <summary>The four arms (x0, y0, x1, y1) round <paramref name="c"/> at scale <paramref name="s"/>: a 3 px gap, 7 px long, 2 px thick at 1080p.</summary>
    public static Vector4[] Arms(Vector2 c, float s)
    {
        float gap = 3 * s, len = 7 * s, half = s;
        float x = MathF.Round(c.X), y = MathF.Round(c.Y);
        return
        [
            new(x - gap - len, y - half, x - gap, y + half),
            new(x + gap, y - half, x + gap + len, y + half),
            new(x - half, y - gap - len, x + half, y - gap),
            new(x - half, y + gap, x + half, y + gap + len),
        ];
    }

    /// <summary>The reload bar under the crosshair (null when ready): 20 px wide at 1080p when just fired, shrinking to nothing as the gun reloads.</summary>
    public static Vector4? ReloadBar(Vector2 c, float s, float reload)
    {
        if (!float.IsFinite(reload) || reload <= 0.01f) return null;
        float w = 10 * s * Math.Min(reload, 1), y = MathF.Round(c.Y) + 14 * s, x = MathF.Round(c.X);
        return new(x - w, y, x + w, y + 2 * s);
    }

    static Vector4 Grow(Vector4 r, float by) => new(r.X - by, r.Y - by, r.Z + by, r.W + by);

    static void Rect(object overlay, Vector4 r, Vector4 colour) => s_rect!.Invoke(overlay, [r.X, r.Y, r.Z, r.W, colour]);
}
