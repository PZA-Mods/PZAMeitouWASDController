// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The Settings > Mods group (MeitouClient docs/modding.md "Settings"). The page sets these on the interface thread, the same thread the patches
// run on (the host's), outside the tick.
using Meitou.Modding;

namespace PZA.WASDControl.Meitou;

public sealed class DcSettings
{
    public const float MinSteer = 15, MaxSteer = 120;

    /// <summary>WASD Control is on when a game starts (V flips it any time).</summary>
    [Setting(Strings.En.StartOnLabel, Hint = Strings.En.StartOnHint)]
    public bool StartOn { get; set; }

    /// <summary>How far ahead each move order points, world units (10 is about a metre; Meitou's arrive radius is 10).</summary>
    [Setting(Strings.En.SteerLabel, Hint = Strings.En.SteerHint, Min = MinSteer, Max = MaxSteer, Step = 5)]
    public float SteerDistance { get; set; } = 40;

    /// <summary>Letting go of W A S D stops the character at once (else it walks on to the last point).</summary>
    [Setting(Strings.En.StopLabel, Hint = Strings.En.StopHint)]
    public bool StopOnRelease { get; set; } = true;

    /// <summary>The controller's left stick: a light push walks, a full push uses the chosen run speed (StickSpeed).</summary>
    [Setting(Strings.En.StickWalkLabel, Hint = Strings.En.StickWalkHint)]
    public bool StickWalk { get; set; } = true;

    /// <summary>The camera follows the controlled character while WASD Control is on.</summary>
    [Setting(Strings.En.FollowLabel, Hint = Strings.En.FollowHint)]
    public bool CameraFollows { get; set; } = true;


    /// <summary>Time while a controller dial is open (DialTime): Slow through PZA's SlowMo (pauses without it), Pause, or Normal.</summary>
    [Setting(Strings.En.DialTimeLabel, Hint = Strings.En.DialTimeHint, Options = ["Slow", "Pause", "Normal"])]
    public string DialTime { get; set; } = "Slow";

    /// <summary>At a drop's lip a step stops 75 cm short (Stop), or aims at the lip and a push outward tumbles the character over it (Fall:
    /// LedgeRules, TumbleSystem; legs hurt past 3 m). 0.11.0; OFF (Stop) by default.</summary>
    [Setting(Strings.En.LedgesLabel, Hint = Strings.En.LedgesHint, Options = ["Stop", "Fall"])]
    public string Ledges { get; set; } = "Stop";

    /// <summary>Fall damage for every other limp body (FallWatchSystem; user 2026-12-23): thrown, dropped or knocked off, the same rules as a
    /// steered fall. On by default. In multiplayer the server's setting counts.</summary>
    [Setting(Strings.En.NpcFallsLabel, Hint = Strings.En.NpcFallsHint)]
    public bool NpcFalls { get; set; } = true;

    /// <summary>A fall of 15 m or more takes a leg off (the user's pick, 2026-12-23: a setting, off by default), the steered character's too.</summary>
    [Setting(Strings.En.FallLimbLossLabel, Hint = Strings.En.FallLimbLossHint)]
    public bool FallLimbLoss { get; set; }

    /// <summary>An NPC that falls 12 m or more bursts where it lands (user 2026-12-23: "toggleable on, off by default ... NPCs only").</summary>
    [Setting(Strings.En.NpcBurstLabel, Hint = Strings.En.NpcBurstHint)]
    public bool NpcBurst { get; set; }

    /// <summary>The jump (the jump key, JumpKey; the pad's A with nothing under the crosshair; JumpSystem): On, or Off (no key, A gives the safe action
    /// only, the clips never play). User 2026-11-20: "both Jump stuff AND the Ledge thing should be toggleable".</summary>
    /// <summary>Landings by impact speed (0.12.3, Landings.cs): the hardest glider / flight landings (PZA's Motion's Knockdown tier) knock the
    /// character down (a tumble, Meitou's own ragdoll), or play the hard landing clip and stay up.</summary>
    [Setting(Strings.En.HardLandingsLabel, Hint = Strings.En.HardLandingsHint, Options = ["Knock down", "Stay up"])]
    public string HardLandings { get; set; } = "Knock down";

    [Setting(Strings.En.JumpLabel, Hint = Strings.En.JumpHint, Options = ["On", "Off"])]
    public string Jump { get; set; } = "On";

