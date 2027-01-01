// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The three Harmony patches (docs/design.md). Each body is wrapped: a throw is logged (at most once a second) and never reaches the game.
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;

namespace PZA.WASDControl.Meitou;

public static class Patches
{
    /// <summary>Applies all eleven or none; returns one line per patch.</summary>
    public static List<string> Apply(Harmony h)
    {
        var lines = new List<string>();
        try
        {
            h.Patch(Access.Steer, prefix: Hook(nameof(SteerPrefix)));
            lines.Add("patched PlayerInterface.Steer prefix");
            h.Patch(Access.Resolve, postfix: Hook(nameof(ResolvePostfix)));
            lines.Add("patched InputBindings.Resolve postfix");
            h.Patch(Access.SessionTick, postfix: Hook(nameof(TickPostfix)));
            lines.Add("patched WorldSession.Tick postfix");
            h.Patch(Access.FollowCamera, postfix: Hook(nameof(FollowCameraPostfix)));
            lines.Add("patched SandboxScenario.FollowCamera postfix");
            h.Patch(Access.MouseLook, postfix: Hook(nameof(MouseLookPostfix)));
            lines.Add("patched GameHost.MouseLook postfix");
            h.Patch(Access.PlaceSceneCameras, prefix: Hook(nameof(PlaceSceneCamerasPrefix)));
            lines.Add("patched GameLoop.PlaceSceneCameras prefix");
            h.Patch(Access.MouseDownMethod, prefix: Hook(nameof(MouseDownPrefix)));
            lines.Add("patched PlayerInterface.MouseDown prefix (a raised gun keeps the left press for the shot)");
            h.Patch(Access.MouseUp, prefix: Hook(nameof(MouseUpPrefix)), postfix: Hook(nameof(MouseUpPostfix)));
            lines.Add("patched PlayerInterface.MouseUp prefix postfix");
            h.Patch(Access.SelectMethod, prefix: Hook(nameof(SelectPrefix)));
            lines.Add("patched PlayerInterface.Select prefix");
            h.Patch(Access.PickedRightDown, prefix: Hook(nameof(RightDownPrefix)), postfix: Hook(nameof(RightDownPostfix)));
            lines.Add("patched PlayerInterface.PickedRightDown prefix postfix");
            h.Patch(Access.MoveMethod, prefix: Hook(nameof(MovePrefix)));
            lines.Add("patched PlayerInterface.Move prefix");
            h.Patch(Access.ContextMenuRelease, prefix: Hook(nameof(MenuReleasePrefix)));
            lines.Add("patched ContextMenuWindow.ContextMenuRelease prefix");
            h.Patch(Access.HotkeyKey, prefix: Hook(nameof(HotkeyKeyPrefix)));
            lines.Add("patched GameHotkeys.Key prefix (Shift+F stays Follow Me, Shift+T stays the flight toggle, Shift+I the jump when it is the jump key)");
            lines.Add(MenuAccess.PatchNative(h));
        }
        catch
        {
            h.UnpatchAll(h.Id);
            throw;
        }
        return lines;
    }

    static HarmonyMethod Hook(string name) => new(AccessTools.Method(typeof(Patches), name));

    static void SteerPrefix(object __instance)
    {
        try
        {
            Driver.Player = __instance;
            Log.Tick();
        }
        catch (Exception e)
        {
            Log.Exception("Steer prefix", e);
        }
    }

    static void ResolvePostfix(TickInput input, ActionState __result)
    {
        try
        {
            if (Driver.InJoinedGame()) return;   // a joined multiplayer game: the game's own input, untouched (0.12.2-test.7)
            Driver.OnResolve(input, __result);
        }
        catch (Exception e)
        {
            Log.Exception("Resolve postfix", e);
        }
    }

    static void FollowCameraPostfix(object __instance)
    {
        try
        {
            if (Driver.InJoinedGame()) return;
            if (Access.ScenarioHost(__instance) is { } host) Driver.OnFrame(host);
        }
        catch (Exception e)
        {
            Log.Exception("FollowCamera postfix", e);
        }
    }

    static void MouseLookPostfix(ref bool __result)
    {
        try
        {
            if (Driver.SteppedAside) return;   // the game's own answer
            __result = Look.Answer(__result);
        }
        catch (Exception e)
        {
            Log.Exception("MouseLook postfix", e);
        }
    }

    static void PlaceSceneCamerasPrefix(object __instance)
    {
        try
        {
            Access.NoteLoop(__instance);
            Driver.Player ??= Access.LoopPlayer(__instance);   // the title has the player interface before any world (2026-11-20)
            if (Driver.InJoinedGame()) return;
            Look.Frame(__instance);
            PadPointer.Frame(__instance);   // the controller's pointer in game windows
        }
        catch (Exception e)
        {
            Log.Exception("PlaceSceneCameras prefix", e);
        }
    }

