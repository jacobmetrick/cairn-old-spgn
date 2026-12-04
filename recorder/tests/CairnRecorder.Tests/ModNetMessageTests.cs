using System.Reflection;
using System.Runtime.CompilerServices;
using CairnRecorder;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Multiplayer.Quality;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>E1 keys 7 and 8: mods' own network messages, decided from the game's real <c>NetMessageBus</c>.</summary>
public class ModNetMessageTests
{
    private const ulong Mate = 76561190000000002;

    // A message type declared outside sts2.dll, as a mod's is (Downfall's PrismaticConfigMessage has this shape).
    private struct ModConfigMessage : INetMessage
    {
        public ulong Owner;
        public int Mode;
        public void Serialize(PacketWriter writer) { writer.WriteULong(Owner); writer.WriteInt(Mode); }
        public void Deserialize(PacketReader reader) { Owner = reader.ReadULong(); Mode = reader.ReadInt(); }
        public bool ShouldBroadcast => true;
        NetTransferMode INetMessage.Mode => NetTransferMode.Reliable;
        public LogLevel LogLevel => LogLevel.Debug;
        public bool ShouldBuffer => true;
    }

    private struct ModUnbufferedMessage : INetMessage
    {
        public void Serialize(PacketWriter writer) { }
        public void Deserialize(PacketReader reader) { }
        public bool ShouldBroadcast => false;
        public NetTransferMode Mode => NetTransferMode.Reliable;
        public LogLevel LogLevel => LogLevel.Debug;
        public bool ShouldBuffer => false;
    }

    private struct ModLocationMessage : INetMessage, IRunLocationTargetedMessage
    {
        public void Serialize(PacketWriter writer) { }
        public void Deserialize(PacketReader reader) { }
        public bool ShouldBroadcast => true;
        public NetTransferMode Mode => NetTransferMode.Reliable;
        public LogLevel LogLevel => LogLevel.Debug;
        public bool ShouldBuffer => false;
        public RunLocation Location => default;
    }

    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    /// <summary>
    /// The game's bus without its constructor: the game's <c>Logger</c> calls into Godot when first used, which crashes
    /// outside the game. Registering and unregistering handlers do not log; buffering is set on the field.
    /// </summary>
    private static NetMessageBus Bus()
    {
        var bus = (NetMessageBus)RuntimeHelpers.GetUninitializedObject(typeof(NetMessageBus));
        var handlers = typeof(NetMessageBus).GetField("_messageHandlers", Instance)!;
        handlers.SetValue(bus, Activator.CreateInstance(handlers.FieldType));
        return bus;
    }

    private static void SetBuffering(NetMessageBus bus, bool on) =>
        typeof(NetMessageBus).GetField("_isBufferingMessages", Instance)!.SetValue(bus, on);

    [Fact]
    public void TheBusFieldsAreFoundInThisBuild() => Assert.True(ModNetMessages.Available);

    [Fact]
    public void GameTypesAreLeftToTheRunLocationPatch()
    {
        var bus = Bus();
        bus.RegisterMessageHandler<RewardSelectedMessage>((_, _) => { });
        Assert.Equal(ModNetMessages.Verdict.GameType, ModNetMessages.Classify(bus, new RewardSelectedMessage()));
    }

    [Fact]
    public void AModMessageIsRecordedOnlyWhenTheBusHandsItToAHandler()
    {
        var bus = Bus();
        Assert.Equal(ModNetMessages.Verdict.NoHandler, ModNetMessages.Classify(bus, new ModConfigMessage()));
        MessageHandlerDelegate<ModConfigMessage> handler = (_, _) => { };
        bus.RegisterMessageHandler(handler);
        Assert.Equal(ModNetMessages.Verdict.Record, ModNetMessages.Classify(bus, new ModConfigMessage()));
        bus.UnregisterMessageHandler(handler);
        Assert.Equal(ModNetMessages.Verdict.NoHandler, ModNetMessages.Classify(bus, new ModConfigMessage()));
    }

