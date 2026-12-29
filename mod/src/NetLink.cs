// PZA's WASD & Controller Support for Meitou: multiplayer wire & net-shim link. Author: PZA. Licence: GPLv3 or later.
// Main assembly builds against Meitou 0.20.1 and never references the 0.27.1+ networking types directly. When Meitou has
// ModContext.RegisterCommand (0.27.1-nightly.20261213.4+ / 0.28.0+), NetLink loads PZAWASDControl.Net.dll on demand so all
// WASD commands, the compact WasdView snapshot extra, and remote `wasd` admin commands cross the wire.
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Meitou.Modding;
using Meitou.Simulation;

namespace PZA.WASDControl.Meitou;

/// <summary>Compact immutable server view published via RegisterSnapshotExtra("wasd") so replicas know active airborne states and admin state.</summary>
public sealed record WasdView(
    bool WorldOff,
    int Refusals,
    CharacterId[] Jumping,
    CharacterId[] Gliding,
    CharacterId[] Flying,
    CharacterId[] Tumbling)
{
    public static readonly WasdView Empty = new(false, 0, [], [], [], []);

    /// <summary>The climbs under way (0.16.0-mp.1): who, along which way, how far.</summary>
    public ClimbView[] Climbing { get; init; } = [];
    public bool IsClimbing(CharacterId id)
    {
        foreach (var c in Climbing) if (c.Id == id) return true;
        return false;
    }

    /// <summary>The flight and the glide under way (one of each at most, FlightSystem / GlideSystem): what WasdApi.Flight answers in a joined game.</summary>
    public FlightState? Flight { get; init; }
    public Vector3? GlideVelocity { get; init; }

    public bool IsJumping(CharacterId id) => Contains(Jumping, id);
    public bool IsGliding(CharacterId id) => Contains(Gliding, id);
    public bool IsFlying(CharacterId id) => Contains(Flying, id);
    public bool IsTumbling(CharacterId id) => Contains(Tumbling, id);

    static bool Contains(CharacterId[] arr, CharacterId id)
    {
        for (int i = 0; i < arr.Length; i++) if (arr[i] == id) return true;
        return false;
    }
}

/// <summary>Remote admin console command ("wasd on|off|reset|reload") sent from a replica; server allows only seat 0 or pza-admins.txt.</summary>
public sealed record PzaAdminCommand(string Key, string Args) : SimCommand
{
    public static void Write(BinaryWriter w, PzaAdminCommand c)
    {
        w.Write((byte)1);
        Wire.Text(w, c.Key);
        Wire.Text(w, c.Args);
    }

    public static PzaAdminCommand Read(BinaryReader r, long tick)
    {
        byte ver = r.ReadByte();
        if (ver != 1) throw new InvalidDataException($"PzaAdminCommand version {ver}");
        return new PzaAdminCommand(Wire.Text(r), Wire.Text(r)) { Tick = tick };
    }
}

/// <summary>Versioned binary codecs for all WASD commands and WasdView (pure: shared with PZAWASDControl.Net and offline tests).</summary>
public static class Wire
{
    /// <summary>2 (0.16.0-mp.1): climbing in the view, the climb command. 3 (0.16.0-mp.6): the flight and the glide's velocity in the view.
    /// Both ends need the same mod files anyway.</summary>
    public const byte Version = 3;
    public const int MaxText = 256;
    public const int MaxIds = 64;

    public static void Id(BinaryWriter w, CharacterId id) { w.Write(id.Slot); w.Write(id.Generation); }
    public static CharacterId Id(BinaryReader r) => new(r.ReadInt32(), r.ReadInt32());

    public static void Vec2(BinaryWriter w, Vector2 v) { w.Write(v.X); w.Write(v.Y); }
    public static Vector2 Vec2(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle());

