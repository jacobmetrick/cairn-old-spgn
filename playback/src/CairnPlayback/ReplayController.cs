using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using Spgn.Codex;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;

namespace CairnPlayback;

internal enum PlaybackMode
{
    /// <summary>Waits for the Step button before each decision.</summary>
    Paused,
    /// <summary>Advances one decision per tick at the chosen speed.</summary>
    Playing,
}

/// <summary>
/// Drives a replay: walks the <see cref="ReplayScript"/> in order, performs inputs, hands recorded choices to the
/// game, waits for the actions the game issues by itself and compares every boundary with the game's state.
/// Inputs are fired without waiting for them to finish, because many of them only finish after a later choice
/// record (an event option that opens a card grid, a rest site Smith). Progress is checked through the expected
/// actions and boundaries that follow.
/// </summary>
internal sealed class ReplayController
{
    public static ReplayController? Active { get; private set; }

    private readonly Dictionary<int, DecodedAction> _actions;
    private readonly Dictionary<int, DecodedChoice> _choices;
    private readonly HashSet<int> _preExecuted = new();
    private readonly Dictionary<BoundaryType, int> _observedBoundaries = new();
    private readonly Dictionary<BoundaryType, int> _consumedBoundaries = new();
    private readonly List<string> _observedActions = new();
    private readonly List<ulong> _observedOwners = new();
    private int _observedActionCursor;
    private readonly Dictionary<int, DecodedMessage> _messages = new();
    /// <summary>Choices handed to the game per teammate: the next one's live choice ID (see <see cref="TeammateChoice"/>).</summary>
    private readonly Dictionary<ulong, uint> _teammateChoices = new();
    private readonly Dictionary<ulong, int> _liveResumes = new();
    private readonly ChoiceBroker _broker;
    internal ChoiceBroker Broker => _broker;
    private IDisposable? _selectorScope;
    private bool _stepRequested;
    private bool _skipRequested;
    private bool _stopped;
    private TaskCompletionSource? _wake;

    private ReplayController(string tapePath, ReplayScript script, RunPlan plan,
        List<DecodedAction> actions, List<DecodedChoice> choices)
    {
        TapePath = tapePath;
        Script = script;
        Plan = plan;
        _actions = actions.ToDictionary(a => a.Record.Index);
        _choices = choices.ToDictionary(c => c.Record.Index);
        Log = new ReplayLog(tapePath, script.Source);
        _broker = new ChoiceBroker(() => CombatManager.Instance.DebugOnlyGetState(),
            r => Log.Line($"Choice request dropped unanswered ({r.Description}: " +
                $"{string.Join(", ", r.Options.Select(c => c.Id.Entry))}): it was asked in a combat that has ended, " +
                "which abandons it in the game; the recording made no choice for it"));
    }

    public string TapePath { get; }
    /// <summary>The .spgn tape, or null for a Spire Codex journal.</summary>
    public SpgnTape? Tape => Script.Tape;
    public ReplaySource Source => Script.Source;
    /// <summary>True when replaying a Spire Codex journal (best effort, fewer checkpoints).</summary>
    public bool IsCodex => Source.Format == "codex";
    public ReplayScript Script { get; }
    public RunPlan Plan { get; }
    public ReplayLog Log { get; }
    public int Cursor { get; private set; }

    /// <summary>A ModChoice pick (E13 part E) whose screen a later input opens; see <see cref="ModChoiceReplay.SettleAsync"/>.</summary>
    internal ModChoiceReplay.Held? HeldModChoice { get; set; }
    public PlaybackMode Mode { get; private set; } = PlaybackMode.Paused;
    /// <summary>Decisions per second in autoplay.</summary>
    public double Speed { get; set; } = 2.0;
    public string Status { get; private set; } = "Starting";
    public string? Waiting { get; private set; }
    public List<Divergence> Divergences { get; } = new();
    /// <summary>
    /// Every state checksum the game made during this replay, in order, with its normalized description (kept when
    /// the tape has checksum records): what <c>--cairn-check-attention</c> compares between two replays of a tape.
    /// </summary>
    internal List<(string Value, string Context)> LiveChecksums { get; } = new();
    /// <summary>Cairn E13 part B: mod state to apply and room-entry digests to check; null when the tape has none.</summary>
    internal ModStateReplay? ModState { get; private set; }
    public bool Finished { get; private set; }

    public ReplayStep? Current => Cursor < Script.Steps.Count ? Script.Steps[Cursor] : null;

    /// <summary>True while this replay drives its run (see <see cref="PlaybackStatus.IsReplaying"/>).</summary>
    internal bool IsDrivingRun => !_stopped && !Finished;

    /// <summary>Index of the last tape record the replay performed, or -1 before the first.</summary>
    internal int LastPerformedRecordIndex => Cursor > 0 ? Script.Steps[Cursor - 1].Record.Index : -1;

    public int CurrentDecision => Current?.Number ?? Script.DecisionCount;

    public event Action? Changed;

    /// <summary>The option "Show attention" (spgn-spec E17).</summary>
    internal AttentionShow Attention { get; } = new();
    internal void NotifyChanged() => Changed?.Invoke();
    internal bool IsStopped => _stopped;

    // ---------------------------------------------------------------- lifecycle

    /// <param name="viewSlot">Co-op tapes: the slot of the player whose view to show (default: the recording player).</param>
    /// <param name="seekFloor">Fast-forward to this floor and pause at its first decision (see <see cref="FastSeek"/>).</param>
    /// <param name="check">Unattended check (<see cref="BulkCheck"/>): fast-forward to the end, stop when stuck.</param>
    /// <param name="start">Start from this save at this record instead of the beginning of the run (<see cref="StartPoint"/>).</param>
    /// <param name="replayAnyway">Replay a tape that needs a mod this game has not loaded (<see cref="ModBuildRefusedException"/>).</param>
    /// <param name="simSeekFloor">A check only (<see cref="BulkCheck.SimSeekArgument"/>): start from the engine's save at this floor.</param>
    public static async Task<ReplayController> StartAsync(string tapePath, int? viewSlot = null, int? seekFloor = null, bool check = false,
        StartPoint? start = null, bool replayAnyway = false, int? simSeekFloor = null, int? stepBackTo = null)
    {
        if (Active != null) throw new InvalidOperationException("A replay is already running.");
        if (stepBackTo == null) StepBack.FreshReplay();
        FightCopies.Clear();
        UndoMeasure.BeginReplay(tapePath, start?.Record);
        ReplayScript script;
        List<DecodedAction> actions = new();
        List<DecodedChoice> choices = new();
        var (journal, tape) = Recording.Load(tapePath);
        // Seek by simulation: let the engine make a save at the target floor. Any refusal or failure falls back to
        // fast-forwarding from the start, so everything that can fail happens here, before the run is set up.
        string? simNote = null;
        // Seek by the game's own saves (prototype, GameSeekCache, docs/GAME-SEEK.md): a room-entry save an earlier clean
        // replay of this tape kept. Tried before the engine; a seek past the kept save fast-forwards the rest.
        if (tape != null && start == null && GameSeekCache.Enabled && (check ? GameSeekCache.CheckFloor : seekFloor) is int gameFloor && gameFloor > 1)
        {
            var (keptFloor, kept, why) = GameSeekCache.Find(tapePath, gameFloor);
            if (kept != null)
            {
                start = kept;
                simNote = $"Seek by the game's saves: kept save at floor {keptFloor} (record #{kept.Record}) for floor {gameFloor}.";
            }
            else simNote = $"Seek by the game's saves not used: {why}.";
        }
        if (tape != null && start == null && (check ? simSeekFloor : seekFloor) is int simFloor && simFloor > 1)
        {
            var (simStart, why) = await SimSeek.TryAsync(tape, tapePath, simFloor);
            if (simStart != null)
            {
                try
                {
                    _ = ReplayScript.Build(tape, null).StartingAt(simStart.Record);
                    // FromJson reports a save this game can't read in its result instead of throwing.
                    var read = MegaCrit.Sts2.Core.Saves.SaveManager.FromJson<MegaCrit.Sts2.Core.Saves.SerializableRun>(simStart.SaveJson);
                    if (!read.Success || read.SaveData == null) throw new System.IO.InvalidDataException($"this game can't read it ({read.Status} {read.ErrorMessage})");
                    start = simStart;
                    simNote = $"Seek by simulation: the engine made a save at floor {simFloor} (record #{simStart.Record})" + (why.Length > 0 ? $"; {why}" : "") + ".";
                }
                catch (Exception ex) { why = $"its save could not be used: {ex.Message}"; }
            }
            simNote ??= $"Seek by simulation not used, fast-forwarding instead: {why}.";
        }
        if (tape == null)
        {
            script = CodexScript.Build(journal!);
        }
        else
        {
            ulong? view = viewSlot is { } slot && slot >= 0 && slot < tape.PlayerIds.Count ? tape.PlayerIds[slot] : null;
            script = ReplayScript.Build(tape, view);
            if (start != null) script = script.StartingAt(start.Record);
            (actions, choices) = TapeDecoder.DecodeAll(tape);
        }
        if (start != null && tape == null) throw new NotSupportedException("Only a tape can start from a save.");
        // Cairn E13 part A: the tape's mods and builds against this game's. Hashing the mod files runs off the game thread.
        int startRecord = start?.Record ?? 0;
        var modFindings = await Task.Run(() => ModBuildCheck.Before(script, startRecord, replayAnyway));
        if (!replayAnyway) ModStateReplay.CheckMods(script);
        var plan = RunSetup.Plan(script);
        var controller = new ReplayController(tapePath, script, plan, actions, choices);
        if (script.IsCoop && script.Tape is { } coopTape)
            foreach (var m in TapeDecoder.DecodeMessages(coopTape))
                controller._messages[m.Record.Index] = m;
        Active = controller;
        controller.ViewSlot = viewSlot;
        controller.StartPointUsed = start;
        controller.Log.Header(plan, actions, choices);
        // §8.11: the engine's states for the rooms before the landing, made on a worker thread while the run loads.
        if (script.Tape is { } landed && (start?.Record ?? (seekFloor is int sf ? EngineStates.RoomStartAt(landed, sf) : null)) is int landing)
            EngineStates.Prefetch(landed, tapePath, landing);
        else EngineStates.Prefetch(null, tapePath, 0);
        controller.SimNote = simNote;
        if (simNote != null) controller.Log.Line(simNote);
        if (replayAnyway) controller.Log.Line("Warning: replaying anyway, without a mod the tape needs. Its entries on the tape are skipped where they cannot be applied.");
        foreach (var f in modFindings) controller.Log.Line((f.Severity == ModBuildSeverity.Note ? "Note: " : "Warning: ") + f.Text);
        controller.ModState = ModStateReplay.For(script);
        if (controller.ModState is { } modState)
        {
            controller.Log.Line($"Note: this tape keeps mod state (Cairn E13): {modState.Records} ModState record(s), put back at their place by saved properties, and {modState.Digests} room-entry digest(s), checked against the replay.");
            if (modState.Excluded.Count > 0)
                controller.Log.Line($"Note: the recorder left out the state of {string.Join(", ", modState.Excluded)} on purpose (its mod_state_exclude); not recorded, not applied and not in the digests.");
            if (modState.OtherSeatLine is { } otherSeat) controller.Log.Line(otherSeat);
            else if (modState.ConfigValues > 0)
            {
                // Before the run starts: mods read their config when the run launches.
                controller.Log.Line($"Mod config on the tape ({modState.ConfigValues} value(s), declared or scanned), applied in memory for the replay:");
                foreach (string line in modState.ApplyConfigBeforeRun()) controller.Log.Line(line);
            }
        }
        if (script.Source.Damage is { } damaged)
        {
            controller.Log.Line($"Warning: {damaged.Summary}.");
            foreach (var f in damaged.Faults.Take(20)) controller.Log.Line($"  recorder fault at {damaged.Describe(f)}: {f.Message}");
        }
        // Cairn E14: say up front that the run used the dev console; each command is logged at its step.
        if (script.Tape is { } recorded && ConsoleUse.FromHeader(recorded.Header) is { Used: true } console)
            controller.Log.Line($"Note: this run used the dev console: {console.Commands} command(s), {console.RunChanging} of them change the run and are replayed" +
                (console.DebugFlag == true ? "; the game marked the run as debug-tool-used" : "") + ".");
        try
        {
            CoopView.Reset();
            // Before the run starts: the run's own setup already marks cards and relics seen.
            ReplayProgress.Guard.Begin();
            controller.Hook();
            if (start != null)
            {
                controller.Log.Line($"Starting from a save at record #{start.Record}" + (start.Source is { } by ? $" (made by {by})" : "")
                    + "; the records before it are not replayed.");
                var counters = RunCounters.Before(script.Tape!, start.Record);
                // A save GameSeekCache kept carries the live action and hook IDs of its save point: exact, where the
                // tape's derivation can miss an ID the game used by itself.
                if (GameSeekCache.CountersOf(start) is var (liveAction, liveHook))
                {
                    if (liveAction != counters.NextActionId || liveHook != counters.NextHookId)
                        controller.Log.Line($"Note: the kept save's action/hook IDs {liveAction}/{liveHook} replace the tape's derived {counters.NextActionId}/{counters.NextHookId}.");
                    counters = counters with { NextActionId = liveAction, NextHookId = liveHook };
                }
                await RunSetup.StartFromSave(plan, start, counters);
            }
            else await RunSetup.Start(plan);
            ReplayRun = new WeakReference<RunState>(RunManager.Instance.DebugOnlyGetState()!);
            try
            {
                foreach (var f in ModBuildCheck.AfterStart(script, startRecord)) controller.Log.Line("Warning: " + f.Text);
            }
            catch (Exception ex) { controller.Log.Line($"Note: the mods' patch summaries could not be compared: {ex.Message}"); }
            controller.Log.Flush();
            controller.InstallSelector();
            ReplayOverlay.Show(controller);
            controller.CheckMode = check;
            if (stepBackTo != null) { BackTimings.Mark("after the load"); BackTimings.LoadEnded(); }
            if (check || stepBackTo != null) controller.BeginSeek(int.MaxValue);
            else if (seekFloor is int floor && floor > 0) controller.BeginSeek(floor);
            _ = TaskHelper.RunSafely(controller.RunAsync());
        }
        catch
        {
            controller.Stop("failed to start");
            throw;
        }
        return controller;
    }

