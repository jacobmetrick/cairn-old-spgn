using System.Collections;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Quality;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// The net service of a co-op replay: the replaying game is the host of a lobby whose other players are the tape.
/// <para>
/// The game's own <c>NetReplayGameService</c> (<c>NetGameType.Replay</c>) is not used: in Replay mode
/// <c>ActionQueueSynchronizer.RequestEnqueue</c>, <c>RequestEnqueueHookAction</c> and
/// <c>RequestResumeActionAfterPlayerChoice</c> do nothing for anyone, the ready-to-begin-enemy-turn action is never
/// requested, and no handler receives a message, so every action, hook, resume and out-of-combat decision of every
/// player, the local one included, would have to be scripted. It was built for one combat (<c>CombatReplay</c>).
/// </para>
/// <para>
/// As a host, the local player plays through the same paths as a single-player replay, the game issues its own hook
/// actions, resumes and map moves, and each teammate's input reaches the game as the message the recording host
/// received from that teammate (<see cref="Deliver"/>): an action request, a resume or hook request, a player choice,
/// or a kind-13 message. Nothing is sent anywhere; <see cref="SendMessage{T}(T)"/> drops everything.
/// </para>
/// </summary>
internal sealed class ReplayHostService : INetGameService
{
    private readonly Dictionary<Type, List<Delegate>> _handlers = new();
    private bool _isLoading;

    public ReplayHostService(ulong netId) => NetId = netId;

    public ulong NetId { get; }
    public bool IsConnected => true;
    public bool IsGameLoading => _isLoading;
    public NetGameType Type => NetGameType.Host;
    public PlatformType Platform => PlatformType.None;
    public PeerVersionInfo LocalVersion { get; } = PeerVersionInfo.LocalDefault();

    // Never raised: a replay has no connection to lose.
    public event Action<NetErrorInfo>? Disconnected { add { } remove { } }

    public void SendMessage<T>(T message, ulong playerId) where T : INetMessage { }

    public void SendMessage<T>(T message) where T : INetMessage { }

    // A mod's own message types reach their handlers through a game NetMessageBus, as on a real host
    // (NetHostGameService), so a recorder watching NetMessageBus.SendMessageToAllHandlers sees them: the new world's
    // Cairn Recorder records a mod's message there, and in a dual-run re-record it saw none (D206P7HKQDH4).
    private readonly NetMessageBus _modBus = new(new PacketReader(), new PacketWriter());
    private static readonly Assembly GameAssembly = typeof(INetMessage).Assembly;

    public void RegisterMessageHandler<T>(MessageHandlerDelegate<T> handler) where T : INetMessage
    {
        if (!_handlers.TryGetValue(typeof(T), out var list)) _handlers[typeof(T)] = list = new List<Delegate>();
        list.Add(handler);
        if (typeof(T).Assembly != GameAssembly) _modBus.RegisterMessageHandler(handler);
    }

    public void UnregisterMessageHandler<T>(MessageHandlerDelegate<T> handler) where T : INetMessage
    {
        if (_handlers.TryGetValue(typeof(T), out var list)) list.Remove(handler);
        if (typeof(T).Assembly != GameAssembly) _modBus.UnregisterMessageHandler(handler);
    }

    /// <summary>
    /// Hands a teammate's message to every handler registered for its type, as the game's message bus does when a
    /// message arrives. Location-targeted messages go through <c>RunLocationTargetedMessageBuffer</c>, which holds
    /// them until the run reaches their location. A mod's own message type goes through a game <c>NetMessageBus</c>,
    /// as on a real host. Returns false when nothing handles the type.
    /// </summary>
    public bool Deliver(INetMessage message, ulong senderId)
    {
        if (!_handlers.TryGetValue(message.GetType(), out var list) || list.Count == 0) return false;
        if (message.GetType().Assembly != GameAssembly)
        {
            _modBus.SendMessageToAllHandlers(message, senderId);
            return true;
        }
        foreach (var handler in list.ToArray())
        {
            try { handler.DynamicInvoke(message, senderId); }
            catch (TargetInvocationException ex) when (ex.InnerException != null) { throw ex.InnerException; }
        }
        return true;
    }