    public static void Vec3(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    public static Vector3 Vec3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    public static void Text(BinaryWriter w, string? s)
    {
        s ??= "";
        if (s.Length > MaxText) s = s[..MaxText];
        w.Write(s);
    }

    public static string Text(BinaryReader r)
    {
        string s = r.ReadString();
        return s.Length > MaxText ? s[..MaxText] : s;
    }

    public static void Ids(BinaryWriter w, CharacterId[] ids)
    {
        int n = Math.Min(ids.Length, MaxIds);
        w.Write((ushort)n);
        for (int i = 0; i < n; i++) Id(w, ids[i]);
    }

    public static CharacterId[] Ids(BinaryReader r)
    {
        int n = Math.Min((int)r.ReadUInt16(), MaxIds);
        if (n == 0) return [];
        var arr = new CharacterId[n];
        for (int i = 0; i < n; i++) arr[i] = Id(r);
        return arr;
    }

    public static void WriteJump(BinaryWriter w, JumpCommand c)
    {
        Id(w, c.Id);
        w.Write((byte)c.Clip);
        w.Write(c.Quick);
        w.Write(c.Steered);
        w.Write(c.Land.HasValue);
        if (c.Land is { } land) Vec3(w, land);
    }

    public static JumpCommand ReadJump(BinaryReader r, long tick)
    {
        var id = Id(r);
        var clip = (JumpClip)r.ReadByte();
        bool quick = r.ReadBoolean();
        bool steered = r.ReadBoolean();
        Vector3? land = r.ReadBoolean() ? Vec3(r) : null;
        return new JumpCommand(id, clip, quick) { Tick = tick, Steered = steered, Land = land };
    }

    public static void WriteGlide(BinaryWriter w, GlideCommand c)
    {
        Id(w, c.Id);
        w.Write((byte)c.Ask);
        Vec2(w, c.Steer);
        w.Write(c.Lip);
        w.Write(c.Dive);
        w.Write(c.Steered);
    }

    public static GlideCommand ReadGlide(BinaryReader r, long tick)
    {
        var id = Id(r);
        var ask = (GlideAsk)r.ReadByte();
        var steer = Vec2(r);
        bool lip = r.ReadBoolean();
        bool dive = r.ReadBoolean();
        bool steered = r.ReadBoolean();
        return new GlideCommand(id, ask, steer, lip, dive) { Tick = tick, Steered = steered };
    }

    public static void WriteFlight(BinaryWriter w, FlightCommand c)
    {
        Id(w, c.Id);
        w.Write((byte)c.Ask);
        Vec3(w, c.Steer);
        w.Write(c.Boost);
        w.Write(c.Steered);
    }

    public static FlightCommand ReadFlight(BinaryReader r, long tick)
    {
        var id = Id(r);
        var ask = (FlightAsk)r.ReadByte();
        var steer = Vec3(r);
        bool boost = r.ReadBoolean();
        bool steered = r.ReadBoolean();
        return new FlightCommand(id, ask, steer, boost) { Tick = tick, Steered = steered };
    }

    public static void WriteTumble(BinaryWriter w, TumbleCommand c)
    {
        Id(w, c.Id);
        Vec3(w, c.Push);
        w.Write(c.Steered);
    }

    public static TumbleCommand ReadTumble(BinaryReader r, long tick)
    {
        var id = Id(r);
        var push = Vec3(r);
        bool steered = r.ReadBoolean();
        return new TumbleCommand(id, push) { Tick = tick, Steered = steered };
    }

    public static void WriteVehicleHands(BinaryWriter w, VehicleHandsCommand c) { w.Write(c.Vehicle); Vec3(w, c.Steer); }
    public static VehicleHandsCommand ReadVehicleHands(BinaryReader r, long tick) => new(r.ReadInt32(), Vec3(r)) { Tick = tick, Remote = true };

    public static void WriteWeaponPick(BinaryWriter w, WeaponPickCommand c) { Id(w, c.Id); w.Write((byte)c.Pick); }
    public static WeaponPickCommand ReadWeaponPick(BinaryReader r, long tick) => new(Id(r), (WeaponPick)r.ReadByte()) { Tick = tick };

    public static void WritePace(BinaryWriter w, SquadPaceCommand c) { Id(w, c.Id); w.Write(c.On); }
    public static SquadPaceCommand ReadPace(BinaryReader r, long tick) => new(Id(r), r.ReadBoolean()) { Tick = tick };
    public static void WriteStrafe(BinaryWriter w, StrafeCommand c) { Id(w, c.Id); w.Write(c.On); w.Write(c.Yaw); }
    public static StrafeCommand ReadStrafe(BinaryReader r, long tick) => new(Id(r), r.ReadBoolean(), r.ReadSingle()) { Tick = tick };

    public static void WriteTurn(BinaryWriter w, TurnCommand c) { Id(w, c.Id); w.Write(c.Yaw); }
    public static TurnCommand ReadTurn(BinaryReader r, long tick) => new(Id(r), r.ReadSingle()) { Tick = tick };

    public static void WriteBark(BinaryWriter w, BarkCommand c) { Id(w, c.Speaker); Text(w, c.Text); }
    public static BarkCommand ReadBark(BinaryReader r, long tick) => new(Id(r), Text(r)) { Tick = tick };

    public static void WriteClimb(BinaryWriter w, ClimbCommand c)
    {
        Id(w, c.Id);
        Vec2(w, c.Facing);
        w.Write(c.Steered);
        w.Write((byte)c.Else);
        w.Write(c.ElseQuick);
        w.Write(c.ElseLand.HasValue);
        if (c.ElseLand is { } land) Vec3(w, land);
    }

    /// <summary>What comes over the wire is always a joined game's ask.</summary>
    public static ClimbCommand ReadClimb(BinaryReader r, long tick)
    {
        var id = Id(r);
        var facing = Vec2(r);
        bool steered = r.ReadBoolean();
        var clip = (JumpClip)r.ReadByte();
        bool quick = r.ReadBoolean();
        Vector3? land = r.ReadBoolean() ? Vec3(r) : null;
        if (!Enum.IsDefined(clip)) clip = JumpClip.None;
        if (land is { } p && !ClimbRules.Finite(p)) (clip, land) = (JumpClip.None, null);
        return new ClimbCommand(id, facing) { Tick = tick, Steered = steered, Remote = true, Else = clip, ElseQuick = quick, ElseLand = land };
    }

    static void Climbs(BinaryWriter w, ClimbView[] all)
    {
        int n = Math.Min(all.Length, MaxIds);
        w.Write((ushort)n);
        for (int i = 0; i < n; i++)
        {
            var c = all[i];
            Id(w, c.Id);
            Vec3(w, c.Plan.From); Vec3(w, c.Plan.Edge); Vec2(w, c.Plan.Dir); w.Write(c.Plan.Top); Vec3(w, c.Plan.Land); w.Write(c.Plan.Over);
            w.Write(c.Time); w.Write(c.LetGoAt);
        }
    }

    static ClimbView[] Climbs(BinaryReader r)
    {
        int n = Math.Min((int)r.ReadUInt16(), MaxIds);
        if (n == 0) return [];
        var all = new ClimbView[n];
        for (int i = 0; i < n; i++)
            all[i] = new ClimbView(Id(r), new ClimbPlan(Vec3(r), Vec3(r), Vec2(r), r.ReadSingle(), Vec3(r), r.ReadBoolean()), r.ReadSingle(), r.ReadSingle());
        return all;
    }

    public static void WriteView(BinaryWriter w, WasdView v)
    {
        w.Write(Version);
        w.Write(v.WorldOff);
        w.Write(v.Refusals);
        Ids(w, v.Jumping);
        Ids(w, v.Gliding);
        Ids(w, v.Flying);
        Ids(w, v.Tumbling);
        Climbs(w, v.Climbing);
        w.Write(v.Flight.HasValue);
        if (v.Flight is { } f) { Vec3(w, f.At); Vec3(w, f.Velocity); w.Write(f.Yaw); w.Write(f.Pitch); w.Write(f.Roll); w.Write(f.Age); w.Write((byte)f.Mode); }
        w.Write(v.GlideVelocity.HasValue);
        if (v.GlideVelocity is { } g) Vec3(w, g);
    }

    static FlightState Flight(BinaryReader r) =>
        new(Vec3(r), Vec3(r), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), (FlightMode)r.ReadByte());

