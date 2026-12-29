// PZA's WASD & Controller Support for Meitou: `wasd` console command and per-world admin state. Author: PZA. Licence: GPLv3 or later.
// Standard PZA multiplayer admin console command: `wasd help|status|on|off|reset [--yes]|reload`.
//   wasd help          anyone  list subcommands
//   wasd status        anyone  version, on/off, multiplayer state, active airborne characters, refusals
//   wasd on | off      admin   enable/disable server-side jump, glide, flight and tumble systems for this world
//   wasd reset [--yes] admin   clear per-world jump/glide/flight/tumble/strafe/weapon state
//   wasd reload        admin   re-read server settings from the mod folder
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Modding;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

public sealed class WasdWorldState
{
    public bool WorldOff;
    public int Refusals;
}

public static class Admin
{
    public const string Key = "wasd";
    static readonly ConditionalWeakTable<World, WasdWorldState> s_byWorld = new();
    static string s_version = "?";
    static string s_folder = "";
    static DateTime s_adminsStamp;
    static HashSet<string> s_admins = new(StringComparer.Ordinal);
    static readonly object s_adminsGate = new();

    /// <summary>Wired by PZAWASDControl.Net.dll on Meitou 0.27.1+ / 0.28.0+.</summary>
    public static Func<World, SimCommand, string>? WhoOf;
    public static Action<World, SimCommand, string>? Reply;
    public static readonly ConcurrentQueue<(SimCommand Cmd, string Text)> PendingReplies = new();

    public static WasdWorldState StateOf(World world) => s_byWorld.GetOrCreateValue(world);
    public static bool IsWorldOff(World? world) => world is not null && s_byWorld.TryGetValue(world, out var s) && s.WorldOff;
    public static void RecordRefusal(World? world) { if (world is not null) Interlocked.Increment(ref StateOf(world).Refusals); }

    /// <summary>Publishes the compact WasdView snapshot extra for a world (called by ViewSource in PZAWASDControl.Net).</summary>
    public static WasdView Publish(World world)
    {
        var st = StateOf(world);
        var j = JumpSystem.ActiveIds(world);
        var g = GlideSystem.ActiveIds(world);
        var f = FlightSystem.ActiveIds(world);
        var t = TumbleSystem.ActiveIds(world);
        return new WasdView(st.WorldOff, Volatile.Read(ref st.Refusals), j, g, f, t) 
        {
            Climbing = ClimbSystem.Views(world), Flight = FlightSystem.Now(world), GlideVelocity = GlideSystem.Now(world)?.Velocity,
        };
    }

