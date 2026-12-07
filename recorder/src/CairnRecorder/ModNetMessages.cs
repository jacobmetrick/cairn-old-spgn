using System.Collections;
using System.Reflection;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;

namespace CairnRecorder;

/// <summary>
/// E1 keys 7 and 8: a teammate's message of a type a mod declares. Such a message passes the game's
/// <c>NetMessageBus.SendMessageToAllHandlers</c> like any other but reaches <c>RunLocationTargetedMessageBuffer</c>
/// (E1's first source) only if the mod registered it there. This decides, from the bus's own state, whether the bus
/// hands the message to handlers now and whether the run-location patch already records it. Only game types are used,
/// so it is tested outside the game.
/// </summary>
internal static class ModNetMessages
{
    internal enum Verdict
    {
        /// <summary>Record it: a mod's type, handed to handlers now, none of them a run-location buffer's.</summary>
        Record,
        /// <summary>A type in <c>sts2.dll</c>; E1's run-location patch covers the game's own messages.</summary>
        GameType,
        /// <summary>The bus puts it aside while it buffers; it passes again on release and is decided then.</summary>
        Buffered,
        /// <summary>No handler is registered: the game logs and drops it.</summary>
        NoHandler,
        /// <summary>A run-location buffer handles it; E1's run-location patch records it there.</summary>
        ViaRunLocationBuffer,
        /// <summary>The bus's private state could not be read (a changed game build); nothing is recorded.</summary>
        Unknown,
    }

    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly FieldInfo? BufferingField = typeof(NetMessageBus).GetField("_isBufferingMessages", Instance);
    private static readonly FieldInfo? HandlersField = typeof(NetMessageBus).GetField("_messageHandlers", Instance);
    private static readonly Assembly GameAssembly = typeof(INetMessage).Assembly;

    /// <summary>True when the bus's private fields this needs exist in the running build.</summary>
    internal static bool Available => BufferingField != null && HandlersField != null;

    internal static bool IsModType(Type type) => type.Assembly != GameAssembly;

    internal static Verdict Classify(NetMessageBus bus, INetMessage message)
    {
        var type = message.GetType();
        if (!IsModType(type)) return Verdict.GameType;
        if (!Available) return Verdict.Unknown;
        if (message.ShouldBuffer && BufferingField!.GetValue(bus) is true) return Verdict.Buffered;
        if (HandlersField!.GetValue(bus) is not IDictionary handlers) return Verdict.Unknown;
        if (!handlers.Contains(type) || handlers[type] is not IList list || list.Count == 0) return Verdict.NoHandler;
        foreach (var pair in list)
        {
            if (pair == null) continue;
            var original = pair.GetType().GetField("originalHandler", Instance)?.GetValue(pair) as Delegate;
            if (original?.Target is RunLocationTargetedMessageBuffer) return Verdict.ViaRunLocationBuffer;
        }
        return Verdict.Record;
    }

    private static readonly Dictionary<Type, string> Owners = new();

    /// <summary>
    /// The manifest ID of the mod that declares <paramref name="type"/>: the game's <c>AssemblyInfo.ModForType</c>,
    /// else the loaded mod whose registered assemblies include the type's. <c>""</c> when no loaded mod owns it.
    /// </summary>
    internal static string OwnerOf(Type type)
    {
        lock (Owners)
        {
            if (Owners.TryGetValue(type, out var cached)) return cached;
            string? id = null;
            try { id = AssemblyInfo.ModForType(type, out _)?.manifest?.id; }
            catch { /* not known to the game's map */ }
            if (string.IsNullOrEmpty(id))
            {
                try
                {
                    id = ModManager.GetLoadedMods()
                        .FirstOrDefault(m => m.assemblies != null && m.assemblies.Contains(type.Assembly))?.manifest?.id;
                }
                catch { /* outside the game */ }
            }
            return Owners[type] = id ?? "";
        }
    }
}