    /// <summary>What seek by simulation did for this replay (used or why not), or null when it wasn't asked for.</summary>
    public string? SimNote { get; private set; }

    /// <summary>The run the last replay started, which outlives the replay once the player takes over or it hands off.</summary>
    private static WeakReference<RunState>? ReplayRun;

    /// <summary>True when this run was started by a replay, whether or not the replay still drives it.</summary>
    internal static bool IsReplayRun(RunState? state) =>
        state != null && ReplayRun != null && ReplayRun.TryGetTarget(out var run) && ReferenceEquals(run, state);

    public void Stop(string reason)
    {
        if (_stopped) return;
        EndSeek("the replay stopped", pause: false);
        _stopped = true;
        Status = $"Stopped: {reason}";
        Unhook();
        _selectorScope?.Dispose();
        _selectorScope = null;
        _broker.Clear();
        LoadGuard.ReplayEnded(this);
        if (!Finished) foreach (string line in _timings.Report()) Log.Line(line);
        // Cairn E13 part C: the player's own config values go back once the replay is over.
        if (DeclaredConfigReplay.Restore() is { } restored) Log.Line(restored);
        Log.Line($"Replay stopped: {reason}");
        UndoMeasure.EndReplay("stopped: " + reason);
        Log.Flush();
        if (Active == this) Active = null;
        ReportToCheck();
        Wake();
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- taking over

    /// <summary>
    /// How long after a step the game may still act on the replay's own clicks (a screen handler that runs a little
    /// later) without that counting as the player taking over.
    /// </summary>
    private const ulong TakeoverGraceMs = 1500;
    private int _issuing;
    private int _driving;
    private ulong _drivenUntil;

    /// <summary>True while the replay itself is queueing an action for the local player.</summary>
    internal bool IsIssuing => _issuing > 0;

    /// <summary>True while the replay performs a step, and shortly after (see <see cref="TakeoverGraceMs"/>).</summary>
    internal bool IsDriving => _driving > 0 || Time.GetTicksMsec() < _drivenUntil;

    /// <summary>True only while the replay is inside a step (no grace period after it).</summary>
    internal bool IsPerformingStep => _driving > 0;

    /// <summary>Queues an action for the local player as the replay (not as the player taking over).</summary>
    private void Issue(GameAction action)
    {
        _issuing++;
        try { RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(action); }
        finally { _issuing--; }
    }

    /// <summary>
    /// True while the replay waits after a step it could not perform: the player may then do that step by hand and
    /// press Skip (see <see cref="ReplayInputGuard"/>).
    /// </summary>
    internal bool IsStuck { get; private set; }

    /// <summary>Single player only: the player may end the replay and play on (see <see cref="TakeOver"/>).</summary>
    public bool CanTakeOver => !Script.IsCoop;

    /// <summary>A move of the player's own was refused; says why in the overlay.</summary>
    internal void RefusedMove(string what)
    {
        Notice = $"You cannot {what} during a replay. " + (CanTakeOver
            ? "Press Take over to play the run yourself."
            : "In co-op the replay plays every player; press Quit to leave it.");
        _noticeUntil = Time.GetTicksMsec() + 4000;
        Changed?.Invoke();
    }

    private ulong _noticeUntil;

    /// <summary>A short message for the overlay (a refused move), or null when there is none.</summary>
    public string? Notice
    {
        get => Time.GetTicksMsec() < _noticeUntil ? _notice : null;
        private set => _notice = value;
    }

    private string? _notice;

    /// <summary>
    /// Single player, after Take over: the replay is paused and the player's own moves are allowed. The first one ends
    /// the replay and hands the run over (<see cref="HandOffToPlayer"/>), before that move runs. Until then the replay
    /// still owns the run (<see cref="PlaybackStatus.IsReplaying"/> stays true), and Resume, Play or Step go back to it.
    /// </summary>
    public bool TakeOverPending { get; private set; }

    /// <summary>True once the replay handed the run to the player: the game's run timer runs on its own from then on.</summary>
    internal bool HasHandedOff { get; private set; }

    /// <summary>Single player: pauses the replay and lets the player's next move take the run over.</summary>
    public void TakeOver()
    {
        if (!CanTakeOver || _stopped || Finished) return;
        _modeBeforeTakeOver = Mode;
        Pause();
        TakeOverPending = true;
        Log.Line("Take over pressed: the replay is paused; the player's next move ends it.");
        Changed?.Invoke();
    }

    private PlaybackMode _modeBeforeTakeOver;

    /// <summary>
    /// Single player: the player changed their mind after Take over (Resume replay). The replay keeps the run and goes
    /// on as before: autoplay again if it was playing, else paused.
    /// </summary>
    public void CancelTakeOver()
    {
        if (!TakeOverPending) return;
        TakeOverPending = false;
        Log.Line("Take over cancelled: the replay keeps the run.");
        if (_modeBeforeTakeOver == PlaybackMode.Playing) Play();
        else Changed?.Invoke();
    }

    /// <summary>
    /// Ends the replay and hands the run to the player, from the guard of their first own move after Take over, before
    /// that move runs: a recorder that starts recording on <see cref="PlaybackStatus.HandedOff"/> sees the move itself.
    /// </summary>
    internal void HandOffToPlayer(string move)
    {
        if (!TakeOverPending || _stopped) return;
        TakeOverPending = false;
        int last = LastPerformedRecordIndex;
        HasHandedOff = true;
        Stop($"you took over ({move}); the run is yours (it is not saved)");
        // The run is the player's now: the replay controls go.
        ReplayOverlay.Hide();
        HandOffRunTime.Apply(Tape, last, Log.Line);
        PlaybackStatus.RaiseHandedOff(TapePath, last, "the player took over");
    }

    /// <summary>
    /// Ends the replay and goes straight back to the main menu, the way the pause menu's Save and Quit does (fade out,
    /// clean up the run, load the menu), without an abandon's death sequence. A replay saves nothing.
    /// </summary>
    public async Task QuitToMenuAsync()
    {
        if (_quitting) return;
        _quitting = true;
        Stop("you quit the replay");
        MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController.Instance?.StopMusic();
        await MegaCrit.Sts2.Core.Nodes.NGame.Instance!.ReturnToMainMenu();
    }

    private bool _quitting;

    // ---------------------------------------------------------------- fast seek

    private FastSeek? _seek;

    /// <summary>True while fast-forwarding to a floor (see <see cref="FastSeek"/>).</summary>
    public bool Seeking => _seek != null;

    /// <summary>The floor a seek runs to, or null.</summary>
    public int? SeekFloor => _seek?.TargetFloor;

    /// <summary>A step back replays the actions to its target fast (StepBack); it pauses there.</summary>
    internal void FastForward()
    {
        if (!Seeking) BeginSeek(int.MaxValue);
    }

    private void BeginSeek(int floor)
    {
        _seek = FastSeek.Begin(floor, BackLoad.SeekOptions(StepBack.Target != null, CheckMode));
        Mode = PlaybackMode.Playing;
        string target = floor == int.MaxValue ? "the end of the tape" : $"floor {floor}";
        Log.Line($"Fast-forwarding to {target}: fast mode Instant, {_seek.Options.Describe()}, frame rate uncapped; every check stays on.");
        Changed?.Invoke();
    }

    /// <summary>An unattended check (<see cref="BulkCheck"/>): runs to the end and stops instead of waiting when stuck.</summary>
    public bool CheckMode { get; private set; }

    /// <summary>True when a check replay ended by handing the run off (<see cref="BulkCheck.HandOff"/>).</summary>
    public bool HandedOffInCheck { get; private set; }

    private readonly ulong _startedMsec = Time.GetTicksMsec();
    private readonly StepTimings _timings = new();

    /// <summary>Seconds since the replay was created.</summary>
    public double ElapsedSeconds => (Time.GetTicksMsec() - _startedMsec) / 1000.0;

    private bool _reportedToCheck;

    /// <summary>The co-op seat the replay was started for (null: the recording player).</summary>
    internal int? ViewSlot { get; private set; }
    /// <summary>The save the replay started from, if any.</summary>
    internal StartPoint? StartPointUsed { get; private set; }
    /// <summary>Stopped to start again for a step back (<see cref="StepBack"/>): not the end of a check's replay.</summary>
    internal bool Restarting { get; set; }

    private void ReportToCheck()
    {
        // A step back's replay that failed to start goes again from the run's start (StepBack), not to the check.
        if (!CheckMode || _reportedToCheck || Restarting || (!_loopStarted && StepBack.Target != null)) return;
        _reportedToCheck = true;
        BulkCheck.ReplayEnded(this);
    }

    /// <summary>Ends a seek and restores the player's settings. At the target, the replay pauses there.</summary>
    private void EndSeek(string why, bool pause)
    {
        if (_seek is not { } seek) return;
        _seek = null;
        seek.End();
        Log.Line($"Fast-forward ended after {seek.ElapsedSeconds:0.0} s: {why}.");
        if (pause) Mode = PlaybackMode.Paused;
        Changed?.Invoke();
    }

    /// <summary>The seek's floor is reached once the run is on it (or past it) and a decision is next.</summary>
    private bool SeekTargetReached() =>
        _seek is { } seek && RunManager.Instance.DebugOnlyGetState()?.TotalFloor is int floor && floor >= seek.TargetFloor;

    public void Play() { TakeOverPending = false; Mode = PlaybackMode.Playing; Wake(); Changed?.Invoke(); }

    /// <summary>A check paused by a Back during autoplay (<see cref="StepBack.CheckStartAutoplay"/>) fast-forwards on.</summary>
    internal void ResumeCheck()
    {
        if (CheckMode && !_stopped && !Seeking) BeginSeek(int.MaxValue);
    }

    /// <summary>Pauses; during a seek, ends it here at normal speed.</summary>
    public void Pause()
    {
        EndSeek("paused by you", pause: false);
        Mode = PlaybackMode.Paused;
        Changed?.Invoke();
    }

    public void Step() { TakeOverPending = false; _stepRequested = true; Wake(); Changed?.Invoke(); }

    /// <summary>Skips the step the replay is stuck on, for example after doing it by hand.</summary>
    public void Skip() { _skipRequested = true; Wake(); }

    private void Wake() => _wake?.TrySetResult();

    // ---------------------------------------------------------------- game hooks

    // Spirebird writes boundaries from these same events, so state captured here lines up with the recording.
    private void Hook()
    {
        TurnStartConsole.Reset();
        RunManager.Instance.RunStarted += OnRunStarted;
        RunManager.Instance.RoomEntered += OnRoomEntered;
        RunManager.Instance.RoomExited += OnRoomExited;
        RunManager.Instance.ActEntered += OnActEntered;
        CombatManager.Instance.CombatSetUp += OnCombatSetUp;
        CombatManager.Instance.CombatBegan += OnCombatBegan;
        // Subscribed before the combat screen subscribes (it does so per combat), so this runs first.
        CombatManager.Instance.CombatWon += OnCombatWon;
        CombatManager.Instance.CombatEnded += OnCombatEnded;
        CombatManager.Instance.TurnStarted += OnTurnStarted;
    }

    private void Unhook()
    {
        TurnStartConsole.Reset();
        RunManager.Instance.RunStarted -= OnRunStarted;
        RunManager.Instance.RoomEntered -= OnRoomEntered;
        RunManager.Instance.RoomExited -= OnRoomExited;
        RunManager.Instance.ActEntered -= OnActEntered;
        CombatManager.Instance.CombatSetUp -= OnCombatSetUp;
        CombatManager.Instance.CombatBegan -= OnCombatBegan;
        CombatManager.Instance.CombatWon -= OnCombatWon;
        CombatManager.Instance.CombatEnded -= OnCombatEnded;
        CombatManager.Instance.TurnStarted -= OnTurnStarted;
        if (_executor != null) _executor.BeforeActionExecuted -= OnBeforeActionExecuted;
        CancelledActionIds.End();
        if (_checksums is { HasRecords: true } checks) { checks.Detach(); Log.Line(checks.Summary()); }
        if (ModState?.Summary() is { } modStateSummary) Log.Line(modStateSummary);
        _checksums = null;
        _executor = null;
    }

    private MegaCrit.Sts2.Core.GameActions.ActionExecutor? _executor;
    private ChecksumCheck? _checksums;

    /// <summary>State checksums that differed from the tape's so far (<see cref="GameSeekCache"/> keeps no save after one).</summary>
    public int ChecksumsDiffering => _checksums?.Differing ?? 0;
    /// <summary>Rewind prototype (UndoMeasure, combat load): the record the replay jumps to after this step.</summary>
    private int? _jumpToRecord;

    private sealed record Rewind(int Index, Func<Task<string?>> Apply, Action? After);
    private Rewind? _rewind;

    /// <summary>A step back inside the current fight: at the replay's next turn of its loop, <paramref name="apply"/>
    /// writes the copy back (null: no copy, nothing happens) and the cursor moves to <paramref name="record"/>.</summary>
    internal bool RequestRewind(int record, Func<Task<string?>> apply, Action? after = null)
    {
        int index = -1;
        for (int k = 0; k < Script.Steps.Count; k++) if (Script.Steps[k].Record.Index == record) { index = k; break; }
        if (index < 0) return false;
        _rewind = new Rewind(index, apply, after);
        Wake();
        return true;
    }
    private ResumeReload? _resumeReload;

    private void InstallSelector()
    {
        // The action executor is created per run, so subscribe once the run exists.
        _executor = RunManager.Instance.ActionExecutor;
        _executor.BeforeActionExecuted += OnBeforeActionExecuted;
        _checksums = new ChecksumCheck(this, Script);
        _resumeReload = ResumeReload.For(Script);
        // Cairn E18: the IDs the recording's game gave to actions it cancelled.
        if (Script.Steps.Count > 0 && CancelledActionIds.Begin(Script.Tape, Script.Steps[0].Record.Index, Log.Line) is > 0 and var cancelled)
            Log.Line($"The tape names {cancelled} action IDs given to cancelled actions (action_cancelled); the replay skips them.");
        // A teammate's choice IDs count again from 0 after a resume (0HMKWXD21573 #212).
        if (_resumeReload != null) _resumeReload.Reset += () => _teammateChoices.Clear();
        _checksums.Attach();
        var player = Me ?? throw new InvalidOperationException("No local player in the replay run.");
        // The local selector, not a per-player one: with a per-player selector the game reserves no choice ID, does
        // not pause the action for the choice (so no resume and no new action ID) and reports nothing, unlike the live
        // run. With the local selector it does all of that except the report, which ReplaySelector makes itself.
        _selectorScope = GameBuild.UseLocalSelector(new ReplaySelector(_broker, player));
    }

    private void OnRunStarted(RunState _) => Observe(BoundaryType.RunStart);
    private void OnRoomExited() => Observe(BoundaryType.RoomExit);
    private void OnActEntered() => Observe(BoundaryType.ActEnter);
    private void OnCombatSetUp(CombatState _)
    {
        _resumeReload?.OnCombatSetUp(Log.Line);
        _combatBegan = null;
        _combatSetUp = CaptureNow(nameof(BoundaryType.CombatStart));
        Observe(BoundaryType.CombatStart, _combatSetUp);
    }

    // A replay started from a save (StartPoint): the loaded combat room rolls its first enemy intents before it raises
    // RoomEntered, so the room entry's MonsterAi counter is one ahead of the recording's, every other value equal and the
    // combat start, every turn start and every state checksum after it matching (5GA605Z88E8V floor 2 from Spire Mentor's
    // save; the game's own Continue of that save showed the same, 2026-12-02). Inferred: with nothing queued from the room
    // entry, CombatManager.StartCombatInternal does not yield before AfterCreatureAdded. So the first room entry of a
    // loaded start also passes with the state at combat set-up, before any intent.
    private StateSnapshot? _combatSetUp;
    private bool _loadedRoomEntered;

    // A combat room raises RoomEntered after it starts the combat's turn loop (CombatRoom.StartCombat). At normal speed
    // the loop then waits 0.5 s before the first turn (CombatManager.StartCombatInternal), so the recorders write the
    // room entry before the first turn. Under a fast-forward (fast mode Instant) the wait is skipped, and the first turn,
    // with its draws and shuffles, can run before RoomEntered (ER0ZY92QYFGU floor 38, Battleworn Dummy: the run Shuffle
    // counter 3 ahead, matching again at the combat end). So when the combat began before RoomEntered, the room entry
    // also gets the state at CombatBegan, just before that wait.
    private StateSnapshot? _combatBegan;
    private void OnCombatBegan(CombatState _) => _combatBegan = CaptureNow("combat began");
    private void OnRoomEntered()
    {
        // A start from a save with the fight finished (StepBack): the load enters that room again, which the tape
        // doesn't record (its next room entry is the next room's).
        if (!_loadedRoomEntered && Script.StartRecord is int start && Script.AfterFightEnd(start))
        {
            _loadedRoomEntered = true;
            Log.Line($"Loaded the save at the fight's end: back on its reward screen (record #{start}).");
            return;
        }
        var snapshot = CaptureNow(nameof(BoundaryType.RoomEnter));
        if (snapshot != null && _combatBegan != null
            && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is MegaCrit.Sts2.Core.Rooms.CombatRoom)
        {
            snapshot.Alternative = _combatBegan;
            snapshot.AlternativeNote = "the state when the combat began (the replay's first turn ran before the room-entered event)";
        }
        if (snapshot != null && Script.StartRecord != null && !_loadedRoomEntered && _combatSetUp != null
            && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is MegaCrit.Sts2.Core.Rooms.CombatRoom)
        {
            snapshot.Alternative = _combatSetUp;
            snapshot.AlternativeNote = "the state at combat set-up (a loaded combat room rolls its first intents before the room-entered event)";
        }
        _loadedRoomEntered = true;
        _combatBegan = null;
        ModState?.OnRoomEntered();
        FightCopies.OnRoomEntered();
        StepBack.OnRoomEntered(this);
        UndoMeasure.OnRoomEntered();
        Observe(BoundaryType.RoomEnter, snapshot);
    }
    // The recorders write a combat end at CombatEnded. At normal speed nothing changes between CombatWon and it, but the
    // combat screen rolls the rewards on CombatWon, after its victory animation: with fast mode Instant (a fast-forward)
    // that comes before CombatEnded, a combat's worth of Rewards RNG early (0VSKKWZQY9D2). So a won combat's end is
    // captured at CombatWon, which this handler sees first; a lost combat has none and is captured at CombatEnded.
    private StateSnapshot? _combatWon;
    private MegaCrit.Sts2.Core.Rooms.CombatRoom? _wonRoom, _endedByFallback;
    private ulong _wonAt;
    private void OnCombatWon(MegaCrit.Sts2.Core.Rooms.CombatRoom room)
    {
        _combatWon = CaptureNow("combat won");
        _wonRoom = room;
        _wonAt = Time.GetTicksMsec();
        TurnStartConsole.OnCombatWon();
    }
    private void OnCombatEnded(MegaCrit.Sts2.Core.Rooms.CombatRoom room)
    {
        _wonRoom = null;
        if (ReferenceEquals(room, _endedByFallback)) { _endedByFallback = null; return; }
        // The combat screen rolls the rewards after a wait (NCombatUi.ShowRewards). For a boss under the game's Fast
        // setting that wait is half the death animation, and with none it is 0 and skipped: the rewards are rolled
        // inside CombatWon, before the recorders' combat end, so the recording's Rewards RNG counter is higher (11-16 on
        // 9LJM56441HVB and U8212Q653QEF, every later state checksum matching). Under Normal speed, or with a death
        // animation, they are rolled later, as for any other combat. So a boss also gets the state at CombatEnded,
        // after the replay's own instant roll, and its combat end passes if either matches.
        if (_combatWon != null && room.RoomType == MegaCrit.Sts2.Core.Rooms.RoomType.Boss)
        {
            _combatWon.Alternative = CaptureNow("boss combat ended");
            _combatWon.AlternativeNote = "the state after the boss rewards were rolled (recorded under Fast speed)";
        }
        Observe(BoundaryType.CombatEnd, _combatWon);
        _combatWon = null;
    }

    /// <summary>
    /// A fight an event starts without leaving the event (Battleworn Dummy: <c>EnterCombatWithoutExitingEvent</c>) is won
    /// (CombatWon, "has won against encounter" in the game log) and the event screen comes back, but CombatEnded is not
    /// raised in the replay, while the recorders wrote a combat end there (9LJM56441HVB and ER0ZY92QYFGU floor 45/38:
    /// every state checksum of the fight matched, then the replay waited for the end forever). So while the replay waits
    /// for a combat end, a combat won a second ago and over since then counts as ended, with the CombatWon snapshot; a
    /// CombatEnded raised later for that same room is ignored. The cause, a skipped <c>Cmd.Wait</c> that lets the room
    /// proceed inside CombatWon, is handled by <see cref="ProceedAfterCombatEnds"/> since 0.9.61; this stays as a fallback.
    /// </summary>
    private void EndWonCombatWithoutEndedEvent()
    {
        if (_wonRoom == null || Time.GetTicksMsec() - _wonAt < 1000 || CombatManager.Instance.IsInProgress) return;
        Log.Line($"Combat won with no CombatEnded from the game ({_wonRoom.Encounter?.Id}); counting its end from the win.");
        _endedByFallback = _wonRoom;
        _wonRoom = null;
        Observe(BoundaryType.CombatEnd, _combatWon);
        _combatWon = null;
    }
    // Spirebird records a turn-start boundary for both sides' turns.
    private void OnTurnStarted(CombatState _) => Observe(BoundaryType.TurnStart);

    private readonly Dictionary<BoundaryType, List<StateSnapshot?>> _snapshots = new();

    private StateSnapshot? CaptureNow(string where)
    {
        try { return StateSnapshot.Capture(RunManager.Instance.DebugOnlyGetState(), Me); }
        catch (Exception ex) { ModEntry.LogError($"Snapshot at {where} failed: {ex.Message}"); return null; }
    }

    private void Observe(BoundaryType type, StateSnapshot? captured = null)
    {
        _observedBoundaries[type] = _observedBoundaries.GetValueOrDefault(type) + 1;
        var snapshot = captured ?? CaptureNow(type.ToString());
        if (!_snapshots.TryGetValue(type, out var list)) _snapshots[type] = list = new List<StateSnapshot?>();
        list.Add(snapshot);
        Wake();
    }

    private StateSnapshot? _runEndSnapshot;

    /// <summary>Called from a prefix on <c>RunManager.OnEnded</c>: the state the recorders write as the run end.</summary>
    internal void ObserveRunEnd()
    {
        try { _runEndSnapshot ??= StateSnapshot.Capture(RunManager.Instance.DebugOnlyGetState(), Me); }
        catch (Exception ex) { ModEntry.LogError($"Snapshot at the run end failed: {ex.Message}"); }
        Wake();
    }

    private readonly List<StateSnapshot?> _beforeCombatStart = new();

    /// <summary>Called from <c>Hook.BeforeCombatStart</c>: the moment Spire Codex records a combat start.</summary>
    internal void ObserveBeforeCombatStart()
    {
        StateSnapshot? snapshot = null;
        try { snapshot = StateSnapshot.Capture(RunManager.Instance.DebugOnlyGetState(), Me); }
        catch (Exception ex) { ModEntry.LogError($"Snapshot before combat start failed: {ex.Message}"); }
        _beforeCombatStart.Add(snapshot);
        Wake();
    }

    /// <summary>
    /// The state when the game called <c>Hook.BeforeCombatStart</c> for the combat whose start boundary was consumed
    /// last, waiting up to <paramref name="timeoutSeconds"/> for it. Null when it never came.
    /// </summary>
    internal async Task<StateSnapshot?> BeforeCombatStartSnapshotAsync(double timeoutSeconds)
    {
        int wanted = _consumedBoundaries.GetValueOrDefault(BoundaryType.CombatStart);
        if (wanted <= 0) return null;
        if (!await WaitUntilAsync(() => _beforeCombatStart.Count >= wanted, timeoutSeconds)) return null;
        return _beforeCombatStart[wanted - 1];
    }

    private void OnBeforeActionExecuted(GameAction action)
    {
        if (_executor != null) NonInteractiveSwitch.BeforeAction(_executor, action);
        string? name = null;
        try { name = action.ToNetAction().GetType().Name; }
        catch { /* Hook actions have no net form; Spirebird records them as aux hook_action. */ }
        if (name == null) return;
        // An action paused for a player choice goes through the executor again when it resumes
        // (GameAction.Execute from ReadyToResumeExecuting). It is not a new action: counting it would shift every
        // later check by one (seen on 0HMKWXD21573 after a teammate's resume).
        if (action.State == MegaCrit.Sts2.Core.Entities.Actions.GameActionState.ReadyToResumeExecuting)
        {
            _liveResumes[action.OwnerId] = _liveResumes.GetValueOrDefault(action.OwnerId) + 1;
            Wake();
            return;
        }
        _observedActions.Add(name);
        _observedOwners.Add(action.OwnerId);
        Wake();
    }

    internal static Player? Me => LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState());

