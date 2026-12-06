using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Playing on from a loaded fight state (docs/UNDO-VIA-SIMULATOR.md §8.11, step 4). The loader doesn't write
/// everything the game keeps (the turn's combat history, a power's internal data), so a replay that goes on from a
/// loaded state can part from the tape a few actions later. After a load, until the fight ends, a state checksum that
/// differs from the tape's is not reported as a divergence at once: the engine's state for the next fight decision is
/// written (<see cref="CombatLoader"/>, <see cref="EngineStates"/>) and the replay goes on from it. A difference still
/// open when the fight ends (no engine state left to write), or after <see cref="MaxHeals"/> writes, is reported as the
/// divergence it was.
/// </summary>
internal static class LoadGuard
{
    public const int MaxHeals = 8;

    private static ReplayController? _rc;
    private static int _fightEnd;
    private static (ReplayStep Step, string What)? _open;
    private static int _heals;
    private static string? _tape;
    private static CombatLoader.MoveTable? _moves;

    /// <summary>Writes this run made in the current guard, for the log and the measurements.</summary>
    public static int Heals => _heals;
    public static bool Armed => _rc != null;
    public static bool Pending => _open != null;

    /// <summary>After a load at <paramref name="at"/>: guard until the fight's end on the tape.</summary>
    public static void Arm(ReplayController rc, int at, CombatLoader.MoveTable moves)
    {
        if (rc.Script.Tape is not { } tape) return;
        _rc = rc;
        _tape = Path.GetFileName(rc.TapePath);
        _moves = moves;
        _open = null;
        _heals = 0;
        _fightEnd = tape.Records.FirstOrDefault(r => r.Index > at && r is BoundaryRecord { Type: BoundaryType.CombatEnd or BoundaryType.RoomEnter })?.Index ?? int.MaxValue;
    }

    /// <summary>From the checksum check: true when the difference is held for a write at the next decision.</summary>
    public static bool Absorb(ReplayController rc, ReplayStep step, string what)
    {
        if (_rc != rc || step.Record.Index >= _fightEnd) return false;
        if (_open == null) _open = (step, what);
        return true;
    }

    /// <summary>Before each step: past the fight's end, an open difference is reported and the guard ends.</summary>
    public static void BeforeStep(ReplayController rc, ReplayStep step)
    {
        if (_rc != rc || step.Record.Index < _fightEnd) return;
        End(rc, "the fight ended before the engine's state could be written");
    }

    private static void End(ReplayController rc, string why)
    {
        var open = _open;
        Measure("guard-end", open != null ? 0 : 1, _heals, why);
        _rc = null;
        _open = null;
        if (open is { } o) rc.Diverge(o.Step, "state checksum", o.What + $" (after a combat load; {why})", pause: false);
    }

    /// <summary>
    /// Before a fight action is issued, with the game idle: with a difference open, write the engine's state for this
    /// decision. Returns false when the guard gives up (the difference is then reported).
    /// </summary>
    public static async Task HealAsync(ReplayController rc, ReplayStep step)
    {
        if (_rc != rc || _open == null || rc.Script.Tape is not { } tape || !CombatManager.Instance.IsInProgress) return;
        int s = step.Record.Index;
        if (_heals >= MaxHeals) { End(rc, $"still differing after {MaxHeals} writes of the engine's state"); return; }
        if (EngineStates.Current?.State(s) is not { } row) return; // no state here: try at the next decision
        var counters = RunCounters.Before(tape, s);
        var loaded = CombatLoader.Load(row, counters, counters, _moves!, null, row);
        CombatLoader.RefreshScreen(loaded);
        for (int i = 0; i < 3; i++) await rc.NextFrameAsync();
        await rc.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
        _heals++;
        rc.Log.Line($"#{s} step {step.Number}: the state differed from the tape after the combat load ({_open.Value.What.Split(" the game's state")[0]}); the engine's state for this decision was written ({loaded.Ms:F1} ms" +
            (loaded.Gaps.Count > 0 ? $"; not written: {string.Join(", ", loaded.Gaps.Distinct())}" : "") + ").");
        Measure("heal", s, _open.Value.Step.Record.Index, $"{loaded.Ms:F1}", string.Join(";", loaded.Gaps.Distinct()));
        _open = null;
    }

    /// <summary>The replay ends: an open difference is reported.</summary>
    public static void ReplayEnded(ReplayController rc)
    {
        if (_rc == rc) End(rc, "the replay ended");
    }

    private static void Measure(string kind, params object?[] cols)
    {
        if (UndoMeasure.Enabled) UndoMeasure.Write(kind, new object?[] { _tape }.Concat(cols).ToArray());
    }
}
