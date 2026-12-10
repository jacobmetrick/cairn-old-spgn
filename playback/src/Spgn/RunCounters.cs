namespace Spgn;

/// <summary>
/// The game's run-wide ID counters a save does not hold, as they stood before a tape record: the next game action ID
/// (<c>ActionQueueSet</c>), the next hook action ID (<c>ActionQueueSynchronizer</c>), each player's next reward set
/// ID (<c>RewardsSetSynchronizer</c>) and each player's next choice ID (<c>PlayerChoiceSynchronizer</c>). All four are
/// in the state checksum (<c>NetFullCombatState</c>: <c>lastExecutedActionId</c>, <c>lastExecutedHookId</c>,
/// <c>nextRewardIds</c>, <c>nextChoiceIds</c>), so a replay started from a save must set them as the recording had
/// them, or every checksum after the load differs.
/// <para>
/// A resumed session starts them all again at 0: the game makes new synchronizers whenever it sets up a run
/// (<c>RunManager.InitializeShared</c>, v0.114.0 <c>Runs/RunManager.cs</c>), a loaded save included. So they are
/// counted from the last <see cref="SessionRecord"/> before the record (ER0ZY92QYFGU, resumed at record 1021, started
/// from a save at record 1228).
/// </para>
/// <para>
/// A tape with the game's IDs (spgn-recorder: <see cref="ActionRecord.GameActionId"/>, <see cref="AuxRecord.HookId"/>)
/// gives them directly: the next ID is one past the highest named, where an <c>action_resumed</c> names the resumed
/// action's old ID and stands for one more, its new ID (L865GRZWSP5A: the resume at #817 names 215 and took 216, so
/// the next ID before #823 is 217, not 216). Otherwise they are counted from the records, as the game assigns them:
/// </para>
/// <list type="bullet">
/// <item>Action IDs: one per enqueued action (<c>ActionQueueSet.GetAndIncrementActionId</c>), so one per action record
/// and one per <c>hook_action</c>; and one per resume after a player choice made inside an action
/// (<c>ActionQueueSet.ResumeActionWithoutSynchronizing</c>, through <c>GameActionPlayerChoiceContext</c>). A tape with
/// <c>action_resumed</c> records names those resumes. One without them (Spirebird, older spgn-recorder tapes) gets one
/// per choice made in combat: a card play's or a potion's pick, a turn-start hook's pick. Choices outside combat
/// (events, rewards, rest sites) are made outside any action and take none.</item>
/// <item>Choice IDs: one past the highest recorded. The game also reserves an ID for a choice it settles by itself
/// (<c>CardSelectCmd.FromHand</c> with no more cards than must be picked), which no tape records: a gap in the IDs. Such
/// a choice is made inside a card play, so a gap is placed in the combat between its neighbours (the one open at the
/// earlier choice, else the first that starts before the later one) and takes an action ID too; with no combat
/// between them it is placed right after the earlier choice.</item>
/// <item>Hook IDs: one per <c>hook_action</c>.</item>
/// <item>Reward set IDs: one per <c>RewardsSetSynchronizer.BeginRewardsSet</c>, per player. A set shows on a tape as
/// one or more reward claims in a room with no boundary or aux record between them (a combat's rewards, an event's
/// rewards), as a treasure room's first <c>treasure_relic</c> for that player, or as a rest site's HEAL: a chest's set
/// comes from <c>TreasureRoom.DoExtraRewardsIfNeeded</c> (<c>RewardsCmd.GenerateForRoomEnd</c>), once per player and
/// room, and a Blitz chest's second pick round (<c>TreasureRoomRelicSynchronizer</c>'s rounds) only repeats the vote
/// (BHZSEBQ0SHYG: two <c>treasure_relic</c> records, one ID). A rest site's HEAL: <c>HealRestSiteOption</c> offers the
/// rewards its relics add (<c>RewardsCmd.OfferCustom</c>), and <c>RewardsSet.Offer</c> begins the set before it
/// returns on an empty one, so every heal takes an ID (29DK4U7SKR7L floor 32).</item>
/// </list>
/// Checked against the game's checksum dumps of full in-game replays (v0.114.0): N5WQALPVD6BR (225 dumps),
/// 29DK4U7SKR7L (436 action IDs) and ER0ZY92QYFGU (909), every one equal outside the stretch between a game-settled
/// choice and the next recorded one, where the gap's exact place is not known.
/// </summary>
public sealed record RunCounters(uint NextActionId, uint NextHookId, IReadOnlyDictionary<ulong, int> NextRewardIds,
    IReadOnlyDictionary<ulong, uint> NextChoiceIds)
{
    /// <summary>
    /// Each owner's next choice ID where the tape leaves it open (<see cref="NextChoiceIds"/> is the placement's): the
    /// lowest and highest counts it allows. A choice the game settled by itself between two recorded ones with a combat
    /// start or end between them may have been made on either side (L865GRZWSP5A: ID 7, between #242 in floor 6's
    /// fight and #304 in floor 7's; the placement put it in floor 6, the game made it in floor 7, after the save at
    /// #273). Only owners with such a gap around the record are listed; a replay started from a save settles the count
    /// with the first recorded checksum (<c>ChoiceIdSettle</c> in Cairn Playback).
    /// </summary>
    public IReadOnlyDictionary<ulong, (uint Low, uint High)> ChoiceIdRange { get; init; } = new Dictionary<ulong, (uint, uint)>();

    /// <summary>
    /// The counters before record <paramref name="recordIndex"/>. Reward sets and choices are keyed by owner net ID; a
    /// record with no owner (tapes without key 9) counts for owner 0, the single-player net ID's placeholder.
    /// </summary>
    public static RunCounters Before(SpgnTape tape, int recordIndex)
    {
        var records = tape.Records;
        // The session the record is in: from the last resume before it to the next one.
        int from = 0, to = records.Count;
        for (int i = 0; i < records.Count; i++)
        {
            if (records[i] is not SessionRecord) continue;
            if (records[i].Index < recordIndex) from = i + 1;
            else { to = i; break; }
        }
        bool resumesRecorded = records.Any(r => r is AuxRecord { AuxType: AuxRecord.ActionResumed });

        uint actions = 0, hooks = 0;
        long? maxActionId = null, maxHookId = null;
        var rewards = new Dictionary<ulong, int>();
        var choices = new Dictionary<ulong, uint>();
        var open = new HashSet<ulong>();
        var chests = new HashSet<ulong>();
        foreach (var (at, owner, id, inCombat) in ChoiceIds(records, from, to))
        {
            if (at >= recordIndex) continue;
            choices[owner] = Math.Max(choices.GetValueOrDefault(owner), id + 1);
            if (inCombat && !resumesRecorded) actions++;
        }
        for (int i = from; i < to; i++)
        {
            var r = records[i];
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
                    // One set per player and chest, however many pick rounds it has.
                    else if (aux.AuxType is AuxRecord.TreasureRelic && chests.Add(aux.Owner)) Add(rewards, aux.Owner);
                    // A rest-site heal offers its relics' rewards as a set, an empty one too.
                    else if (aux is { AuxType: AuxRecord.RestOption, DataText: "HEAL" }) Add(rewards, aux.Owner);
                    if (aux.GameActionId is { } gid)
                    {
                        maxActionId = Math.Max(maxActionId ?? gid, gid);
                        // A resume names the action's old ID, but takes a new one, past every ID handed out before it
                        // (ResumeActionWithoutSynchronizing: GetAndIncrementActionId).
                        if (aux.AuxType is AuxRecord.ActionResumed) maxActionId++;
                    }
                    break;
                case RewardClaimRecord claim:
                    ulong owner = claim.Owner ?? 0;
                    if (open.Add(owner)) Add(rewards, owner);
                    break;
                case BoundaryRecord:
                    open.Clear();
                    chests.Clear();
                    break;
            }
        }
        if (maxActionId is { } ma) actions = Math.Max(actions, (uint)(ma + 1));
        if (maxHookId is { } mh) hooks = Math.Max(hooks, (uint)(mh + 1));
        return new RunCounters(actions, hooks, rewards, choices) { ChoiceIdRange = UncertainChoiceIds(records, from, to, recordIndex, choices) };
    }

    /// <summary>
    /// The range of each owner's next choice ID before <paramref name="recordIndex"/> when a gap in the recorded IDs
    /// (choices the game settled by itself) lies between a recorded choice before the record and one at or after it,
    /// with a combat start or end between the two: the gap's IDs may all have been reserved before the record, or none.
    /// </summary>
    private static Dictionary<ulong, (uint Low, uint High)> UncertainChoiceIds(IReadOnlyList<TapeRecord> records, int from, int to,
        int recordIndex, IReadOnlyDictionary<ulong, uint> placed)
    {
        var range = new Dictionary<ulong, (uint, uint)>();
        var last = new Dictionary<ulong, (int Pos, long Id)>();
        for (int i = from; i < to; i++)
        {
            if (records[i] is not ChoiceRecord c) continue;
            var (prevPos, prevId) = last.TryGetValue(c.Owner, out var p) ? p : (from - 1, -1L);
            last[c.Owner] = (i, Math.Max(prevId, c.ChoiceId));
            int prevIndex = prevPos >= from ? records[prevPos].Index : int.MinValue;
            if (c.ChoiceId <= prevId + 1 || prevIndex >= recordIndex || c.Index < recordIndex) continue;
            bool boundary = false;
            for (int j = prevPos + 1; j < i; j++)
                if (records[j] is BoundaryRecord { Type: BoundaryType.CombatStart or BoundaryType.CombatEnd }) { boundary = true; break; }
            if (!boundary) continue;
            uint low = (uint)(prevId + 1), high = c.ChoiceId, now = placed.GetValueOrDefault(c.Owner, low);
            if (low < high && now >= low && now <= high) range[c.Owner] = (low, high);
        }
        return range;
    }

    /// <summary>
    /// Every choice ID the game reserved in records [<paramref name="from"/>, <paramref name="to"/>) of one session,
    /// recorded or a gap, with the record index it is placed at and whether it was made in combat.
    /// </summary>
    private static IEnumerable<(int At, ulong Owner, uint Id, bool InCombat)> ChoiceIds(IReadOnlyList<TapeRecord> records, int from, int to)
    {
        // combatAt[i - from]: a combat is open at record i (from its CombatStart to before its CombatEnd).
        var combatAt = new bool[to - from];
        bool combat = false;
        for (int i = from; i < to; i++)
        {
            if (records[i] is BoundaryRecord { Type: BoundaryType.CombatStart }) combat = true;
            else if (records[i] is BoundaryRecord { Type: BoundaryType.CombatEnd }) combat = false;
            combatAt[i - from] = combat;
        }
        var last = new Dictionary<ulong, (int Pos, long Id)>();
        for (int i = from; i < to; i++)
        {
            if (records[i] is not ChoiceRecord c) continue;
            var (prevPos, prevId) = last.TryGetValue(c.Owner, out var p) ? p : (from - 1, -1L);
            for (long g = prevId + 1; g < c.ChoiceId; g++)
            {
                int place = Math.Min(prevPos + 1, i);
                bool inCombat = prevPos >= from && combatAt[prevPos - from];
                if (!inCombat)
                    for (int j = prevPos + 1; j < i; j++)
                        if (records[j] is BoundaryRecord { Type: BoundaryType.CombatStart }) { place = j; inCombat = true; break; }
                yield return (records[place].Index, c.Owner, (uint)g, inCombat);
            }
            yield return (c.Index, c.Owner, c.ChoiceId, combatAt[i - from]);
            last[c.Owner] = (i, Math.Max(prevId, c.ChoiceId));
        }
    }

    private static void Add(Dictionary<ulong, int> rewards, ulong owner) =>
        rewards[owner] = rewards.TryGetValue(owner, out var n) ? n + 1 : 1;
}