    // ---------------------------------------------------------------- main loop

    private bool _loopStarted;

    /// <summary>The last decision taken in the current room while nothing of an option was under way, and its floor.</summary>
    private (int Record, int Floor)? _roomOpener;

    /// <summary>
    /// The decision whose option <paramref name="step"/> is inside, or null: in a rest site, a shop or an event, a
    /// decision reached while the option of the room's last decision is still under way, waiting for it (a card choice
    /// it asks for, the rewards screen it offered, a screen of its own such as a mini-game). The room's exit (a map
    /// vote) never is. Otherwise this decision becomes the room's last.
    /// </summary>
    private async Task<int?> InsideOptionAsync(ReplayStep step)
    {
        int floor = RunManager.Instance.DebugOnlyGetState()?.TotalFloor ?? -1;
        if (RoomScreens.Kind() is not CopyKind kind) { _roomOpener = null; return null; }
        // The option's effects may still be ending (an event's next page comes after its task): wait for either.
        if (_roomOpener is { } o && o.Floor == floor && o.Record < step.Record.Index
            && step.Record is not ActionRecord { TypeName: "NetVoteForMapCoordAction" }
            && RoomScreens.OptionUnderWay(kind)
            && await WaitUntilAsync(() => !RoomScreens.OptionUnderWay(kind) || _broker.HasPending || MegaCrit.Sts2.Core.Nodes.Screens.Overlays.NOverlayStack.Instance?.Peek() != null, 3)
            && RoomScreens.OptionUnderWay(kind))
            return o.Record;
        _roomOpener = (step.Record.Index, floor);
        return null;
    }

