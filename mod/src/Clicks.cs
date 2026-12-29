// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// Clicks in the views (user, 2026-11-17), on the world only (the interface: portraits, windows, keeps its own behaviour):
// - a left click on one of your own characters inspects it (its info in the panels) instead of selecting it, so control stays; a left click on
//   the ground keeps the selection (selecting nobody would drop control);
// - a right click on a character opens its context menu at once, with no quick order (a short right click on anyone not yours is an attack);
//   on an object it does the object's own click but never falls back to a move; on bare ground it does nothing (W A S D move in a view), and
//   with nothing exactly under the crosshair it looks a little around it first (aim help);
// - while a context menu is open the cursor is free (Look.Wanted), so its rows can be reached.
using System.Numerics;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public static class Clicks
{
    /// <summary>Pixels around the crosshair (at 1080 lines; scaled with the screen) the aim help tries for a person, nearest ring first.</summary>
    public static readonly float[] AimRings = [20, 40, 70];
    /// <summary>The ring (at 1080 lines) within which the aim help also takes an object (a door, a box, a rock...).</summary>
    public const float ObjectRing = 20;

    /// <summary>A left button release on the world is being handled (PlayerInterface.MouseUp).</summary>
    static bool s_leftUp;
    /// <summary>A right press in a view is being handled (PickedRightDown): its fallback move is refused.</summary>
    static bool s_rightDown;

    /// <summary>The views' click rules apply: WASD Control on and a view on (in build mode the view is aside: BuildPan).</summary>
    public static bool InView => Driver.On && Views.Current != View.Normal && !BuildPan.On;

    #region Left click (PlayerInterface.MouseDown prefix, MouseUp prefix / postfix, Select prefix)

    /// <summary>The kinds a kept click was logged for (once each a run).</summary>
    static readonly HashSet<string> s_keptLogged = [];

    /// <summary>
    /// MouseDown prefix: false skips the game's left press while a gun is up (Stobe's Foundry's Scrap Carbine, or a manned flak / artillery gun)
    /// and the press is on the world, so the shot is never lost to what is under the crosshair. 2026-12-13, the user: "if our mouse hovers over
    /// something like a door, or we accidentally click a building frame, it won't take the shot". With the mouse look off the shot came only from
    /// the Select hook on the release, and the game's release selects a building or a mod object (or a press starts a build placement,
    /// Build.BuildClick) before it ever selects: those clicks fired nothing. Now the press itself is the shot (the mouse look on: the input step
    /// already took it from the button) and the game sees no press at all, so no drag, no building select, no placement. The interface (HUD,
    /// windows), an open context menu and the pad's A / B (fed through Access.Click) keep theirs; a lowered gun gives the world its clicks back.
    /// </summary>
    public static bool AllowLeftDown(object player, int button, Vector2 p)
    {
        // CATS aim to call (CatsApi v3): the middle mouse button aims in the views (taken from the game); a left click while aiming with no
        // gun up commits a swing at the lit part instead of the game's click
        if (button == 2 && InView && CatsLink.HasAim && !Access.Feeding) return false;
        if (button == 0 && InView && CatsLink.Aiming && !CarbineLink.Active && !AirCombatLink.GunHand && !Access.Feeding)
        {
            CatsLink.Commit();
            return false;
        }
        if (button != 0 || !InView || Access.Feeding) return true;
        bool gun = AirCombatLink.GunHand, carbine = CarbineLink.Active;
        if (!gun && !carbine) return true;
        if (Access.ContextMenuOpen(player) || Access.OverHud(player, p)) return true;

        string kind = Access.PickKind(player, p);
        // 0.12.3-strafe.7: always record the click as a shot (even with Look.On, a quick press/release between 30 Hz ticks or on 0.28.0 can miss
        // Driver's InputBindings.Resolve IsDown(MouseButton.Left) check, leaving click.kept_for_shot swallowing shots without firing).
        if (gun) AirCombatLink.Clicked();
        else CarbineLink.Clicked();
        Counters.Add("click.kept_for_shot");
        Counters.Add("click.kept_for_shot." + kind);
        if (s_keptLogged.Add(kind))
            Log.Line(string.Format(Strings.Get("log.click_kept_for_shot"), kind, gun ? "gun" : "carbine"));
        return false;
    }

    public static void LeftUpStarts(object player, int button, Vector2 p)
    {
        s_leftUp = InView && button == 0 && !Access.OverHud(player, p);
    }

    public static void LeftUpEnds() => s_leftUp = false;

    /// <summary>Select prefix: false skips the game's select (an own character is inspected instead; a ground click keeps the selection).</summary>
    public static bool AllowSelect(object player, IReadOnlyList<CharacterId> ids)
    {
        if (!s_leftUp) return true;

        if (AirCombatLink.GunHand)
        {
            // on a flak gun the left button fires (AirCombatLink): it never selects or inspects. The click itself fires (2026-12-06, the user in
            // game: "left-clicking fires nothing"; log click.left_gun_fire=10, no gun.fire): with the mouse look off the input step never saw
            // the button held, so swallowing the click alone fired nothing
            Counters.Add("click.left_gun_fire");
            AirCombatLink.Clicked();
            return false;
        }

        if (CarbineLink.Active)
        {
            // Stobe's Foundry's Scrap Carbine up: the left button fires it (CarbineLink), never selects or inspects. With the mouse look on the
            // input step already took the press; with it off, the click is the press
            if (!Look.On) CarbineLink.Clicked();
            Counters.Add("click.left_carbine");
            return false;
        }

        if (ids.Count == 0)
        {
            Counters.Add("click.left_ground_kept");
            return false;
        }

        if (ids.Count != 1) return true;

        var snapshot = Access.View(player)?.CurrentSnapshot;
        if (snapshot is null || snapshot.Characters.FirstOrDefault(c => c.Id == ids[0]) is not { IsPlayer: true } own) return true;

        Access.Inspect(player, own.Id);
        Counters.Add("click.left_inspect_own");
        return false;
    }

    #endregion

    #region Right click (PlayerInterface.PickedRightDown prefix / postfix, Move prefix)

    /// <summary>PickedRightDown prefix: true runs the game's click (at <paramref name="p"/>, possibly moved by the aim help).</summary>
    public static bool RightDown(object player, ref Vector2 p)
    {
        if (CarbineLink.RightFromNormal()) return false;   // the normal camera with the carbine out: the right button aims (CarbineLink)
        if (!InView) return true;
        if (CarbineLink.Active)
        {
            Counters.Add("click.right_carbine_sights");   // the right button aims the Scrap Carbine down its sights (CarbineLink)
            return false;
        }

        string kind = Access.PickKind(player, p);
        if (HeldExit.RightClick(player, kind, p)) return false;   // in a bed, a cage or playing dead: the way out (0.13.8)
        if (kind is "None" or "Site")
        {
            if (AimHelp(player, p) is not { } near)
            {
                Counters.Add("click.right_ground_ignored");
                return false;
            }

            (p, kind) = near;
            Counters.Add("click.right_aim_help");
        }

        if (kind == "Character")
        {
            if (Access.OpenContextMenuNow(player, p)) Menus.Opened(player);
            Counters.Add("click.right_menu");
            return false;
        }

        s_rightDown = true;
        Counters.Add("click.right_object");
        return true;
    }

    /// <summary>PickedRightDown postfix: no steering after a view's right click.</summary>
    public static void RightDownEnds(object player)
    {
        if (!s_rightDown) return;

        s_rightDown = false;
        Access.StopSteering(player);
    }

    /// <summary>Move prefix: false refuses the move a view's right click falls back to.</summary>
    public static bool AllowMove()
    {
        if (!s_rightDown) return true;

        Counters.Add("click.right_move_refused");
        return false;
    }

    /// <summary>The first person on the aim help's rings round <paramref name="p"/> (scaled with the screen), or null.</summary>
    public static CharacterId? PersonNear(object player, Vector2 p)
    {
        var (_, h) = Access.UiSize(player);
        float s = Math.Max(1, h / 1080f);
        foreach (float r in AimRings)
            for (int i = 0; i < 8; i++)
            {
                float a = i * MathF.PI / 4;
                if (Access.CharacterAt(player, p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r * s) is { } id) return id;
            }
        return null;
    }

    /// <summary>
    /// The nearest point around the crosshair with something on it, and what it is: a person anywhere within the rings first, else an object
    /// only right by the crosshair. Play test 2026-11-17 (clip 16.35.51: right clicks at the crosshair "having trouble registering the target",
    /// then "it seemingly clicked on a iron ore node"): the old help took the first thing of any kind in rings of 18 / 36 / 60 px, unscaled at
    /// 4K, so a rock beside a person won and the click sent a mining order. Rings now scale with the screen height.
    /// </summary>
    static (Vector2 P, string Kind)? AimHelp(object player, Vector2 p)
    {
        var (_, h) = Access.UiSize(player);
        float s = Math.Max(1, h / 1080f);
        (Vector2 P, string Kind)? nearObject = null;
        foreach (float r in AimRings)
        {
            for (int i = 0; i < 8; i++)
            {
                float a = i * MathF.PI / 4;
                var q = p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * r * s;
                string kind = Access.PickKind(player, q);
                if (kind == "Character") return (q, kind);
                if (r <= ObjectRing && nearObject is null && kind is not ("None" or "Site")) nearObject = (q, kind);
            }
        }
        if (nearObject is not null) Counters.Add("click.aim_object");
        return nearObject;
    }

    #endregion
}