    public static WasdView ReadView(BinaryReader r)
    {
        byte ver = r.ReadByte();
        if (ver != Version) return WasdView.Empty;
        bool off = r.ReadBoolean();
        int refusals = r.ReadInt32();
        return new WasdView(off, refusals, Ids(r), Ids(r), Ids(r), Ids(r))
        {
            Climbing = Climbs(r),
            Flight = r.ReadBoolean() ? Flight(r) : null,
            GlideVelocity = r.ReadBoolean() ? Vec3(r) : null,
        };
    }
}

/// <summary>Loads PZAWASDControl.Net.dll on demand when Meitou exposes the networked mod API (0.27.1+ / 0.28.0+).</summary>
public static class NetLink
{
    /// <summary>True once PZAWASDControl.Net.dll has registered the commands and snapshot extra.</summary>
    public static bool Active { get; internal set; }

    public static string TryInit(ModContext context)
    {
        if (context.GetType().GetMethod("RegisterCommand") is null)
            return "multiplayer: this Meitou has no networked mod API; single player only";
        try
        {
            string dll = Path.Combine(context.Folder, "PZAWASDControl.Net.dll");
            if (!File.Exists(dll))
                return "multiplayer: PZAWASDControl.Net.dll not found beside the mod; single player only";
            return LoadAndRegister(context, dll);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return $"multiplayer: net shim failed ({e.GetType().Name}: {e.Message}); single player only";
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string LoadAndRegister(ModContext context, string dll)
    {
        var alc = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(typeof(WasdControlMod).Assembly)
                  ?? System.Runtime.Loader.AssemblyLoadContext.Default;
        var asm = alc.LoadFromAssemblyPath(dll);
        var hook = asm.GetType("PZA.WASDControl.Net.NetHook");
        var reg = hook?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static, [typeof(ModContext)]);
        if (reg is null) return "multiplayer: PZAWASDControl.Net.NetHook.Register not found; single player only";
        string msg = (string)(reg.Invoke(null, [context]) ?? "on");
        Active = true;
        return "multiplayer: " + msg;
    }
}
