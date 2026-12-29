// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// When to look for another mod again: a mod may load after this one, so "not there" is only true for now (user 2026-12-27, repairs round).
namespace PZA.WASDControl.Meitou;

/// <summary>Lets one look through at once, and another only every ten seconds after it.</summary>
public struct Relook
{
    public const long EveryMs = 10000;
    /// <summary>The time in ms (the offline check puts its own here).</summary>
    public static Func<long> Clock = static () => Environment.TickCount64;

    bool _looked;
    long _at;

    public bool Due()
    {
        long now = Clock();
        if (_looked && now - _at < EveryMs) return false;
        (_looked, _at) = (true, now);
        return true;
    }
}
