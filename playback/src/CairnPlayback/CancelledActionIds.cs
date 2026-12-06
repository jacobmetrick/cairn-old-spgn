using HarmonyLib;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// The action IDs the recording's game gave to actions it cancelled before they ran (spgn-spec Cairn E18, aux
/// <c>action_cancelled</c>), which the replay's game must skip as well.
/// <para>
/// <c>ActionQueueSet.EnqueueWithoutSynchronizing</c> takes the next action ID (<c>GetAndIncrementActionId</c>) before it
/// decides whether to cancel the action: a card play while a choice cancels card plays, a player's action after the end
/// of their turn, a combat action after the combat's end. It also cancels queued actions later (<c>CombatEnded</c>,
/// <c>StartCancellingAllPlayerDrivenCombatActions</c>). A cancelled action never runs, so no action record holds its ID,
/// but the counter moved, and every state checksum holds it (<c>NetFullCombatState.lastExecutedActionId</c>). The replay
/// issues an action only once the game is idle, so it cancels none of these itself, and without this its action IDs
/// run low from the cancellation on (confirmed in the decompiled v0.111.0, v0.113.1 and v0.114.0 code; seen on
/// Spirebird tape LND1ENVLW35P, whose format has no such record: 57 checksums at floor 46 differ only in that field).
/// </para>
/// <para>
/// So whenever the replay's game is about to hand out an ID the recording's game gave to a cancelled action, it hands out
/// the next one instead. IDs start again at 0 after a resume (<see cref="ResumeReload"/>), so the IDs are kept per tape
/// session. They are never dropped once passed: a rewind (combat load) can take the counter back.
/// </para>
/// </summary>
internal static class CancelledActionIds
{
    // Per session: the index of its first record and its cancelled IDs.
    private static List<(int From, HashSet<uint> Ids)>? _sessions;
    private static HashSet<uint>? _current;
    private static Action<string>? _log;

    /// <summary>The replay starts at record <paramref name="firstRecord"/>. Returns how many cancelled IDs the tape has.</summary>
    public static int Begin(SpgnTape? tape, int firstRecord, Action<string> log)
    {
        End();
        if (tape == null) return 0;
        var sessions = new List<(int From, HashSet<uint> Ids)> { (0, new HashSet<uint>()) };
        int count = 0;
        foreach (var r in tape.Records)
        {
            if (r is SessionRecord) sessions.Add((r.Index + 1, new HashSet<uint>()));
            else if (r is AuxRecord { AuxType: AuxRecord.ActionCancelled, GameActionId: { } id } && id >= 0 && id <= uint.MaxValue)
            {
                sessions[^1].Ids.Add((uint)id);
                count++;
            }
        }
        if (count == 0) return 0;
        _sessions = sessions;
        _log = log;
        EnterSessionOf(firstRecord);
        return count;
    }

    /// <summary>The game's action IDs now count as in the session of record <paramref name="recordIndex"/>.</summary>
    public static void EnterSessionOf(int recordIndex)
    {
        if (_sessions == null) return;
        _current = null;
        foreach (var (from, ids) in _sessions)
            if (from <= recordIndex) _current = ids;
    }

    public static void End()
    {
        _sessions = null;
        _current = null;
        _log = null;
    }

    private static readonly AccessTools.FieldRef<ActionQueueSet, uint> NextId =
        AccessTools.FieldRefAccess<ActionQueueSet, uint>("_nextId");

    /// <summary>Before the game hands out an action ID: past any the recording's game gave to a cancelled action.</summary>
    internal static void SkipCancelled(ActionQueueSet queues)
    {
        if (_current is not { Count: > 0 }) return;
        ref uint next = ref NextId(queues);
        next = Skip(next);
    }

    /// <summary>The first action ID from <paramref name="next"/> on that the recording's game did not give a cancelled action.</summary>
    internal static uint Skip(uint next)
    {
        if (_current is not { Count: > 0 } ids) return next;
        while (ids.Contains(next))
        {
            _log?.Invoke($"Action ID {next} skipped: the recording's game gave it to an action it cancelled (action_cancelled)");
            next++;
        }
        return next;
    }
}

/// <summary>
/// Both callers of <c>ActionQueueSet.GetAndIncrementActionId</c> (v0.111.0 to v0.114.0), patched rather than that small
/// private method, which the JIT may inline into them.
/// </summary>
[HarmonyPatch(typeof(ActionQueueSet), nameof(ActionQueueSet.EnqueueWithoutSynchronizing))]
internal static class SkipCancelledActionIdsOnEnqueue
{
    [HarmonyPrefix]
    public static void Prefix(ActionQueueSet __instance) => CancelledActionIds.SkipCancelled(__instance);
}

[HarmonyPatch(typeof(ActionQueueSet), nameof(ActionQueueSet.ResumeActionWithoutSynchronizing))]
internal static class SkipCancelledActionIdsOnResume
{
    [HarmonyPrefix]
    public static void Prefix(ActionQueueSet __instance) => CancelledActionIds.SkipCancelled(__instance);
}
