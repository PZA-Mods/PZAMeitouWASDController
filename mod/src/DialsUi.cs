// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// The dials on Meitou's native interface (0.13.0, 2026-12-14; the user: "the radial dial menus are largely missing now, and portraits don't
// render - we should update them to be like Meitou's native UI now, (portraits look better anyway)").
// - One overlay contribution (UiSlots.Overlay, layer Popup: over the game's windows) draws whichever dial is open: the squad dial (RB), the
//   screens dial (LB) or the Orders dial (LB + RB, with its Weapons page). Nothing is drawn while none is open.
// - The ring and the lit slice are pictures from the mod's ui\ folder (tools\dial_art\make_native_dial_art.py, the same palette as before):
//   one ring per slice count, one lit wedge per count drawn for the top slice and turned to the lit one with UiNode.ImageAngle.
// - The squad dial's faces are Meitou's own live portraits (UiNode.PortraitOf: the squad bar's cells, current gear and pose).
// - The dials' state and gestures are unchanged (Dials, SquadWheel); only the drawing moved here. Where the native interface is missing (a
//   Meitou without IUiExtension) the old overlay drawing in SquadWheel stays.
using System.Numerics;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public sealed class DialsUi : IUiExtension
{
    /// <summary>Registered with the interface: the dials draw here, not through the old overlay (SquadWheel.DrawInterfacePostfix).</summary>
    public static bool Native { get; private set; }

    /// <summary>The offline check only: 1 draws the squad dial, 2 the screens dial, whatever is open.</summary>
    internal static int CheckOpen;

    static string s_folder = "";
    static string s_centre = "";

    public DialsUi(string folder) => s_folder = folder;

    public string Id => "pza-wasd-dials";

    public void Register(UiRegistration r)
    {
        s_centre = r.RegisterStyle("centre", new UiStyle { TextAlign = "Center VCenter" });
        r.Contribute(UiSlots.Overlay, Build, order: 50);
        r.AddCharacterMenuVerbs(WeaponVerbs);
        Native = true;
    }

    /// <summary>
    /// The weapon pick on the game's own right-click menu of the character you steer (2026-12-14, the user: "I can't find my thing to change
    /// weapons"; until now the pad's Orders dial and the retired window only): Weapon: AUTO / HIP WEAPON / FISTS, the current one in gold.
    /// </summary>
    static IEnumerable<UiMenuVerb> WeaponVerbs(UiMenuContext c)
    {
        if (!Driver.On || Driver.ControlledId is not { } me || c.Target.Id != me || !WeaponChoiceSystem.Installed) yield break;
        var now = WeaponChoiceSystem.Of(me);
        foreach (var pick in new[] { WeaponPick.Auto, WeaponPick.Hip, WeaponPick.Fists })
        {
            var chosen = pick;
            bool noHip = pick == WeaponPick.Hip && Driver.Player is { } p && !OrdersDial.HasHipWeapon(p);
            yield return new UiMenuVerb(Strings.Format("menu.weapon", Strings.Get("weapon." + pick.ToString().ToLowerInvariant())), () =>
            {
                c.Enqueue(new WeaponPickCommand(me, chosen) { Tick = c.Tick });
                Counters.Add("weapon.menu");
            }) { Unavailable = noHip, Colour = pick == now ? SquadWheel.Gold : null };
        }
    }

    static readonly UiNode Hidden = new("pza-wasd-dial-none", UiNodeKind.Label) { Visible = false, Placement = new UiPlacement(0, 0) };

    /// <summary>The overlay's tree this frame (the host's thread).</summary>
    static UiNode Build(UiFrameContext frame)
    {
        try
        {
            var vp = frame.Viewport;
            if (CheckOpen == 1) return Squad(vp) ?? Hidden;   // the offline check (tools\check): a dial forced open, no game
            if (CheckOpen == 2) return TextDial(vp, ScreenWheel.Dial, new object()) ?? Hidden;
            if (vp.Width <= 0 || vp.Height <= 0 || !Driver.On && !SquadWheel.IsOpen && !ScreenWheel.IsOpen && !OrdersDial.IsOpen) return Hidden;
            UiNode? node = SquadWheel.IsOpen ? Squad(vp)
                : Driver.Player is { } p && ScreenWheel.IsOpen ? TextDial(vp, ScreenWheel.ActiveDial, p)
                : Driver.Player is { } q && OrdersDial.IsOpen ? TextDial(vp, OrdersDial.Dial, q)
                : null;
            if (node is null) return Hidden;
            Counters.Add("wheel.native_drawn");
            return node;
        }
        catch (Exception e)
        {
            Log.Exception("native dial", e);
            return Hidden;
        }
    }

    static UiNode Root(UiRect vp) => new("pza-wasd-dial", UiNodeKind.Label)
    {
        Placement = new UiPlacement(vp.Width, vp.Height),
        Layer = UiOverlayLayer.Popup,
        Pickable = false,
    };

    static string Art(string kind, string name) => Path.Combine(s_folder, "ui", $"pza_dial_{kind}_{name}.png");

    /// <summary>The ring picture's size for an outer rim of <paramref name="outer"/> pixels (the art's rim sits at 0.475 of its size).</summary>
    static float ArtSize(float outer) => outer / 0.475f;

    static UiNode Picture(string id, string path, Vector2 centre, float size, float angle = 0, float opacity = 1) => new(id, UiNodeKind.Image)
    {
        Image = path,
        Placement = new UiPlacement(size, size, centre.X - size / 2, centre.Y - size / 2),
        ImageAngle = angle,
        Opacity = opacity,
        Pickable = false,
    };

    static UiNode Text(string id, string text, float cx, float cy, float scale, Vector4 colour, float width) => new(id, UiNodeKind.Label)
    {
        Text = text,
        Style = s_centre,
        TextScale = Math.Clamp(scale, 0.3f, 8f),
        TextColour = colour,
        Placement = new UiPlacement(width, 30 * scale, cx - width / 2, cy - 15 * scale),
        Pickable = false,
    };

    static string ArtName(int slots, bool squad) => squad ? (slots == SquadWheel.SmallRing ? "s8" : "s12")
        : slots switch { <= 3 => "t3", 5 => "t5", 6 => "t6", 9 => "t9", _ => "t8" };

    /// <summary>The scale that keeps a caption with a changing text inside its slice: 1 up to <paramref name="fits"/> letters (a Chinese or
    /// Japanese character counts as two), smaller past it.</summary>
    internal static float Shrink(string text, int fits = 14)
    {
        int n = text.Sum(ch => ch >= 0x2E80 ? 2 : 1);
        return n <= fits ? 1 : (float)fits / n;
    }

    /// <summary>A text dial (screens, Orders): the same layout as Dial.Draw.</summary>
    static UiNode? TextDial(UiRect vp, Dial dial, object player)
    {
        var slices = dial.Slices;
        int slots = slices.Length;
        if (slots == 0) return null;
        var c = new Vector2(vp.Width / 2f, vp.Height / 2f);
        float s = vp.Height / 1080f, ts = MathF.Max(0.95f, s), radius = 230 * s, outer = radius + 70 * s, step = MathF.Tau / slots;
        string art = ArtName(slots, false);
        if (art == "t3" && slots != 3 || art == "t5" && slots != 5 || art == "t6" && slots != 6 || art == "t8" && slots != 8 || art == "t9" && slots != 9) Counters.Add("wheel.native_art_count");
        var root = Root(vp);
        float size = ArtSize(outer);
        root.Children.Add(Picture("ring", Art("ring", art), c, size));
        int lit = dial.Lit;
        if (lit >= 0 && lit < slots) root.Children.Add(Picture("lit", Art("lit", art), c, size, lit * step));
        for (int i = 0; i < slots; i++)
        {
            var sl = slices[i];
            bool available = sl.Available?.Invoke(player) ?? true;
            var p = SquadWheel.SlotCentre(c, i, slots, radius);
            var colour = i == lit ? SquadWheel.Gold : available ? SquadWheel.Ink : SquadWheel.Seam;
            string caption = sl.Text(player);
            root.Children.Add(Text("s" + i, caption, p.X, p.Y - 9 * s, 1.15f * ts * (sl.Label is null ? 1 : Shrink(caption)), colour, 160 * ts));
            if (sl.State?.Invoke(player) is { } on)
                root.Children.Add(Text("o" + i, Strings.Get(on ? "dial.on" : "dial.off"), p.X, p.Y + 11 * s, 0.9f * ts, on ? SquadWheel.Gold : SquadWheel.Faint, 150 * ts));
            else if (sl.Sub?.Invoke(player) is { } sub)
                root.Children.Add(Text("o" + i, sub, p.X, p.Y + 11 * s, 0.9f * ts * Shrink(sub, 17), SquadWheel.Gold, 160 * ts));
        }
        string title = lit >= 0 && lit < slots ? slices[lit].Text(player)
            : Strings.Get(dial.PageKeys is { } keys && dial.Page < keys.Length ? keys[dial.Page] : dial.TitleKey);
        root.Children.Add(Text("title", title, c.X, c.Y - 34 * s, 1.35f * ts, lit >= 0 ? SquadWheel.Gold : SquadWheel.Faint, 320 * ts));
        if (lit >= 0 && lit < slots)
        {
            var sl = slices[lit];
            string what = !(sl.Available?.Invoke(player) ?? true) ? Strings.Get("dial.sub_not_now")
                : sl.State?.Invoke(player) is { } on ? Strings.Get(on ? "dial.sub_turn_off" : "dial.sub_turn_on") : sl.Sub?.Invoke(player) ?? "";
            if (what.Length > 0) root.Children.Add(Text("what", what, c.X, c.Y - 8 * s, 1.0f * ts, SquadWheel.Faint, 320 * ts));
        }
        else if (dial.Pages.Length > 1)
            root.Children.Add(Text("page", Strings.Format("wheel.page", dial.Page + 1, dial.Pages.Length), c.X, c.Y - 8 * s, 1.0f * ts, SquadWheel.Faint, 320 * ts));
        root.Children.Add(Text("hint", Strings.Format("dial.hint", dial.ButtonNames), c.X, c.Y + 14 * s, 0.95f * ts, SquadWheel.Faint, 320 * ts));
        string cancel = dial.Pages.Length == 1 ? "dial.cancel"
            : dial.Buttons.Contains(PadButton.LeftBumper) || dial.Buttons.Contains(PadButton.RightBumper) ? "dial.cancel_pages_dpad" : "dial.cancel_pages";
        root.Children.Add(Text("cancel", Strings.Get(cancel), c.X, c.Y + 36 * s, 0.95f * ts, SquadWheel.Faint, 320 * ts));
        return root;
    }

    /// <summary>The squad dial: the ring, Meitou's live portraits in the member slices, EVERYONE / FOLLOW ME / SQUAD PACE, the lit name.</summary>
    static UiNode? Squad(UiRect vp)
    {
        var members = SquadWheel.Members;
        int count = members.Count, slots = SquadWheel.Slots(count), pages = SquadWheel.Pages(count), page = SquadWheel.PageNow, lit = SquadWheel.LitNow;
        var c = new Vector2(vp.Width / 2f, vp.Height / 2f);
        var (radius, face, _, outer) = SquadWheel.Sizes(slots, vp.Height);
        float step = MathF.Tau / slots, s = vp.Height / 1080f;
        string art = ArtName(slots, true);
        var root = Root(vp);
        float size = ArtSize(outer);
        root.Children.Add(Picture("ring", Art("ring", art), c, size));
        int litSlot = -1;
        for (int i = 0; i < slots; i++) if (SquadWheel.EntryAt(page, i, count) == lit && lit != int.MinValue) litSlot = i;
        if (litSlot >= 0) root.Children.Add(Picture("lit", Art("lit", art), c, size, litSlot * step));

        for (int i = 1; i < slots; i++)
        {
            int m = SquadWheel.EntryAt(page, i, count);
            if (m < 0 || m >= count) continue;
            bool on = m == lit;
            float f = face * (on ? 1.12f : 1f);
            var p = SquadWheel.SlotCentre(c, i, slots, radius);
            root.Children.Add(new UiNode("face" + i, UiNodeKind.Image)
            {
                PortraitOf = members[m],
                Placement = new UiPlacement(f, f, p.X - f / 2, p.Y - f / 2),
                Tint = on ? Vector4.One : SquadWheel.Dim,
                Pickable = false,
            });
            Counters.Add("wheel.native_face");
        }

        var top = SquadWheel.SlotCentre(c, 0, slots, radius);
        root.Children.Add(Text("all", Strings.Get("wheel.all"), top.X, top.Y - 10 * s, 1.1f * s, lit == SquadWheel.Everyone ? SquadWheel.Gold : SquadWheel.Ink, 150 * s));
        root.Children.Add(Text("all_n", Strings.Format("wheel.all_count", count), top.X, top.Y + 12 * s, 0.85f * s, SquadWheel.Faint, 150 * s));
        var left = SquadWheel.SlotCentre(c, slots * 3 / 4, slots, radius);
        root.Children.Add(Text("follow", Strings.Get("wheel.follow"), left.X, left.Y - 10 * s, 1.0f * s, lit == SquadWheel.FollowMe ? SquadWheel.Gold : SquadWheel.Ink, 150 * s));
        root.Children.Add(Text("follow_s", Strings.Get("wheel.follow_sub"), left.X, left.Y + 12 * s, 0.85f * s, SquadWheel.Faint, 150 * s));
        var bottom = SquadWheel.SlotCentre(c, slots / 2, slots, radius);
        root.Children.Add(Text("pace", Strings.Get("wheel.pace"), bottom.X, bottom.Y - 10 * s, 1.0f * s, lit == SquadWheel.SquadPace ? SquadWheel.Gold : SquadWheel.Ink, 150 * s));
        root.Children.Add(Text("pace_s", Strings.Get(SquadWheel.PaceOn ? "wheel.pace_on" : "wheel.pace_off"), bottom.X, bottom.Y + 12 * s, 0.85f * s, SquadWheel.Faint, 150 * s));

        var names = SquadWheel.Names;
        string name = lit == SquadWheel.Everyone ? Strings.Get("wheel.everyone")
            : lit == SquadWheel.SquadPace ? Strings.Get(SquadWheel.PaceOn ? "wheel.pace_turn_off" : "wheel.pace_turn_on")
            : lit == SquadWheel.FollowMe ? Strings.Get(Driver.ControlledId is { } who && Driver.FollowingNow(who) ? "wheel.unfollow_name" : "wheel.follow_name")
            : lit >= 0 && lit < names.Count ? names[lit] : "";
        if (name.Length > 0) root.Children.Add(Text("name", name, c.X, c.Y - 30 * s, 1.35f * s, SquadWheel.Gold, 300 * s));
        if (pages > 1) root.Children.Add(Text("page", Strings.Format("wheel.page", page + 1, pages), c.X, c.Y + 4 * s, 0.95f * s, SquadWheel.Faint, 300 * s));
        root.Children.Add(Text("hint", Strings.Get(pages > 1 ? "wheel.hint_pages" : "wheel.hint"), c.X, c.Y + (pages > 1 ? 28 : 8) * s, 0.85f * s, SquadWheel.Faint, 300 * s));
        root.Children.Add(Text("cancel", Strings.Get("dial.cancel"), c.X, c.Y + (pages > 1 ? 50 : 30) * s, 0.85f * s, SquadWheel.Faint, 300 * s));
        return root;
    }
}
