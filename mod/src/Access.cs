// PZA's WASD Control (Meitou). Author: PZA. Licence: GPLv3 or later.
// The game's non-public types and members this mod reaches, looked up ONCE by name (MeitouClient 0.20.1, clone at ae1a402, docs/design.md).
// A missing one turns the mod off with a line naming it, never a crash later.
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Frame;
using Meitou.Simulation;
using PZA.MeitouUi;

namespace PZA.WASDControl.Meitou;

public static class Access
{
    /// <summary>Meitou.Game.PlayerInterface (internal sealed partial class).</summary>
    public static Type PlayerInterface = null!;
    /// <summary>PlayerInterface.Steer(bool final): once a frame on the host thread.</summary>
    public static MethodInfo Steer = null!;
    /// <summary>InputBindings.Resolve(TickInput): the control tick's keys into actions.</summary>
    public static MethodInfo Resolve = null!;
    /// <summary>WorldSession.Tick(): one control tick (input, camera, Ticked).</summary>
    public static MethodInfo SessionTick = null!;

    /// <summary>PlayerInterface.Session (internal readonly field).</summary>
    /// A WorldSession field to Meitou 0.27.1-nightly.20261211.2, a ClientSession property after (PzaSession). A joined server's replica has no
    /// WorldSession: null there, as an unset field was before (callers run inside their patches' try blocks).
    public static WorldSession Session(object player) => s_session(player)!;
    static PZA.MeitouUi.PzaSessionGetter s_session = null!;
    /// <summary>PlayerInterface.Session read as it is (field or property, typed object): a joined game's replica is non-null there and not a
    /// WorldSession (0.12.2-test.7, the multiplayer audit 2026-12-13).</summary>
    static FieldInfo? s_rawSessionField;
    static PropertyInfo? s_rawSessionProperty;

    public static object? RawSession(object? player)
    {
        if (player is null) return null;
        try
        {
            if (s_rawSessionField is not null) return s_rawSessionField.GetValue(player);
            if (s_rawSessionProperty is not null) return s_rawSessionProperty.GetValue(player);
            return s_session is not null ? s_session(player) : null;
        }
        catch { return null; }
    }

    public static SessionView? View(object? player) => SessionView.Of(RawSession(player));

    /// <summary>True in a joined multiplayer game (the host's too): the player interface's session is set but is no WorldSession. Never
    /// throws; a failed read counts as not joined.</summary>
    public static bool Joined(object? player)
    {
        try
        {
            if (player is null || s_session is null || s_session(player) is not null) return false;
            object? raw = s_rawSessionField is not null ? s_rawSessionField.GetValue(player) : s_rawSessionProperty?.GetValue(player);
            return raw is not null and not WorldSession;
        }
        catch
        {
            return false;
        }
    }
    /// <summary>PlayerInterface.Follow { get; set; } (CharacterId?): the character the strategy camera follows.</summary>
    static PropertyInfo s_follow = null!;
    /// <summary>PlayerInterface.FlyTo (Func&lt;CharacterId, bool&gt;?): optional Meitou camera flight to a distant character.</summary>
    static PropertyInfo? s_flyTo;
    /// <summary>GameLoop._tour and SquadTour.Active: optional check for an active character flight / squad tour.</summary>
    static FieldInfo? s_loopTour;
    static PropertyInfo? s_tourActive;
    static volatile object? s_lastLoop;
    /// <summary>ActionState.Set(action, held, pressed, released) (internal).</summary>
    public static Action<ActionState, InputAction, bool, bool, bool> SetAction = null!;
    /// <summary>TickInput.Wheel setter (internal): clears consumed wheel notches so the strategy camera does not drift behind a close view.</summary>
    static Action<TickInput, float>? s_setWheel;

    /// <summary>Clears <see cref="TickInput.Wheel"/> when the close-view wheel zoom consumed it.</summary>
    public static void ClearWheel(TickInput input) => s_setWheel?.Invoke(input, 0f);

    /// <summary>Resolves everything; returns what is missing (empty = all there).</summary>
    public static List<string> ResolveAll()
    {
        var missing = new List<string>();
        var game = typeof(WorldSession).Assembly;

        PlayerInterface = game.GetType("Meitou.Game.PlayerInterface")!;
        if (PlayerInterface is null)
        {
            missing.Add("type Meitou.Game.PlayerInterface");
            return missing;
        }

        Steer = Need(AccessTools.Method(PlayerInterface, "Steer", [typeof(bool)]), "PlayerInterface.Steer(bool)", missing);
        Resolve = Need(AccessTools.Method(typeof(InputBindings), "Resolve", [typeof(TickInput)]), "InputBindings.Resolve(TickInput)", missing);
        SessionTick = Need(PZA.MeitouUi.PzaSession.Tick(), "WorldSession.Tick()", missing); // ClientSession's on 0.27.1 nightlies

        if (PZA.MeitouUi.PzaSession.Bind(PlayerInterface) is { } session) s_session = session;
        else missing.Add("PlayerInterface.Session (" + PZA.MeitouUi.PzaSession.Shape(PlayerInterface) + ")");
        s_rawSessionField = AccessTools.Field(PlayerInterface, "Session") is { IsStatic: false } rf ? rf : null;
        if (s_rawSessionField is null && AccessTools.Property(PlayerInterface, "Session") is { } rp && rp.GetMethod is { IsStatic: false }
            && rp.GetIndexParameters().Length == 0) s_rawSessionProperty = rp;

        s_follow = AccessTools.Property(PlayerInterface, "Follow")!;
        if (s_follow is null || s_follow.PropertyType != typeof(CharacterId?) || !s_follow.CanWrite) missing.Add("property PlayerInterface.Follow");
        s_flyTo = AccessTools.Property(PlayerInterface, "FlyTo");

        s_mouse = AccessTools.Field(PlayerInterface, "Mouse")!;
        if (s_mouse is null || s_mouse.FieldType != typeof(Vector2)) missing.Add("field PlayerInterface.Mouse");
        s_picking = AccessTools.Property(PlayerInterface, "Picking")!;
        if (s_picking is null) missing.Add("property PlayerInterface.Picking");
        else
        {
            s_pick = AccessTools.Method(s_picking.PropertyType, "Pick", [typeof(Vector2)])!;
            if (s_pick is null || s_pick.ReturnType != typeof(CharacterId?)) missing.Add("method WorldPicking.Pick(Vector2)");
            s_surfaceBelow = AccessTools.Property(s_picking.PropertyType, "SurfaceBelow")!;
            if (s_surfaceBelow is null || s_surfaceBelow.PropertyType != typeof(Func<Vector3, float?>)) missing.Add("property WorldPicking.SurfaceBelow");
        }
        s_select = AccessTools.Method(PlayerInterface, "Select", [typeof(IReadOnlyList<CharacterId>), typeof(bool), typeof(bool)])!;
        if (s_select is null) missing.Add("method PlayerInterface.Select(ids, additive, toggle)");
        ResolveViews(game, missing);
        ResolveLook(game, missing);
        ResolveClicks(missing);
        ResolveMenus(missing);
        s_mouseDown = Need(AccessTools.Method(PlayerInterface, "MouseDown", [typeof(MouseButton), typeof(Vector2), typeof(bool), typeof(bool), typeof(bool)]),
            "PlayerInterface.MouseDown", missing);
        s_gameHotkeys = AccessTools.Property(PlayerInterface, "GameHotkeys")!;
        HotkeyKey = s_gameHotkeys is null ? null! : AccessTools.Method(s_gameHotkeys.PropertyType, "Key", [typeof(Key), typeof(bool)])!;
        if (HotkeyKey is null) missing.Add("method GameHotkeys.Key(Key, bool) via PlayerInterface.GameHotkeys");
        s_notice = AccessTools.Method(PlayerInterface, "Notice", [typeof(string), typeof(bool), typeof(string)])!;
        if (s_notice is null) missing.Add("method PlayerInterface.Notice(text, error, logText)");

        var set = AccessTools.Method(typeof(ActionState), "Set", [typeof(InputAction), typeof(bool), typeof(bool), typeof(bool)]);
        if (set is null) missing.Add("method ActionState.Set");
        else SetAction = AccessTools.MethodDelegate<Action<ActionState, InputAction, bool, bool, bool>>(set);

        var setWheel = AccessTools.PropertySetter(typeof(TickInput), nameof(TickInput.Wheel));
        if (setWheel is not null) s_setWheel = AccessTools.MethodDelegate<Action<TickInput, float>>(setWheel);

        return missing;
    }

