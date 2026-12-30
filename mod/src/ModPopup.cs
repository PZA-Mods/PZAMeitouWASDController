// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Popup overlays from other code mods (issue #3: e.g. Execution's "Violence..." MaimMenu, built from UiNode buttons via AddUi):
// - Any visible clickable overlay from another mod on UiOverlayLayer.Popup counts as a cursor window automatically.
// - A clickable overlay on UiOverlayLayer.Hud that appears right after picking a context menu verb (when its owner was not showing clickable
//   buttons before the pick) also counts as a cursor window until that owner hides its buttons again.
// - While open, Look.WindowOpen returns true (mouse-look releases the cursor, right stick moves PadPointer, A left-clicks, B sends Escape),
//   and D-pad up / down step the pointer directly from button to button.
// Optional reflection onto PlayerInterface._uiHost: older Meitou builds without UiHost simply stay inert.
using System.Collections;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;

namespace PZA.WASDControl.Meitou;

public static class ModPopup
{
    /// <summary>Window (ms) after a context-menu pick during which a newly-appeared Hud-layer clickable overlay is treated as a follow-up popup.</summary>
    public const long FollowUpWatchMs = 1500;

    /// <summary>Own overlay extension id (DialsUi draws on Popup layer; never treated as another mod's popup).</summary>
    const string OwnOwner = "pza-wasd-dials";

    static bool s_bound;
    static FieldInfo? s_uiHostField, s_lastField, s_nodesField;
    static PropertyInfo? s_hasOverlayProp, s_nodeProp, s_controlProp, s_parentProp, s_ownerProp, s_layerProp;

    static readonly HashSet<string> s_baselineOwners = new(StringComparer.Ordinal);
    static readonly HashSet<string> s_activeHudOwners = new(StringComparer.Ordinal);
    static long s_watchUntil;

    static readonly List<Vector2> s_buttons = [];
    static int s_index = -1;
    static bool s_wasOpen;

    /// <summary>Snapshot current clickable overlay owners right before a context menu verb runs (so a newly-opened Hud popup is detected).</summary>
    public static void NoteContextPick(object player)
    {
        s_baselineOwners.Clear();
        if (ReadNodes(player) is { } nodes)
        {
            foreach (var n in nodes)
                if (n.Clickable && !IsOwn(n.Owner)) s_baselineOwners.Add(n.Owner);
        }
        s_watchUntil = Environment.TickCount64 + FollowUpWatchMs;
    }

    /// <summary>True when another mod is showing a popup overlay with clickable controls; updates the button list for D-pad navigation.</summary>
    public static bool Open(object player)
    {
        s_buttons.Clear();
        var nodes = ReadNodes(player);
        if (nodes is null || nodes.Count == 0)
        {
            s_activeHudOwners.Clear();
            s_wasOpen = false;
            s_index = -1;
            return false;
        }

        long now = Environment.TickCount64;
        bool watching = now <= s_watchUntil;
        var seenHudOwners = new HashSet<string>(StringComparer.Ordinal);
        bool anyPopup = false;

        foreach (var n in nodes)
        {
            if (!n.Clickable || IsOwn(n.Owner)) continue;
            if (n.IsPopup)
            {
                anyPopup = true;
                s_buttons.Add(n.Centre);
            }
            else
            {
                seenHudOwners.Add(n.Owner);
                if (s_activeHudOwners.Contains(n.Owner) || (watching && !s_baselineOwners.Contains(n.Owner)))
                {
                    s_activeHudOwners.Add(n.Owner);
                    s_buttons.Add(n.Centre);
                }
            }
        }

        if (s_activeHudOwners.Count > 0) s_activeHudOwners.IntersectWith(seenHudOwners);

        bool open = anyPopup || s_activeHudOwners.Count > 0;
        if (!open)
        {
            s_wasOpen = false;
            s_index = -1;
            return false;
        }

        // Top-to-bottom, then left-to-right so D-pad up / down follow the visual list.
        s_buttons.Sort((a, b) =>
        {
            int cy = a.Y.CompareTo(b.Y);
            return cy != 0 ? cy : a.X.CompareTo(b.X);
        });

        if (!s_wasOpen)
        {
            s_wasOpen = true;
            s_index = -1;
            Counters.Add("mod_popup.open");
        }
        return true;
    }

    /// <summary>D-pad up / down step the pointer across the open mod popup's clickable buttons. True when a step was taken.</summary>
    public static bool StepPad(object player, PadState pad)
    {
        if (!Open(player) || s_buttons.Count == 0) return false;
        int step = (Pad.WasPressed(PadButton.DPadDown) ? 1 : 0) - (Pad.WasPressed(PadButton.DPadUp) ? 1 : 0);
        if (step == 0) return false;

        if (s_index < 0 || s_index >= s_buttons.Count)
            s_index = step > 0 ? 0 : s_buttons.Count - 1;
        else
            s_index = ((s_index + step) % s_buttons.Count + s_buttons.Count) % s_buttons.Count;

        Access.MoveCursorToUi(player, s_buttons[s_index]);
        Counters.Add("mod_popup.pad_step");
        return true;
    }

