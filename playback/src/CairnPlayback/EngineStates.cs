using System.Diagnostics;
using System.Text.Json.Nodes;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Stepping back across rooms (docs/UNDO-VIA-SIMULATOR.md §8.11, step 2): when a replay lands at a room's start, the
/// engine replays the tape up to that room on a worker thread (<c>cairn_sim_call("combat_states")</c>) and keeps its
/// combat state before each decision of the rooms just before it. Nothing here touches the game, so it runs while the
/// user watches the room; <see cref="CombatLoader"/> writes one of these states into the game to step back to it.
/// <para>Kept: the nearest whole rooms (at most <see cref="MaxRooms"/>) until at least <see cref="MinDecisions"/>
/// combat decisions are covered. A whole tape's states run to 7–12 MB of JSON, so only that window is asked for and
/// kept. Decisions outside combat have no engine state here.</para>
/// <para>Off unless <c>--cairn-engine-states</c> (nothing uses the states yet outside the measurements), or the
/// undo measurements are on.</para>
/// </summary>
internal sealed class EngineStates
{
    public const int MinDecisions = 15;
    public const int MaxRooms = 6;

    public static bool On => UndoMeasure.Enabled || UndoMeasure.HasArg("--cairn-engine-states");

    /// <summary>The states for the replay that is running, or null.</summary>
    public static EngineStates? Current { get; private set; }

    public string TapePath { get; }
    /// <summary>The record the replay landed at (the room's start).</summary>
    public int Landing { get; }
    /// <summary>The room starts (RoomEnter records) of the window, nearest first.</summary>
    public IReadOnlyList<int> RoomStarts { get; private set; } = Array.Empty<int>();
    public Task Ready { get; }
    /// <summary>Why there are no states (the engine refused or failed), once <see cref="Ready"/> is done.</summary>
    public string? Error { get; private set; }
    public double Ms { get; private set; }
    private readonly SortedDictionary<int, JsonObject> _states = new();

    private EngineStates(SpgnTape tape, string tapePath, int landing)
    {
        TapePath = tapePath;
        Landing = landing;
        Ready = Task.Run(() => Compute(tape));
    }

    /// <summary>Starts the engine for a replay landing at <paramref name="landing"/> (its room's start). Replaces the
    /// previous replay's states.</summary>
    public static EngineStates? Prefetch(SpgnTape? tape, string tapePath, int landing)
    {
        Current = null;
        if (!On || tape == null || landing <= 0 || SimSeek.LibraryPath() == null) return null;
        var e = new EngineStates(tape, tapePath, landing);
        Current = e;
        // Reported on the game thread (Prefetch is called from it): the log and the measurement file are not shared.
        _ = e.Ready.ContinueWith(_ => e.Report(), TaskScheduler.FromCurrentSynchronizationContext());
        return e;
    }

    /// <summary>The record of the room start at floor <paramref name="floor"/>, where a seek to that floor lands.</summary>
    public static int? RoomStartAt(SpgnTape tape, int floor) =>
        tape.Records.FirstOrDefault(r => r is BoundaryRecord { Type: BoundaryType.RoomEnter } b && b.TotalFloor == floor)?.Index;

    /// <summary>The kept combat decisions before the landing, nearest first.</summary>
    public IReadOnlyList<int> DecisionsBefore(int record) =>
        _states.Keys.Where(s => s < record).OrderByDescending(s => s).ToList();

    public JsonObject? State(int record) => _states.GetValueOrDefault(record);

    public int Count => _states.Count;

    /// <summary>The room starts before <paramref name="landing"/>, nearest first: every RoomEnter record.</summary>
    internal static List<int> RoomStartsBefore(IReadOnlyList<TapeRecord> records, int landing, int max)
    {
        var starts = new List<int>();
        for (int i = records.Count - 1; i >= 0 && starts.Count < max; i--)
            if (records[i].Index < landing && records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter })
                starts.Add(records[i].Index);
        return starts;
    }

    /// <summary>Of the states (record → room start), the nearest whole rooms that cover <see cref="MinDecisions"/>.</summary>
    internal static List<int> RoomsToKeep(IReadOnlyList<int> roomStarts, IEnumerable<int> stateRecords)
    {
        var recs = stateRecords.ToList();
        var keep = new List<int>();
        int covered = 0, upper = int.MaxValue;
        foreach (int start in roomStarts)
        {
            if (covered >= MinDecisions) break;
            keep.Add(start);
            covered += recs.Count(s => s >= start && s < upper);
            upper = start;
        }
        return keep;
    }

    private void Compute(SpgnTape tape)
    {
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            var starts = RoomStartsBefore(tape.Records, Landing, MaxRooms);
            if (starts.Count == 0) { Error = "no room before the landing"; return; }
            var records = new JsonArray();
            foreach (var r in tape.Records)
                if (r.Index >= starts[^1] && r.Index < Landing) records.Add(r.Index);
            string rows = TapeRows.ToJsonl(tape, TapePath);
            var (code, json) = SimSeek.Call("combat_states", new JsonObject { ["rows"] = rows, ["records"] = records }.ToJsonString());
            var resp = JsonNode.Parse(json) as JsonObject;
            if (code != 0 || resp?["states"] is not JsonArray states) { Error = resp?["error"]?.ToString() ?? $"engine code {code}"; return; }
            var all = new Dictionary<int, JsonObject>();
            foreach (var n in states)
                if (n is JsonObject o && o["s"] is JsonNode s) all[s.GetValue<int>()] = o;
            var keep = RoomsToKeep(starts, all.Keys);
            int from = keep.Count > 0 ? keep[^1] : Landing;
            foreach (var (s, o) in all)
                if (s >= from) _states[s] = o;
            RoomStarts = keep;
        }
        catch (Exception ex) { Error = ex.GetType().Name + ": " + ex.Message; }
        finally { Ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency; }
    }

    private void Report()
    {
        if (UndoMeasure.Enabled)
        {
            try
            {
                string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
                Directory.CreateDirectory(dir);
                File.WriteAllLines(Path.Combine(dir, $"engine-states-{Path.GetFileNameWithoutExtension(TapePath)}-{Landing}.jsonl"),
                    _states.Values.Select(o => o.ToJsonString()));
            }
            catch (Exception ex) { UndoMeasure.Write("states-dump", ex.GetType().Name); }
        }
        if (UndoMeasure.Enabled)
            UndoMeasure.Write("states", Path.GetFileName(TapePath), Landing, RoomStarts.Count, _states.Count, $"{Ms:F0}",
                (Error ?? "").Replace('\t', ' ').Replace('\n', ' '));
        if (ReplayController.Active is { TapePath: var p } rc && p == TapePath)
            rc.Log.Line(Error == null
                ? $"Engine states for stepping back: {_states.Count} combat decision(s) in the {RoomStarts.Count} room(s) before record #{Landing}, in {Ms:F0} ms."
                : $"Engine states for stepping back not made: {Error}.");
    }
}