    static void MouseUpPrefix(object __instance, global::Meitou.Game.Host.Input.MouseButton button, System.Numerics.Vector2 p)
    {
        try
        {
            if (Driver.SteppedAside) return;
            Clicks.LeftUpStarts(__instance, (int)button, p);
        }
        catch (Exception e)
        {
            Log.Exception("MouseUp prefix", e);
        }
    }

    static void MouseUpPostfix() => Clicks.LeftUpEnds();

    static bool MouseDownPrefix(object __instance, global::Meitou.Game.Host.Input.MouseButton button, System.Numerics.Vector2 p, ref bool __result)
    {
        try
        {
            if (Driver.SteppedAside || Clicks.AllowLeftDown(__instance, (int)button, p)) return true;
            __result = true;   // taken: the camera input does not see it either
            return false;
        }
        catch (Exception e)
        {
            Log.Exception("MouseDown prefix", e);
            return true;
        }
    }

    static bool SelectPrefix(object __instance, IReadOnlyList<global::Meitou.Simulation.CharacterId> ids)
    {
        try
        {
            if (Driver.SteppedAside) return true;
            return Clicks.AllowSelect(__instance, ids);
        }
        catch (Exception e)
        {
            Log.Exception("Select prefix", e);
            return true;
        }
    }

    static bool RightDownPrefix(object __instance, ref System.Numerics.Vector2 p)
    {
        try
        {
            if (Driver.SteppedAside) return true;
            return Clicks.RightDown(__instance, ref p);
        }
        catch (Exception e)
        {
            Log.Exception("PickedRightDown prefix", e);
            return true;
        }
    }

    static void RightDownPostfix(object __instance)
    {
        try
        {
            if (Driver.SteppedAside) return;
            Clicks.RightDownEnds(__instance);
        }
        catch (Exception e)
        {
            Log.Exception("PickedRightDown postfix", e);
        }
    }

    static bool MovePrefix() => Clicks.AllowMove();

    /// <summary>The release of the press that opened a view's menu is the menu's (true) and the menu stays open.</summary>
    static bool MenuReleasePrefix(global::Meitou.Game.Host.Input.MouseButton button, ref bool __result)
    {
        try
        {
            if (!Menus.SwallowRelease(button)) return true;

            __result = true;
            return false;
        }
        catch (Exception e)
        {
            Log.Exception("ContextMenuRelease prefix", e);
            return true;
        }
    }

    /// <summary>
    /// The game's own hotkey for a Shift+letter WASD uses is not run (Meitou's hotkeys ignore Shift): Shift+F (Follow Me, not FocusCharacter)
    /// while WASD is on and not in Free Camera; Shift+T (the flight toggle, not the Tech screen: user 2026-11-29, "T opens the damn tech menu
    /// and ignores the whole fact we have Shift pressed") while WASD is on and flight is on; Shift+I while it is the jump key (2026-12-10). Pure: the check and the fuzzer.
    /// </summary>
    public static bool SwallowGameHotkey(bool on, bool shift, Key key, bool freeCamera, bool flightOn, bool jumpOnShiftI = false) =>
        shift && (key == Key.F && !freeCamera || on && (key == Key.T && flightOn || key == Key.I && jumpOnShiftI));

    /// <summary>Skip Meitou's hotkey for a Shift+letter WASD uses (SwallowGameHotkey).</summary>
    static bool HotkeyKeyPrefix(Key key, bool shift)
    {
        try
        {
            if (Driver.InJoinedGame()) return true;   // a joined multiplayer game without net shim: the game's hotkeys as they are
            bool free = Driver.Player is not null && Access.View(Driver.Player)?.Camera.IsFree == true;
            bool jumpI = Driver.JumpOn && Driver.JumpBinding(Driver.Settings.JumpKey) == new Driver.JumpBind(Key.I, true, false, false);   // Shift+I jumps, not the inventory
            if (SwallowGameHotkey(Driver.On, shift, key, free, Driver.FlightOn, jumpI))
            {
                Counters.Add("hotkey.swallowed." + key);
                return false;
            }
            return true;
        }
        catch (Exception e)
        {
            Log.Exception("GameHotkeys.Key prefix", e);
            return true;
        }
    }

    // object: on Meitou 0.27.1 nightlies Tick is ClientSession's (a WorldSession-typed __instance makes Harmony refuse the patch), and a joined
    // server's replica is no WorldSession.
    static void TickPostfix(object __instance)
    {
        try
        {
            if (SessionView.Of(__instance) is { } sv && sv.Usable)
            {
                Driver.OnTick(sv);
                SquadPaceHost.EndTick(sv);
                StrafeHost.EndTick(sv);   // a tick that steered nobody on foot lets the strafe go
            }
        }
        catch (Exception e)
        {
            Log.Exception("Tick postfix", e);
        }
    }
}
