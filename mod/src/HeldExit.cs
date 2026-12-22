// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// Getting up and getting out (0.13.8; a player's log 2026-12-20, WASD on: "the player's character can't get up from a bed or get out of a cage";
// PZA the same day: the same when "playing dead" after a knock-out). WASD sent nothing for a held or lying character (skip.in_something,
// skip.down), the close views refuse the ground click that gets a sleeper up, and their crosshair looks past your own character (PickThrough),
// whose menu holds Escape and Pick Lock. Now, with W A S D or the left stick let go once and then held:
// - in a bed: a move order that way, which gets the sleeper up (Meitou: any move order does);
// - playing dead: the same move order (Meitou: an order gets one playing dead up);
// - in an open cage: Meitou's own Escape order, after a full second, as it can be a crime; in a locked one a line says how to pick the lock.
// A right click on nothing in a close view does the same at once for a bed and playing dead, and in a cage opens your own character's menu.
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Locks;

namespace PZA.WASDControl.Meitou;

public enum Held { No, Bed, PlayingDead, OpenCage, LockedCage }

/// <summary>When a held push asks (pure: the check).</summary>
public struct HeldPush
{
    Held _kind;
    bool _released;
    long _since, _asked;

    /// <summary>How long the push is held before it asks (ms): a cage a full second, so a brush of a key is no escape.</summary>
    public static long HoldMs(Held kind) => kind switch { Held.Bed => 250, Held.PlayingDead => 500, _ => 1000 };
    /// <summary>A push still held asks again after this long (ms).</summary>
    public const long RepeatMs = 3000;

    /// <summary>One control tick; true when the way out is asked for now. The push must be let go once after the hold began: a key still down
    /// from walking when the character was knocked out, jailed or put to bed never asks.</summary>
    public bool Step(Held kind, bool pushing, long now)
    {
        if (kind != _kind)
        {
            // a lock picked open while the push is held goes on; anything else starts afresh
            bool sameCage = _kind is Held.OpenCage or Held.LockedCage && kind is Held.OpenCage or Held.LockedCage;
            _kind = kind;
            _asked = long.MinValue / 2;
            if (!sameCage) { _released = false; _since = -1; }
        }
        if (kind == Held.No) return false;
        if (!pushing)
        {
            _released = true;
            _since = -1;
            return false;
        }
        if (!_released) return false;
        if (_since < 0) _since = now;
        if (now - _since < HoldMs(kind) || now - _asked < RepeatMs) return false;
        _asked = now;
        return true;
    }
}

public static class HeldExit
{
    static HeldPush s_push;
    /// <summary>Headless test runs only (TestHook "held off"): the way out off, as in 0.13.6.</summary>
    public static bool TestOff;

    /// <summary>How the selected character is held now.</summary>
    public static Held Now { get; private set; }
    static CharacterId s_id;

    /// <summary>How a character is held, from what the game shows of it (pure: the check).</summary>
    public static Held Kind(bool dead, bool carried, bool down, bool playingDead, bool? cageLocked, bool inBed) =>
        dead || carried ? Held.No
        : down && !playingDead ? Held.No
        : cageLocked is { } locked ? (locked ? Held.LockedCage : Held.OpenCage)   // playing dead in a cage too: Escape gets them up, a move only waits
        : playingDead ? Held.PlayingDead
        : inBed ? Held.Bed : Held.No;

    static Held KindOf(SessionView session, CharacterSnapshot c)
    {
        bool inBed = session.LocalWorld is { } w && w.Characters.TryResolveNext(c.Id, out int slot)
            && w.Characters.Cold(slot) is { InSomething: HeldState.Bed };
        return Kind(c.Body is { Dead: true }, !c.CarriedBy.IsNone, c.Down, c.Body is { PlayingDead: true }, c.Prison?.Locked, inBed);
    }

    /// <summary>Each control tick while WASD is on, before the held character is left out of the steering.</summary>
    public static void Tick(SessionView session, WorldSnapshot snap, bool pushing, Vector2 direction, Action<string> notice)
    {
        var c = snap.Characters.FirstOrDefault(o => o.Selected && o.IsPlayer);
        Now = c is null || TestOff ? Held.No : KindOf(session, c);
        if (c is not null && c.Id != s_id) { s_id = c.Id; s_push = default; }
        if (!s_push.Step(Now, pushing, Environment.TickCount64) || c is null) return;
        Ask(session, c, direction, notice);
    }

    static void Ask(SessionView session, CharacterSnapshot c, Vector2 direction, Action<string> notice)
    {
        switch (Now)
        {
            case Held.Bed or Held.PlayingDead:
                var d = direction == Vector2.Zero ? new Vector2(MathF.Sin(c.Yaw), MathF.Cos(c.Yaw)) : Vector2.Normalize(direction);
                session.Enqueue(new MoveOrder([c.Id], c.Position + new Vector3(d.X, 0, d.Y) * 15) { Tick = session.Tick });
                break;
            case Held.OpenCage:
                session.Enqueue(new GetOutOrder([c.Id]) { Tick = session.Tick });
                break;
            case Held.LockedCage:
                notice(Strings.Get("notice.cage_locked"));
                break;
        }
        Counters.Add("held.ask_" + Now.ToString().ToLowerInvariant());
        Log.Line(Strings.Format("log.held_ask", c.Name, Now));
    }

    /// <summary>A close view's right click on nothing (or on the cage round you): true when it was a way out.</summary>
    public static bool RightClick(object player, string kind, Vector2 p)
    {
        if (Now == Held.No || Access.View(player) is not { CurrentSnapshot: { } snap } session) return false;
        if (snap.Characters.FirstOrDefault(o => o.Id == s_id) is not { } c) return false;
        if (Now is Held.OpenCage or Held.LockedCage)
        {
            if (kind is not ("None" or "Site" or "Cage"))
            {
                Counters.Add("held.menu_not_for_" + kind);   // the click is on something else: it is that thing's
                return false;
            }
            if (!Access.OpenMenuOf(player, c, p))
            {
                Counters.Add("held.menu_refused");
                return false;
            }
            Menus.Opened(player);
            Counters.Add("held.menu");
            return true;
        }
        if (kind is not ("None" or "Site")) return false;
        Ask(session, c, Vector2.Zero, _ => { });
        return true;
    }

    /// <summary>A new world: nothing of the old one's push is left.</summary>
    public static void NewWorld() { s_push = default; s_id = default; Now = Held.No; }
}