    private async Task RunAsync()
    {
        _loopStarted = true;
        Status = "Running";
        Changed?.Invoke();
        while (!_stopped && Cursor < Script.Steps.Count)
        {
            var step = Script.Steps[Cursor];
            LoadGuard.BeforeStep(this, step);
            if (UndoMeasure.ShouldStop(step, Script.StartRecord) && !StepBack.Before(step))
            {
                // Let the room entry finish before the run is torn down: its async continuation (a treasure room's
                // relic session, an event) would otherwise run against the next run's synchronizers (rewind §8.5).
                // The step comes before the game has entered that room: wait for the floor to be the record's, then
                // for the room change to end.
                int? floor = (step.Record as BoundaryRecord)?.TotalFloor;
                bool settled = await WaitUntilAsync(() => floor == null || RunManager.Instance.DebugOnlyGetState()?.TotalFloor >= floor, 30)
                    && await WaitUntilAsync(() => !GameBuild.IsChangingRooms, 30);
                Log.Line($"Measurement: stopped at the next room entry (record #{step.Record.Index}){(settled ? "" : ", room change still in progress after 30 s")}.");
                break;
            }
            if (step.IsDecision && Seeking && SeekTargetReached())
                EndSeek($"reached floor {SeekFloor}; paused before its first decision (step {step.Number})", pause: true);
            if (step.IsDecision && StepBack.Arrived(this, step) && !CheckMode)
                EndSeek($"stepped back to step {step.Number}", pause: true);
            // A step back is under way: this replay ends at the main menu.
            if (Restarting)
            {
                await WaitUntilAsync(() => !Restarting, 60);
                if (_stopped) break;
            }
            // A step back inside the current fight (FightCopies): write the copy back and pause at its decision.
            if (_rewind is { } rewind)
            {
                _rewind = null;
                var applied = await rewind.Apply();
                if (applied == null) TaskHelper.RunSafely(ScreenCover.HideAsync(0));
                if (applied is { } line)
                {
                    int again = _checksums?.RewindTo(Script.Steps[rewind.Index].Record.Index) ?? 0;
                    Log.Line($"Step back: {line}; back to step {Script.Steps[rewind.Index].Number} ({again} recorded checksums expected again).");
                    Cursor = rewind.Index;
                    ForgetPreExecutedFrom(Script.Steps[rewind.Index].Record.Index);
                    if (!CheckMode) { Mode = PlaybackMode.Paused; }
                    Changed?.Invoke();
                    rewind.After?.Invoke();
                    continue;
                }
            }
            // A card choice an event's or a rest site's option asks for while it runs: one decision with the option (no
            // pause of its own; a step back after it goes to the option), as a Smith and its card are (§8.28).
            // A resume's reset of the ID counters, before the decision's copy: a copy taken before it and written back
            // by a step back would hold the counters from before the reset, which runs only once (29NTCMDF6R1Q #815: a
            // Smith's Back at the rest site a resume starts in, then the state checksum leaving it differed).
            if (step.IsDecision) _resumeReload?.BeforeRecord(step.Record.Index, Log.Line);
            int? insideOption = null;
            bool joined = false;
            if (step.IsDecision && !_preExecuted.Contains(step.Record.Index) && FightCopies.On(this) && !Restarting
                && !CombatManager.Instance.IsInProgress)
            {
                insideOption = await InsideOptionAsync(step);
                if (insideOption is int o)
                {
                    joined = step.Record is ChoiceRecord && _broker.HasPending && RewardScreen.Offered() == null;
                    StepBack.InsideOption(TapePath, step.Record.Index, o, joined);
                    if (joined) Log.Line($"#{step.Record.Index}: a choice inside the option at #{o}; one decision with it.");
                }
            }
            if (step.IsDecision && !_preExecuted.Contains(step.Record.Index) && !joined)
            {
                // Outside a fight (a won fight's reward screen, a rest site, a shop, an event): a copy of the run first,
                // for a step back to this decision (§8.18, §8.21).
                if (FightCopies.On(this) && !Restarting && !CombatManager.Instance.IsInProgress && Tape is { } tape
                    && (StepBack.OnRewardScreen(tape, step.Record.Index) || RoomScreens.Kind() != null))
                {
                    // Inside an option, only a rewards screen it offered can take a copy (a screen of the option's own, a
                    // mini-game, holds the option's progress in its nodes).
                    if (insideOption == null || RewardScreen.Offered() != null)
                        await FightCopies.CaptureInRoomAsync(this, step.Record.Index, step.Record is RewardClaimRecord or ChoiceRecord, insideOption != null);
                    if (StepBack.MeasureStartInRoom(this, step))
                    {
                        await WaitUntilAsync(() => !Restarting, 60);
                        if (_stopped) break;
                        if (_rewind != null) continue;
                    }
                }
                // --cairn-check-back: the check's run of step backs starts at this decision.
                if (StepBack.CheckStart(this, step))
                {
                    await WaitUntilAsync(() => !Restarting, 60);
                    if (_stopped) break;
                    if (_rewind != null) continue;
                }
                if (!await GateAsync()) break;
                if (_rewind != null) continue;
            }
            if (!_preExecuted.Contains(step.Record.Index)) await Attention.ShowBeforeAsync(this, step.Record.Index);
            Waiting = null;
            bool ok;
            try
            {
                _driving++;
                UndoMeasure.BeforeStep(step);
                _timings.BeginStep();
                CombatReplaySwitch.Apply();
                _resumeReload?.BeforeRecord(step.Record.Index, Log.Line);
                try
                {
                    await TurnStartConsole.BeforeStepAsync(this, Script.Steps, Cursor);
                    ok = await ExecuteAsync(step);
                }
                finally { _driving--; _drivenUntil = Time.GetTicksMsec() + TakeoverGraceMs; _timings.EndStep(step); }
            }
            catch (Exception ex)
            {
                Diverge(step, "replayer error", $"{ex.GetType().Name}: {ex.Message}");
                ModEntry.LogError(ex.ToString());
                ok = false;
            }
            if (_stopped) break;
            if (!ok)
            {
                // Stay on this step until the user presses Step (retry) or Skip (move on).
                if (CheckMode) { Stop($"stuck at step {step.Number}: {Waiting ?? "see the log"}"); break; }
                EndSeek("stuck on a step", pause: false);
                Mode = PlaybackMode.Paused;
                Changed?.Invoke();
                IsStuck = true;
                Changed?.Invoke();
                var choice = await WaitForUserAsync();
                IsStuck = false;
                if (choice == UserChoice.Retry) continue;
            }
            Cursor++;
            if (_jumpToRecord is int jumpTo)
            {
                _jumpToRecord = null;
                int to = -1;
                for (int k = 0; k < Script.Steps.Count; k++) if (Script.Steps[k].Record.Index == jumpTo) { to = k; break; }
                if (to >= Cursor)
                {
                    int skipped = _checksums?.SkipBefore(jumpTo) ?? 0;
                    Log.Line($"Combat load: steps {Cursor}..{to - 1} jumped over ({skipped} recorded checksums not expected)");
                    Cursor = to;
                }
                else if (to >= 0)
                {
                    int again = _checksums?.RewindTo(jumpTo) ?? 0;
                    Log.Line($"Combat load: back to step {to} from {Cursor} ({again} recorded checksums expected again)");
                    Cursor = to;
                    ForgetPreExecutedFrom(jumpTo);
                }
                else Log.Line($"Combat load: no step for record #{jumpTo}; replay goes on from the load");
            }
            Changed?.Invoke();
            if (CheckMode && TimerProbe.Enabled) await TimerProbe.AfterStepAsync(this);
            // --cairn-check-takeover: Take over headless, through the same path as the button and the player's move.
            if (CheckMode && CanTakeOver && BulkCheck.TakeOverAfter is int after && LastPerformedRecordIndex >= after)
            {
                HandedOffInCheck = true;
                TakeOver();
                HandOffToPlayer("a check's --cairn-check-takeover");
                break;
            }
            // --cairn-check-back=RECORD:COUNT:auto: Back pressed while the replay runs (it goes on meanwhile).
            if (CheckMode) StepBack.CheckStartAutoplay(this);
        }
        if (!_stopped && HeldModChoice != null) await ModChoiceReplay.SettleAsync(this, null);
        if (!_stopped)
        {
            EndSeek(SeekFloor == int.MaxValue ? "end of the tape" : $"the tape ended before floor {SeekFloor}", pause: false);
            LoadGuard.ReplayEnded(this);
            Finished = true;
            if (AttentionShow.Enabled) Log.Line($"attention: {Attention.EntriesShown} entries shown, {Attention.ViewsOpened} views opened");
            Status = Divergences.Count == 0 ? "Finished with no divergence" : $"Finished with {Divergences.Count} divergence(s)";
            // An in-progress tape ends at the room the run would resume from; what was recorded after it is undone
            // by a resume, so it was skipped.
            if (Script.ResumePoint is BoundaryRecord resume)
                Status = $"Reached the resume point (floor {resume.TotalFloor} {resume.Room}); the recorded run continues from here. "
                    + (Divergences.Count == 0 ? "No divergence." : $"{Divergences.Count} divergence(s).");
            else if (Script.Source.Result == nameof(TapeResult.InProgress))
                Status = "End of an in-progress tape with no room entry yet. " + Status;
            Waiting = null;
            if (_checksums is { HasRecords: true } checks) Log.Line(checks.Summary());
            if (ModState?.Summary() is { } modStateSummary) Log.Line(modStateSummary);
            // Cairn E13 part C: the player's own config values go back at the end of the tape.
            if (DeclaredConfigReplay.Restore() is { } restored) Log.Line(restored);
            foreach (string line in _timings.Report()) Log.Line(line);
            _checksums?.Detach();
            _checksums = null;
            Log.Line(Status);
            UndoMeasure.EndReplay(Status);
            Log.Flush();
            Changed?.Invoke();
            // A single-player in-progress tape ends where the saved run would resume: the player plays on from here.
            // A check hands off only when asked to (--cairn-check-handoff), to test a recorder's hand-off headless.
            HandedOffInCheck = false;
            if (!Script.IsCoop && Script.ResumePoint != null && (!CheckMode || BulkCheck.HandOff))
            {
                HandedOffInCheck = CheckMode;
                if (!CheckMode) ReplayOverlay.Hide();
                HasHandedOff = true;
                HandOffRunTime.Apply(Tape, LastPerformedRecordIndex, Log.Line);
                PlaybackStatus.RaiseHandedOff(TapePath, LastPerformedRecordIndex, "the in-progress tape ended at its resume point");
            }
            ReportToCheck();
        }
    }

    private enum UserChoice { Retry, Skip, Stopped }

    private async Task<UserChoice> WaitForUserAsync()
    {
        _stepRequested = _skipRequested = false;
        while (!_stopped)
        {
            if (_skipRequested) { _skipRequested = false; Log.Line($"Skipped record #{Current?.Record.Index} by request."); return UserChoice.Skip; }
            if (_stepRequested) { _stepRequested = false; return UserChoice.Retry; }
            await SleepAsync(0.1);
        }
        return UserChoice.Stopped;
    }

    /// <summary>Waits for permission to perform the next decision: a Step press, or the autoplay interval.</summary>
    private async Task<bool> GateAsync()
    {
        if (Seeking) return !_stopped;
        if (Mode == PlaybackMode.Playing)
        {
            double wait = 1.0 / Math.Clamp(Speed, 0.1, 50);
            var until = Time.GetTicksMsec() + (ulong)(wait * 1000);
            while (!_stopped && Mode == PlaybackMode.Playing && Time.GetTicksMsec() < until) await SleepAsync(0.02);
            if (Mode == PlaybackMode.Playing) return !_stopped;
        }
        Waiting = "Press Step or Play";
        Changed?.Invoke();
        AtGate = true;
        try
        {
            return await WaitAtGateAsync();
        }
        finally { AtGate = false; }
    }

    /// <summary>The replay is paused before a decision, waiting for Step or Play (a step back can write a copy here).</summary>
    internal bool AtGate { get; private set; }

    private async Task<bool> WaitAtGateAsync()
    {
        while (!_stopped)
        {
            if (_rewind != null) return true;
            if (_stepRequested) { _stepRequested = false; return true; }
            if (Mode == PlaybackMode.Playing) return true;
            await SleepAsync(0.05);
        }
        return false;
    }

    private async Task<bool> ExecuteAsync(ReplayStep step)
    {
        // E13 part E: a pick held for a screen a later input opens must be answered before the replay goes past that input.
        if (step.Role is not (StepRole.Discarded or StepRole.ResumeEcho) && step.Record is not ModChoiceRecord
            && !await ModChoiceReplay.SettleAsync(this, step))
            return false;
        if (step.Record is CodexRecord codex) return await CodexDriver.ExecuteAsync(this, step, codex);
        if (step.Role == StepRole.Input && step.Record is not ModChoiceRecord) await WaitForActEntryAsync(step);
        if (step.Role is StepRole.Input or StepRole.Choice && Script.IsTeammates(step.Record))
            return await TeammateInputAsync(step);
        switch (step.Role)
        {
            case StepRole.Info when ModState != null && TapeModState.From(step.Record) is { } recordedModState:
                return await ModState.ApplyAsync(this, step, recordedModState);
            case StepRole.Info when step.Record is ConsoleCommandRecord command:
                Log.Line($"#{step.Record.Index} step {step.Number}: {ConsoleReplay.Skipped(command)}");
                return true;
            case StepRole.Info:
            case StepRole.Discarded:
            case StepRole.ResumeEcho:
                return true;
            case StepRole.Checkpoint:
                return step.Record switch
                {
                    BoundaryRecord b => await CheckBoundaryAfterConsoleAsync(step, b),
                    AuxRecord { AuxType: AuxRecord.CrystalSphereBoard } board => await UiDriver.CheckCrystalSphereBoardAsync(this, step, board),
                    _ => true,
                };
            case StepRole.Expected:
                return await ExpectedAsync(step);
            case StepRole.Choice:
                return await ChoiceAsync(step);
            case StepRole.Input when step.Record is ModChoiceRecord modChoice:
                // E13 part E: the screen this answers is waiting, so NoScreenWaitingAsync must not run first.
                return await ModChoiceReplay.AnswerAsync(this, step, modChoice);
            case StepRole.Input:
                if (_preExecuted.Contains(step.Record.Index)) return await ConfirmPreExecutedAsync(step);
                if (!await NoScreenWaitingAsync(step)) return false;
                if (step.Record is NetMessageRecord own)
                    return await CoopView.PerformLocalMessageAsync(this, step, own, _messages.GetValueOrDefault(own.Index));
                return await InputAsync(step);
            default:
                return true;
        }
    }

