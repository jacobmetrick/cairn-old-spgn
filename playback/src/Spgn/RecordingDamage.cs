using Spgn.Codex;

namespace Spgn;

/// <summary>One failure the recorder wrote down in its own recording.</summary>
/// <param name="Position">The record index on a tape, or the line number in a Spire Codex journal.</param>
/// <param name="Floor">The floor, when the recording says: the last boundary's on a tape, the row's own in a journal.</param>
/// <param name="Message">The recorder's message, on one line.</param>
public sealed record RecordingFault(int Position, int? Floor, string Message);

/// <summary>
/// What a recording says about its own damage. A .spgn tape has the integrity flags (header key 9: key 5 faults,
/// key 6 incomplete) and Fault records (kind 6), from Spirebird and Cairn alike. A Spire Codex journal has no
/// incomplete flag; its <c>hook_error</c> and <c>hook_lost</c> rows say that rows may be missing.
/// A damaged recording can still replay; a divergence on it may be the recording's fault, not the replayer's.
/// </summary>
public sealed class RecordingDamage
{
    private RecordingDamage(bool journal, bool incomplete, int faultCount, IReadOnlyList<RecordingFault> faults)
    {
        IsJournal = journal;
        Incomplete = incomplete;
        FaultCount = faultCount;
        Faults = faults;
    }

    /// <summary>True when positions are journal line numbers, false when they are tape record indexes.</summary>
    public bool IsJournal { get; }
    /// <summary>The tape's integrity key 6. Always false for a journal, which has no such flag.</summary>
    public bool Incomplete { get; }
    /// <summary>The larger of the header's fault count and the faults found in the body.</summary>
    public int FaultCount { get; }
    public IReadOnlyList<RecordingFault> Faults { get; }

    /// <summary>The damage of a recording as <see cref="Recording.Load"/> returns it, or null when it reports none.</summary>
    public static RecordingDamage? Of(CodexJournal? journal, SpgnTape? tape) =>
        tape != null ? Of(tape) : journal != null ? Of(journal) : null;

    public static RecordingDamage? Of(SpgnTape tape)
    {
        // A co-op journal translated into a tape: its rows say what was damaged.
        if (tape.Journal is { } journal) return Of(journal);
        var faults = new List<RecordingFault>();
        int? floor = null;
        foreach (var record in tape.Records)
        {
            if (record is BoundaryRecord { TotalFloor: { } at }) floor = at;
            else if (record is FaultRecord fault) faults.Add(new RecordingFault(fault.Index, floor, OneLine(fault.Message)));
        }
        var header = tape.Header;
        int count = Math.Max(header.Faults, faults.Count);
        return header.Incomplete || count > 0 ? new RecordingDamage(false, header.Incomplete, count, faults) : null;
    }

    public static RecordingDamage? Of(CodexJournal journal)
    {
        var faults = new List<RecordingFault>();
        foreach (var line in journal.Lines)
        {
            string? message = line.Type switch
            {
                "hook_error" => $"hook error in {line.Str("hook")}: {line.Str("error")}: {line.Str("message")}",
                "hook_lost" => $"hook lost: {line.Str("method")} ({line.Str("hook")})",
                _ => null,
            };
            if (message != null) faults.Add(new RecordingFault(line.Number, line.Int("floor"), OneLine(message)));
        }
        return faults.Count > 0 ? new RecordingDamage(true, false, faults.Count, faults) : null;
    }

    /// <summary>The fault closest to a position (the earlier of two as close), or null when none is written down.</summary>
    public RecordingFault? Nearest(int position) =>
        Faults.OrderBy(f => Math.Abs((long)f.Position - position)).ThenBy(f => f.Position).FirstOrDefault();

    public string Describe(RecordingFault fault) =>
        (IsJournal ? $"line {fault.Position}" : $"record #{fault.Position}") + (fault.Floor is { } f ? $", floor {f}" : "");

    private string What => IsJournal ? "the journal reports recorder errors"
        : Incomplete ? "the recording was flagged incomplete" : "the recording has recorder faults";

    /// <summary>One line, without tabs: for the check's result file and the log.</summary>
    public string Summary => $"{What}; {FaultCount} fault(s)"
        + (Faults.Count > 0 ? $"; first at {Describe(Faults[0])}: {Shorten(Faults[0].Message, 120)}" : "");

    /// <summary>The warning shown before and during a replay: a headline and up to <paramref name="max"/> different messages.</summary>
    public string Warning(int max = 2)
    {
        string text = $"Warning: {What}. You can still replay it, but a divergence may come from the recording.";
        var messages = Faults.Select(f => f.Message).Where(m => m.Length > 0).Distinct().ToList();
        foreach (string m in messages.Take(max)) text += "\n• " + Shorten(m, 90);
        if (messages.Count > max) text += $"\n(+{messages.Count - max} more, see the replay log)";
        return text;
    }

    /// <summary>What a divergence at <paramref name="position"/> adds to its message; null position when unknown.</summary>
    public string DivergenceNote(int? position) =>
        position is { } at && Nearest(at) is { } fault
            ? $"{What}; nearest fault at {Describe(fault)}: {Shorten(fault.Message, 80)}"
            : What;

    private static string OneLine(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