    public void Update() { }

    public void Disconnect(NetError reason, bool now = false) { }

    public ConnectionStats? GetStatsForPeer(ulong peerId) => new ConnectionStats(peerId);

    public void SetGameLoading(bool isLoading) => _isLoading = isLoading;

    public void SetBufferMessages(bool bufferMessages) { }

    public string? GetRawLobbyIdentifier() => null;

    public static ReplayHostService? Current => RunManager.Instance.NetService as ReplayHostService;
}

/// <summary>Reads the game's queues for the teammate inputs that name an action or hook by its live ID.</summary>
internal static class CoopQueues
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly FieldInfo? QueuesField = typeof(ActionQueueSet).GetField("_actionQueues", Instance);
    private static readonly FieldInfo? HookActionsField = typeof(ActionQueueSynchronizer).GetField("_hookActions", Instance);

    /// <summary>Every action waiting in the game's per-player queues.</summary>
    public static IEnumerable<GameAction> QueuedActions()
    {
        if (QueuesField?.GetValue(RunManager.Instance.ActionQueueSet) is not IEnumerable queues) yield break;
        foreach (var queue in queues)
        {
            if (queue?.GetType().GetField("actions", Instance)?.GetValue(queue) is not IEnumerable actions) continue;
            foreach (var a in actions)
                if (a is GameAction action) yield return action;
        }
    }

    /// <summary>The player's action paused for their choice (the one a resume request names), or null.</summary>
    public static GameAction? PausedForChoice(ulong owner)
    {
        var running = RunManager.Instance.ActionExecutor.CurrentlyRunningAction;
        if (running is { State: GameActionState.GatheringPlayerChoice } && running.OwnerId == owner) return running;
        return QueuedActions().FirstOrDefault(a => a.OwnerId == owner && a.State == GameActionState.GatheringPlayerChoice);
    }

    /// <summary>Hook actions the game generated for this owner and is waiting for that player to request.</summary>
    public static IEnumerable<GenericHookGameAction> PendingHooks(ulong owner)
    {
        if (HookActionsField?.GetValue(RunManager.Instance.ActionQueueSynchronizer) is not IEnumerable hooks) yield break;
        foreach (var h in hooks)
            if (h is GenericHookGameAction hook && hook.OwnerId == owner) yield return hook;
    }
}

/// <summary>
/// Player names in a co-op replay. The replay's host is on no platform, so the game would show each player's net ID
/// as their name; on a run recorded on Steam that is the player's Steam ID. Every name shown goes through
/// <c>PlatformUtil.GetPlayerNameRaw</c> (the escaped <c>GetPlayerName</c> calls it), so a co-op replay shows
/// "Player N" by slot instead, the same labels as its log and overlay.
/// </summary>
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Platform.PlatformUtil), nameof(MegaCrit.Sts2.Core.Platform.PlatformUtil.GetPlayerNameRaw))]
internal static class ReplayPlayerNames
{
    [HarmonyPrefix]
    public static bool Prefix(ulong playerId, ref string __result)
    {
        if (ReplayHostService.Current == null || RunManager.Instance.DebugOnlyGetState() is not { } state) return true;
        int slot = state.Players.ToList().FindIndex(p => p.NetId == playerId);
        if (slot < 0) return true;
        __result = $"Player {slot + 1}";
        return false;
    }
}

/// <summary>
/// The game's <c>RunLobby.AbandonRun</c> casts the net service to the Steam host service to tell clients. In a co-op
/// replay there are no clients: abandon the way a client does when the host says so.
/// </summary>
[HarmonyPatch(typeof(RunLobby), nameof(RunLobby.AbandonRun))]
internal static class ReplayAbandon
{
    [HarmonyPrefix]
    public static bool Prefix()
    {
        if (ReplayHostService.Current == null) return true;
        ((IRunLobbyListener)RunManager.Instance).RunAbandoned();
        return false;
    }
}
