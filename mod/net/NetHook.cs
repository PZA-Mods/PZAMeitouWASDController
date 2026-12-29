// PZA's WASD & Controller Support for Meitou: multiplayer net shim. Author: PZA. Licence: GPLv3 or later.
// Registers all WASD commands + PzaAdminCommand with seat-ownership allow checks, plus the compact "wasd" snapshot extra.
using System.IO;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Network;
using PZA.WASDControl.Meitou;

namespace PZA.WASDControl.Net;

public static class NetHook
{
    public static string Register(ModContext ctx)
    {
        ctx.RegisterCommand("jump", Codec.Of<JumpCommand>(Wire.WriteJump, Wire.ReadJump), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("climb", Codec.Of<ClimbCommand>(Wire.WriteClimb, Wire.ReadClimb), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("glide", Codec.Of<GlideCommand>(Wire.WriteGlide, Wire.ReadGlide), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("flight", Codec.Of<FlightCommand>(Wire.WriteFlight, Wire.ReadFlight), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("tumble", Codec.Of<TumbleCommand>(Wire.WriteTumble, Wire.ReadTumble), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("vehicle_hands", Codec.Of<VehicleHandsCommand>(Wire.WriteVehicleHands, Wire.ReadVehicleHands), (w, c) => Drives(w, c, c.Vehicle));
        ctx.RegisterCommand("weapon_pick", Codec.Of<WeaponPickCommand>(Wire.WriteWeaponPick, Wire.ReadWeaponPick), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("squadpace", Codec.Of<SquadPaceCommand>(Wire.WritePace, Wire.ReadPace), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("strafe", Codec.Of<StrafeCommand>(Wire.WriteStrafe, Wire.ReadStrafe), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("turn", Codec.Of<TurnCommand>(Wire.WriteTurn, Wire.ReadTurn), (w, c) => Owns(w, c, c.Id));
        ctx.RegisterCommand("bark", Codec.Of<BarkCommand>(Wire.WriteBark, Wire.ReadBark), (w, c) => c.Text.Length <= Wire.MaxText && Owns(w, c, c.Speaker));
        ctx.RegisterCommand("admin", new AdminCodec(), AllowAdmin);
        ctx.RegisterSnapshotExtra("wasd", new ViewCodec());
        ctx.AddSystem("pza.wasd.net", _ => new ViewSource(), SystemAnchor.End);

        Admin.WhoOf = static (w, c) =>
        {
            try { return w.Players.SeatOf(c) is { Id: > 0 } s ? s.PlayerId ?? $"seat {s.Id} with no identity" : "server"; }
            catch { return "server"; }
        };
        Admin.Reply = static (w, c, text) => w.Post(c, text);
        return "on (11 WASD commands with seat checks, admin command, \"wasd\" snapshot extra)";
    }

    static bool Owns(World w, SimCommand c, CharacterId id)
    {
        try
        {
            if (w.Players.SeatOf(c) is not { } seat) return false;
            if (seat.Id == 0) return true;
            return seat.Faction is { } f
                && w.Characters.TryResolveNext(id, out int slot)
                && w.Characters.Cold(slot) is { } cold
                && cold.Faction == f.Index;
        }
        catch { return false; }
    }

    /// <summary>A steer is taken only from the player whose character sits at that vehicle's controls.</summary>
    static bool Drives(World w, SimCommand c, int vehicle)
    {
        try { return VehicleLink.DriverOf(w, vehicle) is { IsNone: false } driver && Owns(w, c, driver); }
        catch { return false; }
    }

    static bool AllowAdmin(World w, PzaAdminCommand c)
    {
        try
        {
            if (c.Key != Admin.Key || w.Players.SeatOf(c) is not { } seat) return false;
            return Admin.Allowed(w, c, seat.Id, seat.PlayerId, c.Args);
        }
        catch { return false; }
    }
}

sealed class ViewSource : ISnapshotSource
{
    public object Publish(World world) => Admin.Publish(world);
    public void Inputs(World world, IReadOnlyList<SimCommand> commands) { }
    public void Schedule(World world) { }
    public void Think(World world, Partition partition) { }
    public void Move(World world, Partition partition) { }
    public void BeforeAct(World world, Partition partition) { }
    public void Act(World world, Partition partition, EffectBuffer effects) { }
    public void Apply(World world, ref Effect effect) { }
    public void SlowWorld(World world) { }
}

sealed class ViewCodec : ISnapshotExtraCodec<WasdView>
{
    public void Write(BinaryWriter writer, WasdView value) => Wire.WriteView(writer, value);
    public WasdView Read(BinaryReader reader) => Wire.ReadView(reader);
}

sealed class AdminCodec : ICommandCodec<PzaAdminCommand>
{
    public void Write(BinaryWriter w, PzaAdminCommand c) => PzaAdminCommand.Write(w, c);
    public PzaAdminCommand Read(BinaryReader r, long tick) => PzaAdminCommand.Read(r, tick);
}

static class Codec
{
    sealed class Command<T>(Action<BinaryWriter, T> write, Func<BinaryReader, long, T> read) : ICommandCodec<T> where T : SimCommand
    {
        public void Write(BinaryWriter w, T c) { w.Write(Wire.Version); write(w, c); }
        public T Read(BinaryReader r, long tick)
        {
            byte v = r.ReadByte();
            if (v != Wire.Version) throw new InvalidDataException($"WASD command wire version {v}");
            return read(r, tick);
        }
    }

    public static ICommandCodec<T> Of<T>(Action<BinaryWriter, T> write, Func<BinaryReader, long, T> read) where T : SimCommand =>
        new Command<T>(write, read);
}
