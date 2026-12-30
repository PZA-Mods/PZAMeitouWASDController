// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The code mod's entry (meitou.json "entry"). Patches are applied inside Initialize, before the game's JIT warm-up (MeitouClient docs/modding.md
// "Harmony"). Anything missing -> the mod stays off with a line saying why; the game goes on.
using System.Reflection;
using Meitou.Modding;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public sealed class WasdControlMod : IMod
{
    public void Initialize(ModContext context)
    {
        Log.Sink = LogWriter.To(context.Log);   // never on the game's own threads
        Log.Direct = context.Log;
        Pad.ModFolder = context.Folder;
        foreach (var line in Strings.InitLanguage(context.Folder, global::Meitou.Localisation.Loc.Language?.Code ?? "en")) Log.Line("WASD Control: " + line);
        Driver.Group = context.AddSettings(Driver.Settings);   // saved values are applied before this returns
        // Meitou keeps a value only when the Settings page changes it (before 0.22.2): the window's places, its Keys tab and every other value
        // set from code were lost at each restart. PZA's Meitou UI keeps them all in the mod's own file in its folder (as SlowMo and the Kit do).
        foreach (var line in PZA.MeitouUi.PzaSettings.Keep(Driver.Group, context.Folder)) Log.Line("WASD Control: " + line);
        Driver.On = Driver.Settings.StartOn;

        string version = typeof(WasdControlMod).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        int plus = version.IndexOf('+');
        if (plus >= 0) version = version[..plus];

        if (!Start(context.Harmony)) return;
        Log.Line("WASD Control: " + Access.BindFrameState(context));   // 0.33.0+ PR #2698 public ModFrame UI/input state (falls back on <0.33.0)
        // 0.13.0: the dials on Meitou's native interface (squad faces are Meitou's own live portraits); without it the old overlay drawing stays
        try { context.AddUi(new DialsUi(context.Folder)); Log.Line("WASD Control: the dials draw on Meitou's native interface (live portraits)."); }
        catch (Exception e) { Log.Exception("native dials", e); }
        Log.Line("WASD Control: " + FirstPersonArms.Register(context));
        // The first-person neck limit: the body turns on the spot past 90 degrees (NeckSystem).
        context.AddSystem("neck", _ => new NeckSystem(), SystemAnchor.AfterPart(StandardParts.Movement));
        // Falling off ledges (0.10.2): after the animation part, which holds Meitou's ragdolls, so the tracker reads where the body landed.
        Log.Line(Strings.Format("log.patch", LedgePatch.Apply(context.Harmony)));   // optional: without it Ledges stays on Stop
        context.AddSystem("ledge", b => new TumbleSystem(b.Data, b.Find<global::Meitou.Simulation.Ragdolls.RagdollSystem>(),
            b.Find<global::Meitou.Simulation.Combat.CombatSystem>()),
            SystemAnchor.AfterPart(StandardParts.Animation));
        // Fall damage for every other limp body (2026-12-23), on the same rules: after the tumbles, so theirs are known
        context.AddSystem("falls", b => new FallWatchSystem(b.Data, b.Find<global::Meitou.Simulation.Ragdolls.RagdollSystem>(),
            b.Find<global::Meitou.Simulation.Combat.CombatSystem>()),
            SystemAnchor.AfterPart(StandardParts.Animation));

        // The jump (0.11.0): the combat-move source (Meitou 0.21.0+) and the system that starts and ends each jump.
        if (JumpSystem.Register(context))
        {
            Log.Line(StaleStumblePatch.Apply(context.Harmony));   // Meitou's stale stumble (2026-11-20): optional, logged
            Log.Line(JumpOverPatch.Apply(context.Harmony));
            Log.Line(FirstPersonHead.Apply(context.Harmony));   // first person draws no head of its own (2026-11-29)       // the jump over leftover crossbow poses and stumbles where the clip is chosen
        }
        // Strafe (2026-12-06): the facing held on the camera and the combat footwork out of a fight; optional, logged
        Log.Line(StrafePatch.Apply(context.Harmony));
        context.AddSystem("strafe", _ => new StrafeSystem(), SystemAnchor.AfterPart(StandardParts.Movement));
        context.AddSystem("squadpace", _ => new SquadPaceSystem(), SystemAnchor.AfterPart(StandardParts.Movement));   // Group speed while steering (2026-12-23)
        Log.Line(RoofsIndoors.Apply(context.Harmony));   // roofs drawn indoors in the close views (2026-11-29)
        // manual weapon switching (2026-11-20): the choice per character and the patch on Fighter.Weapon
        Log.Line(WeaponChoiceSystem.Apply(context.Harmony));
        if (WeaponChoiceSystem.Installed) context.AddSystem("weapon", _ => new WeaponChoiceSystem(), SystemAnchor.AfterPart(StandardParts.Movement));
        if (JumpSystem.Registered)
        {
            context.AddSystem("jump", b => new JumpSystem(b.Find<global::Meitou.Simulation.Combat.CombatSystem>()), SystemAnchor.AfterPart(StandardParts.Movement));
            // the planned leap's flight (prototype): at the very end, after the root motion it overrides (LeapSystem)
            context.AddSystem("leap", _ => new LeapSystem(), SystemAnchor.End);
        }
        // climbing (2026-12-27): the pull-up over a wall; at the very end too, for the same reason
        Log.Line("WASD Control: " + ClimbPose.Register(context));
        context.AddSystem("climb", b => new ClimbSystem(b.Find<global::Meitou.Simulation.Combat.CombatSystem>()), SystemAnchor.End);
        // the glider: at the very end too, after the leap, so its place is the last written
        context.AddSystem("glide", b => new GlideSystem(b.Find<global::Meitou.Simulation.Combat.CombatSystem>()), SystemAnchor.End);
        // controlled 3D flight: at SystemAnchor.End after the glider
        // hands on an air vehicle of the VehicleFramework: the held steer, per world; the postfix on its pilot is patched in
        // when the framework is found (VehicleLink)
        VehicleHandsPatch.Harmony = context.Harmony;
        context.AddSystem("vehicle_hands", _ => new VehicleHands(), SystemAnchor.End);
        context.AddSystem("flight", b => new FlightSystem(b.Find<global::Meitou.Simulation.Combat.CombatSystem>()), SystemAnchor.End);

        context.AddDebugCommand(Strings.Get("debug.toggle"), _ => Driver.Toggle("F10"));
        context.AddDebugCommand(Strings.Get("debug.window"), _ => { WasdWindow.Window.Open(); return Strings.Get("debug.window"); });
        // the shoulder view from F10 (the Director's Kit session's headless runs, 2026-11-21: the agent channel has no key presses)
        context.AddDebugCommand(Strings.Get("debug.shoulder"), _ => { Views.Set(Views.Current == View.Shoulder ? View.Normal : View.Shoulder, Driver.ShowNotice); return Strings.Format("debug.shoulder_now", Views.Current); });
        // the window and the tiny button: PZA's Meitou UI (compiled in)
        PZA.MeitouUi.PzaUi.Log = s => Log.Line(s);
        PZA.MeitouUi.PzaUi.EachFrame = () => { WasdWindow.EachFrame(); SquadWheel.EachFrame(); ScreenWheel.EachFrame(); OrdersDial.EachFrame(); DialTime.EachFrame(); };
        WasdWindow.Setup();
        if (!PZA.MeitouUi.PzaUi.Install(context)) Log.Line(Strings.Get("log.ui_off"));
        Admin.Register(context, version);
        Log.Line(NetLink.TryInit(context));
        Log.Line(Strings.Format("log.loaded", version));
    }

    /// <summary>Resolves the game's members and patches; false (with a line) when anything is missing. Public for the offline check.</summary>
    public static bool Start(HarmonyLib.Harmony harmony)
    {
        var missing = Access.ResolveAll();
        if (missing.Count > 0)
        {
            Log.Line(Strings.Format("log.missing", string.Join("; ", missing)));
            return false;
        }

        try
        {
            foreach (var line in Patches.Apply(harmony)) Log.Line(Strings.Format("log.patch", line));
            Log.Line(Strings.Format("log.patch", Crosshair.Apply(harmony)));   // optional: without it the arrow stays
            Log.Line(Strings.Format("log.patch", SquadWheel.Apply(harmony)));   // optional: without it the dial is not drawn
            Log.Line(Strings.Format("log.patch", PickThrough.Apply(harmony)));  // optional: your character can block the crosshair without it
            Log.Line(Strings.Format("log.patch", FlightVisual.Apply(harmony))); // optional: Tier 2 3D flight pitch & bank (falls back to upright)
            return true;
        }
        catch (Exception e)
        {
            Log.Line(Strings.Format("log.patch_failed", e.GetType().Name + ": " + e.Message));
            return false;
        }
    }
}