    /// <summary>PlayerInterface.GameHotkeys and its Key(key, shift): the game view's hotkeys as the game loop feeds a key-down.</summary>
    static PropertyInfo s_gameHotkeys = null!;
    public static MethodInfo HotkeyKey = null!;

    /// <summary>Presses a game hotkey as the keyboard would (the orders, members, run speed...).</summary>
    public static void PressHotkey(object player, Key key) => HotkeyKey.Invoke(s_gameHotkeys.GetValue(player), [key, false]);

    #region Clicks (PlayerInterface's world clicks)

    public static MethodInfo MouseUp = null!, SelectMethod = null!, PickedRightDown = null!, MoveMethod = null!;
    static MethodInfo s_overHud = null!, s_inspect = null!, s_pickAt = null!, s_contextPress = null!;
    static FieldInfo s_steering = null!, s_contextPending = null!;
    static PropertyInfo s_contextWindow = null!;

    static void ResolveClicks(List<string> missing)
    {
        MouseUp = Need(AccessTools.Method(PlayerInterface, "MouseUp", [typeof(MouseButton), typeof(Vector2), typeof(bool)]), "PlayerInterface.MouseUp", missing);
        SelectMethod = s_select;
        PickedRightDown = Need(AccessTools.Method(PlayerInterface, "PickedRightDown", [typeof(Vector2), typeof(bool), typeof(bool)]),
            "PlayerInterface.PickedRightDown", missing);
        // 0.29.0 added an attackMove bool to PlayerInterface.Move(Vector3, bool, bool); MovePrefix takes no args so any (Vector3, ...) overload works.
        MoveMethod = Need(
            AccessTools.Method(PlayerInterface, "Move", [typeof(Vector3), typeof(bool), typeof(bool)])
            ?? AccessTools.Method(PlayerInterface, "Move", [typeof(Vector3), typeof(bool)])
            ?? PlayerInterface.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == "Move" && m.GetParameters() is { Length: >= 1 } ps && ps[0].ParameterType == typeof(Vector3)),
            "PlayerInterface.Move", missing);
        s_overHud = Need(AccessTools.Method(PlayerInterface, "OverHud", [typeof(Vector2)]), "PlayerInterface.OverHud", missing);
        s_inspect = Need(AccessTools.Method(PlayerInterface, "Inspect", [typeof(CharacterId)]), "PlayerInterface.Inspect", missing);
        s_steering = AccessTools.Field(PlayerInterface, "Steering")!;
        if (s_steering is null || s_steering.FieldType != typeof(bool)) missing.Add("field PlayerInterface.Steering");
        if (s_picking is not null) s_pickAt = Need(AccessTools.Method(s_picking.PropertyType, "PickAt", [typeof(Vector2)]), "WorldPicking.PickAt", missing);
        s_contextWindow = AccessTools.Property(PlayerInterface, "ContextMenuWindow")!;
        if (s_contextWindow is null)
        {
            missing.Add("property PlayerInterface.ContextMenuWindow");
            return;
        }