    [Fact]
    public void ABufferedMessageIsDecidedWhenTheBusReleasesIt()
    {
        var bus = Bus();
        bus.RegisterMessageHandler<ModConfigMessage>((_, _) => { });
        bus.RegisterMessageHandler<ModUnbufferedMessage>((_, _) => { });
        SetBuffering(bus, true);
        Assert.Equal(ModNetMessages.Verdict.Buffered, ModNetMessages.Classify(bus, new ModConfigMessage()));
        // ShouldBuffer false: the bus hands it over at once even while buffering.
        Assert.Equal(ModNetMessages.Verdict.Record, ModNetMessages.Classify(bus, new ModUnbufferedMessage()));
        SetBuffering(bus, false);
        Assert.Equal(ModNetMessages.Verdict.Record, ModNetMessages.Classify(bus, new ModConfigMessage()));
    }

    [Fact]
    public void AModMessageRoutedThroughTheRunLocationBufferIsNotRecordedTwice()
    {
        // What RunLocationTargetedMessageBuffer.RegisterMessageHandler<T> puts on the bus: its own HandleMessage<T>.
        var buffer = RuntimeHelpers.GetUninitializedObject(typeof(RunLocationTargetedMessageBuffer));
        var method = typeof(RunLocationTargetedMessageBuffer).GetMethod("HandleMessage", Instance)!
            .MakeGenericMethod(typeof(ModLocationMessage));
        var handler = (MessageHandlerDelegate<ModLocationMessage>)Delegate.CreateDelegate(
            typeof(MessageHandlerDelegate<ModLocationMessage>), buffer, method);
        var bus = Bus();
        bus.RegisterMessageHandler(handler);
        Assert.Equal(ModNetMessages.Verdict.ViaRunLocationBuffer, ModNetMessages.Classify(bus, new ModLocationMessage()));
        // The same type registered on the bus directly is recorded here.
        var direct = Bus();
        direct.RegisterMessageHandler<ModLocationMessage>((_, _) => { });
        Assert.Equal(ModNetMessages.Verdict.Record, ModNetMessages.Classify(direct, new ModLocationMessage()));
    }

    [Fact]
    public void ModKeysRoundTripAndGameMessagesKeepTheirLayout()
    {
        static long[] Keys(CMap map) => map.Select(kv => kv.Key).ToArray();
        Assert.Equal(new long[] { 0, 1, 2, 3, 4, 5 }, Keys(TapeRecords.NetMessage(1, Mate, "X", new byte[] { 1 }, 4, deferred: false)));

        var writer = new PacketWriter();
        new ModConfigMessage { Owner = Mate, Mode = 2 }.Serialize(writer);
        var payload = writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
        var tape = SpgnTape.Parse(TapeBuilder.Build(
            TapeBuilder.Header(new PreambleInfo { Seed = "MODNET", Multiplayer = true }, new FinalizeInfo()),
            new List<byte[]>
            {
                CborEncoder.Encode(TapeRecords.NetMessage(1, Mate, nameof(ModConfigMessage), payload, 120, deferred: false, mod: "Downfall", beforeRun: true)),
                CborEncoder.Encode(TapeRecords.NetMessage(2, Mate, nameof(ModConfigMessage), payload, 120, deferred: false, mod: "")),
                CborEncoder.Encode(TapeRecords.NetMessage(3, Mate, nameof(RewardSelectedMessage), new byte[] { 0 }, 42, deferred: false)),
            }));
        Assert.True(tape.CrcValid);

        var first = Assert.IsType<NetMessageRecord>(tape.Records[0]);
        Assert.Equal(("Downfall", true), (first.Mod, first.BeforeRun));
        var reader = new PacketReader();
        reader.Reset(first.Payload);
        var received = new ModConfigMessage();
        received.Deserialize(reader);
        Assert.Equal((Mate, 2), (received.Owner, received.Mode));

        var second = Assert.IsType<NetMessageRecord>(tape.Records[1]);
        Assert.Equal(("", false), (second.Mod, second.BeforeRun));
        var game = Assert.IsType<NetMessageRecord>(tape.Records[2]);
        Assert.Null(game.Mod);
        Assert.False(game.Raw.Has(7) || game.Raw.Has(8));
    }
}
