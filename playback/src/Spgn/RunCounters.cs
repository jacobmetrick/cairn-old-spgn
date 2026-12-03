namespace Spgn;

/// <summary>
/// The game's run-wide ID counters a save does not hold, as they stood before a tape record: the next game action ID
/// (<c>ActionQueueSet</c>), the next hook action ID (<c>ActionQueueSynchronizer</c>) and each player's next reward set
/// ID (<c>RewardsSetSynchronizer</c>). All three are in the state checksum (<c>NetFullCombatState</c>:
/// <c>lastExecutedActionId</c>, <c>lastExecutedHookId</c>, <c>nextRewardIds</c>), so a replay started from a save
/// must set them as the recording had them, or every checksum after the load differs.
/// <para>
/// A tape with the game's IDs (spgn-recorder: <see cref="ActionRecord.GameActionId"/>, <see cref="AuxRecord.HookId"/>)
/// gives them directly. Otherwise they are counted from the records, as the game assigns them:
/// </para>
/// <list type="bullet">
/// <item>Action IDs: one per enqueued action (<c>ActionQueueSet.GetAndIncrementActionId</c>), so one per action record,
/// one per <c>hook_action</c> and one per <c>action_resumed</c> (a resume after a player choice takes a new ID).</item>
/// <item>Hook IDs: one per <c>hook_action</c>.</item>
/// <item>Reward set IDs: one per <c>RewardsSetSynchronizer.BeginRewardsSet</c>, per player. A set shows on a tape as
/// one or more reward claims in a room with no boundary or aux record between them (a combat's rewards, an event's
/// rewards), or as a treasure room's <c>treasure_relic</c>.</item>
/// </list>
/// Checked on N5WQALPVD6BR (Spirebird-format records, single player): the counts match the game's checksum dumps at
/// every one of 225 dumped checksums.
/// </summary>
public sealed record RunCounters(uint NextActionId, uint NextHookId, IReadOnlyDictionary<ulong, int> NextRewardIds)
{
    /// <summary>
    /// The counters before record <paramref name="recordIndex"/>. Reward sets are keyed by owner net ID; a claim with
    /// no owner (tapes without key 9) counts for owner 0, the single-player net ID's placeholder.
    /// </summary>
    public static RunCounters Before(SpgnTape tape, int recordIndex)
    {
        uint actions = 0, hooks = 0;
        long? maxActionId = null, maxHookId = null;
        var rewards = new Dictionary<ulong, int>();
        var open = new HashSet<ulong>();
        foreach (var r in tape.Records)
        {
            if (r.Index >= recordIndex) break;
            switch (r)
            {
                case ActionRecord a:
                    actions++;
                    if (a.GameActionId is { } id) maxActionId = Math.Max(maxActionId ?? id, id);
                    break;
                case AuxRecord aux:
                    open.Clear();
                    if (aux.AuxType is AuxRecord.HookAction)
                    {
                        actions++;
                        hooks++;
                        if (aux.HookId is { } h) maxHookId = Math.Max(maxHookId ?? h, h);
                    }
                    else if (aux.AuxType is AuxRecord.ActionResumed) actions++;
                    else if (aux.AuxType is AuxRecord.TreasureRelic) Add(rewards, aux.Owner);
                    if (aux.GameActionId is { } gid) maxActionId = Math.Max(maxActionId ?? gid, gid);
                    break;
                case RewardClaimRecord claim:
                    ulong owner = claim.Owner ?? 0;
                    if (open.Add(owner)) Add(rewards, owner);
                    break;
                case BoundaryRecord:
                    open.Clear();
                    break;
            }
        }
        if (maxActionId is { } ma) actions = Math.Max(actions, (uint)(ma + 1));
        if (maxHookId is { } mh) hooks = Math.Max(hooks, (uint)(mh + 1));
        return new RunCounters(actions, hooks, rewards);
    }

    private static void Add(Dictionary<ulong, int> rewards, ulong owner) =>
        rewards[owner] = rewards.TryGetValue(owner, out var n) ? n + 1 : 1;
}
