using MegaCrit.Sts2.Core.Helpers;
using System.Diagnostics;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Stepping back to the previous decision (docs/UNDO-VIA-SIMULATOR.md Â§8.11, step 3). The replay starts again at the
/// target decision's room (a room save the engine makes, <see cref="SimSeek"/>), fast-forwards to the room's fight, and
/// at the fight's first action writes the engine's state for the target (<see cref="EngineStates"/>,
/// <see cref="CombatLoader"/>) and goes on from there; it then pauses at the target. A target with no engine state (a
/// decision outside combat, a run the engine can't model) is reached by fast-forwarding the game itself.
/// <para>
/// Each step back goes through the main menu and a room load. A step back inside the room the cursor has played in this
/// session could use the in-memory copy instead (Â§8.2); not done yet.
/// </para>
/// </summary>
internal static class StepBack
{
    private sealed record Plan(string TapePath, int? ViewSlot, bool Check, StartPoint? Start, int Target, long Started, int Remaining);

    private static Plan? _pending;
    /// <summary>The record the running replay steps back to, until it gets there.</summary>
    public static int? Target { get; private set; }
    private static long _started;
    private static int _remaining;
    private static string? _how;
    private static string? _source;
    private static readonly Dictionary<(string, int), StartPoint?> Starts = new();
    private static CombatLoader.MoveTable? _moves;

    /// <summary>Test harness: step back this many times in a row from the first combat decision after the landing.</summary>
    public static int MeasureBacks =>
        int.TryParse(UndoMeasure.ArgValue("--cairn-measure-stepback="), out int n) ? n : 0;
    private static bool _measureStarted;

    /// <summary>The decision before the one the replay is paused at, or null at the tape's first.</summary>
    public static int? PreviousDecision(ReplayController rc)
    {
        if (rc.Script.Tape is not { } tape || rc.Cursor >= rc.Script.Steps.Count) return null;
        int here = rc.Script.Steps[rc.Cursor].Record.Index;
        // The whole tape's script: a replay from a save marks the steps before it as discarded.
        if (_full?.Path != rc.TapePath || _full?.Slot != rc.ViewSlot)
        {
            ulong? view = rc.ViewSlot is { } slot && slot >= 0 && slot < tape.PlayerIds.Count ? tape.PlayerIds[slot] : null;
            _full = (rc.TapePath, rc.ViewSlot, ReplayScript.Build(tape, view));
        }
        var steps = _full.Value.Script.Steps;
        for (int k = steps.Count - 1; k >= 0; k--)
            if (steps[k].Record.Index < here && steps[k].IsDecision) return steps[k].Record.Index;
        return null;
    }

    private static (string Path, int? Slot, ReplayScript Script)? _full;

    public static bool CanStepBack(ReplayController rc) =>
        _pending == null && !rc.IsStopped && rc.Script.Tape != null && PreviousDecision(rc) != null;

    /// <summary>The Back button: start again at the previous decision's room.</summary>
    public static Task RequestAsync(ReplayController rc) => RequestAsync(rc, null);

    private static async Task RequestAsync(ReplayController rc, int? remaining)
    {
        if (_pending != null || rc.Script.Tape is not { } tape || PreviousDecision(rc) is not int target) { rc.Restarting = false; return; }
        long t0 = Stopwatch.GetTimestamp();
        rc.Log.Line($"Step back: to the decision at record #{target}.");
        var start = await StartFor(rc, tape, target);
        _pending = new Plan(rc.TapePath, rc.ViewSlot, rc.CheckMode, start, target, t0, remaining ?? 0);
        rc.Restarting = true;
        rc.Stop($"stepping back to record #{target}");
        MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController.Instance?.StopMusic();
        await NGame.Instance!.ReturnToMainMenu();
    }

    // ---------------------------------------------------------------- the game's own room saves (§5.5 "G")

