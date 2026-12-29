// PZA's WASD & Controller Support for Meitou: unified session view (WorldSession in single player, ClientSession in multiplayer).
// Author: PZA. Licence: GPLv3 or later.
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Game.Host;
using Meitou.Game.Host.Cameras;
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Navigation;
using Meitou.Simulation.Session;

namespace PZA.WASDControl.Meitou;

/// <summary>
/// Wraps either a <see cref="WorldSession"/> (single player) or a Meitou 0.27.1+ <c>ClientSession</c> (joined multiplayer game),
/// exposing Camera, Simulation, Bindings, CurrentSnapshot, Walkability, Tick, and Enqueue without requiring the main assembly to
/// compile against 0.27.1+ types.
/// </summary>
public sealed class SessionView
{
    const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly ConditionalWeakTable<object, SessionView> s_cache = new();

    public object Raw { get; }
    public WorldSession? Local { get; }
    public World? LocalWorld => Local?.World;
    public bool Joined => Local is null;
    public bool Usable => Local is not null || NetLink.Active;

    readonly Func<CameraRig?> _camera;
    readonly Func<SimulationClock?> _sim;
    readonly Func<InputBindings?> _bindings;
    readonly Func<InputState?> _input;
    readonly Func<WorldSnapshot?> _snapshot;
    readonly Func<IWalkability?> _walk;
    readonly Func<long> _tick;
    readonly Action<SimCommand>? _enqueue;

    SessionView(object raw, WorldSession? local,
        Func<CameraRig?> camera, Func<SimulationClock?> sim, Func<InputBindings?> bindings, Func<InputState?> input,
        Func<WorldSnapshot?> snapshot, Func<IWalkability?> walk, Func<long> tick, Action<SimCommand>? enqueue)
    {
        Raw = raw; Local = local;
        _camera = camera; _sim = sim; _bindings = bindings; _input = input;
        _snapshot = snapshot; _walk = walk; _tick = tick; _enqueue = enqueue;
    }

    public CameraRig Camera => _camera()!;
    public SimulationClock Simulation => _sim()!;
    public InputBindings? Bindings => _bindings();
    public InputState? Input => _input();
    public WorldSnapshot? CurrentSnapshot => _snapshot();
    public IWalkability? Walkability => _walk();
    public long Tick => Local is not null ? Local.World.Tick : _tick();
    public float TickSeconds => Local is not null ? Local.World.TickSeconds : (1f / 30f);

    /// <summary>Most recent SessionView for Driver.Player (null before a session exists).</summary>
    public static SessionView? Current => Driver.Player is not null ? Of(Access.RawSession(Driver.Player)) : null;

    /// <summary>Routes a SimCommand through ClientSession.Enqueue (stamped with CommandTick) when available, else World.Commands.Enqueue.</summary>
    public void Enqueue(SimCommand cmd)
    {
        long tick = Tick;
        if (cmd.Tick == 0 && tick > 0) cmd = cmd with { Tick = tick };
        if (_enqueue is not null)
        {
            _enqueue(cmd);
            return;
        }
        if (Local is not null)
        {
            Local.World.Commands.Enqueue(cmd);
        }
    }

    public WasdView? ServerView => LocalWorld is { } w ? Admin.Publish(w) : ReadView(CurrentSnapshot);

    public bool IsJumping(CharacterId id) => LocalWorld is { } w ? JumpSystem.Jumping(w, id, w.Tick) : (ServerView?.IsJumping(id) ?? false);
    public bool IsClimbing(CharacterId id) => LocalWorld is { } w ? ClimbSystem.Climbing(w, id) : (ServerView?.IsClimbing(id) ?? false);
    public bool IsGliding(CharacterId id) => LocalWorld is { } w ? GlideSystem.Gliding(w, id) : (ServerView?.IsGliding(id) ?? false);
    public bool IsFlying(CharacterId id) => LocalWorld is { } w ? FlightSystem.Flying(w, id) : (ServerView?.IsFlying(id) ?? false);
    public bool IsTumbling(CharacterId id) => LocalWorld is { } w ? TumbleSystem.Falling(w, id) : (ServerView?.IsTumbling(id) ?? false);

    public static SessionView? Of(object? raw)
    {
        if (raw is null) return null;
        if (s_cache.TryGetValue(raw, out var cached)) return cached;
        var built = Build(raw);
        if (built is not null) s_cache.AddOrUpdate(raw, built);
        return built;
    }

    static SessionView? Build(object raw)
    {
        var t = raw.GetType();
        var enqMethod = t.GetMethod("Enqueue", Any, [typeof(SimCommand)]);
        var cmdTickProp = t.GetProperty("CommandTick", Any);
        Action<SimCommand>? enq = enqMethod is null ? null : cmd =>
        {
            if (cmdTickProp?.GetValue(raw) is long ct) cmd = cmd with { Tick = ct };
            enqMethod.Invoke(raw, [cmd]);
        };

        if (raw is WorldSession ws)
        {
            return new SessionView(raw, ws,
                () => ws.Camera, () => ws.Simulation, () => ws.Bindings, () => ws.Input,
                () => ws.CurrentSnapshot, () => ws.World.Walkability,
                () => ws.World.Tick, enq);
        }

        var camP = t.GetProperty("Camera", Any);
        var simP = t.GetProperty("Simulation", Any);
        var bindP = t.GetProperty("Bindings", Any);
        var inputP = t.GetProperty("Input", Any);
        var snapP = t.GetProperty("CurrentSnapshot", Any);
        var walkP = t.GetProperty("Walkability", Any);
        if (camP is null || simP is null || snapP is null) return null;

        return new SessionView(raw, null,
            () => camP.GetValue(raw) as CameraRig,
            () => simP.GetValue(raw) as SimulationClock,
            () => bindP?.GetValue(raw) as InputBindings,
            () => inputP?.GetValue(raw) as InputState,
            () => snapP.GetValue(raw) as WorldSnapshot,
            () => walkP?.GetValue(raw) as IWalkability,
            () => cmdTickProp?.GetValue(raw) is long ct ? ct : (snapP.GetValue(raw) as WorldSnapshot)?.Tick ?? 0,
            enq);
    }

    static MethodInfo? s_extraMethod;
    static bool s_extraLooked;

    /// <summary>Reads WorldSnapshot.Extra&lt;WasdView&gt;() via reflection so main assembly stays 0.20.1-compatible.</summary>
    public static WasdView? ReadView(WorldSnapshot? snap)
    {
        if (snap is null) return null;
        if (!s_extraLooked)
        {
            s_extraLooked = true;
            var m = typeof(WorldSnapshot).GetMethod("Extra", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
            if (m is not null && m.IsGenericMethodDefinition) s_extraMethod = m.MakeGenericMethod(typeof(WasdView));
        }
        try { return s_extraMethod?.Invoke(snap, null) as WasdView; }
        catch { return null; }
    }
}