    public static void Register(ModContext context, string version)
    {
        s_version = version;
        s_folder = context.Folder;
        var add = context.GetType().GetMethod("AddConsoleCommand", BindingFlags.Public | BindingFlags.Instance);
        if (add is null) return;
        try
        {
            var ps = add.GetParameters();
            if (ps.Length != 4) return;
            var handlerType = ps[3].ParameterType;
            var invoke = typeof(Admin).GetMethod(nameof(RunConsole), BindingFlags.NonPublic | BindingFlags.Static)!;
            var ctxType = handlerType.GetGenericArguments()[0];
            // Build a typed Func<ConsoleCommandContext, string> delegate via a generic trampoline
            var generic = typeof(Admin).GetMethod(nameof(MakeHandler), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(ctxType);
            var del = generic.Invoke(null, null);
            add.Invoke(context, [Key, "wasd <help|status|on|off|reset|reload>", "PZA's WASD & Controller Support status and admin controls", del]);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Line($"wasd console command: not registered ({e.GetType().Name}: {e.Message})");
        }
    }

    static Func<TCtx, string> MakeHandler<TCtx>() => ctx => RunConsole(ctx!);

    static string RunConsole(object ctx)
    {
        var t = ctx.GetType();
        var args = (t.GetProperty("Args")?.GetValue(ctx) as IReadOnlyList<string>) ?? Array.Empty<string>();
        string sub = args.Count > 0 ? args[0].Trim().ToLowerInvariant() : "status";
        if (sub is "help" or "?" or "-h" or "--help")
            return "wasd help: this list | wasd status (anyone): version, on/off, multiplayer state, active airborne characters, refusals | " +
                   "wasd on|off (admin): enable/disable server-side jump/glide/flight/tumble for this world (until restart) | " +
                   "wasd reset [--yes] (admin): clear per-world airborne/strafe/weapon state | wasd reload (admin): re-read server settings.";

        var snap = t.GetProperty("Snapshot")?.GetValue(ctx) as WorldSnapshot;
        var sv = SessionView.Current;
        if (sub == "status") return FormatStatus(sv, snap);

        if (sub is not ("on" or "off" or "reset" or "reload"))
            return $"wasd: unknown subcommand '{sub}'. Run 'wasd help'.";

        string rawArgs = string.Join(" ", args);
        if (sv is { LocalWorld: { } localWorld })
        {
            return ApplyWorld(localWorld, rawArgs, "local");
        }

        // Joined replica: send PzaAdminCommand to server
        if (!NetLink.Active)
            return "wasd: multiplayer admin commands need Meitou 0.27.1+ with PZAWASDControl.Net.dll";
        long tick = t.GetProperty("Tick")?.GetValue(ctx) is long tk ? tk : (sv?.Tick ?? 0);
        var enq = t.GetProperty("Enqueue")?.GetValue(ctx) as Action<SimCommand>;
        var cmd = new PzaAdminCommand(Key, rawArgs) { Tick = tick };
        if (enq is not null) enq(cmd);
        else if (sv is not null) sv.Enqueue(cmd);
        else return "wasd: no session to send admin command";
        return $"wasd {rawArgs}: sent to the server (admins on pza-admins.txt only); reply comes in your faction messages";
    }

    static string FormatStatus(SessionView? sv, WorldSnapshot? snap)
    {
        WasdView? view = null;
        if (sv?.LocalWorld is { } w) view = Publish(w);
        else view = SessionView.ReadView(snap ?? sv?.CurrentSnapshot);

        string mode = sv is null ? "no session"
            : !sv.Joined ? "single player"
            : NetLink.Active ? "multiplayer (net shim active)" : "multiplayer (stepped aside; no net shim)";
        string worldState = view is null ? "server state unknown"
            : $"world={(view.WorldOff ? "OFF" : "on")}, jumping={view.Jumping.Length}, gliding={view.Gliding.Length}, flying={view.Flying.Length}, tumbling={view.Tumbling.Length}, refusals={view.Refusals}";
        return $"WASD {s_version}: local={(Driver.On ? "on" : "off")}, {mode}; {worldState}";
    }

    /// <summary>Server-side check for remote PzaAdminCommand (called by PZAWASDControl.Net.dll).</summary>
    public static bool Allowed(World world, SimCommand cmd, int seat, string? identity, string args)
    {
        if (seat == 0) return true;
        if (!string.IsNullOrWhiteSpace(identity) && IsListedAdmin(identity)) return true;
        Log.Line($"wasd admin: refused \"wasd {args}\" from {identity ?? $"seat {seat} with no identity"} (not on pza-admins.txt)");
        if (PendingReplies.Count < 64) PendingReplies.Enqueue((cmd, "wasd admin: you are not on this server's PZA admin list"));
        return false;
    }

    /// <summary>Processes PzaAdminCommand on the server (called from TumbleSystem.Inputs).</summary>
    public static void HandleCommands(World world, IReadOnlyList<SimCommand> commands)
    {
        while (PendingReplies.TryDequeue(out var r)) Reply?.Invoke(world, r.Cmd, r.Text);
        for (int i = 0; i < commands.Count; i++)
        {
            if (commands[i] is not PzaAdminCommand ac || ac.Key != Key) continue;
            string who = WhoOf?.Invoke(world, ac) ?? "server";
            string res = ApplyWorld(world, ac.Args, who);
            Reply?.Invoke(world, ac, $"wasd {ac.Args}: {res}");
        }
    }

    public static string ApplyWorld(World world, string rawArgs, string who)
    {
        var parts = rawArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : "status";
        var st = StateOf(world);
        switch (sub)
        {
            case "on":
                st.WorldOff = false;
                Log.Line($"wasd admin ({who}): world systems ON");
                return "world systems ON (until restart)";
            case "off":
                st.WorldOff = true;
                Log.Line($"wasd admin ({who}): world systems OFF");
                return "world systems OFF for this world (until restart)";
            case "reset":
                bool yes = parts.Any(p => p.Equals("--yes", StringComparison.OrdinalIgnoreCase));
                if (!yes) return "would clear active jumps, glides, flights, tumbles, strafes and refusal counter; run 'wasd reset --yes' to confirm";
                st.Refusals = 0;
                JumpSystem.ResetWorld(world);
                ClimbSystem.ResetWorld(world);
                GlideSystem.ResetWorld(world);
                FlightSystem.ResetWorld(world);
                TumbleSystem.ResetWorld(world);
                Log.Line($"wasd admin ({who}): world state reset");
                return "cleared active airborne states and refusal counter";
            case "reload":
                if (Driver.Group is not null && !string.IsNullOrEmpty(s_folder))
                {
                    foreach (var line in PZA.MeitouUi.PzaSettings.Keep(Driver.Group, s_folder)) Log.Line("WASD reload: " + line);
                }
                Log.Line($"wasd admin ({who}): settings reloaded");
                return "settings reloaded";
            default:
                return FormatStatus(null, null);
        }
    }

    static bool IsListedAdmin(string identity)
    {
        string? path = AdminsFilePath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (s_adminsGate)
            {
                if (stamp != s_adminsStamp)
                {
                    var next = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var raw in File.ReadAllLines(path))
                    {
                        int hash = raw.IndexOf('#');
                        string line = (hash >= 0 ? raw[..hash] : raw).Trim();
                        if (line.Length > 0) next.Add(line);
                    }
                    s_admins = next;
                    s_adminsStamp = stamp;
                }
                return s_admins.Contains(identity);
            }
        }
        catch { return false; }
    }

    static string? AdminsFilePath()
    {
        try
        {
            // Meitou.Content.DataFolder lives in Meitou.Core.dll (never typeof(ModContext).Assembly)
            var df = Type.GetType("Meitou.Content.DataFolder, Meitou.Core");
            var m = df?.GetMethod("Folder", BindingFlags.Public | BindingFlags.Static, [typeof(string[])]);
            if (m is not null) return m.Invoke(null, [new[] { "multiplayer", "pza-admins.txt" }]) as string;
            var m2 = df?.GetMethod("Folder", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(string)]);
            if (m2 is not null) return m2.Invoke(null, ["multiplayer", "pza-admins.txt"]) as string;
        }
        catch { }
        return null;
    }
}