        var cm = s_contextWindow.PropertyType;
        s_contextPress = Need(AccessTools.Method(cm, "ContextPress", [typeof(Vector2), typeof(Action)]), "ContextMenuWindow.ContextPress", missing);
        s_contextPending = AccessTools.Field(cm, "_contextPending")!;
        if (s_contextPending is null) missing.Add("field ContextMenuWindow._contextPending");
    }

    static MethodInfo s_mouseDown = null!;
    /// <summary>PlayerInterface.MouseDown (patched by Patches: a raised gun keeps the left press, Clicks.AllowLeftDown).</summary>
    public static MethodInfo MouseDownMethod => s_mouseDown;
    /// <summary>A press Click feeds the interface (the pad's A and B), not the player's mouse: the gun's hook leaves it to the game.</summary>
    public static bool Feeding;

    /// <summary>Where the interface's pointer is (PlayerInterface.Mouse; in a view, the pinned crosshair).</summary>
    public static Vector2 Pointer(object player) => (Vector2)s_mouse.GetValue(player)!;

    /// <summary>A mouse button pressed / let go at the pointer, as the game loop feeds a real one (the pad's A and B).</summary>
    public static void Click(object player, MouseButton button, bool down, bool alt = false)
    {
        var p = Pointer(player);
        Feeding = true;
        try
        {
            if (down) s_mouseDown.Invoke(player, [button, p, false, false, alt]);
            else MouseUp.Invoke(player, [button, p, false]);
        }
        finally { Feeding = false; }
    }

    public static bool OverHud(object player, Vector2 p) => (bool)s_overHud.Invoke(player, [p])!;

    public static void Inspect(object player, CharacterId id) => s_inspect.Invoke(player, [id]);

    public static void StopSteering(object player) => s_steering.SetValue(player, false);

    /// <summary>What the ray at <paramref name="p"/> picks first (WorldPicking.Picked's name: Character, Door, GroundItem, None...).</summary>
    public static string PickKind(object player, Vector2 p)
    {
        var picking = s_picking.GetValue(player);
        var result = s_pickAt.Invoke(picking, [p]);
        return result?.GetType().GetField("Item1")?.GetValue(result)?.ToString() ?? "None";
    }

    public static bool ContextMenuOpen(object player) => s_frameContextMenu;

    /// <summary>The character's context menu, opened on the next frame with no quick order: ContextPress with no quick order, its hold timer
    /// set as already run out (UpdateContextMenu opens the menu once the hold has passed).</summary>
    /// <summary>The character's context menu, opened now with no quick order: ContextPress (no quick order) builds the pending press; its menu
    /// is made at once (pending.Menu(pending.At), as UpdateContextMenu does after the hold) and set as OpenMenu, the press cleared. True when open.</summary>
    public static bool OpenContextMenuNow(object player, Vector2 p)
    {
        var cm = s_contextWindow.GetValue(player)!;
        if (!(bool)s_contextPress.Invoke(cm, [p, null])!) return false;

        object? pending = s_contextPending.GetValue(cm);
        if (pending is null) return false;

        var t = pending.GetType();
        if (t.GetField("Item1")?.GetValue(pending) is not Delegate make || t.GetField("Item2")?.GetValue(pending) is not Vector2 at) return false;

        var menu = make.DynamicInvoke(at);
        s_contextPending.SetValue(cm, null);
        if (menu is null) return false;

        s_openMenu.SetValue(cm, menu);
        return true;
    }

    static MethodInfo? s_characterMenu;

    /// <summary>Opens <paramref name="c"/>'s own right-click menu at <paramref name="p"/> without a pick (ContextMenuWindow.CharacterMenu: for a
    /// caged one the cage's rows, Pick Lock among them, and its own, Escape). False when it has none or the member is missing.</summary>
    public static bool OpenMenuOf(object player, CharacterSnapshot c, Vector2 p)
    {
        if (s_contextWindow.GetValue(player) is not { } cm) return false;
        s_characterMenu ??= AccessTools.Method(cm.GetType(), "CharacterMenu", [typeof(CharacterSnapshot), typeof(Vector2)]);
        if (s_characterMenu?.Invoke(cm, [c, p]) is not { } menu) return false;
        s_openMenu.SetValue(cm, menu);
        return true;
    }

    /// <summary>The offline check: ContextMenuWindow.CharacterMenu is on this Meitou.</summary>
    public static bool HasCharacterMenu => AccessTools.Method(s_contextWindow.PropertyType, "CharacterMenu", [typeof(CharacterSnapshot), typeof(Vector2)]) is not null;

    static FieldInfo s_openMenu = null!;
    static MethodInfo s_contextAction = null!, s_contextClose = null!, s_mouseMove = null!;
    static FieldInfo s_uiWidth = null!, s_uiHeight = null!;
    /// <summary>ContextMenuWindow.ContextMenuRelease(button, p): a mouse release while a menu is open.</summary>
    public static MethodInfo ContextMenuRelease = null!;

    static void ResolveMenus(List<string> missing)
    {
        if (s_contextWindow is null) return;

        var cm = s_contextWindow.PropertyType;
        s_openMenu = AccessTools.Field(cm, "OpenMenu")!;
        if (s_openMenu is null) missing.Add("field ContextMenuWindow.OpenMenu");
        s_contextAction = Need(AccessTools.Method(cm, "ContextAction", [typeof(string)]), "ContextMenuWindow.ContextAction", missing);
        s_contextClose = Need(AccessTools.Method(cm, "CloseContextMenu", Type.EmptyTypes), "ContextMenuWindow.CloseContextMenu", missing);
        ContextMenuRelease = Need(AccessTools.Method(cm, "ContextMenuRelease", [typeof(MouseButton), typeof(Vector2)]), "ContextMenuWindow.ContextMenuRelease", missing);
        s_mouseMove = Need(AccessTools.Method(PlayerInterface, "MouseMove", [typeof(Vector2)]), "PlayerInterface.MouseMove", missing);
        s_uiWidth = AccessTools.Field(PlayerInterface, "Width")!;
        s_uiHeight = AccessTools.Field(PlayerInterface, "Height")!;
        if (s_uiWidth is null || s_uiHeight is null) missing.Add("PlayerInterface.Width / Height");
    }

    static object? OpenMenu(object player) => s_contextWindow.GetValue(player) is { } cm ? s_openMenu.GetValue(cm) : null;

    static PropertyInfo? s_menuVerbs, s_menuAt, s_menuBeside;
    static bool s_menuPropsBound;

    static void BindMenuProps(object menu)
    {
        if (s_menuPropsBound) return;
        s_menuPropsBound = true;
        var t = menu.GetType();
        s_menuVerbs = t.GetProperty("Verbs");
        s_menuAt = t.GetProperty("At");
        s_menuBeside = t.GetProperty("Beside");
    }

    static int VerbCount(object? menu) =>
        menu is not null && s_menuVerbs?.GetValue(menu) is System.Collections.ICollection v ? v.Count : 0;

    /// <summary>How many verbs the open menu has in its main and optional left-side Beside panels (0, 0 without one).</summary>
    public static (int Main, int Beside) ContextMenuCounts(object player)
    {
        if (OpenMenu(player) is not { } m) return (0, 0);
        BindMenuProps(m);
        int main = VerbCount(m);
        int beside = s_menuBeside is not null ? VerbCount(s_menuBeside.GetValue(m)) : 0;
        return (main, beside);
    }

    /// <summary>How many verbs the open menu has (0 without one).</summary>
    public static int ContextMenuRows(object player) => ContextMenuCounts(player).Main;

    /// <summary>Where the open menu was opened (its layout's anchor), or null.</summary>
    public static Vector2? ContextMenuAt(object player)
    {
        if (OpenMenu(player) is not { } m) return null;
        BindMenuProps(m);
        return s_menuAt?.GetValue(m) is Vector2 at ? at : null;
    }

    /// <summary>Gives verb <paramref name="row"/> of the open menu (or its Beside panel when <paramref name="beside"/> is true) and closes it.</summary>
    public static void ContextMenuPick(object player, int row, bool beside = false)
    {
        ModPopup.NoteContextPick(player);
        string arg = (beside ? "beside:" : "") + row.ToString(System.Globalization.CultureInfo.InvariantCulture);
        s_contextAction.Invoke(s_contextWindow.GetValue(player), [arg]);
    }

    public static void ContextMenuClose(object player) => s_contextClose.Invoke(s_contextWindow.GetValue(player), []);

    /// <summary>The interface's size in its pixels (PlayerInterface.Width / Height).</summary>
    public static (int W, int H) UiSize(object player) => ((int)s_uiWidth.GetValue(player)!, (int)s_uiHeight.GetValue(player)!);

    /// <summary>Puts the interface's pointer at <paramref name="p"/> (its hover follows), as a mouse move does.</summary>
    public static void MovePointer(object player, Vector2 p) => s_mouseMove.Invoke(player, [p]);

    /// <summary>Moves both the OS/loop cursor and the interface's pointer to <paramref name="uiPos"/> (in interface pixels).</summary>
    public static void MoveCursorToUi(object player, Vector2 uiPos)
    {
        MovePointer(player, uiPos);
        if (s_loop is null || LoopWindowCentre(s_loop) is not { } centre) return;
        var (w, h) = UiSize(player);
        if (w <= 0 || h <= 0) return;
        var winPos = new Vector2(uiPos.X * (centre.X * 2f / w), uiPos.Y * (centre.Y * 2f / h));
        CentrePointer(s_loop, winPos);
        View(player)?.Input?.SetMousePosition(winPos.X, winPos.Y);
    }

    #endregion

    #region Mouse-look (GameHost.MouseLook, GameLoop's pointer)

    /// <summary>GameHost.MouseLook(): the game's "mouse turns the camera, pointer pinned" switch.</summary>
    public static MethodInfo MouseLook = null!;
    /// <summary>GameLoop.PlaceSceneCameras(): once a frame, where the pointer is centred.</summary>
    public static MethodInfo PlaceSceneCameras = null!;
    static FieldInfo s_loopWindow = null!, s_loopMice = null!, s_loopLastMouse = null!, s_loopAnchor = null!;
    static PropertyInfo s_uiCaptures = null!;

    static void ResolveLook(Assembly game, List<string> missing)
    {
        var host = game.GetType("Meitou.Game.GameHost");
        var loop = game.GetType("Meitou.Game.Host.GameLoop");
        if (host is null || loop is null)
        {
            missing.Add("type GameHost / GameLoop");
            return;
        }

        // GameHost's own up to Meitou 0.26.3-nightly.20261205; the nightly .2 moved it to the HostInput in host.Input (found by shape)
        MouseLook = Need(PzaHostShape.Find(host, "MouseLook", Type.EmptyTypes, out _, typeof(bool)), "GameHost.MouseLook() (or the input helper's)", missing);
        PlaceSceneCameras = Need(AccessTools.Method(loop, "PlaceSceneCameras", Type.EmptyTypes), "GameLoop.PlaceSceneCameras()", missing);
        s_loopWindow = Field(loop, "_window", missing);
        s_loopMice = Field(loop, "_mice", missing);
        s_loopLastMouse = Field(loop, "_lastMouse", missing);
        s_loopAnchor = Field(loop, "_orbitAnchor", missing);
        s_loopWindowCursor = AccessTools.Field(loop, "_windowCursor");          // optional: without them the pin waits for a mouse move (as 0.9.1)
        s_loopCursorBefore = AccessTools.Field(loop, "_cursorBeforeOrbit");
        s_loopTour = AccessTools.Field(loop, "_tour");
        s_tourActive = s_loopTour is null ? null : AccessTools.Property(s_loopTour.FieldType, "Active");
        if (s_loopLastMouse is not null && s_loopLastMouse.FieldType != typeof(Vector2?)) missing.Add("GameLoop._lastMouse is not Vector2?");
        if (s_loopAnchor is not null && s_loopAnchor.FieldType != typeof(Vector2?)) missing.Add("GameLoop._orbitAnchor is not Vector2?");
        s_uiCaptures = AccessTools.Property(PlayerInterface, "UiCapturesPointer")!;
        if (s_uiCaptures is null) missing.Add("PlayerInterface.UiCapturesPointer");
    }

    static FieldInfo Field(Type t, string name, List<string> missing)
    {
        var f = AccessTools.Field(t, name);
        if (f is null) missing.Add($"field {t.Name}.{name}");
        return f!;
    }

    public static bool ModalOpen(object player) => s_frameModal;

    public static bool UiCapturesPointer(object player) => (bool)s_uiCaptures.GetValue(player)!;

    /// <summary>Records the active GameLoop instance (called from PlaceSceneCameras prefix) so CameraFlightActive can check _tour.Active.</summary>
    public static void NoteLoop(object loop) => s_lastLoop = loop;

    /// <summary>True while Meitou's character flight or squad tour is holding the camera in mid-air.</summary>
    public static bool CameraFlightActive()
    {
        try
        {
            return s_lastLoop is { } loop && s_loopTour?.GetValue(loop) is { } tour && s_tourActive?.GetValue(tour) is true;
        }
        catch { return false; }
    }

    /// <summary>Asks Meitou to fly the camera to <paramref name="id"/> (CharacterFlights on and &gt; FlightDistance away). False when off, nearby, or unavailable.</summary>
    public static bool TryFlyTo(object player, CharacterId id)
    {
        try
        {
            return s_flyTo?.GetValue(player) is Func<CharacterId, bool> fly && fly(id);
        }
        catch { return false; }
    }

    /// <summary>
    /// The right mouse button held now, read from the window's mouse itself (Silk IMouse.IsButtonPressed on GameLoop._mice); null when it cannot
    /// be read. 2026-12-15 (0.30.2, the user: "the inability to ADS while in 3rd/1st person using just mouse and keyboard"): the tick's input
    /// showed the right button down for the press only (WASD takes the press from PickedRightDown), so aiming down the sights lasted one tick.
    /// </summary>
    public static bool? RawButtonDown(object loop, string button)
    {
        if (s_loopMice.GetValue(loop) is not System.Collections.IEnumerable mice) return null;
        foreach (var mouse in mice)
        {
            if (mouse is null) continue;
            s_isButtonPressed ??= mouse.GetType().GetMethods().FirstOrDefault(m => m.Name == "IsButtonPressed" && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType.IsEnum)
                ?? mouse.GetType().GetInterfaces().SelectMany(i => i.GetMethods()).FirstOrDefault(m => m.Name == "IsButtonPressed" && m.GetParameters().Length == 1);
            if (s_isButtonPressed is null) return null;
            if (!s_buttons.TryGetValue(button, out var b)) s_buttons[button] = b = Enum.Parse(s_isButtonPressed.GetParameters()[0].ParameterType, button);
            return s_isButtonPressed.Invoke(mouse, [b]) is true;
        }
        return null;
    }

    static MethodInfo? s_isButtonPressed;
    static readonly Dictionary<string, object> s_buttons = [];

    /// <summary>Live held state of a mouse button from the cached <see cref="s_loop"/> (so Driver.OnResolve sees presses from this frame's DoEvents before PlaceSceneCameras runs).</summary>
    public static bool? RawButtonDownNow(string button) => s_loop is null ? null : RawButtonDown(s_loop, button);

    /// <summary>The middle of the game window in window coordinates (the mouse's), or null without a window.</summary>
    public static Vector2? LoopWindowCentre(object loop)
    {
        if (s_loopWindow.GetValue(loop) is not { } window) return null;

        var size = window.GetType().GetProperty("Size")?.GetValue(window);
        if (size is null) return null;

        var t = size.GetType();
        object? x = t.GetField("X")?.GetValue(size), y = t.GetField("Y")?.GetValue(size);
        return x is int w && y is int h && w > 0 && h > 0 ? new Vector2(w / 2f, h / 2f) : null;
    }

    /// <summary>The loop's pinned point (GameLoop._orbitAnchor), null before Meitou pins the pointer.</summary>
    public static Vector2? LoopAnchor(object loop) => (Vector2?)s_loopAnchor.GetValue(loop);

    static FieldInfo? s_loopWindowCursor, s_loopCursorBefore;

    /// <summary>
    /// Pins the pointer at <paramref name="centre"/> now, as GameLoop.OnMouseMove does on the first move after MouseLook turns true (the anchor,
    /// the cursor mode before, the window cursor Disabled, the last position read back from GLFW). Play test 2026-11-17: Meitou pins only on a
    /// mouse move, so until the mouse moved the pointer was drawn where it had been, not at the centre. False when a member is missing.
    /// </summary>
    public static bool PinNow(object loop, Vector2 centre)
    {
        if (s_loopWindowCursor is null || s_loopCursorBefore is null || s_loopAnchor.GetValue(loop) is not null) return false;
        if (s_loopMice.GetValue(loop) is not System.Collections.IEnumerable mice) return false;
        object? mouse = null;
        foreach (var m in mice) { mouse = m; break; }
        if (mouse is null) return false;

        var position = mouse.GetType().GetProperty("Position");
        var cursor = mouse.GetType().GetProperty("Cursor")?.GetValue(mouse);
        var mode = cursor?.GetType().GetProperty("CursorMode");
        if (position is null || cursor is null || mode is null) return false;

        position.SetValue(mouse, centre);
        s_loopAnchor.SetValue(loop, (Vector2?)centre);
        s_loopCursorBefore.SetValue(loop, s_loopWindowCursor.GetValue(loop));
        object disabled = Enum.Parse(mode.PropertyType, "Disabled");
        mode.SetValue(cursor, disabled);
        s_loopWindowCursor.SetValue(loop, disabled);
        s_loopLastMouse.SetValue(loop, (Vector2?)(Vector2)position.GetValue(mouse)!);
        return true;
    }

    /// <summary>The OS pointer's position in window coordinates (the loop's first mouse), or null.</summary>
    public static Vector2? LoopPointer(object loop)
    {
        // Prefer GameLoop._lastMouse: real mouse movement updates it, and CentrePointer updates it too — on Wayland / Steam Deck
        // (Gamescope), setting IMouse.Position is ignored for unlocked cursors, so reading IMouse.Position snapped the pad pointer back every frame.
        if (s_loopLastMouse.GetValue(loop) is Vector2 last) return last;
        if (s_loopMice.GetValue(loop) is not System.Collections.IEnumerable mice) return null;
        foreach (var mouse in mice) return mouse.GetType().GetProperty("Position")?.GetValue(mouse) as Vector2?;
        return null;
    }

    /// <summary>Puts the OS pointer, the loop's last pointer position and (when already pinned) the pinned point at <paramref name="centre"/>.</summary>
    public static void CentrePointer(object loop, Vector2 centre)
    {
        if (s_loopMice.GetValue(loop) is System.Collections.IEnumerable mice)
        {
            foreach (var mouse in mice)
            {
                mouse.GetType().GetProperty("Position")?.SetValue(mouse, centre);
                break;
            }
        }

        s_loopLastMouse.SetValue(loop, (Vector2?)centre);
        if (s_loopAnchor.GetValue(loop) is not null) s_loopAnchor.SetValue(loop, (Vector2?)centre);
    }

    #endregion

    #region Views (once a frame, host thread)

    /// <summary>SandboxScenario.FollowCamera(): Meitou's follow camera, once a frame (GameLoop.PlaceSceneCameras), before the eye clearance.</summary>
    public static MethodInfo FollowCamera = null!;
    /// <summary>The scenario's GameHost (its primary constructor's parameter, found by type).</summary>
    static FieldInfo s_scenarioHost = null!;
    /// <summary>GameHost.Camera: the frame's WorldCamera (orbit: Target, Yaw, Pitch, Distance).</summary>
    static FieldInfo s_hostCamera = null!;
    /// <summary>GameHost.DrawnPosition(CharacterSnapshot) and GameHost.Tracked(CharacterSnapshot): where a character is drawn this frame, and the
    /// one the camera centres on for it (a carried body: its carrier).</summary>
    static MethodInfo s_drawnPosition = null!, s_tracked = null!;
    /// <summary>The field or property that reaches the owner of each (null = GameHost itself; 0.26.3 nightly .2: host.Characters).</summary>
    static MemberInfo? s_drawnVia, s_trackedVia;
    /// <summary>PlayerInterface.StealthView and its DrawnHead (Func&lt;CharacterId, Vector3?&gt;: the drawn "Bip01 Head" bone, set by GameHost).</summary>
    static PropertyInfo s_stealthView = null!, s_drawnHead = null!;

    static void ResolveViews(Assembly game, List<string> missing)
    {
        var scenario = game.GetType("Meitou.Game.Scenarios.SandboxScenario");
        var host = game.GetType("Meitou.Game.GameHost");
        if (scenario is null || host is null)
        {
            missing.Add("type SandboxScenario / GameHost");
            return;
        }

        FollowCamera = Need(AccessTools.Method(scenario, "FollowCamera", Type.EmptyTypes), "SandboxScenario.FollowCamera()", missing);
        s_scenarioHost = AccessTools.GetDeclaredFields(scenario).FirstOrDefault(f => f.FieldType == host)!;
        if (s_scenarioHost is null) missing.Add("SandboxScenario's GameHost field");
        s_hostCamera = AccessTools.Field(host, "Camera")!;
        if (s_hostCamera is null || s_hostCamera.FieldType != typeof(WorldCamera)) missing.Add("field GameHost.Camera (WorldCamera)");
        // GameHost's own up to Meitou 0.26.3-nightly.20261205; the nightly .2 moved both to the CharacterFeed in host.Characters (found by shape)
        s_drawnPosition = Need(PzaHostShape.Find(host, "DrawnPosition", [typeof(CharacterSnapshot)], out s_drawnVia, typeof(Vector3)), "GameHost.DrawnPosition(CharacterSnapshot) (or the character feed's)", missing);
        s_tracked = Need(PzaHostShape.Find(host, "Tracked", [typeof(CharacterSnapshot)], out s_trackedVia, typeof(CharacterSnapshot)), "GameHost.Tracked(CharacterSnapshot) (or the character feed's)", missing);
        s_stealthView = AccessTools.Property(PlayerInterface, "StealthView")!;
        s_drawnHead = s_stealthView is null ? null! : AccessTools.Property(s_stealthView.PropertyType, "DrawnHead")!;
        if (s_drawnHead is null || s_drawnHead.PropertyType != typeof(Func<CharacterId, Vector3?>)) missing.Add("property StealthView.DrawnHead");
    }

    /// <summary>The scenario's host (the FollowCamera postfix's instance's); the last one seen is kept for the interface switch.</summary>
    public static object? ScenarioHost(object scenario) => s_lastHost = s_scenarioHost.GetValue(scenario);

    static object? s_lastHost;
    /// <summary>The GameHost last seen (TestHook's pose read-out).</summary>
    internal static object? LastHost => s_lastHost;
    static FieldInfo? s_loopHost, s_hostPlayer, s_hostConfig;
    static PropertyInfo? s_hardwareMouse;
    static bool s_hwMouseBound;

    /// <summary>
    /// The game's one PlayerInterface, read from the game loop (GameLoop's GameHost, GameHost.Player): it exists from the title on, before the
    /// world's Steer hands it over (the title menu on the pad, 2026-11-20). Null when this Meitou's fields are not found.
    /// </summary>
    public static object? LoopPlayer(object gameLoop)
    {
        s_loopHost ??= AccessTools.GetDeclaredFields(gameLoop.GetType()).FirstOrDefault(f => f.FieldType.FullName == "Meitou.Game.GameHost");
        if (s_loopHost?.GetValue(gameLoop) is not { } host) return null;
        s_hostPlayer ??= AccessTools.Field(host.GetType(), "Player");
        return s_hostPlayer?.GetValue(host) is { } p && p.GetType() == PlayerInterface ? p : null;
    }

    /// <summary>Whether Meitou's "Hardware mouse" setting is enabled (GameHost.Config.HardwareMouse); null when unavailable on this Meitou.</summary>
    public static bool? HardwareMouse(object gameLoop)
    {
        try
        {
            s_loopHost ??= AccessTools.GetDeclaredFields(gameLoop.GetType()).FirstOrDefault(f => f.FieldType.FullName == "Meitou.Game.GameHost");
            if (s_loopHost?.GetValue(gameLoop) is not { } host) return null;
            if (!s_hwMouseBound)
            {
                s_hwMouseBound = true;
                s_hostConfig = AccessTools.Field(host.GetType(), "Config");
                if (s_hostConfig is not null)
                    s_hardwareMouse = AccessTools.Property(s_hostConfig.FieldType, "HardwareMouse");
            }
            if (s_hostConfig?.GetValue(host) is not { } cfg || s_hardwareMouse is null) return null;
            return s_hardwareMouse.GetValue(cfg) is true;
        }
        catch { return null; }
    }
    static FieldInfo? s_agentChannel, s_interfaceHidden;

    /// <summary>Meitou's photo mode is active (0.33.0+ public ModFrame.PhotoModeActive).</summary>
    public static bool PhotoModeActive(WorldSession session) => s_framePhotoMode;

    public static bool PhotoModeActive(global::Meitou.Game.Host.Cameras.CameraRig camera) => s_framePhotoMode;

    /// <summary>Meitou's "interface hidden" (GameHost.AgentChannel.InterfaceHidden, what F7 flips, GameLoop.InterfaceKey); null when it cannot be read.</summary>
    public static bool? InterfaceHidden => HiddenField() is { } f && s_lastHost is { } h && s_agentChannel!.GetValue(h) is { } ch ? (bool?)f.GetValue(ch) : null;

    /// <summary>Hides or shows the interface as F7 does; false when this Meitou has no such switch.</summary>
    public static bool SetInterfaceHidden(bool hidden)
    {
        if (HiddenField() is not { } f || s_lastHost is not { } h || s_agentChannel!.GetValue(h) is not { } ch) return false;
        f.SetValue(ch, hidden);
        return true;
    }

    static FieldInfo? HiddenField()
    {
        if (s_interfaceHidden is not null) return s_interfaceHidden;
        if (s_lastHost is null) return null;
        s_agentChannel ??= AccessTools.Field(s_lastHost.GetType(), "AgentChannel");
        s_interfaceHidden = s_agentChannel is null ? null : AccessTools.Field(s_agentChannel.FieldType, "InterfaceHidden");
        return s_interfaceHidden is { } f && f.FieldType == typeof(bool) ? f : s_interfaceHidden = null;
    }

    public static WorldCamera HostCamera(object host) => (WorldCamera)s_hostCamera.GetValue(host)!;

    public static CharacterSnapshot Tracked(object host, CharacterSnapshot c) => (CharacterSnapshot)s_tracked.Invoke(PzaHostShape.Owner(host, s_trackedVia), [c])!;

    public static Vector3 DrawnPosition(object host, CharacterSnapshot c) => (Vector3)s_drawnPosition.Invoke(PzaHostShape.Owner(host, s_drawnVia), [c])!;

    static MethodInfo? s_eyeGroundAt;
    static bool s_eyeGroundLooked;

    /// <summary>Highest ground, floor, or map feature at (x, z) near <paramref name="eyeY"/> (Meitou 0.23+ CameraRig.EyeGroundAt, falling back to GroundAt).</summary>
    public static float EyeGroundAt(global::Meitou.Game.Host.Cameras.CameraRig rig, float x, float z, float eyeY)
    {
        if (!s_eyeGroundLooked)
        {
            s_eyeGroundLooked = true;
            s_eyeGroundAt = AccessTools.Method(rig.GetType(), "EyeGroundAt", [typeof(float), typeof(float), typeof(float)]);
        }
        if (s_eyeGroundAt is not null)
        {
            try { return (float)s_eyeGroundAt.Invoke(rig, [x, z, eyeY])!; }
            catch { }
        }
        return rig.GroundAt(x, z);
    }

    static PropertyInfo? s_features;
    static FieldInfo? s_rigGround;
    static bool s_featuresLooked;

    /// <summary>The rig's bare terrain height (x, z), or null when this Meitou has no such field.</summary>
    public static Func<float, float, float>? Terrain(global::Meitou.Game.Host.Cameras.CameraRig rig) =>
        (s_rigGround ??= AccessTools.Field(rig.GetType(), "_ground"))?.GetValue(rig) as Func<float, float, float>;

    /// <summary>
    /// The ground the over-the-shoulder eye keeps above at (x, z): the terrain and building floors (CameraRig.GroundAt), raised by a map feature
    /// only when its top is at most <see cref="Views.FeatureLift"/> above <paramref name="refY"/> (Views.CameraGround). 0.11.5 (Discord
    /// 2026-12-05: "when you walk under gates with 3rd person on your camera often teleports to the top of the gate"): EyeGroundAt took features
    /// up to 10 m above the look point (KenshiCamera.FeatureRayLift), so a gate's top over the walker counted as ground and lifted the eye onto it.
    /// </summary>
    public static float ShoulderGroundAt(global::Meitou.Game.Host.Cameras.CameraRig rig, float x, float z, float refY)
    {
        float ground = rig.GroundAt(x, z);
        if (!s_featuresLooked)
        {
            s_featuresLooked = true;
            s_features = rig.GetType().GetProperty("Features", BindingFlags.Public | BindingFlags.Instance);
            s_rigGround = rig.GetType().GetField("_ground", BindingFlags.NonPublic | BindingFlags.Instance);
        }
        // 0.13.5 (Baroque 2026-12-20: walking under a walkable catwalk/grating/gate walkway jumped the camera onto the upper deck):
        // CameraRig.GroundAt returns MathF.Max(_ground, Floors) where Floors is the highest walkable building floor at (x, z) with no upper cap.
        // If that floor is more than FeatureLift above refY, it is an overhead deck, not the floor under the character — fall back to terrain.
        if (ground > refY + Views.FeatureLift && s_rigGround?.GetValue(rig) is Func<float, float, float> terrain)
        {
            try { ground = terrain(x, z); } catch { }
        }
        float? feature = null;
        try
        {
            if (s_features?.GetValue(rig) is Func<float, float, float, float?> f) feature = f(x, z, refY + Views.FeatureLift);
        }
        catch { }
        return Views.CameraGround(ground, feature, refY);
    }

    /// <summary>The drawn head bone; null when the character is not drawn this frame.</summary>
    public static Vector3? DrawnHead(object player, CharacterId id) =>
        s_stealthView.GetValue(player) is { } view && s_drawnHead.GetValue(view) is Func<CharacterId, Vector3?> head ? head(id) : null;

    #endregion

    static MethodInfo Need(MethodInfo? m, string name, List<string> missing)
    {
        if (m is null) missing.Add("method " + name);
        return m!;
    }

    /// <summary>The character the camera follows.</summary>
    public static CharacterId? GetFollow(object player) => (CharacterId?)s_follow.GetValue(player);

    /// <summary>Makes the camera follow a character (null lets go).</summary>
    public static void SetFollow(object player, CharacterId? id) => s_follow.SetValue(player, id);

    /// <summary>A text box has the keyboard (0.33.0+ public ModFrame.TextInputFocused, also covering DevConsole and PhotoMode typing).</summary>
    public static bool UiEditing(object player) => s_frameTyping;

    // ---------------------------------------------------------------- 0.33.0+ ModFrame public UI/input state (PR #2698)
    static bool s_frameTyping, s_frameModal, s_frameContextMenu, s_framePhotoMode, s_frameBuildMode;

    /// <summary>Registers a typed ModContext.AddFrame observer reading Meitou 0.33.0+ public ModFrame UI/input state each frame (zero reflection).</summary>
    public static string BindFrameState(global::Meitou.Modding.ModContext context)
    {
        context.AddFrame(OnFrame);
        return "frame state: bound public 0.33.0+ ModFrame UI/input state (TextInputFocused, ModalOpen, ContextMenuOpen, PhotoModeActive, BuildModeActive)";
    }

    static void OnFrame(global::Meitou.Modding.ModFrame frame)
    {
        s_frameTyping = frame.TextInputFocused;
        s_frameModal = frame.ModalOpen;
        s_frameContextMenu = frame.ContextMenuOpen;
        s_framePhotoMode = frame.PhotoModeActive;
        s_frameBuildMode = frame.BuildModeActive;
    }

    /// <summary>PlayerInterface.Mouse (internal field): the pointer in window pixels.</summary>
    static FieldInfo s_mouse = null!;
    /// <summary>PlayerInterface.Picking (internal WorldPicking) and its Pick(pixel): the player's character under the pointer.</summary>
    static PropertyInfo s_picking = null!;
    static MethodInfo s_pick = null!;
    /// <summary>PlayerInterface.Select(ids, additive, toggle): the game's own selection command (the click's).</summary>
    static MethodInfo s_select = null!;

    /// <summary>The player's own character under the mouse pointer, as a left click picks it (WorldPicking.Pick: IsPlayer only).</summary>
    public static CharacterId? PickOwnUnderMouse(object player)
    {
        var picking = s_picking.GetValue(player);
        if (picking is null) return null;
        return (CharacterId?)s_pick.Invoke(picking, [(Vector2)s_mouse.GetValue(player)!]);
    }

    /// <summary>PlayerInterface.Notice(text, error, logText): the message panel's line (4 s each, in turn) and the message log, as "Saved" is.</summary>
    static MethodInfo s_notice = null!;

    /// <summary>WorldPicking.SurfaceBelow: the host's navmesh height (highest walkable surface at a point's x, z not above it), set by GameHost.</summary>
    static PropertyInfo s_surfaceBelow = null!;

    /// <summary>The navmesh's surface lookup as the right click uses it; null before the host has set it.</summary>
    public static Func<Vector3, float?>? SurfaceBelow(object player) =>
        s_picking.GetValue(player) is { } picking ? (Func<Vector3, float?>?)s_surfaceBelow.GetValue(picking) : null;

    /// <summary>Shows a line in Meitou's message panel (and its message log).</summary>
    public static void Notice(object player, string text) => s_notice.Invoke(player, [text, false, null]);

    static MethodInfo? s_pickWhereAt, s_verbs;

    /// <summary>
    /// The character the ray at <paramref name="p"/> meets first, any character (WorldPicking.PickWhereAt, the right click's own character pick:
    /// the drawn body, else a capsule; hidden ones not); null for none or when the member is missing.
    /// </summary>
    public static CharacterId? CharacterAt(object player, Vector2 p)
    {
        if (s_picking.GetValue(player) is not { } picking) return null;
        s_pickWhereAt ??= AccessTools.Method(picking.GetType(), "PickWhereAt");
        if (s_pickWhereAt is null) return null;
        Func<CharacterSnapshot, bool> any = _ => true;
        var hit = s_pickWhereAt.Invoke(picking, [p, any]);
        return hit is System.Runtime.CompilerServices.ITuple t && t[0] is CharacterId id ? id : null;
    }

    /// <summary>
    /// The right-click menu's verbs for <paramref name="target"/> with the selection as it is (ContextMenuWindow.Verbs: caption and the order it
    /// gives), so an action through it is exactly the menu's. Empty when a member is missing.
    /// </summary>
    public static IReadOnlyList<(string Caption, Action Give)> Verbs(object player, CharacterSnapshot target)
    {
        if (s_contextWindow.GetValue(player) is not { } cm) return [];
        s_verbs ??= AccessTools.Method(cm.GetType(), "Verbs", [typeof(CharacterSnapshot)]);
        return s_verbs?.Invoke(cm, [target]) as List<(string Caption, Action Give)> ?? [];
    }

    // ---------------------------------------------------------------- doors and containers under a point (0.10, tap A)
    static PropertyInfo? s_furniture;
    static MethodInfo? s_pickDoor, s_pickContainer, s_doorVerbs, s_containerVerbs;

    /// <summary>
    /// The door at <paramref name="p"/> and the right-click menu's verbs for it (FurnitureUse.PickDoor, then ContextMenuWindow.DoorVerbs: the
    /// menu's own captions and actions), or null when there is no door or a member is missing.
    /// </summary>
    public static IReadOnlyList<(string Caption, Action Give)>? DoorVerbsAt(object player, Vector2 p)
    {
        if (Furniture(player) is not { } f || s_contextWindow.GetValue(player) is not { } cm) return null;
        s_pickDoor ??= AccessTools.Method(f.GetType(), "PickDoor", [typeof(Vector2)]);
        if (s_pickDoor?.Invoke(f, [p]) is not { } pick) return null;   // a boxed (DoorPick, bool), or null for no door
        s_doorVerbs ??= AccessTools.Method(cm.GetType(), "DoorVerbs");
        return s_doorVerbs?.Invoke(cm, [pick]) as List<(string Caption, Action Give)>;
    }

    /// <summary>
    /// The container at <paramref name="p"/>: whether it is the player's faction's, and the menu's verbs for it (FurnitureUse.PickContainer,
    /// ContextMenuWindow.ContainerVerbs); null when there is none or a member is missing.
    /// </summary>
    public static (bool Ours, IReadOnlyList<(string Caption, Action Give)> Verbs)? ContainerAt(object player, Vector2 p)
    {
        if (Furniture(player) is not { } f || s_contextWindow.GetValue(player) is not { } cm) return null;
        s_pickContainer ??= AccessTools.Method(f.GetType(), "PickContainer", [typeof(Vector2)]);
        if (s_pickContainer?.Invoke(f, [p]) is not global::Meitou.Simulation.Locks.ContainerSpot spot) return null;
        s_containerVerbs ??= AccessTools.Method(cm.GetType(), "ContainerVerbs");
        if (s_containerVerbs?.Invoke(cm, [spot]) is not List<(string Caption, Action Give)> verbs) return null;
        return (spot.Owner == Session(player).World.Player.Faction, verbs);
    }

    static object? Furniture(object player)
    {
        s_furniture ??= AccessTools.Property(PlayerInterface, "Furniture");
        return s_furniture?.GetValue(player);
    }

    static MethodInfo? s_escapeKey;

    /// <summary>The interface's own Esc (PlayerInterface.EscapeKey): closes the trade or the loot with the inventories, else the top window.</summary>
    public static void Escape(object player)
    {
        s_escapeKey ??= AccessTools.Method(PlayerInterface, "EscapeKey", Type.EmptyTypes);
        s_escapeKey?.Invoke(player, null);
    }

    #region Meitou's build mode (0.10.1, BuildPad)

    static PropertyInfo? s_build;
    static MethodInfo? s_buildKey, s_buildKeyUp, s_buildAction, s_buildDiscard, s_buildCurrent;
    static bool s_buildLooked;

    /// <summary>PlayerInterface.Build (BuildMode) and its members, once; false when one is missing (the pad then has no build rules).</summary>
    static object? Build(object player)
    {
        if (!s_buildLooked)
        {
            s_buildLooked = true;
            s_build = AccessTools.Property(PlayerInterface, "Build");
            var t = s_build?.PropertyType;
            if (t is not null)
            {
                s_buildKey = AccessTools.Method(t, "BuildKey", [typeof(Key), typeof(bool)]);
                s_buildKeyUp = AccessTools.Method(t, "BuildKeyUp", [typeof(Key)]);
                s_buildAction = AccessTools.Method(t, "BuildAction", [typeof(global::Meitou.Game.Ui.MyGuiEvent)]);
                s_buildDiscard = AccessTools.Method(t, "BuildDiscard", Type.EmptyTypes);
                s_buildCurrent = AccessTools.Method(t, "CurrentBuilding", Type.EmptyTypes);
            }
            bool all = s_buildKey is not null && s_buildKeyUp is not null && s_buildAction is not null
                && s_buildDiscard is not null && s_buildCurrent is not null;
            if (!all)
            {
                s_build = null;
                Counters.Add("build.missing");
                Log.Line("WASD Control: Meitou's build mode members not found; the controller has no build controls.");
            }
        }
        return s_build?.GetValue(player);
    }

    /// <summary>Meitou's build mode is on (0.33.0+ public ModFrame.BuildModeActive).</summary>
    public static bool BuildModeOn => s_frameBuildMode;

    /// <summary>The offline check's only: build mode as the frame observer would report it.</summary>
    internal static void SetBuildModeForCheck(bool on) => s_frameBuildMode = on;

    /// <summary>A build key goes down (BuildMode.BuildKey, as the keyboard's: , . - = [ ] held, Backspace undo).</summary>
    public static void BuildKey(object player, Key key)
    {
        if (Build(player) is { } b) s_buildKey!.Invoke(b, [key, false]);
    }

    /// <summary>A build key goes up (BuildMode.BuildKeyUp).</summary>
    public static void BuildKeyUp(object player, Key key)
    {
        if (Build(player) is { } b) s_buildKeyUp!.Invoke(b, [key]);
    }

    /// <summary>A build window button, as its click (BuildMode.BuildAction: ConfirmButton, UndoButton, FloorArrowUp, FloorArrowDown).</summary>
    public static void BuildButton(object player, string widget)
    {
        if (Build(player) is { } b && GuiEvent("build", widget, "click") is { } e) s_buildAction!.Invoke(b, [e]);
    }

    /// <summary>
    /// A MyGuiEvent (screen, widget, kind), built through whichever constructor the running Meitou has: 0.21 changed it (refcheck 2026-11-19:
    /// the 0.20.1 constructor (String, String, String, String, Single) is gone, so a direct `new` threw MissingMethodException on 0.21+).
    /// The first three string parameters are filled, the rest get their defaults. Null (logged once) when no constructor fits.
    /// </summary>
    public static global::Meitou.Game.Ui.MyGuiEvent? GuiEvent(string screen, string widget, string kind)
    {
        foreach (var c in typeof(global::Meitou.Game.Ui.MyGuiEvent).GetConstructors().OrderBy(c => c.GetParameters().Length))
        {
            var ps = c.GetParameters();
            if (ps.Length < 3 || ps.Take(3).Any(p => p.ParameterType != typeof(string))) continue;
            var args = new object?[ps.Length];
            args[0] = screen;
            args[1] = widget;
            args[2] = kind;
            for (int i = 3; i < ps.Length; i++)
            {
                var t = ps[i].ParameterType;
                args[i] = ps[i].HasDefaultValue && ps[i].DefaultValue is not (DBNull or System.Reflection.Missing) ? ps[i].DefaultValue
                    : t.IsValueType ? Activator.CreateInstance(t) : t == typeof(string) ? "" : null;
            }
            return (global::Meitou.Game.Ui.MyGuiEvent)c.Invoke(args);
        }
        if (!s_guiEventMissing)
        {
            s_guiEventMissing = true;
            Counters.Add("build.gui_event_missing");
            Log.Line("WASD Control: no MyGuiEvent constructor takes (screen, widget, kind); the pad's build window buttons do nothing.");
        }
        return null;
    }

    static bool s_guiEventMissing;

    /// <summary>A building is held (BuildMode.CurrentBuilding is not null).</summary>
    public static bool BuildHolding(object player) => Build(player) is { } b && s_buildCurrent!.Invoke(b, null) is not null;

    /// <summary>Drops the held building (BuildMode.BuildDiscard: the right click's "Clear Building").</summary>
    public static void BuildDiscard(object player)
    {
        if (Build(player) is { } b) s_buildDiscard!.Invoke(b, null);
    }

    #endregion

    #region Meitou's settings panel (0.10.1)

    // Play test 2026-11-18: Esc > Options opens Meitou's settings panel (SettingsMenu, GameLoop._panel); A on its MODS button did nothing, and
    // B closed the game menu under it instead of the panel. The panel is not a MyGui screen: the game loop gives it the mouse first
    // (GameLoop.PointerDown / PointerUp: _panel.MouseDown before the interface) and the keys (OnKeyDown: _panel.KeyDown while it is Visible), so
    // the pad's A went past it (PlayerInterface.MouseDown) and its B was the interface's Esc (PlayerInterface.EscapeKey).
    // While the panel is shown the pad does what the mouse and the keyboard do: A goes through the loop's own pointer path, B is the panel's Esc.

    static object? s_loop;
    static PropertyInfo? s_loopPanel, s_panelVisible;
    static MethodInfo? s_loopDown, s_loopUp, s_loopPixels, s_panelKey, s_panelMove;
    static bool s_panelLooked;

    /// <summary>The game loop, once a frame (GameLoop.PlaceSceneCameras prefix).</summary>
    public static void RememberLoop(object loop) => s_loop = loop;

    /// <summary>Finds the members once; false (and the pad keeps its usual window rules) when one is missing.</summary>
    static bool PanelMembers()
    {
        if (s_panelLooked) return s_loopPanel is not null && s_panelVisible is not null;
        if (s_loop is null) return false;

        s_panelLooked = true;
        var loop = s_loop.GetType();
        s_loopPanel = AccessTools.Property(loop, "Panel");
        s_panelVisible = s_loopPanel is null ? null : AccessTools.Property(s_loopPanel.PropertyType, "Visible");
        s_loopDown = AccessTools.Method(loop, "PointerDown", [typeof(MouseButton?), typeof(Vector2)]);
        s_loopUp = AccessTools.Method(loop, "PointerUp", [typeof(MouseButton?), typeof(Vector2)]);
        s_loopPixels = AccessTools.Method(loop, "Pixels", [typeof(Vector2)]);
        s_panelKey = s_loopPanel is null ? null
            : AccessTools.Method(s_loopPanel.PropertyType, "KeyDown", [typeof(Key), typeof(bool), typeof(bool), typeof(bool)])
            ?? AccessTools.Method(s_loopPanel.PropertyType, "KeyDown", [typeof(Key), typeof(bool), typeof(bool)])
            ?? AccessTools.Method(s_loopPanel.PropertyType, "KeyDown", [typeof(Key), typeof(bool)]);
        s_panelMove = s_loopPanel is null ? null : AccessTools.Method(s_loopPanel.PropertyType, "MouseMove", [typeof(Vector2)]);   // optional: hover, drags
        bool all = s_loopPanel is not null && s_panelVisible is not null && s_loopDown is not null && s_loopUp is not null && s_loopPixels is not null && s_panelKey is not null;
        Log.Line(all ? "WASD Control: Meitou's settings panel: the pad clicks and closes it as the mouse and Esc do."
            : "WASD Control: Meitou's settings panel members not found; the pad uses its usual window rules there.");
        if (!all) Counters.Add("settings_panel.missing");
        return all;
    }

    static object? Panel() => PanelMembers() ? s_loopPanel!.GetValue(s_loop) : null;

    /// <summary>Meitou's settings panel is shown (Esc > Options, or the settings key).</summary>
    public static bool SettingsPanelOpen() => Panel() is { } panel && s_panelVisible!.GetValue(panel) is true;

    /// <summary>The panel's own Esc (SettingsMenu.KeyDown, as GameLoop.OnKeyDown passes it): a choice, a search or a number edit first, else it
    /// closes with Esc's close-all. False when the panel is not shown.</summary>
    public static bool SettingsPanelEscape()
    {
        if (!SettingsPanelOpen()) return false;

        int n = s_panelKey!.GetParameters().Length;
        object[] args = n == 4 ? [Key.Escape, false, false, false] : n == 3 ? [Key.Escape, false, false] : [Key.Escape, false];
        s_panelKey.Invoke(Panel(), args);
        return true;
    }

    /// <summary>The pad pointer moved to <paramref name="window"/> (window coordinates): the panel's hover and slider drags follow, as
    /// GameLoop.OnMouseMove passes a real move (SettingsMenu.MouseMove in framebuffer pixels).</summary>
    public static void SettingsPanelMove(Vector2 window)
    {
        if (s_panelMove is null || !SettingsPanelOpen() || s_loop is not { } loop) return;

        s_panelMove.Invoke(Panel(), [(Vector2)s_loopPixels!.Invoke(loop, [window])!]);
    }

    /// <summary>A mouse button at the pointer through the game loop's own path (GameLoop.PointerDown / PointerUp at the loop's pointer, in
    /// framebuffer pixels, as a real mouse event): the settings panel, then the interface and the world. False when a member is missing.</summary>
    public static bool LoopClick(MouseButton button, bool down)
    {
        if (!PanelMembers() || s_loop is not { } loop || LoopPointer(loop) is not { } at) return false;

        var pixels = (Vector2)s_loopPixels!.Invoke(loop, [at])!;
        (down ? s_loopDown : s_loopUp)!.Invoke(loop, [(MouseButton?)button, pixels]);
        return true;
    }

    #endregion

    static PropertyInfo? s_openScreens;

    /// <summary>The interface's open screens, bottom to top (PlayerInterface.OpenScreens: "inventory", "trader", "loot", ...); empty when missing.</summary>
    public static IReadOnlyList<string> OpenScreens(object player)
    {
        s_openScreens ??= AccessTools.Property(PlayerInterface, "OpenScreens");
        return s_openScreens?.GetValue(player) as IReadOnlyList<string> ?? [];
    }

    static MethodInfo? s_updateMenuPause;

    /// <summary>Closes one game screen by its id, as its own close button does (MyGuiScreenHost.Close), then lets the game re-check its menu
    /// pause (PlayerInterface.UpdateMenuPause), as the screens dial does.</summary>
    public static void CloseScreen(object player, string id)
    {
        PZA.MeitouUi.Access.FaithfulScreens(player).Close(id);
        s_updateMenuPause ??= AccessTools.Method(PlayerInterface, "UpdateMenuPause");
        s_updateMenuPause?.Invoke(player, null);
    }

    static MethodInfo? s_execute;

    /// <summary>The interface's own action, as its buttons and keys run it (PlayerInterface.ExecuteUiAction: "inventory", "stats", "stop",
    /// "medic", "rescue", "prospect", "order.Block" ...).</summary>
    public static void UiAction(object player, string action, string argument = "")
    {
        s_execute ??= AccessTools.Method(PlayerInterface, "ExecuteUiAction", [typeof(string), typeof(string)]);
        s_execute!.Invoke(player, [action, argument]);
    }

    /// <summary>Selects exactly this character (not additive), as a left click on it does.</summary>
    public static void SelectOnly(object player, CharacterId id) => s_select.Invoke(player, [new[] { id }, false, false]);

    static PropertyInfo? s_portraitBar;
    static MethodInfo? s_squadBarMembers;

    /// <summary>
    /// The squad bar's characters, the active squad's in its order (PlayerInterface.PortraitBar.SquadBarMembers, at most 30). Meitou draws each
    /// one's face into the portrait atlas cell of its index every frame (PortraitBar.PortraitMembers), so the squad wheel shows those cells.
    /// Empty when a member is missing.
    /// </summary>
    public static IReadOnlyList<CharacterSnapshot> SquadBarMembers(object player)
    {
        s_portraitBar ??= AccessTools.Property(PlayerInterface, "PortraitBar");
        if (s_portraitBar?.GetValue(player) is not { } bar) return [];
        s_squadBarMembers ??= AccessTools.Method(bar.GetType(), "SquadBarMembers", Type.EmptyTypes);
        return s_squadBarMembers?.Invoke(bar, null) as IReadOnlyList<CharacterSnapshot> ?? [];
    }
}
