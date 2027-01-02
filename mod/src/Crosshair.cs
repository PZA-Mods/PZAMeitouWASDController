// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The views' crosshair (user, 2026-11-17: the native arrow as the crosshair, "which I HATE"): while mouse-look is on, the plain arrow pointer
// is drawn as a small cross at the pinned point instead. The game's action pointers (talk, loot, attack, door, ...) still show there, since
// they say what a click does. A prefix on UiTextureStore.DrawPointer (or UiPainter.DrawPointer on older Meitou); with Hardware mouse or Frame
// Generation, GameLoop.DrawPointer skips PointerPanel.DrawPointer, so a postfix on GameLoop.DrawPointer invokes it during mouse-look (keeping
// ManualCombat's PointerView.DrawPointer patch and action pointers intact) and suppresses Enhanced Hardware mouse's beside icon while pinned.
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

    /// <summary>True when GameLoop.DrawPointer's Hardware mouse / Frame Generation fallback postfix is patched.</summary>
    public static bool HardwarePatched { get; private set; }

    static FieldInfo? s_overlay;
    static MethodInfo? s_rect, s_flush;

    // Hardware mouse / Frame Generation fallback (GameLoop.DrawPointer skips PointerPanel.DrawPointer when either is on).
    static FieldInfo? s_loopOverlay, s_loopFrameGen, s_loopPhoto, s_sizeX, s_sizeY;
    static PropertyInfo? s_frameGenWanted, s_photoActive, s_pointerPanel, s_pointerName, s_fpMouse, s_fpAt, s_fpOverWorld, s_fpFreeLook;
    static MethodInfo? s_panelDrawPointer;
    static int s_panelDrawParamCount;

    /// <summary>Whether the close-view crosshair needs to invoke PointerPanel.DrawPointer itself after GameLoop.DrawPointer skipped it.</summary>
    public static bool NeedsHardwareFallback(bool lookOn, bool freeLook, bool hardwareMouse, bool frameGenWanted) =>
        lookOn && !freeLook && (hardwareMouse || frameGenWanted);

    /// <summary>Patches UiTextureStore/UiPainter.DrawPointer and (optionally) GameLoop.DrawPointer for Hardware mouse / Frame Gen.</summary>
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
        string hw = ApplyHardwareFallback(h);
        return "patched " + painter.Name + ".DrawPointer prefix (crosshair)" + hw;
    }

    static string ApplyHardwareFallback(Harmony h)
    {
        HardwarePatched = false;
        var loopType = AccessTools.TypeByName("Meitou.Game.Host.GameLoop");
        var drawLoop = loopType is null ? null : AccessTools.Method(loopType, "DrawPointer");
        if (loopType is null || drawLoop is null) return "";

        var ps = drawLoop.GetParameters();
        if (ps.Length != 2) return "";
        var sizeType = ps[0].ParameterType;
        var fpType = ps[1].ParameterType;

        s_sizeX = AccessTools.Field(sizeType, "X");
        s_sizeY = AccessTools.Field(sizeType, "Y");
        s_fpMouse = AccessTools.Property(fpType, "Mouse");
        s_fpAt = AccessTools.Property(fpType, "At");
        s_fpOverWorld = AccessTools.Property(fpType, "OverWorld");
        s_fpFreeLook = AccessTools.Property(fpType, "FreeLook");

        s_pointerPanel = Access.PlayerInterface is null ? null : AccessTools.Property(Access.PlayerInterface, "PointerPanel");
        var panelType = s_pointerPanel?.PropertyType;
        s_pointerName = panelType is null ? null : AccessTools.Property(panelType, "PointerName");
        s_panelDrawPointer = panelType is null ? null : AccessTools.Method(panelType, "DrawPointer");
        s_panelDrawParamCount = s_panelDrawPointer?.GetParameters().Length ?? 0;

        if (s_sizeX is null || s_sizeY is null || s_fpMouse is null || s_fpAt is null || s_fpOverWorld is null || s_fpFreeLook is null
            || s_pointerPanel is null || s_pointerName is null || s_panelDrawPointer is null || s_panelDrawParamCount is not (4 or 5))
            return "";

        s_loopOverlay = AccessTools.Field(loopType, "_overlay");
        s_loopFrameGen = AccessTools.Field(loopType, "_frameGen");
        s_frameGenWanted = s_loopFrameGen is null ? null : AccessTools.Property(s_loopFrameGen.FieldType, "Wanted");
        s_loopPhoto = AccessTools.Field(loopType, "_photo");
        s_photoActive = s_loopPhoto is null ? null : AccessTools.Property(s_loopPhoto.FieldType, "Active");

        h.Patch(drawLoop, postfix: new HarmonyMethod(AccessTools.Method(typeof(Crosshair), nameof(DrawLoopPointerPostfix))));
        var beside = AccessTools.Method(panelType, "DrawPointerBeside");
        if (beside is not null)
            h.Patch(beside, prefix: new HarmonyMethod(AccessTools.Method(typeof(Crosshair), nameof(DrawPointerBesidePrefix))));

        HardwarePatched = true;
        return beside is not null
            ? "; GameLoop.DrawPointer postfix + PointerView.DrawPointerBeside prefix (hardware mouse / frame gen crosshair)"
            : "; GameLoop.DrawPointer postfix (hardware mouse / frame gen crosshair)";
    }

    static bool DrawPointerBesidePrefix() => !Look.On;

    static void DrawLoopPointerPostfix(object __instance, [HarmonyArgument(0)] object size, [HarmonyArgument(1)] object pointer)
    {
        try
        {
            if (!Look.On) return;
            if (s_loopOverlay is not null && s_loopOverlay.GetValue(__instance) is null) return;
            if (pointer is null || size is null || s_fpMouse!.GetValue(pointer) is null) return;

            bool freeLook = s_fpFreeLook!.GetValue(pointer) is true;
            bool hw = Access.HardwareMouse(__instance) == true;
            bool fg = s_loopFrameGen is not null && s_frameGenWanted is not null
                && s_loopFrameGen.GetValue(__instance) is { } fgObj && s_frameGenWanted.GetValue(fgObj) is true;
            if (!NeedsHardwareFallback(Look.On, freeLook, hw, fg)) return;

            if (Access.LoopPlayer(__instance) is not { } player || s_pointerPanel?.GetValue(player) is not { } panel) return;
            if (s_fpAt!.GetValue(pointer) is not Vector2 at) return;
            if (s_sizeX!.GetValue(size) is not int w || s_sizeY!.GetValue(size) is not int h || w <= 0 || h <= 0) return;

            bool overWorld = s_fpOverWorld!.GetValue(pointer) is true;
            bool photo = s_loopPhoto is not null && s_photoActive is not null
                && s_loopPhoto.GetValue(__instance) is { } ph && s_photoActive.GetValue(ph) is true;
            string name = overWorld && !photo && s_pointerName?.GetValue(panel) is string pn ? pn : "arrow";

            object?[] args = s_panelDrawParamCount == 5 ? [name, at, w, h, null] : [name, at, w, h];
            s_panelDrawPointer!.Invoke(panel, args);
            Counters.Add("look.crosshair_hw");
        }
        catch (Exception e)
        {
            Log.Exception("crosshair.hw", e);
        }
    }

    static bool DrawPointerPrefix(object __instance, string name, Vector2 mouse, int width, int height, object? pass)
    {
        try
        {
            // F7 HUD hidden: hide the pinned crosshair/pointer too so third-person screenshots stay clean (Baroque 2026-12-20).
            if (Look.On && Access.InterfaceHidden == true) return false;
            // a raised gun keeps the crosshair over everything (2026-12-15, the user: "the crosshair keeps changing to like, a gear icon ... I'd
            // rather see my cross hair"); otherwise only the plain arrow becomes the crosshair and the action pointers show as before
            bool gunUp = CarbineLink.Active || AirCombatLink.GunHand;
            if (!Look.On || name != "arrow" && !gunUp || s_overlay?.GetValue(__instance) is not { } overlay) return true;
            if (name != "arrow") Counters.Add("look.crosshair_over_action");

            float s = Math.Max(1, height / 1080f);
            var rects = Arms(mouse, s);
            s_flush!.Invoke(overlay, [width, height, null, pass]);
            // on a flak gun (AirCombatLink): the hit chance's colour, and a bar under the crosshair that shrinks as the gun reloads
            bool gun = AirCombatLink.GunHand;
            var ink = gun ? GunRules.Tint(Ink, AirCombatLink.HitChance) : Ink;
            if (gun && ReloadBar(mouse, s, AirCombatLink.Reload) is { } bar) rects = [.. rects, bar];
            if (!gun && CarbineLink.Active)
            {
                // Stobe's Foundry's Scrap Carbine: the arms draw in down the sights, the magazine's pips under them, the reload bar while one goes in
                rects = Arms(mouse, s * (1f - 0.4f * CarbineLink.AdsShare));
                rects = [.. rects, .. Pips(mouse, s, CarbineLink.Rounds, CarbineLink.Magazine)];
                if (ReloadBar(mouse, s, CarbineLink.Reload) is { } mag) rects = [.. rects, mag];
                if (CarbineLink.NoAmmo && CarbineLink.Rounds == 0) ink = new Vector4(0.9f, 0.3f, 0.25f, 0.9f);
                Counters.Add("look.crosshair_carbine");
            }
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

    /// <summary>The carbine's rounds as pips under the crosshair (one 2 x 4 px pip a round loaded, 1 px apart at 1080p), 20 px below its centre.</summary>
    public static Vector4[] Pips(Vector2 c, float s, int rounds, int magazine)
    {
        int n = Math.Clamp(rounds, 0, Math.Clamp(magazine, 0, 30));
        float w = 2 * s, gap = s, y = MathF.Round(c.Y) + 20 * s, x0 = MathF.Round(c.X) - (magazine * (w + gap) - gap) / 2;
        var pips = new Vector4[n];
        for (int i = 0; i < n; i++) pips[i] = new(x0 + i * (w + gap), y, x0 + i * (w + gap) + w, y + 4 * s);
        return pips;
    }

    static Vector4 Grow(Vector4 r, float by) => new(r.X - by, r.Y - by, r.Z + by, r.W + by);

    static void Rect(object overlay, Vector4 r, Vector4 colour) => s_rect!.Invoke(overlay, [r.X, r.Y, r.Z, r.W, colour]);
}
