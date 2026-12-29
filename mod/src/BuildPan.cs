// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Build mode moves the view (0.15.7; the user, 2026-12-26: "I feel like I used to navigate around with WASD in build mode to place things all
// around, now it feels like it wont let me"). Meitou pauses the game when build mode opens and pans its own camera with W A S D. WASD Control
// took those four actions for the character and tied the camera to them again every control tick, so while building neither moved.
// While build mode is on:
//   W A S D (the game's four camera moves)  left to Meitou: they pan its normal camera, which lets go of the character (GameLoop.OnTicked)
//   left stick                              the same four moves, pressed for Meitou (Stick)
//   the character                           not steered, and the camera is not tied to them again (Driver.FollowLead)
//   shoulder / first person                 aside (Driver.OnFrame): Meitou's normal camera draws; Views.Current is kept, so the view comes back
//   the mouse                               the builder's alone: no close-view click rules, no gun (Clicks.InView, CarbineLink.Active)
using System.Numerics;
using Meitou.Game.Host.Input;

namespace PZA.WASDControl.Meitou;

public static class BuildPan
{
    /// <summary>How far the left stick must be pushed along an axis before it pans that way (Meitou's camera moves are keys: on or off).</summary>
    public const float StickOn = 0.35f;

    /// <summary>WASD Control is on and Meitou's build mode is open (or its buildings are edited): the view moves, not the character.</summary>
    public static bool On => Driver.On && Access.BuildModeOn;

    static bool s_was;

    /// <summary>Once a control tick while WASD Control is on: logs when build mode takes the moves and when it gives them back.</summary>
    public static void Note()
    {
        bool on = On;
        if (on == s_was) return;
        s_was = on;
        Counters.Add(on ? "build.pan_on" : "build.pan_off");
        Log.Line(Strings.Get(on ? "log.build_pan_on" : "log.build_pan_off"));
    }

    /// <summary>The camera moves a stick position presses (pure): each axis on its own, so a diagonal push presses two.</summary>
    public static (bool Forward, bool Back, bool Left, bool Right) Moves(Vector2 stick) =>
        (stick.Y >= StickOn, stick.Y <= -StickOn, stick.X <= -StickOn, stick.X >= StickOn);

    /// <summary>The left stick pressed as Meitou's camera moves this tick; a key already held stays held.</summary>
    public static void Stick(Vector2 stick, ActionState state)
    {
        var (forward, back, left, right) = Moves(stick);
        Hold(state, InputAction.MoveForward, forward);
        Hold(state, InputAction.MoveBack, back);
        Hold(state, InputAction.MoveLeft, left);
        Hold(state, InputAction.MoveRight, right);
    }

    static void Hold(ActionState state, InputAction a, bool down)
    {
        if (!down || state.Held(a)) return;
        Access.SetAction(state, a, true, false, false);
        Counters.Add("build.pan_stick");
    }
}