    private static readonly Dictionary<int, StartPoint> GameSaves = new();
    private static string? _gameSavesTape;
    private static MegaCrit.Sts2.Core.Saves.SerializableRun? _lastSave;
    public static bool NoEngineSaves => UndoMeasure.HasArg("--cairn-stepback-no-engine-saves");

    /// <summary>The game would save now (a replay runs with saving off): keep a room-entry save for the room entry
    /// that follows. A save with a finished room (the rewards after a fight) is not kept.</summary>
    public static void OnSavePoint(MegaCrit.Sts2.Core.Rooms.AbstractRoom? preFinishedRoom)
    {
        if (preFinishedRoom != null)
        {
            _lastSave = null;
            KeepCombatEndSave(preFinishedRoom);
            return;
        }
        try { _lastSave = RunManager.Instance.ToSave(null); }
        catch (Exception ex) { _lastSave = null; ModEntry.LogError($"Step back: could not take the run's save: {ex.Message}"); }
    }

    /// <summary>
    /// The save the game writes when a fight ends, with the room finished (<c>pre_finished_room</c>): loading it puts
    /// the run back on that fight's reward screen, as a resume does. Kept as a start point at the record after the
    /// fight's CombatEnd boundary, so a step back to a reward decision needs no replay of the fight.
    /// </summary>
    private static void KeepCombatEndSave(MegaCrit.Sts2.Core.Rooms.AbstractRoom room)
    {
        if (ReplayController.Active is not { Script.Tape: { } tape } rc || RunManager.Instance.DebugOnlyGetState()?.TotalFloor is not int floor) return;
        if (_gameSavesTape != rc.TapePath) { GameSaves.Clear(); _gameSavesTape = rc.TapePath; }
        int from = rc.Cursor < rc.Script.Steps.Count ? rc.Script.Steps[Math.Max(0, rc.Cursor - 1)].Record.Index : int.MaxValue;
        var records = tape.Records;
        int k = -1;
        for (int i = 0; i < records.Count - 1; i++)
            if (records[i].Index >= from && records[i] is BoundaryRecord { Type: BoundaryType.CombatEnd } b && b.TotalFloor == floor) { k = i; break; }
        if (k < 0) return;
        int start = records[k + 1].Index;
        if (GameSaves.ContainsKey(start)) return;
        // The last fight of an act (its boss): a load of this save parted from the tape at the next act's Ancient
        // (0VSKKWZQY9D2 floor 33, §8.11), where a replay from an earlier room save does not. Not kept.
        for (int i = k + 1; i < records.Count; i++)
        {
            if (records[i] is not BoundaryRecord { Type: BoundaryType.RoomEnter }) continue;
            for (int j = i + 1; j < records.Count && records[j] is BoundaryRecord; j++)
                if (records[j] is BoundaryRecord { Type: BoundaryType.ActEnter }) return;
            break;
        }
        try
        {
            string json = MegaCrit.Sts2.Core.Saves.JsonSerializationUtility.ToJson(RunManager.Instance.ToSave(room));
            GameSaves[start] = new StartPoint(start, json, "the game's save at the fight's end, earlier in this session");
        }
        catch (Exception ex) { ModEntry.LogError($"Step back: could not keep the fight's end save: {ex.Message}"); }
    }

