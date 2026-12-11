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
            if (steps[k].Record.Index < here && steps[k].IsDecision)
            {
                int t = steps[k].Record.Index;
                // An input the replay starts early for the choice or claim before it (a rest site's Smith and its card;
                // Tiny Mailbox's HEAL and its potions): the two are one decision, made at the choice or claim. Pausing
                // "at" the input would show it done already, and the next Back would land there again (0VSKKWZQY9D2
                // #1327, the forge played over and over).
                if (EarlyChoice.TryGetValue((rc.TapePath, t), out int choice) && choice < here) return choice;
                // A decision inside an event's or a rest site's option (§8.28): a card choice the option asked for is
                // one decision with it; a reward the option offered is one from outside, once its screen has closed and
                // the option has gone on (a copy can't hold the option's waiting task).
                if (Inside.TryGetValue((rc.TapePath, t), out var inside) && inside.Option < here
                    && (inside.Joined || !Inside.TryGetValue((rc.TapePath, here), out var hereInside) || hereInside.Option != inside.Option))
                    return inside.Option;
                return t;
            }
        return null;
    }

    private static readonly Dictionary<(string Tape, int Decision), (int Option, bool Joined)> Inside = new();

    /// <summary><paramref name="decision"/> was reached inside the option of <paramref name="option"/>; joined: a card
    /// choice taken with the option, without a pause of its own.</summary>
    public static void InsideOption(string tapePath, int decision, int option, bool joined) => Inside[(tapePath, decision)] = (option, joined);

    private static readonly Dictionary<(string Tape, int Input), int> EarlyChoice = new();

    /// <summary>The replay started <paramref name="input"/> early because <paramref name="choice"/> belongs to it.</summary>
    public static void StartedEarly(string tapePath, int input, int choice) => EarlyChoice[(tapePath, input)] = choice;

    private static (string Path, int? Slot, ReplayScript Script)? _full;

    public static bool CanStepBack(ReplayController rc) =>
        _pending == null && !rc.IsStopped && rc.Script.Tape != null && PreviousDecision(rc) != null;

    /// <summary>The Back button: start again at the previous decision's room.</summary>
    public static async Task RequestAsync(ReplayController rc)
    {
        // During autoplay: pause first and let the replay reach its next decision, where the game is idle, so a
        // step back inside the fight can use its in-memory copy instead of starting the room again.
        if (rc.Mode == PlaybackMode.Playing)
        {
            rc.Pause();
            await rc.WaitUntilAsync(() => rc.AtGate && !RunManager.Instance.ActionExecutor.IsRunning, 10);
        }
        await RequestAsync(rc, null);
    }

    private static async Task RequestAsync(ReplayController rc, int? remaining)
    {
        if (_pending != null || rc.Script.Tape is not { } tape || PreviousDecision(rc) is not int target) { rc.Restarting = false; return; }
        long t0 = Stopwatch.GetTimestamp();
        // Test harness (--cairn-measure-stepback-rooms): a chain of step backs inside one room ends where the room's
        // copies end, and the replay plays on from there.
        if (_copiesOnly && remaining != null && !(FightCopies.HasInRoom(target) && FightCopies.CanRestoreInRoom(target)))
        {
            _copiesOnly = false;
            rc.Log.Line($"Step back (measurement): no in-room copy for record #{target}; playing on.");
            rc.Restarting = false;
            return;
        }
        _roundBefore = Round();
        ScreenCover.Show();
        // Inside the current fight, from the in-memory copy taken there (exact, no room load). Not while the game is
        // inside an action (waiting for a choice): the copy can't hold the action's own progress.
        // A choice inside an action (a card picked from the hand) is paused with the action suspended, which the action
        // executor doesn't count as running: a write-back there leaves that action waiting, and the turn never ends
        // (LHDBKP9JATAT #910). Such a Back loads the room.
        bool idleInFight = CombatManager.Instance.IsInProgress && !RunManager.Instance.ActionExecutor.IsRunning && !AtChoice(rc);
        if (FightCopies.HasFight(target) && idleInFight)
        {
            rc.Restarting = false;
            int left = remaining ?? 0;
            if (rc.RequestRewind(target, () => FightCopies.RestoreAsync(rc, target), () => AfterCopy(rc, target, t0, left))) return;
        }
        // Outside a fight, in the current room, from the copy taken there: a won fight's reward screen (§8.18), a rest
        // site, a shop, an event (§8.21). A target inside the fight from its reward screen is a room load: the fight's
        // turn loop has ended, and a copy can't start it again.
        if (FightCopies.HasInRoom(target) && FightCopies.CanRestoreInRoom(target))
        {
            rc.Restarting = false;
            int left = remaining ?? 0;
            if (rc.RequestRewind(target, () => FightCopies.RestoreInRoomAsync(rc, target), () => AfterCopy(rc, target, t0, left))) return;
        }
        // From an event's fight to a decision of the event before it (§8.33): the fight ends, the event's copy is
        // written back, and the event's page is made again.
        if (!AtChoice(rc) && FightCopies.CanRestoreOverEventFight(target))
        {
            rc.Restarting = false;
            int left = remaining ?? 0;
            if (rc.RequestRewind(target, () => FightCopies.RestoreOverEventFightAsync(rc, target), () => AfterCopy(rc, target, t0, left))) return;
        }
        // Inside the current fight without a copy of the target (the replay arrived in this fight by a step back's
        // engine load): write back the fight's earliest copy and let the game replay the actions from there to the
        // target, fast, without a room load. The game's own replay is exact; the engine's state written there instead
        // missed state outside the checksum (LHDBKP9JATAT #692: two actions on, the game asked for no card choice).
        if (idleInFight && FightCopies.Earliest is int first && first < target && SameFight(tape, first, target))
        {
            rc.Restarting = false;
            int left = remaining ?? 0;
            if (rc.RequestRewind(first, () => FightCopies.RestoreAsync(rc, first), () =>
                {
                    Target = target;
                    _gameOnly = true;
                    _started = t0;
                    _remaining = left;
                    _how = $"from the fight's first copy (record #{first}), the actions replayed in the game";
                    _source = "an in-memory copy";
                    rc.FastForward();
                })) return;
        }
        rc.Log.Line($"Step back: to the decision at record #{target}.");
        BackTimings.Begin(t0);
        var start = await StartFor(rc, tape, target);
        BackTimings.Mark("save picked or made");
        _pending = new Plan(rc.TapePath, rc.ViewSlot, rc.CheckMode, start, target, t0, remaining ?? 0);
        rc.Restarting = true;
        rc.Stop($"stepping back to record #{target}");
        // Load the save in place, as the game's own debug load of a dropped save does (FileDropHandler: CleanUp, then
        // LoadRun): no main menu, its music or its fades; the old screen stays up until the new room replaces it.
        // The main menu (TapeBrowser's hook starts the plan there) is the fallback.
        var plan = _pending;
        _pending = null;
        if (UndoMeasure.HasArg("--cairn-stepback-via-menu")) { BackTimings.Cancel(); _pending = plan; await GoViaMenuAsync(); return; }
        try
        {
            ReplayOverlay.Hide();
            BackTimings.Mark("stop");
            BackTimings.LoadStarts();
            RunManager.Instance.CleanUp();
            BackTimings.Mark("teardown");
            await StartAsync(plan!, inRun: true);
        }
        catch (Exception ex)
        {
            BackTimings.Cancel();
            ModEntry.LogError("step back: the load in place failed, going through the main menu: " + ex);
            _pending = plan;
            await GoViaMenuAsync();
        }
    }

    private static async Task GoViaMenuAsync()
    {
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
        try { _lastSave = RunManager.Instance.ToSave(null); GameSeekCache.OnSavePoint(); }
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
        try
        {
            string json = WithCombatLeftovers(MegaCrit.Sts2.Core.Saves.JsonSerializationUtility.ToJson(RunManager.Instance.ToSave(room)));
            GameSaves[start] = new StartPoint(start, json, "the game's save at the fight's end, earlier in this session");
            DumpSave(rc, "fightend", start, json);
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
        while (k > 0 && records[k - 1] is BoundaryRecord { Type: not BoundaryType.RoomExit }) k--;
        int start = records[k].Index;
        if (GameSaves.ContainsKey(start)) return;
        try
        {
            string json = WithCombatLeftovers(MegaCrit.Sts2.Core.Saves.JsonSerializationUtility.ToJson(save));
            GameSaves[start] = new StartPoint(start, json, "the game, earlier in this session");
            DumpSave(rc, "roomentry", start, json);
            GameSeekCache.Keep(rc, floor, GameSaves[start]);
        }
        catch (Exception ex) { ModEntry.LogError($"Step back: could not keep the room save: {ex.Message}"); }
    }

    /// <summary>The replay is paused at a choice made inside a fight action.</summary>
    private static bool AtChoice(ReplayController rc) =>
        rc.Cursor < rc.Script.Steps.Count && rc.Script.Steps[rc.Cursor].Role == StepRole.Choice;

    /// <summary>No room entry or fight end between the two records.</summary>
    private static bool SameFight(SpgnTape tape, int from, int to) =>
        !tape.Records.Any(r => r.Index > from && r.Index <= to && r is BoundaryRecord { Type: BoundaryType.RoomEnter or BoundaryType.CombatEnd });

    /// <summary>The step back under way replays the game's own actions to its target (no engine load).</summary>
    private static bool _gameOnly;

    private static int? _roundBefore;

    private static int? Round() =>
        CombatManager.Instance.IsInProgress && RunManager.Instance.DebugOnlyGetState()?.Players[0].Creature.CombatState is CombatState cs
            ? cs.RoundNumber : null;

    /// <summary>A step back that crossed a turn: the game's "Player Turn" banner for the round it landed in, as the game
    /// shows it when a player turn starts (CombatManager: NPlayerTurnBanner.Create(round)).</summary>
    private static void TurnBanner()
    {
        if (Round() is not int round || round == _roundBefore) return;
        try { MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom.Instance?.AddChildSafely(MegaCrit.Sts2.Core.Nodes.Combat.NPlayerTurnBanner.Create(round)); }
        catch (Exception ex) { ModEntry.LogError("step back: no turn banner: " + ex.Message); }
    }

    /// <summary>After a step back from an in-memory copy: the measurement, and the next step back of a test chain.</summary>
    private static void AfterCopy(ReplayController rc, int target, long t0, int remaining)
    {
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        TurnBanner();
        TaskHelper.RunSafely(ScreenCover.HideAsync(2));
        CheckArrivals.Add(target);
        string tape = Path.GetFileName(rc.TapePath);
        if (UndoMeasure.Enabled)
        {
            uint sum = UndoMeasure.Checksum();
            int refOk = CombatLoadTrial.RefChecksum(tape, target) is uint want ? (want == sum ? 1 : 0) : -1;
            UndoMeasure.Write("stepback", tape, target, "copy", $"{ms:F0}", refOk, "", "an in-memory copy");
        }
        bool shot = UndoMeasure.Enabled && UndoMeasure.HasArg("--cairn-measure-stepback-shot");
        if (remaining > 0 || shot)
        {
            rc.Restarting = true; // the replay waits: for the screenshot, then for the next step back
            string name = $"{tape[..Math.Min(12, tape.Length)]}-copy-{target}";
            int left = remaining - 1;
            Callable.From(() => { TaskHelper.RunSafely(AfterArrivalAsync(rc, shot ? name : null, left)); }).CallDeferred();
        }
    }

    /// <summary>
    /// Measurements only: at the first state checksum that differs from the tape's, which of the run's ID counters (one
    /// at a time, -2..+2) would give the tape's checksum. The counters are put back after.
    /// </summary>
    public static string DiagnoseCounters(uint recorded)
    {
        var rm = RunManager.Instance;
        var l = CombatLoader.Snapshot();
        var hits = new List<string>();
        void Put(CombatLoader.Logged x)
        {
            rm.PlayerChoiceSynchronizer.FastForwardChoiceIds(x.ChoiceIds.ToList());
            rm.RewardsSetSynchronizer.FastForwardRewardIds(x.RewardIds.ToList());
            if (x.ActionId is uint a) rm.ActionQueueSet.FastForwardNextActionId(a);
            if (x.HookId is uint h) rm.ActionQueueSynchronizer.FastForwardHookId(h);
        }
        try
        {
            foreach (int d in new[] { -2, -1, 1, 2 })
            {
                var tries = new (string Name, CombatLoader.Logged X)[]
                {
                    ("choice", l with { ChoiceIds = l.ChoiceIds.Select(v => (uint)(v + d)).ToList() }),
                    ("reward", l with { RewardIds = l.RewardIds.Select(v => v + d).ToList() }),
                    ("action", l with { ActionId = l.ActionId is uint a ? (uint)(a + d) : null }),
                    ("hook", l with { HookId = l.HookId is uint h ? (uint)(h + d) : null }),
                };
                foreach (var (name, x) in tries)
                {
                    Put(x);
                    if (UndoMeasure.Checksum() == recorded) hits.Add($"{name}{d:+0;-0}");
                    Put(l);
                }
            }
        }
        catch (Exception ex) { hits.Add("error " + ex.GetType().Name); Put(l); }
        return hits.Count > 0 ? string.Join(",", hits) : "none";
    }

    /// <summary>Measurements: --cairn-measure-dump-saves writes each kept game save to checks/gsave-*.json, as references
    /// for the engine's saves.</summary>
    private static void DumpSave(ReplayController rc, string kind, int start, string json)
    {
        if (!UndoMeasure.Enabled || !UndoMeasure.HasArg("--cairn-measure-dump-saves")) return;
        try
        {
            string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, $"gsave-{Path.GetFileNameWithoutExtension(rc.TapePath)}-{kind}-{start}.json"), json);
        }
        catch (Exception) { }
    }

    /// <summary>
    /// Each player's combat state as the last fight left it (turn number, energy, stars), which the game keeps until
    /// the next fight and the state checksum reads, but its save doesn't hold; added as <c>cairn_player_combat</c>, the
    /// key the engine's saves carry for this (RunSetup.RestoreCombatLeftovers). Without it, a replay from the save at a
    /// fight's end differed in energy and turn number when leaving the next room (0VSKKWZQY9D2 #356, a rest site).
    /// </summary>
    private static string WithCombatLeftovers(string json)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject o
            || RunManager.Instance.DebugOnlyGetState() is not { } state) return json;
        var list = new System.Text.Json.Nodes.JsonArray();
        foreach (var p in state.Players)
            if (p.PlayerCombatState is { } pcs)
                list.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["net_id"] = p.NetId, ["energy"] = pcs.Energy, ["stars"] = pcs.Stars, ["turn_number"] = pcs.TurnNumber,
                });
        if (list.Count == 0) return json;
        o["cairn_player_combat"] = list;
        return o.ToJsonString();
    }

    /// <summary>The latest room save at or before <paramref name="target"/>: the game's own from this session or the
    /// engine's for the target's floor (or the floor before, when its save comes after the target), whichever is later
    /// (the game's on a tie: it is the game's own resume path); else the replay's own start, else the run's start.</summary>
    private static async Task<StartPoint?> StartFor(ReplayController rc, SpgnTape tape, int target)
    {
        StartPoint? game = _gameSavesTape == rc.TapePath
            ? GameSaves.Values.Where(g => g.Record <= target).OrderByDescending(g => g.Record).FirstOrDefault() : null;
        StartPoint? engine = NoEngineSaves ? null : await EngineStartFor(rc, tape, target);
        // A target on a fight's reward screen: the engine's save at that fight's end, unless the session has the
        // game's own (same record) already.
        if (!NoEngineSaves && FightEndBefore(tape, target) is int fe && (game == null || game.Record < fe) && (engine == null || engine.Record < fe))
        {
            if (!Starts.TryGetValue((rc.TapePath, -fe), out var sp))
            {
                var (made, why) = await SimSeek.TryFightEndAsync(tape, rc.TapePath, fe);
                if (made == null) rc.Log.Line($"Step back: no engine save at the fight's end before record #{fe} ({why}).");
                else DumpSave(rc, "engine-fightend", fe, made.SaveJson);
                Starts[(rc.TapePath, -fe)] = sp = made;
            }
            if (sp != null) engine = sp;
        }
        if (game != null && (engine == null || game.Record >= engine.Record)) return game;
        if (engine != null) return engine;
        return rc.StartPointUsed is { } own && own.Record <= target ? own : null;
    }

    /// <summary>True when <paramref name="record"/> comes after a fight's end in the same room: a decision on its reward
    /// screen, or the one that leaves the room.</summary>
    internal static bool OnRewardScreen(SpgnTape tape, int record)
    {
        var records = tape.Records;
        // The last record before it (records are in index order).
        int lo = 0, hi = records.Count - 1, last = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            if (records[mid].Index < record) { last = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        for (int i = last; i >= 0; i--)
        {
            if (records[i] is not BoundaryRecord b) continue;
            if (b.Type == BoundaryType.CombatEnd) return true;
            if (b.Type is BoundaryType.RoomEnter or BoundaryType.RoomExit or BoundaryType.CombatStart) return false;
        }
        return false;
    }

    /// <summary>The record right after the last fight's CombatEnd before <paramref name="target"/>, or null. Its save
    /// is a start for any target after it, in the fight's rooms or past them (an act's change after its boss: 0VSKKWZQY9D2
    /// #1251, which replayed the whole boss fight from the room's start before); the latest start wins.</summary>
    internal static int? FightEndBefore(SpgnTape tape, int target)
    {
        var records = tape.Records;
        for (int i = records.Count - 2; i >= 0; i--)
        {
            if (records[i].Index >= target) continue;
            if (records[i] is BoundaryRecord { Type: BoundaryType.CombatEnd }) return records[i + 1].Index <= target ? records[i + 1].Index : null;
        }
        return null;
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

    private static async Task StartAsync(Plan p, bool inRun = false)
    {
        // Let the main menu finish loading first: a run started on its first frame once failed in the game's asset
        // loader (§8.11).
        if (!inRun)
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
            BackTimings.Cancel();
            ModEntry.LogError("step back failed: " + ex);
            // A save the game could not load: go again from the run's start (slow, but the game's own replay).
            if (p.Start != null)
            {
                Starts.Where(kv => ReferenceEquals(kv.Value, p.Start)).Select(kv => kv.Key).ToList().ForEach(k => Starts[k] = null);
                foreach (var k in GameSaves.Where(kv => ReferenceEquals(kv.Value, p.Start)).Select(kv => kv.Key).ToList()) GameSaves.Remove(k);
                _pending = p with { Start = null };
                Target = null;
                if (ReplayController.Active is { } failed) failed.Restarting = true;
                ReplayController.Active?.Stop("its save could not be loaded; starting again from the run's start");
                await NGame.Instance!.ReturnToMainMenu();
                return;
            }
            Target = null;
        }
    }

    /// <summary>
    /// Before a combat action is issued, with the game idle: if the target is later in this fight and the engine has a
    /// state for both, write the target's state and return it (the replay jumps there).
    /// </summary>
    public static async Task<int?> AtCombatActionAsync(ReplayController rc, ReplayStep step)
    {
        if (Target is not int target || rc.Script.Tape is not { } tape || _gameOnly) return null;
        int s = step.Record.Index;
        if (s >= target || !CombatManager.Instance.IsInProgress) return null;
        if (EngineStates.Current is not { } states) return null;
        // Same fight: no room entry between the two.
        // Same fight: no room entry or fight end between the two (the engine keeps a state for decisions on the reward
        // screen too, which a fight state can't be loaded for: 0VSKKWZQY9D2 #1245, a potion discard).
        if (tape.Records.Any(r => r.Index > s && r.Index <= target && r is BoundaryRecord { Type: BoundaryType.RoomEnter or BoundaryType.CombatEnd })) return null;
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
        _moves ??= CombatLoader.MoveTable.Default();
        var sync = RunManager.Instance.PlayerChoiceSynchronizer;
        var countersFrom = RunCounters.Before(tape, s);
        // A choice the game settles by itself is not on the tape; RunCounters places its ID at the fight's start. When
        // the live game is behind the tape's count here, that ID is still to come, and it has come once the tape shows
        // a later recorded choice before the target. The loader moves the IDs by the tape's difference, so it is added.
        long pending = (long)countersFrom.NextChoiceIds.Values.DefaultIfEmpty(0u).Max() - sync.ChoiceIds.DefaultIfEmpty(0u).Max();
        // The engine's states carry the game's next choice ID since engine 922057cd (load.next_choice_id), which the
        // loader sets; this tape-based correction is for older states only.
        bool settledSince = pending > 0 && to["load"]?["next_choice_id"] == null
            && tape.Records.Any(r => r.Index > s && r.Index < loadAt && r is ChoiceRecord);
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
        bool fromCopy = _gameOnly;
        _gameOnly = false;
        double ms = (Stopwatch.GetTimestamp() - _started) * 1000.0 / Stopwatch.Frequency;
        string how = _how ?? "fast-forwarded in the game";
        TurnBanner();
        TaskHelper.RunSafely(ScreenCover.HideAsync());
        rc.Log.Line($"Step back: at record #{target} after {ms:F0} ms, {how}.");
        if (BackTimings.End() is { } timings) rc.Log.Line(timings);
        CheckArrivals.Add(target);
        string tape = Path.GetFileName(rc.TapePath);
        // The measurement (once the game is idle: a fast-forward reaches the target as soon as the previous action is
        // issued and seen, while its effects may still be resolving; 22 arrivals by the game's own replay read a
        // checksum different from the reference that way, and every one played on clean), then the next step back of
        // a chain (the measurements, a check's --cairn-check-back) and the measurements' screenshot.
        bool measure = UndoMeasure.Enabled;
        bool shot = measure && UndoMeasure.HasArg("--cairn-measure-stepback-shot");
        int left = _remaining - 1;
        if (measure || _remaining > 0 || shot)
        {
            rc.Restarting = true; // the replay waits here: for the measurement, the screenshot, the next step back
            string name = $"{tape[..Math.Min(12, tape.Length)]}-back-{target}";
            string kind = fromCopy ? "copy+game" : _how != null ? "engine" : "game";
            string detail = (_how ?? "").Replace('\t', ' ');
            string? source = _source;
            Callable.From(() => { TaskHelper.RunSafely(MeasureArrivalAsync(rc, measure, tape, target, kind, ms, detail, source, shot ? name : null, left)); }).CallDeferred();
        }
        return true;
    }

    private static async Task MeasureArrivalAsync(ReplayController rc, bool measure, string tape, int target, string kind,
        double ms, string detail, string? source, string? shot, int left)
    {
        if (measure)
        {
            await rc.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
            for (int i = 0; i < 2; i++) await rc.NextFrameAsync();
            uint sum = UndoMeasure.Checksum();
            int refOk = CombatLoadTrial.RefChecksum(tape, target) is uint want ? (want == sum ? 1 : 0) : -1;
            if (refOk == 0) CombatDump.Write(tape, target, "undo-load", "stepback");
            UndoMeasure.Write("stepback", tape, target, kind, $"{ms:F0}", refOk, detail, source);
        }
        await AfterArrivalAsync(rc, shot, left);
    }

    private static async Task AfterArrivalAsync(ReplayController rc, string? shot, int left)
    {
        // In a shop the replay buys without opening the merchant's rug: the shot opens it, to show the stock.
        var rug = shot != null && RoomScreens.Kind() == CopyKind.Shop ? RoomScreens.Rug() : null;
        bool opened = rug is { IsOpen: false };
        if (opened) { rug!.Open(); for (int i = 0; i < 60; i++) await rc.NextFrameAsync(); }
        if (shot != null) await CombatLoadTrial.ShotAsync(rc, shot, 30);
        // (v0.111 has no Close: the rug stays open there.)
        if (opened && rug!.GetType().GetMethod("Close", Type.EmptyTypes) is { } close) { close.Invoke(rug, null); for (int i = 0; i < 30; i++) await rc.NextFrameAsync(); }
        if (left >= 0) await RequestAsync(rc, left);
        else rc.Restarting = false;
    }

    /// <summary>Test harness: at the first combat decision after a fresh landing, start a run of step backs.</summary>
    public static bool MeasureStart(ReplayController rc, ReplayStep step)
    {
        if (MeasureBacks <= 0 || _measureStarted || _pending != null || Target != null || !CombatManager.Instance.IsInProgress
            || UndoMeasure.HasArg("--cairn-measure-stepback-from-rewards") || UndoMeasure.HasArg("--cairn-measure-stepback-rooms")) return false;
        // --cairn-measure-stepback-after=K: play K fight decisions first (in-room copies to step back to).
        int after = int.TryParse(UndoMeasure.ArgValue("--cairn-measure-stepback-after="), out int k) ? k : 0;
        if (_decisionsSeen++ < after) return false;
        _measureStarted = true;
        int n = MeasureBacks - 1;
        rc.Restarting = true;
        Callable.From(() => { TaskHelper.RunSafely(RequestAsync(rc, n)); }).CallDeferred();
        return true;
    }

    /// <summary>
    /// Test harness, at the decision that leaves a room (the next decision of the script is past a room exit), with a copy
    /// taken there outside a fight. <c>--cairn-measure-stepback-from-rewards</c>: once per replay, on a won fight's
    /// reward screen, a chain of step backs that goes on into the fight (room loads included).
    /// <c>--cairn-measure-stepback-rooms</c>: in every such room, a chain of step backs through the room's own copies
    /// only; it ends at the first decision without one, and the replay plays on through the room again. True when a
    /// chain starts.
    /// </summary>
    public static bool MeasureStartInRoom(ReplayController rc, ReplayStep step)
    {
        bool fromRewards = UndoMeasure.HasArg("--cairn-measure-stepback-from-rewards"), rooms = UndoMeasure.HasArg("--cairn-measure-stepback-rooms");
        if (MeasureBacks <= 0 || !(fromRewards || rooms) || _pending != null || Target != null || rc.Script.Tape is not { } tape
            || !FightCopies.HasInRoom(step.Record.Index)) return false;
        if (fromRewards && (_measureStarted || !FightCopies.HasRewardsCopy(step.Record.Index))) return false;
        if (rooms && !RoomsMeasured.Add((rc.TapePath, step.Record.Index))) return false;
        var steps = rc.Script.Steps;
        int i = rc.Cursor;
        if (i >= steps.Count || steps[i] != step || tape.Records.FirstOrDefault(r => r.Index > step.Record.Index && r is BoundaryRecord { Type: BoundaryType.RoomExit }) is not { } exit
            || steps.Skip(i + 1).FirstOrDefault(s => s.IsDecision) is { } next && next.Record.Index < exit.Index) return false;
        _measureStarted = true;
        _copiesOnly = rooms;
        int n = MeasureBacks - 1;
        rc.Restarting = true;
        Callable.From(() => { TaskHelper.RunSafely(RequestAsync(rc, n)); }).CallDeferred();
        return true;
    }

    private static bool _copiesOnly;
    private static readonly HashSet<(string, int)> RoomsMeasured = new();

    /// <summary>
    /// A check's <c>--cairn-check-back</c> (<see cref="BulkCheck.Back"/>): at the decision at or after its record, start
    /// its run of step backs. True when started (the replay waits while <see cref="ReplayController.Restarting"/>).
    /// </summary>
    public static bool CheckStart(ReplayController rc, ReplayStep step)
    {
        if (!rc.CheckMode || BulkCheck.Back is not { Autoplay: false } back || _measureStarted || _pending != null || Target != null
            || step.Record.Index < back.Record) return false;
        _measureStarted = true;
        rc.Log.Line($"Check: {back.Count} step back(s) from record #{step.Record.Index} (--cairn-check-back).");
        rc.Restarting = true;
        Callable.From(() => { TaskHelper.RunSafely(RequestAsync(rc, back.Count - 1)); }).CallDeferred();
        return true;
    }

    /// <summary>
    /// A check's <c>--cairn-check-back=RECORD:COUNT:auto</c>: once the replay has performed RECORD, press Back while it
    /// runs, as the button does during autoplay (pause, wait for the next decision, step back), without holding up the
    /// replay's loop. The check's fast-forward starts again after.
    /// </summary>
    public static void CheckStartAutoplay(ReplayController rc)
    {
        if (!rc.CheckMode || BulkCheck.Back is not { Autoplay: true } back || _measureStarted || _pending != null || Target != null
            || rc.LastPerformedRecordIndex < back.Record) return;
        _measureStarted = true;
        rc.Log.Line($"Check: Back during autoplay after record #{rc.LastPerformedRecordIndex}, {back.Count} step back(s) (--cairn-check-back).");
        Callable.From(() => { TaskHelper.RunSafely(FromAutoplayAsync(rc, back.Count - 1)); }).CallDeferred();
    }

    private static async Task FromAutoplayAsync(ReplayController rc, int remaining)
    {
        if (rc.Mode == PlaybackMode.Playing)
        {
            rc.Pause();
            await rc.WaitUntilAsync(() => rc.AtGate && !RunManager.Instance.ActionExecutor.IsRunning, 10);
        }
        await RequestAsync(rc, remaining);
        // A step back inside the fight leaves this replay paused (the button's behaviour); a check goes on by itself.
        rc.ResumeCheck();
    }

    /// <summary>The targets the step backs of the current check replay landed on, in order.</summary>
    public static List<int> CheckArrivals { get; } = new();

    /// <summary>A new replay from the tape browser or a check: forget the measurement's state.</summary>
    private static int _decisionsSeen;

    public static void FreshReplay()
    {
        CheckArrivals.Clear();
        _measureStarted = false;
        _decisionsSeen = 0;
        _pending = null;
        Target = null;
        _gameOnly = false;
    }

    /// <summary>True while the replay is still on its way to a step back's target.</summary>
    public static bool Before(ReplayStep step) => Target is int t && step.Record.Index < t;
}