    /// <summary>
    /// Waits until the act being entered has run its act-entered hooks (<see cref="ActEntry"/>), so an input is not
    /// performed before effects the recording player saw land first. A screen that waits for a pick (a hook can open
    /// one) ends the wait: the input may be what answers it.
    /// </summary>
    private async Task WaitForActEntryAsync(ReplayStep step)
    {
        if (!ActEntry.InProgress) return;
        Waiting = "Waiting for the act to be entered";
        Changed?.Invoke();
        if (!await WaitUntilAsync(() => !ActEntry.InProgress || ScreenAnswer.FindWaiting() != null, 20))
            Log.Line($"#{step.Record.Index} step {step.Number}: the act was still being entered after 20 s; going on.");
    }

    /// <summary>
    /// False, with a divergence, when a screen Playback does not answer by its own code waits on the top of the overlays
    /// for a result the tape has no choice for. Performing the next input would close it, and the mod would cancel its
    /// own task and carry on without the recorded pick (ARAM: Mayhem's single-player rune screen). A screen that is
    /// closing gets two seconds.
    /// </summary>
    private async Task<bool> NoScreenWaitingAsync(ReplayStep step)
    {
        if (ScreenAnswer.FindWaiting() == null) return true;
        await WaitUntilAsync(() => ScreenAnswer.FindWaiting() == null, 2);
        if (ScreenAnswer.FindWaiting() is not { } screen) return true;
        Diverge(step, "mod screen", $"{screen.GetType().Name} is waiting for a choice the tape does not have "
            + $"({string.Join(", ", ScreenAnswer.PendingTasks(screen))}); the replay stops here rather than close it");
        return false;
    }

    // ---------------------------------------------------------------- boundaries

    private async Task<bool> CheckBoundaryAsync(ReplayStep step, BoundaryRecord boundary)
    {
        if (boundary.Type is not { } type) return true;
        var (reached, snapshot) = await ReachBoundaryAsync(step, type, Describe(boundary));
        if (!reached) return false;
        if (type == BoundaryType.RoomEnter && ModState?.CheckRoomEntry(boundary, _consumedBoundaries[type] - 1) is { } modStateDiff)
            Diverge(step, Describe(boundary), modStateDiff, pause: false);
        if (snapshot == null) return true;
        // An abandon kills every player (RunManager.GuaranteeKillAllPlayers), so an abandoned tape's run end records 0
        // HP; the replay checks the run as it is now, without abandoning.
        bool abandonedEnd = type == BoundaryType.RunEnd
            && string.Equals(Script.Source.Result, nameof(TapeResult.Abandoned), StringComparison.OrdinalIgnoreCase);
        var diffs = StateCheck.Compare(boundary, snapshot, Script.IsCoop ? PlayerLabel : null, abandonedEnd);
        if (diffs.Count > 0 && snapshot.Alternative is { } other
            && StateCheck.Compare(boundary, other, Script.IsCoop ? PlayerLabel : null, abandonedEnd).Count == 0)
        {
            Log.Line($"#{boundary.Index}: {Describe(boundary)} matches {snapshot.AlternativeNote}.");
            return true;
        }
        foreach (string diff in diffs)
            Diverge(step, Describe(boundary), diff, pause: false);
        return true;
    }

    /// <summary>True once the game has raised the next boundary of this type that a checkpoint has not consumed yet.</summary>
    internal bool HasObservedNext(BoundaryType type) =>
        _observedBoundaries.GetValueOrDefault(type) >= _consumedBoundaries.GetValueOrDefault(type) + 1;

    /// <summary>
    /// Waits until the game has raised the next boundary of this type and returns the state captured inside that
    /// event. The run end is captured once the run has ended (for a death or a win) or as it is now (for an
    /// abandoned or in-progress tape). Reports a divergence when the game does not get there.
    /// </summary>
    internal async Task<(bool Reached, StateSnapshot? Snapshot)> ReachBoundaryAsync(ReplayStep step, BoundaryType type, string description)
    {
        int wanted = _consumedBoundaries.GetValueOrDefault(type) + 1;
        if (type == BoundaryType.RunEnd && RunEndIsPlayed(Script.Source.Result))
        {
            // A run that ends in a death or a win ends inside the game after the last input (a death usually comes
            // in the enemy turn after the last end turn), so wait for RunManager.OnEnded, where the recorders write
            // their run-end boundary. Abandoned and in-progress tapes end without an input to replay, so they are
            // checked as they are now.
            Waiting = $"Waiting for the game to reach {description}";
            Changed?.Invoke();
            if (!await WaitUntilAsync(() => GameBuild.HasRunEnded, TimeoutFor(type)))
            {
                Diverge(step, description, "the run did not end");
                return (false, null);
            }
        }
        else if (type != BoundaryType.RunEnd)
        {
            Waiting = $"Waiting for the game to reach {description}";
            Changed?.Invoke();
            if (!await WaitUntilAsync(() =>
                {
                    if (type == BoundaryType.CombatEnd) EndWonCombatWithoutEndedEvent();
                    return _observedBoundaries.GetValueOrDefault(type) >= wanted;
                }, TimeoutFor(type)))
            {
                Diverge(step, description, "the game did not reach this point");
                return (false, null);
            }
        }
        _consumedBoundaries[type] = wanted;
        // A run that ended by play is checked as it was when RunManager.OnEnded ran, where the recorders write their
        // run-end boundary: after a win the game takes the players to 0 HP once the run has ended (0VSKKWZQY9D2).
        var snapshot = type == BoundaryType.RunEnd
            ? (RunEndIsPlayed(Script.Source.Result) ? _runEndSnapshot : null) ?? StateSnapshot.Capture(RunManager.Instance.DebugOnlyGetState(), Me)
            : _snapshots.GetValueOrDefault(type)?.ElementAtOrDefault(wanted - 1);
        return (true, snapshot);
    }

    /// <summary>True when the recorded run ended by play (a death or a win) rather than by an abandon or a pause.</summary>
    internal static bool RunEndIsPlayed(string? result) =>
        string.Equals(result, nameof(TapeResult.Defeat), StringComparison.OrdinalIgnoreCase) ||
        string.Equals(result, nameof(TapeResult.Victory), StringComparison.OrdinalIgnoreCase);

    private static string Describe(BoundaryRecord b) =>
        $"{b.Type} floor {b.TotalFloor}" + (b.Room is { Length: > 0 } r ? $" {r}" : "") + (b.Data is { Length: > 0 } d ? $" {d}" : "");

    private static double TimeoutFor(BoundaryType type) => type switch
    {
        BoundaryType.TurnStart => 30,
        BoundaryType.CombatEnd => 30,
        _ => 20,
    };

    // ---------------------------------------------------------------- actions

    private async Task<bool> ExpectedAsync(ReplayStep step)
    {
        // Another player's Lord's Parasol purchases happen in their own shop; only the local shop is checked.
        if (step.Record is ShopBuyRecord teammates && Script.IsTeammates(teammates)) return true;
        if (step.Record is ShopBuyRecord buy) return await UiDriver.WaitForAutomaticPurchaseAsync(this, step, buy);
        if (step.Record is not ActionRecord record) return true;
        Waiting = $"Waiting for the game to issue {record.TypeName}";
        Changed?.Invoke();
        if (await WaitForObservedActionAsync(step, record.TypeName, 8)) return true;
        // Fall back to issuing it ourselves, the way the game's own combat replay does.
        if (_actions.TryGetValue(record.Index, out var decoded) && decoded.Ok && Me is { } me)
        {
            Log.Line($"#{record.Index}: the game did not issue {record.TypeName} by itself; enqueuing the recorded one.");
            Issue(decoded.Action!.ToGameAction(me));
            if (await WaitForObservedActionAsync(step, record.TypeName, 10)) return true;
        }
        Diverge(step, record.TypeName, "the game never executed this action");
        return false;
    }

    private async Task<bool> InputAsync(ReplayStep step)
    {
        switch (step.Record)
        {
            case ActionRecord action:
                return await InputActionAsync(step, action);
            case AuxRecord { AuxType: AuxRecord.EventOption } aux:
                return await UiDriver.ChooseEventOptionAsync(this, step, aux);
            case AuxRecord { AuxType: AuxRecord.RestOption } aux:
                return await UiDriver.ChooseRestOptionAsync(this, step, aux.DataText ?? "");
            case AuxRecord { AuxType: AuxRecord.CrystalSphereClick } aux:
                return await UiDriver.CrystalSphereClickAsync(this, step, aux);
            case AuxRecord aux when ReplayScript.IsBlitzPurchase(aux):
                return await UiDriver.BuyBlitzAsync(this, step, ReplayScript.BlitzEntryType(aux)!);
            case RewardClaimRecord claim:
                await StartSourceForClaimAsync(step);
                return await UiDriver.ClaimRewardAsync(this, step, claim);
            case ShopBuyRecord buy:
                return await UiDriver.BuyAsync(this, step, buy);
            case ConsoleCommandRecord command:
                return await ConsoleReplay.IssueAsync(this, step, command);
            default:
                Diverge(step, step.Record.Describe(), "the replayer cannot perform this decision yet; do it by hand and press Skip");
                return false;
        }
    }