    /// <summary>On each room entry during a replay: the save taken just before is that room's entry save, kept as a
    /// start point at the room's first record (the one after leaving the previous room, as the engine's saves).</summary>
    public static void OnRoomEntered(ReplayController rc)
    {
        var save = _lastSave;
        _lastSave = null;
        if (save == null || rc.Script.Tape is not { } tape || RunManager.Instance.DebugOnlyGetState()?.TotalFloor is not int floor) return;
        if (_gameSavesTape != rc.TapePath) { GameSaves.Clear(); _gameSavesTape = rc.TapePath; }
        int from = rc.Cursor < rc.Script.Steps.Count ? rc.Script.Steps[rc.Cursor].Record.Index : int.MaxValue;
        var records = tape.Records;
        int k = -1;
        for (int i = 0; i < records.Count; i++)
            if (records[i].Index >= from && records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter } b && b.TotalFloor == floor) { k = i; break; }
        if (k < 0) return;
        int enter = k;
        while (k > 0 && records[k - 1] is BoundaryRecord { Type: not BoundaryType.RoomExit }) k--;
        int start = records[k].Index;
        if (GameSaves.ContainsKey(start)) return;
        // An act's first room (its Ancient): a load of this save parted from the tape when leaving the event (0VSKKWZQY9D2
        // floor 35, §8.11). Not kept: a step back there starts from the previous fight's end save instead.
        for (int i = k; i < enter; i++)
            if (records[i] is BoundaryRecord { Type: BoundaryType.ActEnter }) return;
        for (int i = enter - 1; i >= 0 && records[i] is not BoundaryRecord { Type: BoundaryType.RoomEnter }; i--)
            if (records[i] is BoundaryRecord { Type: BoundaryType.ActEnter }) return;
        for (int i = enter + 1; i < records.Count && records[i] is BoundaryRecord; i++)
            if (records[i] is BoundaryRecord { Type: BoundaryType.ActEnter }) return;
        try
        {
            string json = MegaCrit.Sts2.Core.Saves.JsonSerializationUtility.ToJson(save);
            GameSaves[start] = new StartPoint(start, json, "the game, earlier in this session");
        }
        catch (Exception ex) { ModEntry.LogError($"Step back: could not keep the room save: {ex.Message}"); }
    }

    /// <summary>The latest room save at or before <paramref name="target"/>: the game's own from this session or the
    /// engine's for the target's floor (or the floor before, when its save comes after the target), whichever is later
    /// (the game's on a tie: it is the game's own resume path); else the replay's own start, else the run's start.</summary>
    private static async Task<StartPoint?> StartFor(ReplayController rc, SpgnTape tape, int target)
    {
        StartPoint? game = _gameSavesTape == rc.TapePath
            ? GameSaves.Values.Where(g => g.Record <= target).OrderByDescending(g => g.Record).FirstOrDefault() : null;
        StartPoint? engine = NoEngineSaves ? null : await EngineStartFor(rc, tape, target);
        if (game != null && (engine == null || game.Record >= engine.Record)) return game;
        if (engine != null) return engine;
        return rc.StartPointUsed is { } own && own.Record <= target ? own : null;
    }

    private static async Task<StartPoint?> EngineStartFor(ReplayController rc, SpgnTape tape, int target)
    {
        int? floor = tape.Records.LastOrDefault(r => r.Index <= target && r is BoundaryRecord { Type: BoundaryType.RoomEnter })
            is BoundaryRecord { TotalFloor: int f } ? f : null;
        for (int fl = floor ?? 0; fl > 1 && fl >= (floor ?? 0) - 1; fl--)
        {
            if (!Starts.TryGetValue((rc.TapePath, fl), out var sp))
            {
                var (made, why) = await SimSeek.TryAsync(tape, rc.TapePath, fl);
                if (made == null) rc.Log.Line($"Step back: no engine save at floor {fl} ({why}).");
                else if (UndoMeasure.Enabled)
                    try
                    {
                        string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
                        Directory.CreateDirectory(dir);
                        File.WriteAllText(Path.Combine(dir, $"stepback-save-{Path.GetFileNameWithoutExtension(rc.TapePath)}-floor{fl}.json"), made.SaveJson);
                    }
                    catch (Exception) { }
                Starts[(rc.TapePath, fl)] = sp = made;
            }
            if (sp != null && sp.Record <= target) return sp;
        }
        return null;
    }

    /// <summary>Called when the main menu is ready. True when a step back starts its replay (the menu's other work waits).</summary>
    public static bool OnMainMenu()
    {
        if (_pending is not { } p) return false;
        _pending = null;
        Callable.From(() => { TaskHelper.RunSafely(StartAsync(p)); }).CallDeferred();
        return true;
    }

    private static async Task StartAsync(Plan p)
    {
        // Let the main menu finish loading first: a run started on its first frame once failed in the game's asset
        // loader (§8.11).
        for (int i = 0; i < 10; i++) await ((SceneTree)Engine.GetMainLoop()).ToSignal((SceneTree)Engine.GetMainLoop(), SceneTree.SignalName.ProcessFrame);
        Target = p.Target;
        _started = p.Started;
        _remaining = p.Remaining;
        _how = null;
        _source = p.Start?.Source ?? "the run's start";
        try
        {
            var rc = await ReplayController.StartAsync(p.TapePath, p.ViewSlot, check: p.Check, start: p.Start, stepBackTo: p.Target);
            rc.Log.Line($"Step back: replay started again {(p.Start != null ? $"at record #{p.Start.Record}" : "at the run's start")}, to pause at record #{p.Target}.");
        }
        catch (Exception ex)
        {
            Target = null;
            ModEntry.LogError("step back failed: " + ex);
        }
    }

    /// <summary>
    /// Before a combat action is issued, with the game idle: if the target is later in this fight and the engine has a
    /// state for both, write the target's state and return it (the replay jumps there).
    /// </summary>
    public static async Task<int?> AtCombatActionAsync(ReplayController rc, ReplayStep step)
    {
        if (Target is not int target || rc.Script.Tape is not { } tape) return null;
        int s = step.Record.Index;
        if (s >= target || !CombatManager.Instance.IsInProgress) return null;
        if (EngineStates.Current is not { } states) return null;
        // Same fight: no room entry between the two.
        if (tape.Records.Any(r => r.Index > s && r.Index <= target && r is BoundaryRecord { Type: BoundaryType.RoomEnter })) return null;
        // A choice inside an action (a card picked from the hand) has the game waiting in the middle of that action,
        // which a state can't recreate: load the action that opens it, and the game plays on from there to the choice.
        // Only a decision inside the fight: an action with an engine state, or a choice right after one. Anything else
        // (rewards after the fight) is reached by playing on in the game.
        int? at = null;
        if (_full?.Script is { } full)
        {
            var decisions = full.Steps.Where(st => st.IsDecision && st.Record.Index <= target).ToList();
            var t = decisions.LastOrDefault(st => st.Record.Index == target);
            var before = decisions.Count >= 2 ? decisions[^2] : null;
            if (t?.Role == StepRole.Input && states.State(target) != null) at = target;
            else if (t?.Role == StepRole.Choice && before is { Role: StepRole.Input } b && b.Record.Index > s && states.State(b.Record.Index) != null)
                at = b.Record.Index;
        }
        if (at is not int loadAt || states.State(loadAt) is not { } to || states.State(s) is not { } from) return null;
        _moves ??= CombatLoader.MoveTable.Read(MoveTablePath());
        var sync = RunManager.Instance.PlayerChoiceSynchronizer;
        var countersFrom = RunCounters.Before(tape, s);
        // A choice the game settles by itself is not on the tape; RunCounters places its ID at the fight's start. When
        // the live game is behind the tape's count here, that ID is still to come, and it has come once the tape shows
        // a later recorded choice before the target. The loader moves the IDs by the tape's difference, so it is added.
        long pending = (long)countersFrom.NextChoiceIds.Values.DefaultIfEmpty(0u).Max() - sync.ChoiceIds.DefaultIfEmpty(0u).Max();
        bool settledSince = pending > 0 && tape.Records.Any(r => r.Index > s && r.Index < loadAt && r is ChoiceRecord);
        var loaded = CombatLoader.Load(to, countersFrom, RunCounters.Before(tape, loadAt), _moves, null, from);
        if (settledSince) sync.FastForwardChoiceIds(sync.ChoiceIds.Select(x => (uint)(x + pending)).ToList());
        LoadGuard.Arm(rc, loadAt, _moves);
        var screen = CombatLoader.RefreshScreen(loaded);
        for (int i = 0; i < 3; i++) await rc.NextFrameAsync();
        await rc.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
        _how = $"engine state of record #{loadAt} loaded at record #{s} in {loaded.Ms:F1} ms" + (settledSince ? $" (choice IDs +{pending}: a choice the game settled itself)" : "") + (loadAt < target ? ", then played on in the game" : "") + (loaded.Gaps.Count > 0 ? $" (not written: {string.Join(", ", loaded.Gaps.Distinct())})" : "")
            + (screen.Count > 0 ? $" (screen: {string.Join(", ", screen)})" : "");
        return loadAt;
    }

    /// <summary>At a decision step: true when it is the target (the replay pauses there).</summary>
    public static bool Arrived(ReplayController rc, ReplayStep step)
    {
        if (Target is not int target || step.Record.Index != target) return false;
        Target = null;
        double ms = (Stopwatch.GetTimestamp() - _started) * 1000.0 / Stopwatch.Frequency;
        string how = _how ?? "fast-forwarded in the game";
        rc.Log.Line($"Step back: at record #{target} after {ms:F0} ms, {how}.");
        if (UndoMeasure.Enabled)
        {
            string tape = Path.GetFileName(rc.TapePath);
            uint sum = UndoMeasure.Checksum();
            int refOk = CombatLoadTrial.RefChecksum(tape, target) is uint want ? (want == sum ? 1 : 0) : -1;
            if (refOk == 0) CombatDump.Write(tape, target, "undo-load", "stepback");
            UndoMeasure.Write("stepback", tape, target, _how != null ? "engine" : "game", $"{ms:F0}", refOk, (_how ?? "").Replace('\t', ' '), _source);
            bool shot = UndoMeasure.HasArg("--cairn-measure-stepback-shot");
            int left = _remaining - 1;
            if (_remaining > 0 || shot)
            {
                rc.Restarting = true; // the replay waits here: for the screenshot, then for the next step back
                string name = $"{tape[..Math.Min(12, tape.Length)]}-back-{target}";
                Callable.From(() => { TaskHelper.RunSafely(AfterArrivalAsync(rc, shot ? name : null, left)); }).CallDeferred();
            }
        }
        return true;
    }

    private static async Task AfterArrivalAsync(ReplayController rc, string? shot, int left)
    {
        if (shot != null) await CombatLoadTrial.ShotAsync(rc, shot, 30);
        if (left >= 0) await RequestAsync(rc, left);
        else rc.Restarting = false;
    }

    /// <summary>Test harness: at the first combat decision after a fresh landing, start a run of step backs.</summary>
    public static bool MeasureStart(ReplayController rc, ReplayStep step)
    {
        if (MeasureBacks <= 0 || _measureStarted || _pending != null || Target != null || !CombatManager.Instance.IsInProgress) return false;
        _measureStarted = true;
        int n = MeasureBacks - 1;
        rc.Restarting = true;
        Callable.From(() => { TaskHelper.RunSafely(RequestAsync(rc, n)); }).CallDeferred();
        return true;
    }

    /// <summary>A new replay from the tape browser or a check: forget the measurement's state.</summary>
    public static void FreshReplay()
    {
        _measureStarted = false;
        _pending = null;
        Target = null;
    }

    /// <summary>True while the replay is still on its way to a step back's target.</summary>
    public static bool Before(ReplayStep step) => Target is int t && step.Record.Index < t;

    private static string? MoveTablePath()
    {
        string work = Path.Combine(TapeBrowser.WorkDir, "undo-load-moves.tsv");
        if (File.Exists(work)) return work;
        string? dir = Path.GetDirectoryName(typeof(StepBack).Assembly.Location);
        return dir == null ? null : Path.Combine(dir, "engine-moves.tsv");
    }
}