    [Setting(Strings.En.ClimbLabel, Hint = Strings.En.ClimbHint, Options = ["On", "Off"])]
    public string Climb { get; set; } = "On";

    /// <summary>The jump's key (user 2026-12-10: "Shift+U conflicts with our SupplyLines mod", whose Supply Ledger is Shift+U): Shift+I (the
    /// one Shift+letter no PZA mod and no Direct Control key uses; the game's inventory toggle is skipped for it, plain I still opens the
    /// inventory) or Ctrl+Shift+U (the user's own idea). Shift+Space (the user, 2026-12-10: "What if we could do Shift+Spacebar without
    /// pausing the game?") is the default: WASD drops the game's Pause press while Shift is held and the jump is on (Driver.SwallowPause);
    /// plain Space still pauses. Anything else reads as the default (Driver.JumpChord).</summary>
    [Setting(Strings.En.JumpKeyLabel, Hint = Strings.En.JumpKeyHint, Options = ["Shift+Space", "Space", "LeftShift", "RightShift", "LeftControl", "LeftAlt", "Q", "E", "C", "X", "Shift+I", "Ctrl+Shift+U"])]
    public string JumpKey { get; set; } = "Shift+Space";

    /// <summary>The glider (user 2026-11-22: "LIKE A BREATH OF THE WILD GLIDER"): the jump key in the air or at a drop's
    /// lip opens it (GlideSystem). On by default in the test build.</summary>
    [Setting(Strings.En.GliderLabel, Hint = Strings.En.GliderHint, Options = ["On", "Off"])]
    public string Glider { get; set; } = "On";

    /// <summary>Controlled 3D flight: Shift+T toggles flight from ground or air (FlightSystem).</summary>
    [Setting(Strings.En.FlightLabel, Hint = Strings.En.FlightHint, Options = ["On", "Off"])]
    public string Flight { get; set; } = "On";

    /// <summary>Invert flight pitch axis: Off = fly where you look; On = inverted flight-sim pitch.</summary>
    [Setting(Strings.En.FlightInvertLabel, Hint = Strings.En.FlightInvertHint, Options = ["Off", "On"])]
    public string FlightInvert { get; set; } = "Off";

    /// <summary>The body's pose while flying (user 2026-11-29: "either the superman pose ... or basically use the naruto run when you are stealth
    /// crouched and running in-game ... I like the latter more"): Arms back = the game's own sneak run ("ninjarun", rebirth.mod) held mid-stride;
    /// Jump = the forward jump held at its top (the pose before). Superman (one arm forward) needs a clip of its own: later.</summary>
    [Setting(Strings.En.FlightPoseLabel, Hint = Strings.En.FlightPoseHint, Options = ["Arms back", "Jump"])]
    public string FlightPose { get; set; } = "Arms back";

    /// <summary>First person at a full run (2026-11-30, the user's pick "A: raise eye at run"): Clear = the eye rises about 9 cm above the
    /// swinging hands while running fast and looking ahead (Views.RunLiftShare); As is = the eye stays where it is.</summary>
    [Setting(Strings.En.RunViewLabel, Hint = Strings.En.RunViewHint, Options = ["Clear", "As is"])]
    public string FirstRunView { get; set; } = "Clear";

    /// <summary>First-person head hiding (user / Workshop feedback 2026-12-16): On hides the steered character's head, hair and hats while in first person.</summary>
    [Setting(Strings.En.FirstPersonHideHeadLabel, Hint = Strings.En.FirstPersonHideHeadHint, Options = ["On", "Off"])]
    public string FirstPersonHideHead { get; set; } = "On";

    /// <summary>First-person backpack hiding (issue #2): On hides the steered character's worn backpack while in first person.</summary>
    [Setting(Strings.En.FirstPersonHideBackpackLabel, Hint = Strings.En.FirstPersonHideBackpackHint, Options = ["On", "Off"])]
    public string FirstPersonHideBackpack { get; set; } = "On";

    /// <summary>Strafe (2026-12-06; a player's request, MM-0211): a push to the side or back walks that way while the character
    /// keeps facing the camera, with the game's combat side step and back shuffle (StrafeSystem); a full run is capped at jog meanwhile. Off (the
    /// default), Shoulder view (over the shoulder and first person) or Always (the game's camera too). Fights keep the game's own footwork.</summary>
    [Setting(Strings.En.StrafeLabel, Hint = Strings.En.StrafeHint, Options = [StrafeRules.Off, StrafeRules.Shoulder, StrafeRules.Always])]
    public string Strafe { get; set; } = StrafeRules.Off;

