using Spgn.Codex;

namespace Spgn;

/// <summary>Loads a recording of any format the replayer reads.</summary>
public static class Recording
{
    /// <summary>
    /// A .spgn tape, or a Spire Codex journal (<c>.jsonl</c>). A co-op journal comes back as the tape it translates to
    /// (<see cref="CodexCoopTape"/>), so it replays like a co-op tape; a single-player journal comes back as the
    /// journal alone (its tape is null). Throws for a co-op journal that cannot drive a replay.
    /// </summary>
    public static (CodexJournal? Journal, SpgnTape? Tape) Load(string path)
    {
        if (!path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return (null, SpgnTape.Load(path));
        var journal = CodexJournal.Load(path);
        return (journal, CodexCoopTape.TryBuild(journal));
    }
}
