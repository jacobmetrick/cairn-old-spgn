using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Timeline;
using MegaCrit.Sts2.Core.Unlocks;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// The unlocks each player of a replay starts with. Card offers (rewards, shops, Neow bundles) use the owning player's
/// own <c>Player.UnlockState</c>, and the run-wide <c>RunState.UnlockState</c> is the union of every player's, so each
/// player needs the unlocks they entered the recorded run with (spgn-spec core 4.5, Cairn extension E9).
/// <list type="number">
/// <item>Cairn tapes with E9 (header key 120): each player's own, exactly.</item>
/// <item>Other .spgn tapes: the run's merged unlocks from header keys 104–106, rebuilt as the complement of the locked
/// epochs and unseen encounters against this build. In single player that is the player's own state (number of runs
/// known only as zero or not); in co-op it is the union, given to every player, which can differ from a player who
/// had fewer unlocks (confirmed on ULVJWWA3VLAL: the Fool's Scroll Boxes bundle).</item>
/// <item>Spire Codex journals: the current profile's, as before.</item>
/// </list>
/// </summary>
internal static class RunUnlocks
{
    /// <summary>The unlocks of each player in <paramref name="netIds"/> (slot order), with a note on where they came from.</summary>
    public static List<UnlockState> For(ReplayScript script, IReadOnlyList<ulong> netIds, List<string> notes)
    {
        var profile = SaveManager.Instance.GenerateUnlockStateFromProgress();
        if (script.Tape is not { } tape)
        {
            notes.Add("Unlock state comes from your current profile, not from the time of recording (the recording does not store it). Card, relic and event pools can differ if you unlocked content since.");
            return netIds.Select(_ => profile).ToList();
        }

        var header = tape.Header;
        bool coop = netIds.Count > 1;
        UnlockState? merged = null;
        UnlockState Merged() => merged ??= FromMergedKeys(header, profile);
        var result = new List<UnlockState>();
        var missing = new List<int>();
        for (int slot = 0; slot < netIds.Count; slot++)
        {
            // A single-player tape's one entry is the player's, whatever net ID the recording game gave them.
            TapePlayerUnlocks? recorded = header.PlayerUnlocks.TryGetValue(netIds[slot], out var own) ? own
                : !coop && header.PlayerUnlocks.Count == 1 ? header.PlayerUnlocks.Values.First() : null;
            if (recorded != null) result.Add(FromRecorded(recorded));
            else
            {
                result.Add(Merged());
                missing.Add(slot + 1);
            }
        }

        if (missing.Count == 0)
            notes.Add(coop ? "Unlocks: each player's own, as the tape records them." : "Unlocks: the player's own, as the tape records them.");
        else if (!coop)
            notes.Add("Unlocks: rebuilt from the tape's merged unlock state (header keys 104-105), which in single player is the player's own"
                + (header.LockedEpochs.Count == 0 ? " (it lists no locked epochs: everything unlocked)" : "")
                + ". The number of runs is known only as zero or not.");
        else if (missing.Count == netIds.Count)
            notes.Add("Unlocks: the tape has only the run's merged unlocks, the union of every player's, so every player gets that union. "
                + "A player who had fewer unlocks in the recorded run can be offered different cards (the tape predates Cairn Recorder's per-player unlocks).");
        else
            notes.Add($"Unlocks: each player's own from the tape, except player {string.Join(", ", missing)}, who get the run's merged unlocks (not recorded for them).");
        return result;
    }

    private static UnlockState FromRecorded(TapePlayerUnlocks u) => UnlockState.FromSerializable(new SerializableUnlockState
    {
        UnlockedEpochs = u.UnlockedEpochs.ToList(),
        EncountersSeen = u.EncountersSeen.Select(ModelId.Deserialize).ToList(),
        NumberOfRuns = u.NumberOfRuns,
    });

    /// <summary>
    /// The merged unlocks of header keys 104-106: every epoch and encounter of this build that the tape does not list as
    /// locked or unseen. Content newer than the recording build counts as unlocked. Key 106 says only whether the
    /// number of runs was 0, so otherwise the profile's count (at least 1) stands in.
    /// </summary>
    private static UnlockState FromMergedKeys(TapeHeader header, UnlockState profile)
    {
        var locked = header.LockedEpochs.ToHashSet(StringComparer.Ordinal);
        var unseen = header.UnseenEncounters.ToHashSet(StringComparer.Ordinal);
        return UnlockState.FromSerializable(new SerializableUnlockState
        {
            UnlockedEpochs = EpochModel.AllEpochIds.Where(e => !locked.Contains(e)).ToList(),
            EncountersSeen = ModelDb.AllEncounters.Select(e => e.Id).Where(id => !unseen.Contains(id.ToString())).ToList(),
            NumberOfRuns = header.FirstRunProfile ? 0 : Math.Max(1, profile.NumberOfRuns),
        });
    }
}
