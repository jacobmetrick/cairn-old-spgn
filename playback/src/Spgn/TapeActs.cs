namespace Spgn;

/// <summary>
/// Checks on the run's acts a Cairn tape records (spgn-spec E19: run params key 10, session key 10).
/// </summary>
public static class TapeActs
{
    /// <summary>The recorded act IDs the game does not have, in tape order, without repeats.</summary>
    public static IReadOnlyList<string> Missing(IReadOnlyList<string> ids, Func<string, bool> gameHas) =>
        ids.Where(id => !SafeHas(gameHas, id)).Distinct().ToList();

    /// <summary>
    /// The first resume whose acts (session key 10) differ from the tape's run params key 10, or null when every
    /// resume has the same acts or the tape does not say.
    /// </summary>
    public static (SessionRecord Record, IReadOnlyList<string> Acts)? ChangedAtResume(SpgnTape tape)
    {
        if (tape.Header.RunParams.Acts is not { } start) return null;
        foreach (var session in tape.Records.OfType<SessionRecord>())
            if (session.Acts is { } acts && !acts.SequenceEqual(start))
                return (session, acts);
        return null;
    }

    private static bool SafeHas(Func<string, bool> gameHas, string id)
    {
        try { return gameHas(id); }
        catch (Exception) { return false; }
    }
}