    static bool IsOwn(string owner) =>
        string.Equals(owner, OwnOwner, StringComparison.Ordinal) || owner.StartsWith("pza.wasd", StringComparison.OrdinalIgnoreCase);

    internal readonly record struct OverlayItem(string Owner, bool IsPopup, bool Clickable, Vector2 Centre);

    /// <summary>Pure decision helper for tests / fuzzing: decides whether a snapshot of overlay items constitutes an open mod popup.</summary>
    public static bool HasPopup(IReadOnlyList<(string Owner, bool IsPopup, bool Clickable)> items, IReadOnlySet<string> baseline, bool watching, ISet<string> activeHud)
    {
        var seenHud = new HashSet<string>(StringComparer.Ordinal);
        bool anyPopup = false;
        foreach (var (owner, isPopup, clickable) in items)
        {
            if (!clickable || IsOwn(owner)) continue;
            if (isPopup) anyPopup = true;
            else
            {
                seenHud.Add(owner);
                if (activeHud.Contains(owner) || (watching && !baseline.Contains(owner)))
                    activeHud.Add(owner);
            }
        }
        if (activeHud.Count > 0) activeHud.IntersectWith(seenHud);
        return anyPopup || activeHud.Count > 0;
    }

    static List<OverlayItem>? ReadNodes(object player)
    {
        if (!Bind(player)) return null;
        try
        {
            object? host = s_uiHostField!.GetValue(player);
            if (host is null || s_hasOverlayProp!.GetValue(host) is not true) return null;
            object? last = s_lastField!.GetValue(host);
            if (last is null || s_nodesField!.GetValue(last) is not IList rawNodes || rawNodes.Count == 0) return null;

            int count = rawNodes.Count;
            var parents = new int[count];
            var isPopupRoot = new bool[count];
            var rawItems = new (object Node, UiControl Control, string Owner)[count];

            for (int i = 0; i < count; i++)
            {
                object item = rawNodes[i]!;
                object node = s_nodeProp!.GetValue(item)!;
                var ctrl = (UiControl)s_controlProp!.GetValue(item)!;
                int parent = (int)s_parentProp!.GetValue(item)!;
                string owner = s_ownerProp!.GetValue(item) as string ?? "";
                parents[i] = parent;
                if (parent < 0 && s_layerProp is not null)
                {
                    object? layer = s_layerProp.GetValue(node);
                    isPopupRoot[i] = layer is not null && string.Equals(layer.ToString(), "Popup", StringComparison.Ordinal);
                }
                rawItems[i] = (node, ctrl, owner);
            }

            var result = new List<OverlayItem>(count);
            for (int i = 0; i < count; i++)
            {
                var (_, ctrl, owner) = rawItems[i];
                int root = i;
                for (int guard = 0; guard < 32 && parents[root] >= 0 && parents[root] < count; guard++) root = parents[root];
                bool popup = isPopupRoot[root];
                bool clickable = ctrl.Enabled && ctrl.Bounds.Width > 0 && ctrl.Bounds.Height > 0
                    && (string.Equals(ctrl.Type, "Button", StringComparison.Ordinal) || ctrl.Action.Length > 0);
                var centre = new Vector2(ctrl.Bounds.X + ctrl.Bounds.Width * 0.5f, ctrl.Bounds.Y + ctrl.Bounds.Height * 0.5f);
                result.Add(new OverlayItem(owner, popup, clickable, centre));
            }
            return result;
        }
        catch (Exception e)
        {
            Log.Exception("mod popup", e);
            return null;
        }
    }

    static bool Bind(object player)
    {
        if (s_bound) return s_nodesField is not null;
        s_bound = true;
        try
        {
            s_uiHostField = AccessTools.Field(player.GetType(), "_uiHost");
            if (s_uiHostField is null) return false;
            var hostType = s_uiHostField.FieldType;
            s_hasOverlayProp = AccessTools.Property(hostType, "HasOverlayNodes");
            s_lastField = AccessTools.Field(hostType, "_last");
            if (s_hasOverlayProp is null || s_lastField is null) return false;
            s_nodesField = AccessTools.Field(s_lastField.FieldType, "Nodes");
            if (s_nodesField is null || !s_nodesField.FieldType.IsGenericType) { s_nodesField = null; return false; }
            var elemType = s_nodesField.FieldType.GetGenericArguments()[0];
            s_nodeProp = AccessTools.Property(elemType, "Node");
            s_controlProp = AccessTools.Property(elemType, "Control");
            s_parentProp = AccessTools.Property(elemType, "Parent");
            s_ownerProp = AccessTools.Property(elemType, "Owner");
            if (s_nodeProp is null || s_controlProp is null || s_parentProp is null || s_ownerProp is null) { s_nodesField = null; return false; }
            s_layerProp = AccessTools.Property(s_nodeProp.PropertyType, "Layer");
            return true;
        }
        catch
        {
            s_nodesField = null;
            return false;
        }
    }
}