    private async Task<bool> InputActionAsync(ReplayStep step, ActionRecord record)
    {
        if (!_actions.TryGetValue(record.Index, out var decoded) || !decoded.Ok)
        {
            Diverge(step, record.TypeName, $"payload does not decode in this build: {decoded?.Error}");
            return false;
        }
        var me = Me;
        if (me == null) return false;
        var action = decoded.Action!;
        Waiting = $"Waiting until the game accepts {record.TypeName}";
        Changed?.Invoke();
        switch (action)
        {
            case NetVoteForMapCoordAction vote:
                await UiDriver.AdvanceToMapAsync(this);
                // The map generation count restarts when a run is loaded, so votes recorded after a resume carry a
                // lower count than the replay's, which plays through without reloading; the game drops a vote whose
                // count is lower than its own (18E0P229R2SD, 5PG07TU25SEA: Spirebird v0.111.0 tapes of 3 and 2
                // sessions). The vote is for the recorded coordinate on the live map.
                if (vote.destination is { } dest && dest.mapGenerationCount != RunManager.Instance.MapSelectionSynchronizer.MapGenerationCount)
                {
                    dest.mapGenerationCount = RunManager.Instance.MapSelectionSynchronizer.MapGenerationCount;
                    vote.destination = dest;
                    action = vote;
                }
                break;
            case NetPickRelicAction pick:
                await UiDriver.OpenTreasureChestAsync(this);
                pick = GameBuild.WithTreasureRound(pick, TapeDecoder.TreasureRound);
                action = pick;
                break;
            case NetVoteToMoveToNextActAction:
            {
                // After an act boss, the rewards screen's proceed button casts this player's vote itself
                // (ActChangeSynchronizer). The game ignores a second vote, but sending the recorded one as well would be
                // counted twice by the action check (0VSKKWZQY9D2, v0.114.0). Use the clicked vote when there is one.
                ulong mine = me.NetId;
                bool Voted() => FindObserved(nameof(NetVoteToMoveToNextActAction), mine) >= 0;
                await UiDriver.AdvanceToMapAsync(this, Voted);
                if (Voted() || await WaitUntilAsync(Voted, 2))
                {
                    Log.Line($"#{record.Index} step {step.Number}: {action} (cast by the proceed button)");
                    return await WaitForObservedActionAsync(step, record.TypeName, 10);
                }
                break;
            }
        }
        var gameAction = action.ToGameAction(me);
        if (gameAction.ActionType == GameActionType.CombatPlayPhaseOnly || action is NetEndPlayerTurnAction)
        {
            // Ending the turn disables the local player's actions (CombatManager.OnEndedTurnLocally) until the undo
            // re-enables them (TryUndoReadyToEndTurn), so an undo cannot wait for them to be enabled. In co-op the
            // recording player can undo while a teammate is still playing (GF3JAA623YPV #219).
            bool undo = action is NetUndoEndPlayerTurnAction;
            if (!await WaitUntilAsync(() => PlayerCanAct(ignoreEndedTurn: undo), 30))
            {
                Diverge(step, record.TypeName, "combat never returned to the player's turn");
                return false;
            }
        }
        else if (!await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10))
        {
            Diverge(step, record.TypeName, "the game stayed busy");
            return false;
        }
        // A mod screen can open while the input was being prepared (ARAM: Mayhem's rune screen comes up after Neow,
        // while the map vote waits for the map), so look again right before the action is issued.
        if (!await NoScreenWaitingAsync(step)) return false;
        if (UndoMeasure.CombatDumpOn && CombatManager.Instance.IsInProgress)
        {
            await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
            UndoMeasure.DumpCombat(step.Record.Index);
        }
        if (StepBack.Target != null && CombatManager.Instance.IsInProgress)
        {
            await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
            // A copy of the fight here first: later step backs inside this fight start from it (FightCopies).
            FightCopies.Capture(this, step.Record.Index);
            if (await StepBack.AtCombatActionAsync(this, step) is int back)
            {
                _jumpToRecord = back;
                Log.Line($"#{record.Index} step {step.Number}: step back, engine state written, jumping to record #{back}");
                return true;
            }
        }
        else if (StepBack.MeasureStart(this, step))
        {
            await WaitUntilAsync(() => !Restarting, 60);
            if (_stopped || _rewind != null) return true;
        }
        if (LoadGuard.Pending && CombatManager.Instance.IsInProgress)
        {
            await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
            await LoadGuard.HealAsync(this, step);
        }
        if (CombatManager.Instance.IsInProgress && FightCopies.On(this) && !_stopped && !Restarting)
        {
            await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
            FightCopies.Capture(this, step.Record.Index);
        }
        if (UndoMeasure.LoadOn && CombatManager.Instance.IsInProgress)
        {
            await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
            if (await UndoMeasure.AtCombatDecisionAsync(this, step) is int jump)
            {
                _jumpToRecord = jump;
                Log.Line($"#{record.Index} step {step.Number}: combat load, jumping to record #{jump}");
                return true;
            }
        }
        Log.Line($"#{record.Index} step {step.Number}: {action}");
        Issue(gameAction);
        if (await WaitForObservedActionAsync(step, record.TypeName, 10)) return true;
        Diverge(step, record.TypeName, "the game did not execute it");
        return false;
    }

    /// <summary>
    /// Waits until the game can take the action (the player's turn for combat actions, an idle queue otherwise),
    /// enqueues it and waits until it starts executing as the named net action type.
    /// </summary>
    internal async Task<bool> EnqueueAsync(ReplayStep step, GameAction gameAction, string netTypeName, string description)
    {
        Waiting = $"Waiting until the game accepts {description}";
        Changed?.Invoke();
        if (gameAction.ActionType == GameActionType.CombatPlayPhaseOnly || netTypeName == nameof(NetEndPlayerTurnAction))
        {
            if (!await WaitUntilAsync(PlayerCanAct, 30))
            {
                Diverge(step, description, "combat never returned to the player's turn");
                return false;
            }
        }
        else if (!await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10))
        {
            Diverge(step, description, "the game stayed busy");
            return false;
        }
        Log.Line($"#{step.Record.Index} step {step.Number}: {description}");
        Issue(gameAction);
        if (await WaitForObservedActionAsync(step, netTypeName, 10)) return true;
        Diverge(step, description, "the game did not execute it");
        return false;
    }

    internal static bool PlayerCanAct() => PlayerCanAct(ignoreEndedTurn: false);

    /// <param name="ignoreEndedTurn">For an undo of the end turn: the end turn disabled the local player's actions.</param>
    internal static bool PlayerCanAct(bool ignoreEndedTurn)
    {
        var cm = CombatManager.Instance;
        if (!cm.IsInProgress || cm.EndingPlayerTurnPhaseOne || cm.EndingPlayerTurnPhaseTwo) return false;
        if (cm.PlayerActionsDisabled && !ignoreEndedTurn) return false;
        var state = cm.DebugOnlyGetState();
        return state != null && state.CurrentSide == CombatSide.Player && !RunManager.Instance.ActionExecutor.IsRunning
            && Me is { } me && !AwaitingResume(me.NetId);
    }

    /// <summary>
    /// True while one of the player's actions is paused for a choice or has been resumed but not run again. The game
    /// drops any card that player plays meanwhile (<c>ActionQueueSet</c> cancels play-card actions while one waits on a
    /// choice), so a card play waits for this to clear. At normal speed the pause between steps hid it; a fast-forward
    /// played the next card before the resume (0VSKKWZQY9D2 step 352).
    /// </summary>
    internal static bool AwaitingResume(ulong owner) =>
        CoopQueues.QueuedActions().Any(a => a.OwnerId == owner
            && a.State is MegaCrit.Sts2.Core.Entities.Actions.GameActionState.GatheringPlayerChoice
                or MegaCrit.Sts2.Core.Entities.Actions.GameActionState.ReadyToResumeExecuting);

    /// <summary>Net actions the game issues on its own after a player's input, never chosen by the player.</summary>
    internal static readonly HashSet<string> GameIssuedActions = new(StringComparer.Ordinal)
    {
        nameof(NetMoveToMapCoordAction),
        nameof(NetReadyToBeginEnemyTurnAction),
    };

    /// <summary>The first executed action not yet checked with this type and owner, or -1.</summary>
    private int FindObserved(string typeName, ulong owner)
    {
        for (int j = _observedActionCursor; j < _observedActions.Count; j++)
            if (_observedActions[j] == typeName && _observedOwners[j] == owner) return j;
        return -1;
    }

    /// <summary>Consumes the next observed action and checks it has the recorded type.</summary>
    internal async Task<bool> WaitForObservedActionAsync(ReplayStep step, string typeName, double timeoutSeconds)
    {
        // A Spire Codex journal (single-player) has no rows for actions the game issues by itself, which a .spgn tape
        // lists as expected steps: the map move once a vote is in, and "ready to begin the enemy turn" after an end
        // turn. Skip those before matching a journal's input, or each check sees the previous step's action.
        bool journal = step.Record is Spgn.Codex.CodexRecord;
        string got;
        while (true)
        {
            if (!await WaitUntilAsync(() => _observedActionCursor < _observedActions.Count, timeoutSeconds)) return false;
            got = _observedActions[_observedActionCursor];
            if (!journal || got == typeName || !GameIssuedActions.Contains(got)) break;
            _observedActionCursor++;
        }
        if (got == typeName)
        {
            // In co-op, also check whose action it was. The map move is the host's, whoever recorded it.
            ulong gotOwner = _observedOwners[_observedActionCursor];
            if (Script.IsCoop && step.Record is ActionRecord recorded && recorded.TypeName != nameof(NetMoveToMapCoordAction)
                && recorded.Owner != gotOwner)
            {
                // The ready-to-begin-enemy-turn signals only mark players ready; the enemy turn starts with the last.
                // The replaying game is the host and queues its own player's signal as soon as their turn ends, so on
                // a joiner's tape (where the real host's came first) the pair runs in the other order. Accept the
                // recorded player's signal later in the same batch (0HMKWXD21573 joiner tape).
                int later = -1;
                if (typeName == nameof(NetReadyToBeginEnemyTurnAction))
                {
                    int cursor = _observedActionCursor;
                    // The recorded player's signal among the signals executed right after this one.
                    int Find()
                    {
                        for (int j = cursor + 1; j < _observedActions.Count && _observedActions[j] == typeName; j++)
                            if (_observedOwners[j] == recorded.Owner) return j;
                        return -1;
                    }
                    await WaitUntilAsync(() => Find() >= 0, 10);
                    later = Find();
                }
                if (later >= 0)
                {
                    (_observedOwners[_observedActionCursor], _observedOwners[later]) = (_observedOwners[later], _observedOwners[_observedActionCursor]);
                    Log.Line($"#{step.Record.Index}: the ready-to-begin-enemy-turn signals ran in the other order (no effect on the state).");
                }
                else
                    Diverge(step, typeName, $"the game executed it for {PlayerLabel(gotOwner)}, the tape has {PlayerLabel(recorded.Owner)}", pause: false);
            }
            _observedActionCursor++;
            return true;
        }
        // Resynchronise: look ahead in what the game executed for the recorded type.
        int found = _observedActions.FindIndex(_observedActionCursor, n => n == typeName);
        Diverge(step, typeName, $"the game executed {got} where the tape has {typeName}", pause: false);
        if (found >= 0)
        {
            _observedActionCursor = found + 1;
            return true;
        }
        _observedActionCursor++;
        return false;
    }

    // ---------------------------------------------------------------- choices

    private async Task<bool> ChoiceAsync(ReplayStep step)
    {
        if (!_choices.TryGetValue(step.Record.Index, out var decoded) || !decoded.Ok)
        {
            Diverge(step, "choice", $"payload does not decode in this build: {decoded?.Error}");
            return false;
        }
        var recorded = decoded.Result!.Value;
        Waiting = "Waiting for the game to ask for this choice";
        Changed?.Invoke();

        // The choice may belong to an input recorded after it: a card reward taken from the rewards screen, a rest
        // site Smith, a shop card removal. Start that input now so the game asks.
        bool Asking() => _broker.HasPending || UiDriver.FindPendingCardReward() != null || UiDriver.FindPendingRelicSelection() != null
            || UiDriver.FindPendingBundleSelection() != null || ScreenAnswer.FindPending() != null;
        // The input's screen may not be up yet (Brain Leech's card reward appears after its damage), so keep trying until
        // the game asks or one input has been started, within the same 10 seconds.
        var deadline = Time.GetTicksMsec() + 10000;
        bool started = false;
        while (!_stopped && !Asking() && !started && Time.GetTicksMsec() < deadline)
        {
            started = await StartInputThatAsksForChoiceAsync(step);
            if (!started && !Asking()) await SleepAsync(0.3);
        }
        double left = Math.Max(1, (deadline - (double)Time.GetTicksMsec()) / 1000);
        bool asked = await WaitUntilAsync(Asking, left);
        if (!asked)
        {
            Diverge(step, "choice", $"the tape has a choice ({Summarize(recorded)}) but the game is not asking for one");
            return false;
        }
        string? error;
        string what;
        if (_broker.HasPending)
        {
            var request = _broker.Dequeue();
            what = request.Description;
            error = request.Fulfil(recorded);
        }
        else if (UiDriver.FindPendingCardReward() is { } cardReward)
        {
            what = "card reward";
            error = UiDriver.ResolveCardReward(cardReward, recorded);
        }
        else if (UiDriver.FindPendingBundleSelection() is { } bundles)
        {
            what = "bundle choice";
            error = UiDriver.ResolveBundleSelection(bundles, recorded);
        }
        else if (UiDriver.FindPendingRelicSelection() is { } relics)
        {
            what = "relic choice";
            error = UiDriver.ResolveRelicSelection(relics, recorded);
        }
        else
        {
            // A card screen a mod showed itself, without asking the card selector (Downfall's gem screen).
            var screen = ScreenAnswer.FindPending()!;
            what = $"{screen.GetType().Name}, shown without asking the card selector";
            error = Me is { } me ? await ScreenAnswer.AnswerAsync(this, screen, me, recorded) : "no local player";
        }
        Log.Line($"#{step.Record.Index} step {step.Number}: choice {Summarize(recorded)} for {what}" + (error != null ? $" FAILED: {error}" : ""));
        if (error != null)
        {
            Diverge(step, "choice for " + what, error);
            return false;
        }
        return true;
    }

    private static string Summarize(NetPlayerChoiceResult r) => r.type switch
    {
        PlayerChoiceType.Index => $"index [{string.Join(",", r.indexes ?? new List<int>())}]",
        _ => r.ToString(),
    };

    /// <summary>Starts the recorded input a choice belongs to, if its screen is up. True when something was started.</summary>
    private async Task<bool> StartInputThatAsksForChoiceAsync(ReplayStep choiceStep)
    {
        // A card removal the player opened in a shop and cancelled: an empty deck choice and no removal purchase after
        // it (07_10_2026_1P floor 27, a Spirebird v0.111.0 tape). Open the removal service; the empty choice cancels it.
        if (IsCancelledShopRemoval(choiceStep) && await UiDriver.OpenCardRemovalAsync(this, choiceStep))
        {
            Log.Line($"#{choiceStep.Record.Index}: opened the shop's card removal for this empty deck choice (cancelled in the recording).");
            return true;
        }
        // Several card rewards on the screen: open the one the tape's choices and claims say this choice is for.
        if (await OpenPlannedCardRewardAsync(choiceStep)) return true;
        for (int i = Cursor + 1; i < Script.Steps.Count && i <= Cursor + 12; i++)
        {
            var s = Script.Steps[i];
            // A teammate's records are theirs: their choices come with their own messages.
            if (Script.IsTeammates(s.Record)) continue;
            // A rest option the player opened and cancelled (a Smith closed without upgrading) has only its kind-10
            // record, no aux rest_option. Open it so the game asks; the empty choice then cancels it. A mod's rest option
            // can also have only its kind-10 record with a real choice (Downfall's gem option).
            if (s.Record is RestOptionRecord opened
                && await UiDriver.ChooseRestOptionAsync(this, s, opened.Option, quiet: true))
            {
                bool cancelled = _choices.TryGetValue(choiceStep.Record.Index, out var choice) && choice.Ok && IsEmpty(choice.Result!.Value);
                Log.Line($"#{s.Record.Index}: opened rest option {opened.Option} for choice #{choiceStep.Record.Index}"
                         + (cancelled ? " (cancelled in the recording)." : "."));
                return true;
            }
            if (s.Role is StepRole.Checkpoint or StepRole.Info or StepRole.Choice or StepRole.Discarded) continue;
            // A Lord's Parasol purchase (a card removal's deck selection) is the game's to start.
            if (s.Role == StepRole.Expected && s.Record is ShopBuyRecord) return false;
            bool started = s.Record switch
            {
                AuxRecord { AuxType: AuxRecord.RestOption } aux => await UiDriver.ChooseRestOptionAsync(this, s, aux.DataText ?? "", quiet: true),
                RewardClaimRecord { Type: RewardType.Card } claim => await UiDriver.OpenCardRewardAsync(this, claim.Model),
                ShopBuyRecord buy => await UiDriver.BuyAsync(this, s, buy, quiet: true),
                _ => false,
            };
            if (started)
            {
                _preExecuted.Add(s.Record.Index);
                StepBack.StartedEarly(TapePath, s.Record.Index, choiceStep.Record.Index);
                Log.Line($"#{s.Record.Index}: started early because choice #{choiceStep.Record.Index} belongs to it.");
                return true;
            }
            // A card reward may also be taken before a later skip or map vote; keep looking past actions. Any other
            // input ends the search, but a skipped card reward may still be on screen (below): 0QMW9DE588F4 floor 42
            // skipped its card reward, then discarded a potion for the next reward, and the skip's claim follows the
            // map vote.
            if (s.Role == StepRole.Input && s.Record is not ActionRecord) break;
        }
        // Card rewards that the player skipped are recorded only after the map vote; open one if it is on screen.
        if (!await UiDriver.OpenCardRewardAsync(this)) return false;
        Log.Line($"#{choiceStep.Record.Index}: opened the card reward on screen for this choice.");
        return true;
    }

    /// <summary>
    /// When the rewards screen holds two or more card rewards, opens the one <see cref="CardRewardPlan"/> assigns this
    /// choice to, from the index choices and card claims that follow it on the tape. Marks the card claims ahead as
    /// started, as the look-ahead does. False when there is nothing to plan or no assignment fits.
    /// </summary>
    private async Task<bool> OpenPlannedCardRewardAsync(ReplayStep choiceStep)
    {
        var offers = UiDriver.CardRewardOffers();
        if (offers.Count < 2) return false;
        var events = new List<CardRewardEvent>();
        var claims = new List<int>();
        int end = Script.Steps.Count;
        for (int i = Cursor; i < Script.Steps.Count; i++)
        {
            var s = Script.Steps[i];
            if (Script.IsTeammates(s.Record)) continue;
            if (s.Role == StepRole.Choice)
            {
                if (!_choices.TryGetValue(s.Record.Index, out var d) || d.Result is not { } r || r.type != PlayerChoiceType.Index) { end = i; break; }
                events.Add(CardRewardEvent.Choice(r.indexes is { Count: > 0 } ix ? ix[0] : null));
                continue;
            }
            if (s.Record is RewardClaimRecord claim)
            {
                if (claim.Type != RewardType.Card) continue;
                events.Add(CardRewardEvent.Claim(claim.Model, claim.Skipped));
                if (!claim.Skipped) claims.Add(s.Record.Index);
                continue;
            }
            if (s.Role is StepRole.Checkpoint or StepRole.Info or StepRole.Discarded or StepRole.ResumeEcho) continue;
            end = i;
            break;
        }
        int? pick = CardRewardPlan.RewardToOpen(offers.Select(o => o.Offer).ToList(), events, CardRewardsLeftOpen(end));
        if (pick is not { } p) return false;
        if (!await UiDriver.OpenCardRewardAsync(this, offers[p].Button)) return false;
        foreach (int index in claims) _preExecuted.Add(index);
        Log.Line($"#{choiceStep.Record.Index}: opened card reward {p + 1} of {offers.Count} ({string.Join(",", offers[p].Offer.Cards)}) for this choice.");
        return true;
    }

    /// <summary>
    /// How many card rewards were still incomplete when the player left the room, from the steps after a rewards
    /// screen's choices (from <paramref name="from"/>): the game writes a skipped card claim for each after the map vote,
    /// before the room's exit (LB8XDS1UKDKM floor 15: choice [3], the map vote, then the skipped claim). Null when
    /// another choice, a taken card or any other input comes before the room's exit.
    /// </summary>
    private int? CardRewardsLeftOpen(int from)
    {
        int left = 0;
        for (int i = from; i < Script.Steps.Count && i < from + 40; i++)
        {
            var s = Script.Steps[i];
            if (Script.IsTeammates(s.Record)) continue;
            switch (s.Record)
            {
                case BoundaryRecord { Type: BoundaryType.RoomExit }:
                    return left;
                case RewardClaimRecord claim:
                    if (claim.Type != RewardType.Card) continue;
                    if (!claim.Skipped) return null;
                    left++;
                    continue;
                case ActionRecord { TypeName: nameof(NetVoteForMapCoordAction) or nameof(NetMoveToMapCoordAction) }:
                    continue;
            }
            if (s.Role is StepRole.Checkpoint or StepRole.Info or StepRole.Discarded or StepRole.ResumeEcho) continue;
            return null;
        }
        return null;
    }

    /// <summary>
    /// After a step back or a load back to <paramref name="record"/>: the inputs started early from there on are to be
    /// started again (an early start is always of a later record than the step that started it). Kept, a claim found its
    /// rest option already started and the rewards it offers never came (Tiny Mailbox's HEAL, §8.28).
    /// </summary>
    private void ForgetPreExecutedFrom(int record) => _preExecuted.RemoveWhere(i => i >= record);

    /// <summary>
    /// A reward claimed in a rest site or a shop comes from the rest option or purchase that follows it on the tape:
    /// Tiny Mailbox's two potion rewards are offered while HEAL runs, and the rest option is written when it finishes
    /// (07_10_2026_1P floor 47 and 05_10_2026_1P floor 28, Spirebird v0.111.0 tapes); Cauldron's five potion rewards
    /// are offered while its purchase runs, and the purchase is written when the rewards are done (28_09_2026_1P floor
    /// 36). Starts that option or purchase first, unless a rewards screen is already up.
    /// </summary>
    private async Task StartSourceForClaimAsync(ReplayStep claimStep)
    {
        if (UiDriver.IsRewardsScreenUp) return;
        bool restSite = UiDriver.IsInRestSite, shop = !restSite && UiDriver.IsInShop;
        if (!restSite && !shop) return;
        for (int i = Cursor + 1; i < Script.Steps.Count; i++)
        {
            var s = Script.Steps[i];
            if (Script.IsTeammates(s.Record)) continue;
            if (s.Record is BoundaryRecord) return;
            bool started;
            if (restSite && s.Record is AuxRecord { AuxType: AuxRecord.RestOption } aux)
            {
                if (_preExecuted.Contains(s.Record.Index)) return;
                started = await UiDriver.ChooseRestOptionAsync(this, s, aux.DataText ?? "", quiet: true);
            }
            else if (shop && s.Record is ShopBuyRecord buy)
            {
                // A purchase the game makes itself (Expected) is not the replay's to start.
                if (_preExecuted.Contains(s.Record.Index) || s.Role != StepRole.Input) return;
                started = await UiDriver.BuyAsync(this, s, buy, quiet: true);
            }
            else continue;
            if (started)
            {
                _preExecuted.Add(s.Record.Index);
                // One decision with the claim, for a step back (§8.28: Tiny Mailbox's HEAL and its potions).
                StepBack.StartedEarly(TapePath, s.Record.Index, claimStep.Record.Index);
                Log.Line($"#{s.Record.Index}: started early because claim #{claimStep.Record.Index} comes from it.");
            }
            return;
        }
    }

    /// <summary>
    /// An empty deck choice whose next shop purchase, before the room is left, is not a card removal: the player opened
    /// the removal service and cancelled it.
    /// </summary>
    /// <summary>A choice with nothing chosen: how a cancelled selection is recorded.</summary>
    private static bool IsEmpty(NetPlayerChoiceResult r) =>
        r.indexes is not { Count: > 0 } && r.deckCards is not { Count: > 0 } && r.combatCards is not { Count: > 0 }
        && r.mutableCards is not { Count: > 0 } && r.canonicalCards is not { Count: > 0 } && r.playerId == null;

    private bool IsCancelledShopRemoval(ReplayStep choiceStep)
    {
        if (!_choices.TryGetValue(choiceStep.Record.Index, out var decoded) || decoded.Result is not { } recorded) return false;
        if (recorded.type != PlayerChoiceType.DeckCard || recorded.deckCards is { Count: > 0 }) return false;
        for (int i = Cursor + 1; i < Script.Steps.Count; i++)
        {
            var record = Script.Steps[i].Record;
            if (Script.IsTeammates(record)) continue;
            if (record is ShopBuyRecord buy) return buy.EntryKind != ShopEntryKind.CardRemoval;
            if (record is BoundaryRecord { Type: BoundaryType.RoomExit } || record is ChoiceRecord) return true;
        }
        return true;
    }

    private Task<bool> ConfirmPreExecutedAsync(ReplayStep step) => Task.FromResult(true);

    // ---------------------------------------------------------------- teammates (co-op)

    /// <summary>The next record of this player after the current step, skipping discarded ones.</summary>
    internal TapeRecord? NextRecordOf(ulong owner) => NextRecordsOf(owner).FirstOrDefault();

    private IEnumerable<TapeRecord> NextRecordsOf(ulong owner)
    {
        for (int i = Cursor + 1; i < Script.Steps.Count; i++)
        {
            var s = Script.Steps[i];
            if (s.Role is StepRole.Discarded or StepRole.ResumeEcho) continue;
            if (ReplayScript.OwnerOf(s.Record) == owner) yield return s.Record;
        }
    }

    /// <summary>The card the player takes from the card reward of their next choices, if a card claim follows them.</summary>
    private string? NextCardClaimModel(ulong owner) =>
        (NextRecordsOf(owner).SkipWhile(r => r is ChoiceRecord).FirstOrDefault() as RewardClaimRecord) is { Type: RewardType.Card, Skipped: false } claim
            ? claim.Model : null;

    /// <summary>The player's last record before the current step in script order, ignoring discarded ones, or null.</summary>
    internal TapeRecord? PreviousRecordOf(ulong owner)
    {
        for (int i = Cursor - 1; i >= 0; i--)
        {
            var s = Script.Steps[i];
            if (s.Role is StepRole.Discarded or StepRole.ResumeEcho) continue;
            if (ReplayScript.OwnerOf(s.Record) == owner) return s.Record;
        }
        return null;
    }

    /// <summary>"player 2" (slot 1), for co-op divergences. Never a net ID: on Steam runs those are Steam IDs.</summary>
    internal string PlayerLabel(ulong netId)
    {
        int slot = Script.SlotOf(netId);
        string label = slot >= 0 ? $"player {slot + 1}" : "an unknown player";
        return netId == Script.RecordingPlayerId ? label + " (recording player)" : label;
    }

    /// <summary>
    /// Hands a teammate's input to the game as the message the recording host received from that teammate
    /// (<see cref="ReplayHostService"/>): an action request, a player choice, a resume or hook-action request, or one of
    /// the teammate's own messages (kind 13: reward picks, purchases, event and rest-site options, votes).
    /// </summary>
    private async Task<bool> TeammateInputAsync(ReplayStep step)
    {
        if (ReplayHostService.Current is not { } host)
        {
            Diverge(step, step.Record.Describe(), "the replay is not running as a co-op host");
            return false;
        }
        var location = RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation;
        switch (step.Record)
        {
            case ActionRecord action:
                return await TeammateActionAsync(step, action, host);
            case ChoiceRecord choice:
                return await TeammateChoiceAsync(step, choice, host);
            case AuxRecord { AuxType: AuxRecord.ActionResumed } resume:
            {
                Waiting = $"Waiting for {PlayerLabel(resume.Owner)}'s action to pause for their choice";
                Changed?.Invoke();
                await WaitUntilAsync(() => CoopQueues.PausedForChoice(resume.Owner) != null, 10);
                uint? id = CoopQueues.PausedForChoice(resume.Owner)?.Id;
                if (id == null)
                {
                    Diverge(step, "action resume", $"no action of {PlayerLabel(resume.Owner)} is waiting for a choice; resuming the recorded action ID", pause: false);
                    id = (uint?)resume.GameActionId;
                }
                if (id == null) return false;
                Log.Line($"#{step.Record.Index} step {step.Number}: {PlayerLabel(resume.Owner)} resumes action {id}");
                host.Deliver(new RequestResumeActionAfterPlayerChoiceMessage { actionId = id.Value, location = location }, resume.Owner);
                return true;
            }
            case AuxRecord { AuxType: AuxRecord.HookAction } hook:
                return await TeammateHookAsync(step, hook, host, location);
            case NetMessageRecord { Mod: not null } modMessage:
                return await TeammateModMessageAsync(step, modMessage, host);
            case NetMessageRecord message:
            {
                if (!_messages.TryGetValue(message.Index, out var decoded) || !decoded.Ok)
                {
                    Diverge(step, message.TypeName, $"payload does not decode in this build: {decoded?.Error}");
                    return false;
                }
                // Messages arrive between actions in the live game; let a running action finish first.
                await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10);
                Log.Line($"#{step.Record.Index} step {step.Number}: {PlayerLabel(message.Sender)} sends {message.TypeName}");
                if (host.Deliver(decoded.Message!, message.Sender)) return true;
                Diverge(step, message.TypeName, "nothing in the game handles this message now");
                return false;
            }
            default:
                if (Script.IsRecordingPlayersAsTeammate(step.Record))
                    return await CoopView.SendRecordingPlayersDecisionAsync(this, step, host);
                Diverge(step, step.Record.Describe(), "the replayer cannot perform this teammate decision; press Skip");
                return false;
        }
    }

    /// <summary>
    /// A teammate's action, requested the way their client did (<c>RequestEnqueueActionMessage</c>). It waits as the
    /// game's own replay loop does: never while a player turn is ending, and for play-phase actions until it is the
    /// players' side's turn.
    /// </summary>
    private async Task<bool> TeammateActionAsync(ReplayStep step, ActionRecord record, ReplayHostService host)
    {
        if (!_actions.TryGetValue(record.Index, out var decoded) || !decoded.Ok)
        {
            Diverge(step, record.TypeName, $"payload does not decode in this build: {decoded?.Error}");
            return false;
        }
        var player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(record.Owner);
        if (player == null)
        {
            Diverge(step, record.TypeName, $"{PlayerLabel(record.Owner)} is not in the replayed run");
            return false;
        }
        var action = decoded.Action!;
        if (action is NetPickRelicAction && Script.IsRecordingPlayersAsTeammate(record))
            CoopView.OpenRecordingPlayersChest(this, step, host, record.Owner);
        if (action is NetPickRelicAction pick)
        {
            pick = GameBuild.WithTreasureRound(pick, TapeDecoder.TreasureRound);
            action = pick;
        }
        string who = PlayerLabel(record.Owner);
        Waiting = $"Waiting until the game accepts {who}'s {record.TypeName}";
        Changed?.Invoke();
        var cm = CombatManager.Instance;
        if (!await WaitUntilAsync(() => !cm.EndingPlayerTurnPhaseOne && !cm.EndingPlayerTurnPhaseTwo, 30))
        {
            Diverge(step, record.TypeName, "the player turn never finished ending");
            return false;
        }
        if (action.ToGameAction(player).ActionType == GameActionType.CombatPlayPhaseOnly
            && !await WaitUntilAsync(() => !cm.IsInProgress || (cm.DebugOnlyGetState()?.CurrentSide != CombatSide.Enemy && !AwaitingResume(record.Owner)), 30))
        {
            Diverge(step, record.TypeName, "combat never returned to the players' turn");
            return false;
        }
        await WaitForEarlierResumesAsync(step);
        Log.Line($"#{record.Index} step {step.Number}: {who}: {action}");
        host.Deliver(new RequestEnqueueActionMessage
        {
            action = action,
            location = RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation,
        }, record.Owner);
        if (await WaitForObservedActionAsync(step, record.TypeName, 30)) return true;
        Diverge(step, record.TypeName, $"the game did not execute {who}'s action");
        return false;
    }

    /// <summary>
    /// Waits until every action resume the tape records before this step has run in the game. A player's action paused
    /// for a choice runs again only after the choice and a resume request; another player's action delivered meanwhile
    /// can run first, which the recording did not do (743C77T9VBXN from the joiner's side: the host's Strike ran before
    /// the joiner's Survivor finished, and the state checksum differed). Counted per player from the game's own resumed
    /// actions; it does not wait for resumes that never come (logged).
    /// </summary>
    private async Task WaitForEarlierResumesAsync(ReplayStep step)
    {
        var expected = new Dictionary<ulong, int>();
        for (int i = 0; i < Cursor && i < Script.Steps.Count; i++)
        {
            var s = Script.Steps[i];
            if (s.Role is StepRole.Discarded or StepRole.ResumeEcho) continue;
            if (s.Record is AuxRecord { AuxType: AuxRecord.ActionResumed } r)
                expected[r.Owner] = expected.GetValueOrDefault(r.Owner) + 1;
        }
        bool Done() => expected.All(e => _liveResumes.GetValueOrDefault(e.Key) >= e.Value);
        if (Done()) return;
        if (!await WaitUntilAsync(Done, 5))
            Log.Line($"#{step.Record.Index}: an earlier recorded action resume has not run in the game; going on.");
    }

    /// <summary>
    /// A teammate's choice, as their <c>PlayerChoiceMessage</c>. The ID is the one the game reserved for it. A tape's IDs
    /// cannot be used: a resumed save starts again at 0 on the tape while the replay, which never reloaded, keeps
    /// counting. Nor can the recorded choices be counted: the game also reserves an ID for a choice it settles by itself
    /// (<c>CardSelectCmd.FromHand</c> with no more cards than must be picked, as Survivor with one card left), which no
    /// tape records (743C77T9VBXN). So the replay waits until the game has reserved an ID for this player that has not
    /// been answered yet and answers the latest one; if none comes, it falls back to the count of answered choices.
    /// </summary>
    private async Task<bool> TeammateChoiceAsync(ReplayStep step, ChoiceRecord record, ReplayHostService host)
    {
        if (!_choices.TryGetValue(record.Index, out var decoded) || !decoded.Ok)
        {
            Diverge(step, "choice", $"payload does not decode in this build: {decoded?.Error}");
            return false;
        }
        uint next = _teammateChoices.GetValueOrDefault(record.Owner);
        // Watching another player: the recording player's card reward they opened and skipped has no claim right
        // after the choice (see CoopView.OpenCardRewardForChoice), so open it here.
        if (Script.IsRecordingPlayersAsTeammate(record) && decoded.Result!.Value.type == PlayerChoiceType.Index
            && NextRecordOf(record.Owner) is not RewardClaimRecord { Type: RewardType.Card, Skipped: false })
            CoopView.OpenCardRewardForChoice(this, step, host, record.Owner, NextCardClaimModel(record.Owner));
        uint Reserved()
        {
            var state = RunManager.Instance.DebugOnlyGetState();
            var player = state?.GetPlayer(record.Owner);
            if (state == null || player == null) return 0;
            int slot = state.GetPlayerSlotIndex(player);
            var ids = RunManager.Instance.PlayerChoiceSynchronizer.ChoiceIds;
            return slot >= 0 && slot < ids.Count ? ids[slot] : 0;
        }
        // The recording player's pick from a card reward, watched as a teammate, comes before the claim that opens the
        // reward (CoopView.RewardClaimAsync): its ID is the one the opening will reserve, not the latest one reserved,
        // which may be one the game settled by itself (UKZK8EKNGQ67's joiner tape watched as the host, floor 8).
        bool beforeItsReward = Script.IsRecordingPlayersAsTeammate(record) && decoded.Result!.Value.type == PlayerChoiceType.Index
            && NextRecordOf(record.Owner) is RewardClaimRecord { Type: RewardType.Card, Skipped: false };
        if (!beforeItsReward) await WaitUntilAsync(() => Reserved() > next, 3);
        uint reserved = Reserved();
        uint id = beforeItsReward ? Math.Max(reserved, next) : reserved > next ? reserved - 1 : next;
        if (id > next)
            Log.Line($"#{record.Index}: the game reserved {id - next} choice ID(s) of {PlayerLabel(record.Owner)} that it settled by itself.");
        _teammateChoices[record.Owner] = id + 1;
        Log.Line($"#{record.Index} step {step.Number}: {PlayerLabel(record.Owner)} chooses {Summarize(decoded.Result!.Value)} (choice {id}, recorded as {record.ChoiceId})");
        host.Deliver(new PlayerChoiceMessage { choiceId = id, result = decoded.Result!.Value }, record.Owner);
        return true;
    }

    /// <summary>A teammate's hook action: the game generated it on every machine and waits for its owner to request it.</summary>
    private async Task<bool> TeammateHookAsync(ReplayStep step, AuxRecord hook, ReplayHostService host, MegaCrit.Sts2.Core.Runs.RunLocation location)
    {
        GameActionType? type = Enum.TryParse<GameActionType>(hook.ActionType, out var t) ? t : null;
        bool Matches(GenericHookGameAction h) => type == null || h.ActionType == type;
        Waiting = $"Waiting for the game to generate {PlayerLabel(hook.Owner)}'s hook action";
        Changed?.Invoke();
        await WaitUntilAsync(() => CoopQueues.PendingHooks(hook.Owner).Any(Matches), 10);
        var pending = CoopQueues.PendingHooks(hook.Owner).FirstOrDefault(Matches);
        uint? id = pending?.HookId ?? (uint?)hook.HookId;
        var actionType = pending?.ActionType ?? type;
        if (id == null || actionType == null)
        {
            Diverge(step, "hook action", $"no hook action of {PlayerLabel(hook.Owner)} is waiting, and the tape does not name one");
            return false;
        }
        if (pending == null)
            Diverge(step, "hook action", $"the game has no hook action of {PlayerLabel(hook.Owner)} waiting; requesting the recorded hook ID {id}", pause: false);
        Log.Line($"#{step.Record.Index} step {step.Number}: {PlayerLabel(hook.Owner)} requests hook action {id} ({actionType})");
        host.Deliver(new RequestEnqueueHookActionMessage { hookActionId = id.Value, location = location, gameActionType = actionType.Value }, hook.Owner);
        return true;
    }

    /// <summary>
    /// A teammate's message of a type a mod declares (Cairn E1 key 7), handed to the handlers the mod registered, as
    /// the recording game's message bus did. It is the mod's own information, not a game decision Playback can check,
    /// so a message that does not decode or that nothing handles is reported and the replay goes on. A message the
    /// recording game handled before the run started (key 8) comes first in the replay, after the run has started.
    /// </summary>
    private async Task<bool> TeammateModMessageAsync(ReplayStep step, NetMessageRecord message, ReplayHostService host)
    {
        string mod = message.Mod is { Length: > 0 } m ? m : "an unknown mod";
        string where = $"{message.TypeName} ({mod})";
        if (!_messages.TryGetValue(message.Index, out var decoded) || !decoded.Ok)
        {
            Diverge(step, where, $"not replayed: {decoded?.Error ?? "not decoded"}; the mod's own state may differ from the recording", pause: false);
            return true;
        }
        await WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10);
        Log.Line($"#{step.Record.Index} step {step.Number}: {PlayerLabel(message.Sender)} sends {where}"
            + (message.BeforeRun ? ", which the recording game handled before the run started" : ""));
        if (!host.Deliver(decoded.Message!, message.Sender))
            Diverge(step, where, "nothing handles this mod message now; the mod's own state may differ from the recording", pause: false);
        return true;
    }

    // ---------------------------------------------------------------- helpers used by UiDriver

    /// <summary>
    /// The last console command the game refused in the replay (E14 keeps no outcome, so the replay went on), until a
    /// boundary passes its checks. A divergence before then names it as the likely cause.
    /// </summary>
    internal string? RefusedConsole { get; set; }

    private async Task<bool> CheckBoundaryAfterConsoleAsync(ReplayStep step, BoundaryRecord boundary)
    {
        int before = Divergences.Count;
        bool ok = await CheckBoundaryAsync(step, boundary);
        if (ok && Divergences.Count == before) RefusedConsole = null;
        return ok;
    }

    internal void Diverge(ReplayStep step, string where, string what, bool pause = true)
    {
        if (RefusedConsole != null) what += $" (earlier, {RefusedConsole})";
        var damage = Source.Damage;
        var d = new Divergence(step.Record.Index, step.Number, where, what) { Flag = damage?.DivergenceNote(DamagePosition(step.Record)) };
        Divergences.Add(d);
        Log.Divergence(d, Divergences.Count == 1);
        if (pause) Waiting = $"Stuck: {what}. Do it by hand and press Skip, or press Step to retry."
            + (damage == null ? "" : " The recording reports its own damage.");
        Changed?.Invoke();
    }

    /// <summary>Where a record is, as <see cref="RecordingFault.Position"/> counts; null when its journal row is unknown.</summary>
    private int? DamagePosition(TapeRecord record)
    {
        if (Source.Damage is not { IsJournal: true }) return record.Index;
        if (record is Spgn.Codex.CodexRecord codex) return codex.Line.Number;
        // A translated co-op journal: not every record was made from a line of its own, so take the last one before it.
        for (int i = record.Index; i >= 0; i--)
            if (Tape?.JournalLines?.TryGetValue(i, out var line) == true) return line.Number;
        return null;
    }

    internal void SetWaiting(string text)
    {
        Waiting = text;
        Changed?.Invoke();
    }

    /// <summary>Polls a condition every frame until it holds or the timeout passes. Paused time still counts.</summary>
    internal async Task<bool> WaitUntilAsync(Func<bool> condition, double timeoutSeconds)
    {
        var deadline = Time.GetTicksMsec() + (ulong)(timeoutSeconds * 1000);
        while (!_stopped)
        {
            bool ok;
            try { ok = condition(); }
            catch { ok = false; }
            if (ok) return true;
            if (Time.GetTicksMsec() > deadline) return false;
            await NextFrameAsync();
        }
        return false;
    }

    internal async Task SleepAsync(double seconds)
    {
        // A fast-forward does not wait in real time: the game does not either.
        if (Seeking) seconds = Math.Min(seconds, 0.02);
        var until = Time.GetTicksMsec() + (ulong)(seconds * 1000);
        while (!_stopped && Time.GetTicksMsec() < until) await NextFrameAsync();
    }

    internal async Task NextFrameAsync()
    {
        _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tree = (SceneTree)Engine.GetMainLoop();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }
}

