// PZA's WASD & Controller Support (Meitou). Author: PZA. Licence: GPLv3 or later.
// MinigamesLink: PZA's Minigames (mod pza.catcrawlers: Cat Crawlers, Looter's Rights, Shek Arm Wrestling) by type name, neither mod needs
// the other. Its BarGamesApi v2 takes a controller press first while its table is the top window (MenuNav.WindowTick): during an arm-wrestling
// bout the D-pad's left / up / right are the prompts and A / X / Y are PUSH / BRACE / HOLD PUSH (a 5-second bout cannot wait for the D-pad
// to walk to a button). A press it does not use goes on to the window walk as before (the answers list: D-pad highlights, A picks).
using System.Reflection;

namespace PZA.WASDControl.Meitou;

public static class MinigamesLink
{
    public const string WindowId = "pza.catcrawlers";
    public const string TypeName = "PZA.CatCrawlers.BarGamesApi";
    const int NeedVersion = 2;

    static MethodInfo? s_pad;
    static long s_lookedAt = -1;

    /// <summary>The window that hands its presses to the minigame first.</summary>
    public static bool Handles(string window) => string.Equals(window, WindowId, StringComparison.Ordinal);

    static MethodInfo? Find()
    {
        if (s_pad is not null) return s_pad;
        long now = Environment.TickCount64;
        if (s_lookedAt >= 0 && now - s_lookedAt < 10000) return null;
        s_lookedAt = now;
        var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(TypeName, false)).FirstOrDefault(t => t is not null);
        if (type?.GetField("Version", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) is not int v || v < NeedVersion) return null;
        s_pad = type.GetMethod("Pad", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(string)]);
        if (s_pad is not null) Log.Line(Strings.Get("log.minigames_pad"));
        return s_pad;
    }

    /// <summary>Offers one press ("up" "down" "left" "right" "a" "x" "y"); true when the minigame used it.</summary>
    public static bool Pad(string input)
    {
        var pad = Find();
        if (pad is null) return false;
        try
        {
            return pad.Invoke(null, ["pza.wasd", input]) is true;
        }
        catch (Exception e)
        {
            Log.Exception("PZA's Minigames Pad", e);
            s_pad = null;
            return false;
        }
    }
}
