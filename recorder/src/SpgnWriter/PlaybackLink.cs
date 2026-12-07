using System.Reflection;

namespace SpgnWriter;

/// <summary>
/// Reads Cairn Playback's <c>CairnPlayback.PlaybackStatus</c> by reflection, so the recorder needs no reference to
/// that mod and works without it. The contract (Cairn Playback 0.9.10): a static bool property <c>IsReplaying</c>,
/// true while a replay drives the run (already true when the replayed run's <c>RunStarted</c> fires), and a static
/// event <c>HandedOff</c> of type <c>Action&lt;string, int, string&gt;</c> (tape path, index of the last tape
/// record the replay performed, reason), raised after <c>IsReplaying</c> turns false when the player plays on.
/// </summary>
public sealed class PlaybackLink
{
    public const string TypeName = "CairnPlayback.PlaybackStatus";
    public const string AssemblyName = "CairnPlayback";

    private readonly PropertyInfo _isReplaying;
    private readonly EventInfo? _handedOff;

    private PlaybackLink(Type type, PropertyInfo isReplaying, EventInfo? handedOff)
    {
        StatusType = type;
        _isReplaying = isReplaying;
        _handedOff = handedOff;
    }

    public Type StatusType { get; }

    /// <summary>True when the status type has the hand-off event (Cairn Playback 0.9.10 and later).</summary>
    public bool CanHandOff => _handedOff != null;

    /// <summary>Finds Cairn Playback's status type among the loaded assemblies, or null when the mod is not loaded.</summary>
    public static Type? Locate()
    {
        try
        {
            if (Type.GetType($"{TypeName}, {AssemblyName}", throwOnError: false) is { } direct) return direct;
        }
        catch (Exception ex) when (ex is FileLoadException or BadImageFormatException or IOException) { }
        // Mods may load into their own load context, where an assembly-qualified lookup does not see them.
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name != AssemblyName) continue;
            if (assembly.GetType(TypeName, throwOnError: false) is { } type) return type;
        }
        return null;
    }

    /// <summary>A link to <paramref name="type"/>, or null when it lacks a static bool <c>IsReplaying</c>.</summary>
    public static PlaybackLink? For(Type? type)
    {
        if (type == null) return null;
        var isReplaying = type.GetProperty("IsReplaying", BindingFlags.Public | BindingFlags.Static);
        if (isReplaying == null || isReplaying.PropertyType != typeof(bool) || isReplaying.GetMethod == null) return null;
        var handedOff = type.GetEvent("HandedOff", BindingFlags.Public | BindingFlags.Static);
        if (handedOff?.EventHandlerType != typeof(Action<string, int, string>)) handedOff = null;
        return new PlaybackLink(type, isReplaying, handedOff);
    }

    /// <summary>Whether a replay drives the run now; null when the property could not be read.</summary>
    public bool? IsReplaying
    {
        get
        {
            try { return (bool?)_isReplaying.GetValue(null); }
            catch (Exception ex) when (ex is TargetInvocationException or MethodAccessException or InvalidOperationException) { return null; }
        }
    }

    /// <summary>Adds <paramref name="handler"/> to <c>HandedOff</c>. False when the event is missing.</summary>
    public bool Subscribe(Action<string, int, string> handler)
    {
        if (_handedOff == null) return false;
        _handedOff.AddEventHandler(null, handler);
        return true;
    }

    public void Unsubscribe(Action<string, int, string> handler) => _handedOff?.RemoveEventHandler(null, handler);
}

/// <summary>Whether a run that just started is recorded.</summary>
public enum RecordDecision
{
    Record,
    /// <summary>The recorder is switched off (<c>enabled: false</c>).</summary>
    Disabled,
    /// <summary>A replay drives the run. Overrides <c>record_unsaved_runs</c>: a replay records nothing.</summary>
    Replay,
    /// <summary>The run does not save and <c>record_unsaved_runs</c> is off.</summary>
    Unsaved,
    /// <summary>A replay drives the run and the test option <c>record_replays</c> is on: recorded in a journal of its own.</summary>
    ReRecord,
}

public static class RecordingPolicy
{
    /// <param name="replaying">Cairn Playback's <c>IsReplaying</c>; null when the mod is absent or could not be read.</param>
    /// <param name="recordReplays"><c>record_replays</c>, a test option (off by default) that records replays too.</param>
    public static RecordDecision OnRunStarted(bool enabled, bool? replaying, bool shouldSave, bool recordUnsavedRuns,
        bool recordReplays = false)
    {
        if (!enabled) return RecordDecision.Disabled;
        if (replaying == true) return recordReplays ? RecordDecision.ReRecord : RecordDecision.Replay;
        if (!shouldSave && !recordUnsavedRuns) return RecordDecision.Unsaved;
        return RecordDecision.Record;
    }

    /// <summary>
    /// Whether a replay's hand-off starts a branched recording: only when recording is on, the replayed run is the
    /// one the recorder saw start, and no session is open (one would mean the run was not a replay after all).
    /// </summary>
    public static bool BranchOnHandOff(bool enabled, bool sawReplayStart, bool sessionOpen) =>
        enabled && sawReplayStart && !sessionOpen;
}
