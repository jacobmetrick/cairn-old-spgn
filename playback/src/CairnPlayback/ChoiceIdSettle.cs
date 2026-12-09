using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// A replay started from a save sets the players' next choice IDs from the tape (<see cref="Spgn.RunCounters"/>), but a
/// choice the game settled by itself is not recorded, and when its neighbours are in different fights the tape doesn't
/// say on which side of the save it was made (<see cref="Spgn.RunCounters.ChoiceIdRange"/>). L865GRZWSP5A, step back
/// to floor 7 from the game's save at its start (#273): the count said 8, the game had 7 (ID 7 was a pick in floor 7's
/// fight), and every checksum after the load differed. The count is settled by the first recorded checksum instead: when
/// it differs, each other count the tape allows is tried, and the one with the recorded checksum is kept.
/// </summary>
internal static class ChoiceIdSettle
{
    // Per player slot: the range the tape allows. Null: nothing to settle.
    private static List<(int Slot, uint Low, uint High)>? _open;
    private static int _equal;

    /// <summary>After a save start's counters are set: arms the settle when the tape leaves a count open.</summary>
    public static void Arm(RunState state, Spgn.RunCounters counters, bool coop)
    {
        _open = null;
        _equal = 0;
        var open = new List<(int, uint, uint)>();
        foreach (var (owner, (low, high)) in counters.ChoiceIdRange)
        {
            int slot = 0;
            if (coop)
            {
                if (state.GetPlayer(owner) is not { } player) continue;
                slot = state.GetPlayerSlotIndex(player);
            }
            open.Add((slot, low, high));
        }
        if (open.Count > 0) _open = open;
    }

    public static void Disarm() => _open = null;

    /// <summary>A recorded checksum matched: after a few, the count is known to be right.</summary>
    public static void Equal()
    {
        if (_open != null && ++_equal >= 4) _open = null;
    }

    /// <summary>
    /// The first differing checksum after the start: tries the other counts the tape allows, and keeps the one whose
    /// checksum is the recorded one. Returns what it set, or null (the count put back as it was).
    /// </summary>
    public static string? TrySettle(uint recorded)
    {
        if (_open is not { } open) return null;
        _open = null;
        var sync = RunManager.Instance.PlayerChoiceSynchronizer;
        var before = sync.ChoiceIds.ToList();
        try
        {
            foreach (var (slot, low, high) in open)
            {
                if (slot >= before.Count) continue;
                for (uint id = low; id <= high; id++)
                {
                    if (id == before[slot]) continue;
                    var tried = before.ToList();
                    tried[slot] = id;
                    sync.FastForwardChoiceIds(tried);
                    if (UndoMeasure.Checksum() == recorded)
                        return $"player slot {slot}'s next choice ID set to {id} (the tape allows {low}..{high}; counted {before[slot]})";
                }
            }
        }
        catch (Exception)
        {
            // Nothing settled: the count goes back, and the difference is reported as usual.
        }
        sync.FastForwardChoiceIds(before);
        return null;
    }
}