/// <summary>Writes a plain-text replay log next to the copied tape.</summary>
internal sealed class ReplayLog
{
    private readonly List<string> _lines = new();
    private readonly string _path;

    public ReplayLog(string tapePath, ReplaySource source)
    {
        string dir = Path.Combine(Path.GetDirectoryName(tapePath)!, "..", "logs");
        Directory.CreateDirectory(dir);
        _path = Path.GetFullPath(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(tapePath)}_{DateTime.Now:yyyyMMdd-HHmmss}.log"));
        Line($"{(source.Format == "codex" ? "Spire Codex journal" : "Tape")} {Path.GetFileName(tapePath)}: seed {source.Seed}, recorded on {GameBuild.Describe(source.GameVersion, source.GitCommit, source.Platform)}, result {source.Result}");
        if (source.Format == "codex" && source.Multiplayer)
            Line("Co-op Spire Codex journal translated into a tape: the game's action stream and the teammates' messages drive every player. Players get net IDs 1 and 1000 on, as in a --fastmp test lobby.");
        else if (source.Format == "codex")
            Line("Best effort: a Spire Codex journal has fewer checkpoints than a .spgn tape (rooms, combat starts with RNG counters and deck, turns, combat ends), and cards and creatures are matched by ID at replay time.");
    }

