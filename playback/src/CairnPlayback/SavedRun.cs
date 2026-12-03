using System.Reflection;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace CairnPlayback;

/// <summary>
/// <c>RunManager.SetUpSavedSingleplayer</c> (v0.114.0) without its two writes: the same private steps, with
/// <c>shouldSave: false</c> and no <c>SaveManager.IncrementNumReloads</c>, which rewrites the profile's run save. The
/// steps are, in the game's order: set <c>State</c>; <c>InitializeShared(service, new PeerInputSynchronizer(service),
/// shouldSave, dailyTime, startTime, runTime, winTime, numReloads)</c>; <c>InitializeRunLobby(service, state, players)</c>;
/// <c>InitializeSavedRun(save)</c>. <c>SetUpSavedMultiplayer</c> is the same with the lobby's service and players; a
/// co-op replay passes its <see cref="ReplayHostService"/> and every player of the state, and turns combat state sync
/// off as <c>RunManager.SetUpTest</c> does for a new co-op replay (there are no peers to sync with).
/// </summary>
internal static class SavedRun
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static MethodInfo Method(string name) =>
        typeof(RunManager).GetMethod(name, Private) ?? throw new MissingMethodException(nameof(RunManager), name);

    public static void SetUp(RunState state, SerializableRun save, INetGameService service, bool disableCombatStateSync)
    {
        var rm = RunManager.Instance;
        if (rm.DebugOnlyGetState() != null) throw new InvalidOperationException("A run is already set up.");
        var stateProperty = typeof(RunManager).GetProperty("State", Private | BindingFlags.Public)
            ?? throw new MissingMemberException(nameof(RunManager), "State");
        stateProperty.SetValue(rm, state);
        Method("InitializeShared").Invoke(rm, new object?[]
        {
            service, new PeerInputSynchronizer(service), false, save.DailyTime, save.StartTime, save.RunTime, save.WinTime, save.NumReloads,
        });
        var players = state.Players.Select(p => new RunLobbyPlayer { id = p.NetId, isModded = service.LocalVersion.IsModded() }).ToList();
        Method("InitializeRunLobby").Invoke(rm, new object?[] { service, state, players });
        if (disableCombatStateSync) rm.CombatStateSynchronizer.IsDisabled = true;
        Method("InitializeSavedRun").Invoke(rm, new object?[] { save });
    }
}