    /// <summary>Roofs indoors (2026-11-29, a player on Discord: "I can't see the sky from inside a building"): Drawn = in the Shoulder and First
    /// person views every floor and the roof of a building you are in stay drawn (RoofsIndoors); Hidden = Meitou's own interior view.</summary>
    [Setting(Strings.En.RoofsLabel, Hint = Strings.En.RoofsHint, Options = ["Drawn", "Hidden"])]
    public string RoofsIndoors { get; set; } = "Drawn";

    /// <summary>The prompt strip at the top of the screen while the controller is in use (Prompts).</summary>
    [Setting(Strings.En.PromptsLabel, Hint = Strings.En.PromptsHint)]
    public bool ShowPrompts { get; set; } = true;

    /// <summary>Manual Combat (third-party mod, when installed): on or off, persisted across restarts (ManualCombatLink).</summary>
    public bool ManualCombatFound => ManualCombatLink.Available;
    [Setting(Strings.En.ManualCombatLabel, Hint = Strings.En.ManualCombatHint, VisibleWhen = nameof(ManualCombatFound))]
    public bool ManualCombat { get; set; } = true;

    /// <summary>The keys (the window's Keys tab changes them, refusing keys the game's own controls use). Letters only.</summary>
    public const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    [Setting(Strings.En.KeyToggleLabel, Hint = Strings.En.KeyHint, Options = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"], SubGroup = Strings.En.KeysGroup)]
    public string KeyToggle { get; set; } = "V";
    [Setting(Strings.En.KeyShoulderLabel, Hint = Strings.En.KeyHint, Options = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"], SubGroup = Strings.En.KeysGroup)]
    public string KeyShoulder { get; set; } = "Z";
    [Setting(Strings.En.KeyFirstLabel, Hint = Strings.En.KeyHint, Options = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"], SubGroup = Strings.En.KeysGroup)]
    public string KeyFirst { get; set; } = "N";
    [Setting(Strings.En.KeyTakeLabel, Hint = Strings.En.KeyHint, Options = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"], SubGroup = Strings.En.KeysGroup)]
    public string KeyTake { get; set; } = "G";

    public const double MinLook = 0.1, MaxLook = 2, LookStep = 0.05;
    public const double MinFov = ViewLens.MinDeg, MaxFov = ViewLens.MaxDeg, FovStep = 1;
    public const double MinShoulderHeight = 10, MaxShoulderHeight = 28, ShoulderHeightStep = 1;
    public const double MinShoulderDistance = 12, MaxShoulderDistance = 60, ShoulderDistanceStep = 1;

    /// <summary>How fast the mouse and the right stick turn the views, a factor (1 = the old Normal; the old Slow was 0.6, Fast 1.6). 0.10.1:
    /// a slider (Discord 2026-11-18: "even on slow its too fast"), so it goes down to 0.1.</summary>
    [Setting(Strings.En.LookSpeedLabel, Hint = Strings.En.LookSpeedHint, Min = MinLook, Max = MaxLook, Step = LookStep, SubGroup = Strings.En.ViewsGroup)]
    public double LookScale { get; set; } = 1;
    /// <summary>The over-the-shoulder view's field of view, degrees (Meitou's lens is 50). 0.10.1, the same request: a wider third-person view.</summary>
    [Setting(Strings.En.FovLabel, Hint = Strings.En.FovHint, Min = MinFov, Max = MaxFov, Step = FovStep, SubGroup = Strings.En.ViewsGroup)]
    public double ShoulderFov { get; set; } = ViewLens.DefaultDeg;
    /// <summary>The first-person view's field of view, degrees (fp-fov, user 2026-11-20 after the Action RPG study: its first person uses 90).
    /// 50 is the game's lens, so nothing changes until it is moved.</summary>
    [Setting(Strings.En.FirstFovLabel, Hint = Strings.En.FirstFovHint, Min = MinFov, Max = MaxFov, Step = FovStep, SubGroup = Strings.En.ViewsGroup)]
    public double FirstFov { get; set; } = ViewLens.DefaultDeg;
    /// <summary>Vertical height of the over-the-shoulder camera above the character's feet, world units (default 15 = ~1.5 m).</summary>
    [Setting(Strings.En.ShoulderHeightLabel, Hint = Strings.En.ShoulderHeightHint, Min = MinShoulderHeight, Max = MaxShoulderHeight, Step = ShoulderHeightStep, SubGroup = Strings.En.ViewsGroup)]
    public double ShoulderHeight { get; set; } = Views.ShoulderHeight;
    /// <summary>How far behind the character the over-the-shoulder camera sits, world units (default 20 = 2 m). 0.11.5, Discord 2026-12-06: "a
    /// camera distance zoom option for over the shoulder ... By default it's just a bit close".</summary>
    [Setting(Strings.En.ShoulderDistanceLabel, Hint = Strings.En.ShoulderDistanceHint, Min = MinShoulderDistance, Max = MaxShoulderDistance, Step = ShoulderDistanceStep, SubGroup = Strings.En.ViewsGroup)]
    public double ShoulderDistance { get; set; } = Views.ShoulderDistance;
    /// <summary>Mouse wheel / D-pad zoom in the close views (Discord 2026-12-30): Off = unchanged; Shoulder = mouse wheel zooms
    /// over-the-shoulder distance (12-60) without leaving shoulder view; All views = same, plus scrolling in at min enters first person,
    /// scrolling out at max enters the normal camera, and scrolling in at the normal camera's min zoom re-enters shoulder view.</summary>
    [Setting(Strings.En.WheelZoomLabel, Hint = Strings.En.WheelZoomHint, Options = ["Off", "Shoulder", "All views"], SubGroup = Strings.En.ViewsGroup)]
    public string WheelZoom { get; set; } = "Off";
    /// <summary>Mouse / stick forward looks down (flight style).</summary>
    [Setting(Strings.En.InvertLabel, Hint = Strings.En.InvertHint, SubGroup = Strings.En.ViewsGroup)]
    public bool InvertLook { get; set; }
    /// <summary>Which shoulder the over-the-shoulder camera looks over.</summary>
    [Setting(Strings.En.SideLabel, Hint = Strings.En.SideHint, Options = ["Right", "Left"], SubGroup = Strings.En.ViewsGroup)]
    public string ShoulderSide { get; set; } = "Right";

    /// <summary>The window and its tiny button (PZA's Meitou UI). Places are fractions of the screen; the window's is its offset from its first place.</summary>
    [Setting(Strings.En.WindowLabel, Hint = Strings.En.WindowHint, SubGroup = Strings.En.WindowGroup)]
    public bool ShowWindow { get; set; } = true;
    [Setting(Strings.En.TinyLabel, Hint = Strings.En.TinyHint, VisibleWhen = nameof(ShowWindow), SubGroup = Strings.En.WindowGroup)]
    public bool Tiny { get; set; } = true;
    [Setting(Strings.En.PlaceLabel, Hint = Strings.En.PlaceHint, Min = -1, Max = 1, Step = 0.001, VisibleWhen = nameof(ShowWindow), SubGroup = Strings.En.WindowGroup)]
    public double WindowPlaceX { get; set; }
    [Setting(Strings.En.PlaceLabel, Hint = Strings.En.PlaceHint, Min = -1, Max = 1, Step = 0.001, VisibleWhen = nameof(ShowWindow), SubGroup = Strings.En.WindowGroup)]
    public double WindowPlaceY { get; set; }
    [Setting(Strings.En.TinyPlaceLabel, Hint = Strings.En.PlaceHint, Min = 0, Max = 1, Step = 0.001, VisibleWhen = nameof(ShowWindow), SubGroup = Strings.En.WindowGroup)]
    public double TinyPlaceX { get; set; } = 1;
    [Setting(Strings.En.TinyPlaceLabel, Hint = Strings.En.PlaceHint, Min = 0, Max = 1, Step = 0.001, VisibleWhen = nameof(ShowWindow), SubGroup = Strings.En.WindowGroup)]
    public double TinyPlaceY { get; set; } = 0.10;
    [Setting(Strings.En.OpacityLabel, Hint = Strings.En.OpacityHint, Min = 0.35, Max = 1, Step = 0.05, VisibleWhen = nameof(ShowWindow), SubGroup = Strings.En.WindowGroup)]
    public double TinyOpacity { get; set; } = 1;
}
