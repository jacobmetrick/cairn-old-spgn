using System.Collections;
using System.Reflection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// What a resume (save and quit, then Continue) resets in the recorded game that the replay, which never reloads, keeps.
/// The game loads its save and sets the run up again with new synchronizers (<c>RunManager.InitializeShared</c>), so
/// the run-wide ID counters a save does not hold start again at 0 (<see cref="Spgn.RunCounters"/>: next action, hook,
/// choice and reward set IDs), and every player's combat state is gone until the next fight (a loaded run has none).
/// All of them are in the state checksum (<c>NetFullCombatState</c>). Up to Playback 0.9.49 no checksum after a tape's
/// first resume was compared, because they differed from there on (0HMKWXD21573, GF3JAA623YPV: the first turn of the
/// fight after a resume).
/// <para>
/// Confirmed on v0.114.0 tapes (2026-12-05) by searching, at each differing checksum, the counter values that give the
/// recorded checksum: after a resume the recording had no action, hook or choice ID used, and a reward set ID only for
/// the rewards a combat-end save offers again (F93W0Y8BBTWQ #639). A choice the game settled itself (a gap in the choice
/// IDs) is not counted here although <see cref="Spgn.RunCounters.Before"/> places it at the echoed combat start: the
/// live game reserves that ID itself when it settles the choice (CBT4L75XT6UB #183, 753HAH1CM4TA #1797).
/// </para>
/// <para>
/// So at the first record the replay runs after each resume (past the resume's echoed boundaries and checksums), the
/// counters go back to a new synchronizer's (<see cref="Apply"/>), and outside a fight each player's combat state is
/// dropped. A resume into a fight does this earlier, when the live game sets that fight up (<see cref="OnCombatSetUp"/>):
/// the replay ran the decision that entered the room before the resume, and with it the fight's start.
/// </para>
/// </summary>
internal sealed class ResumeReload
{
    // Record indexes to reset at: the first record the replay runs after each resume.
    private readonly HashSet<int> _applyAt = new();
    // A resume into a fight: from the decision that led into the fight's room (record index) to that resume's apply
    // record. The live game sets the fight up while that decision runs, before the replay reaches the resume.
    private readonly Dictionary<int, int> _armAt = new();
    private int? _armed;

    private ResumeReload(ReplayScript script)
    {
        var steps = script.Steps;
        for (int i = 0; i < steps.Count; i++)
        {
            if (steps[i].Record is not SessionRecord || steps[i].Role is StepRole.Discarded) continue;
            // The save the game reloaded (ReplayScript.MarkSaveAndResume): the last room entry or combat end kept.
            int savePoint = -1;
            for (int k = i - 1; k >= 0 && steps[k].Record is not SessionRecord; k--)
                if (steps[k].Role is not StepRole.Discarded && steps[k].Record is BoundaryRecord { Type: BoundaryType.RoomEnter or BoundaryType.CombatEnd })
                {
                    savePoint = k;
                    break;
                }
            bool intoFight = false;
            int apply = -1;
            for (int j = i + 1; j < steps.Count; j++)
            {
                var s = steps[j];
                if (s.Role is StepRole.ResumeEcho && s.Record is BoundaryRecord { Type: BoundaryType.CombatStart }) intoFight = true;
                if (s.Role is StepRole.ResumeEcho or StepRole.Discarded || s.Record is ChecksumRecord or SessionRecord) continue;
                apply = s.Record.Index;
                break;
            }
            if (apply < 0) continue;
            _applyAt.Add(apply);
            if (!intoFight || savePoint < 0 || steps[savePoint].Record is not BoundaryRecord { Type: BoundaryType.RoomEnter }) continue;
            // The first of the map votes and moves that led into the room: in co-op the last player's vote already moves
            // the party and sets the fight up (0HMKWXD21573 #167, before the host's recorded move #168).
            int arm = -1;
            for (int k = savePoint - 1; k >= 0; k--)
            {
                var r = steps[k].Record;
                if (r is ActionRecord { TypeName: "NetVoteForMapCoordAction" or "NetMoveToMapCoordAction" }) { arm = r.Index; continue; }
                if (r is BoundaryRecord or ChecksumRecord || steps[k].Role is StepRole.Discarded) continue;
                break;
            }
            if (arm >= 0) _armAt[arm] = apply;
        }
    }