    public string FilePath => _path;

    public void Header(RunPlan plan, List<DecodedAction> actions, List<DecodedChoice> choices)
    {
        Line($"Replaying on {(GameBuild.RunningVersion is { } running ? GameBuild.Describe(running, null, GameBuild.RunningPlatform) : "this build")}: {plan.Character.Id}, A{plan.Ascension}, {plan.GameMode}{(plan.IsCustom ? " custom" : "")}, modifiers [{string.Join(", ", plan.Modifiers.Select(m => m.Id))}]");
        foreach (string note in plan.Notes) Line("Note: " + note);
        int badActions = actions.Count(a => !a.Ok), badChoices = choices.Count(c => !c.Ok);
        Line($"Decoded {actions.Count - badActions}/{actions.Count} actions and {choices.Count - badChoices}/{choices.Count} choices with this build's serializers.");
        foreach (var a in actions.Where(a => !a.Ok).Take(20)) Line($"  #{a.Record.Index} {a.Record.TypeName}: {a.Error}");
        foreach (var c in choices.Where(c => !c.Ok).Take(20)) Line($"  #{c.Record.Index} choice: {c.Error}");
        Flush();
    }

    public void Divergence(Divergence d, bool first)
    {
        Line((first ? "FIRST DIVERGENCE " : "Divergence ") + d);
        Flush();
    }

    public void Line(string text)
    {
        _lines.Add($"{DateTime.Now:HH:mm:ss.fff} {text}");
        ModEntry.Log(text);
    }

    public void Flush()
    {
        try { File.WriteAllLines(_path, _lines); }
        catch (IOException) { }
    }
}