    /// <summary>Null for a tape the replay plays no resume of.</summary>
    public static ResumeReload? For(ReplayScript script) =>
        script.Steps.Any(s => s.Record is SessionRecord && s.Role is not StepRole.Discarded) ? new ResumeReload(script) : null;

    /// <summary>Before the step for record <paramref name="recordIndex"/> runs.</summary>
    public void BeforeRecord(int recordIndex, Action<string> log)
    {
        if (_armAt.Remove(recordIndex, out int apply)) _armed = apply;
        if (_applyAt.Remove(recordIndex)) Apply(recordIndex, log, settingUpFight: false);
    }

    /// <summary>
    /// The live game set a fight up (<c>CombatManager.CombatSetUp</c>, before the fight's start hooks and its first
    /// checksum). For a resume into that fight the reload set it up with new counters, so they are reset here.
    /// </summary>
    public void OnCombatSetUp(Action<string> log)
    {
        if (_armed is not { } apply) return;
        _armed = null;
        if (_applyAt.Remove(apply)) Apply(apply, log, settingUpFight: true);
    }

    private static void Apply(int recordIndex, Action<string> log, bool settingUpFight)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not RunState state) return;
        RunManager.Instance.ActionQueueSet.FastForwardNextActionId(0);
        RunManager.Instance.ActionQueueSynchronizer.FastForwardHookId(0);
        RunManager.Instance.PlayerChoiceSynchronizer.FastForwardChoiceIds(new List<uint>());
        string rewards = RestartRewardSets(RunManager.Instance.RewardsSetSynchronizer);
        // While a fight is set up CombatManager.IsInProgress is still false, but the fight has its combat state.
        bool inCombat = settingUpFight || CombatManager.Instance.IsInProgress;
        if (!inCombat)
            foreach (var player in state.Players) ClearCombatState(player);
        log($"#{recordIndex}: ID counters reset for the resume before it, as a reload leaves them (open reward sets {rewards})"
            + (inCombat ? "" : "; combat state cleared"));
    }

    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>
    /// A new <c>RewardsSetSynchronizer</c> per player: no finished set IDs, and the sets still open numbered from 0 (a
    /// combat-end save's reload offers its rewards again as set 0), the next ID after them. The finished IDs must go
    /// too: the synchronizer refuses to finish a set whose ID it has finished before ("is already finished"), and the
    /// rewards screen then never closes (F93W0Y8BBTWQ floor 18, 29NTCMDF6R1Q floor 36, 9LJM56441HVB floor 44, when
    /// only the next IDs were reset). Returns the open counts, for the log.
    /// </summary>
    private static string RestartRewardSets(RewardsSetSynchronizer sync)
    {
        if (sync.GetType().GetField("_rewardStates", Any)?.GetValue(sync) is not IList states) return "?";
        var counts = new List<int>();
        foreach (var playerState in states)
        {
            var t = playerState.GetType();
            (t.GetField("completedRewards", Any)?.GetValue(playerState) as IDictionary)?.Clear();
            int next = 0;
            if (t.GetField("rewardsStack", Any)?.GetValue(playerState) is IList stack)
                foreach (var open in stack)
                    if (open.GetType().GetField("set", Any)?.GetValue(open) is RewardsSet set) set.Id = next++;
            t.GetField("nextId", Any)?.SetValue(playerState, next);
            counts.Add(next);
        }
        return string.Join(",", counts);
    }

    private static readonly PropertyInfo? CombatStateProperty = typeof(Player).GetProperty(nameof(Player.PlayerCombatState), Any);

    private static void ClearCombatState(Player player)
    {
        if (player.PlayerCombatState == null) return;
        CombatStateProperty?.GetSetMethod(nonPublic: true)?.Invoke(player, new object?[] { null });
    }
}
