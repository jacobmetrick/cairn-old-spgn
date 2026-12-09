using System.Reflection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Actions;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using RewardType = Spgn.RewardType;
using SpgnWriter;

namespace CairnRecorder;

/// <summary>
/// Records one run (or one play session of a saved run) into its journal. Game events and Harmony hooks call in
/// on the game thread; records are encoded there and written to disk by the journal's background thread.
/// Any exception inside a handler writes a fault record and stops recording for the rest of the session; the
/// game itself is never affected.
/// </summary>
internal sealed partial class RecordingSession
{
    public static RecordingSession? Current { get; private set; }

    private static readonly FieldInfo? CardRewardCards = typeof(CardReward).GetField("_cards", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly RunState _state;
    private readonly JournalWriter _journal;
    private readonly PacketWriter _packet = new();
    private readonly bool _startedIncomplete;
    // Started from a replay's hand-off: the run is not saved, so it can never be resumed.
    private readonly bool _branched;
    private long _anchor;
    // Decision timing (spgn-spec E12).
    private readonly TapeClock _clock = new();
    private bool _disarmed;
    private bool _ended;
    private int _faults;
    // E13: the mod inventory and unattributed patches at the session's start, for the run-end patch check.
    private List<ModBuildInfo> _inventoryAtStart = new();
    private List<UnattributedPatches> _unattributedAtStart = new();

    // E13 mod state, read from the game's run save as it was written. Null when the recorder config turns it off.
    private readonly ModStateCapture? _modState = ModStateCapture.Create();
    // True once the run-start ModState (occasion 1) is settled: written, or not wanted (a resume or a branch).
    private bool _modStateStarted;
    // E10's modifier settings from the preamble: a run-start entry equal to them is left out.
    private List<ModifierPropsInfo?> _e10ModifierProps = new();
    // The mod state of the last save, and whether the game saved since the last room entry.
    private ModStateSnapshot? _lastModState;
    private bool _savedSinceRoom;
    // The resumed save's mod state, written as occasion 2 after the reload's room-entry boundary.
    private ModStateSnapshot? _pendingResumeModState;
    // The built-up state (the last occasion 1 or 2 record with every later occasion 3 applied), for change records.
    private readonly ModStateChangeTracker _modStateChanges = new();
    // Part C and the excluded mods, read when the session starts; written in the run-start and resume records.
    private DeclaredState? _declared;
    private Action? _onSaved;
    private Action<GameAction>? _onActionCancelled;

    private ActionExecutor? _executor;
    private PlayerChoiceSynchronizer? _choices;
    private RestSiteSynchronizer? _restSite;
    private TreasureRoomRelicSynchronizer? _treasure;
    private ChecksumTracker? _checksums;

    private ActionQueueSet? _queues;

    // Decision context gathered between records, per player net ID (co-op teammates decide in parallel),
    // cleared at room boundaries.
    private readonly Dictionary<ulong, List<int>> _deckIndices = new();
    private readonly Dictionary<ulong, CardReward> _pendingCardRewards = new();
    // A card removal or card upgrade reward waiting for its deck pick.
    private readonly Dictionary<ulong, Reward> _pendingDeckRewards = new();
    private readonly Dictionary<ulong, PendingShopBuy> _pendingShops = new();
    // A teammate's choice that arrived before the reward it completes (see RecordRemoteRewardSelected), by player and
    // choice ID. Not cleared at room boundaries: the choice can arrive before this machine enters the room.
    private readonly Dictionary<(ulong Owner, uint ChoiceId), NetPlayerChoiceResult> _earlyChoices = new();
    // The choice ID a teammate's pending card, removal or upgrade reward waits for (its next pick).
    private readonly Dictionary<ulong, uint> _pendingChoiceIds = new();
    private readonly HashSet<Reward> _skippedRewards = new(ReferenceEqualityComparer.Instance);
    // Owner of each game action seen starting, for action_resumed records.
    private readonly Dictionary<uint, ulong> _actionOwners = new();
    // When each game action entered the local queue (clock ms), for the lag of its Action record.
    private readonly Dictionary<uint, long> _enqueuedAt = new();
    // The local player's action requests not yet executed, oldest first: the input moment of their Action records.
    private readonly List<(GameAction Action, Type Type, TapeClock.Input Input)> _requests = new();

    private sealed record PendingShopBuy(MerchantEntry Entry, ShopEntryKind Kind, int Slot, string? Model, int Price, bool? Upgraded,
        TapeClock.Input? Input = null);

    private RecordingSession(RunState state, JournalWriter journal, bool startedIncomplete, bool branched = false)
    {
        _state = state;
        _journal = journal;
        _startedIncomplete = startedIncomplete;
        _branched = branched;
    }

    public string JournalPath => _journal.Path;

    // ------------------------------------------------------------------ lifecycle

    // Cairn Playback's status, found by reflection (null while that mod is not loaded).
    private static PlaybackLink? _playback;
    private static readonly Action<string, int, string> HandOffHandler = OnHandedOff;
    // The run a replay drives, seen at its start; a hand-off branches a recording from it. Game thread only.
    private static RunState? _replayedRun;

    /// <summary>Looks for Cairn Playback once per call until found, and listens for its hand-offs.</summary>
    internal static void LinkPlayback()
    {
        if (_playback != null) return;
        try
        {
            var link = PlaybackLink.For(PlaybackLink.Locate());
            if (link == null) return;
            _playback = link;
            bool listening = link.Subscribe(HandOffHandler);
            ModEntry.Log(listening
                ? "Cairn Playback found: replays are not recorded, and a run a replay hands over is recorded as a branch of its tape."
                : "Cairn Playback found without hand-off support: replays are not recorded.");
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read Cairn Playback's status (recording is unaffected): {ex.Message}");
        }
    }

    public static void OnRunStarted(RunState state)
    {
        try
        {
            if (Current != null)
            {
                ModEntry.Log("A new run started while a session was open; closing the old journal for resume.");
                Current.CloseForResume();
            }
            _replayedRun = null;
            LinkPlayback();
            var config = RecorderConfig.Current;
            switch (RecordingPolicy.OnRunStarted(config.Enabled, _playback?.IsReplaying, RunManager.Instance.ShouldSave, config.RecordUnsavedRuns, config.RecordReplays))
            {
                case RecordDecision.Disabled:
                    return;
                case RecordDecision.Replay:
                    // Nothing is written: no journal, no in-progress tape, and existing ones (the same seed and
                    // character as the replayed run) are neither finalized nor rewritten.
                    _replayedRun = state;
                    ModEntry.Log("Cairn Playback is replaying this run, so it is not recorded.");
                    return;
                case RecordDecision.Unsaved:
                    ModEntry.Log("This run does not save, so it is not recorded.");
                    return;
                case RecordDecision.ReRecord:
                    // record_replays (a test option): a journal of its own, so the replayed run's journal and
                    // in-progress tape (same key) stay untouched. No hand-off branch: this session is already open.
                    ModEntry.Log("Cairn Playback is replaying this run and record_replays is on: re-recording it.");
                    Current = Start(state, ReRecordJournal(state));
                    Current.WriteHeldBeforeRun();
                    return;
            }
            WarnIfSpirebirdLoaded();
            Current = Start(state);
            Current.WriteHeldBeforeRun();
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not start recording; the run is unaffected. {ex}");
            Current = null;
        }
    }

    /// <summary>Called before <c>RunManager.CleanUp</c>: the run, recorded or replayed, is torn down.</summary>
    public static void OnRunCleanUp()
    {
        _replayedRun = null;
        Current?.CloseForResume();
    }

    /// <summary>
    /// Cairn Playback handed the replayed run to the player. The player's play is recorded as a new run whose tape
    /// starts with the replayed tape's records up to the hand-off (see <see cref="TapeBranch"/>).
    /// </summary>
    private static void OnHandedOff(string tapePath, int lastRecordIndex, string reason)
    {
        try
        {
            var state = _replayedRun;
            _replayedRun = null;
            if (!RecordingPolicy.BranchOnHandOff(RecorderConfig.Current.Enabled, state != null, Current != null))
            {
                ModEntry.Log($"A replay handed over its run ({reason}); not recorded" +
                             (Current != null ? " because a recording is already open." : "."));
                return;
            }
            Current = StartBranch(state!, tapePath, lastRecordIndex, reason);
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not start recording the handed-over run; the run is unaffected. {ex}");
            Current = null;
        }
    }

    private static RecordingSession StartBranch(RunState state, string tapePath, int lastRecordIndex, string reason)
    {
        Directory.CreateDirectory(RecorderPaths.Journals);
        var now = DateTimeOffset.UtcNow;
        // A key of its own: the original run's journal and in-progress tape (same seed and character) stay untouched.
        string path = Path.Combine(RecorderPaths.Journals, $"{JournalKey(state)}_branch_{now:yyyyMMdd'T'HHmmss'Z'}.journal");
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(RecorderPaths.Journals, $"{JournalKey(state)}_branch_{now:yyyyMMdd'T'HHmmss'Z'}_{i}.journal");
        string sourceName = Path.GetFileName(tapePath);
        var fallback = GameFacts.Preamble(state, resumed: true);
        TapePrefix prefix;
        string? sourceProblem = null;
        try
        {
            prefix = TapeBranch.FromTape(File.ReadAllBytes(tapePath), sourceName, lastRecordIndex, reason, now.ToUnixTimeSeconds(), fallback);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or IOException or UnauthorizedAccessException
                                       or InvalidCastException or ArgumentException or IndexOutOfRangeException)
        {
            // A Spire Codex journal, or a tape that cannot be read: the branch starts at the hand-off.
            sourceProblem = ex.Message;
            prefix = TapeBranch.Empty(sourceName, lastRecordIndex, reason, now.ToUnixTimeSeconds(), fallback);
        }
        // The prefix goes to disk before the journal writer opens the file for appending.
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            foreach (byte[] record in prefix.Records) file.Write(record);
            file.Flush(flushToDisk: true);
        }

        var session = new RecordingSession(state, new JournalWriter(path), prefix.SourceIncomplete, branched: true)
        {
            _anchor = prefix.LastAnchor,
            _inventoryAtStart = fallback.ModInventory,
            _unattributedAtStart = fallback.UnattributedPatches,
            // The copied records keep their ModState records; nothing is written at the hand-off (E13 section 4).
            _modStateStarted = true,
        };
        // The copied records keep their own times; the player's play is a new clock segment from the hand-off.
        session._clock.StartSegment();
        if (sourceProblem != null)
        {
            session.Emit(TapeRecords.NetIdTable(session.NextAnchor(), GameFacts.NetIdTableText()));
            session.Emit(TapeRecords.Fault(session.NextAnchor(), $"branched from {sourceName}, which could not be read as a tape ({sourceProblem}); the run before the hand-off is missing"));
        }
        else if (!prefix.HasSourcePreamble)
        {
            session.Emit(TapeRecords.Fault(session.NextAnchor(), $"branched from {sourceName}, which has no preamble record; the preamble describes the run at the hand-off"));
        }
        session.Subscribe();
        session.ScheduleInProgressTape();
        ModEntry.Log($"Recording the handed-over run as a branch of {sourceName}: {Path.GetFileName(path)} starts with " +
                     $"{prefix.Records.Count} record(s) copied up to record #{prefix.Branch.LastCopiedIndex}" +
                     (prefix.DroppedTail > 0 ? $" ({prefix.DroppedTail} record(s) after it left out as not performed)" : "") + ".");
        return session;
    }

    private static void WarnIfSpirebirdLoaded()
    {
        try
        {
            if (ModManager_HasMod("spirebird_stats"))
                ModEntry.Log("Spirebird Stats is also loaded. Both mods will record this run: Spirebird to its own outbox " +
                             "(and it may upload), this recorder to " + RecorderPaths.Tapes + ".");
        }
        catch { /* informational only */ }
    }

    private static bool ModManager_HasMod(string id) =>
        GameFacts.LoadedMods().Any(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    private static string JournalKey(RunState state)
    {
        string seed = state.Rng.StringSeed ?? "NOSEED";
        string character = state.Players.Count > 0 ? state.Players[0].Character.Id.Entry : "UNKNOWN";
        // The game version is part of the key: game copies of different versions share the same user folder.
        string raw = $"{seed}_{character}_{state.GameMode}_{state.AscensionLevel}_{GameFacts.GameVersion}";
        return new string(raw.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
    }

    /// <summary>A new journal for a re-recorded replay (<c>record_replays</c>): <c>&lt;key&gt;_rerecord_&lt;UTC time&gt;</c>.</summary>
    private static string ReRecordJournal(RunState state)
    {
        Directory.CreateDirectory(RecorderPaths.Journals);
        string stem = $"{JournalKey(state)}_rerecord_{DateTimeOffset.UtcNow:yyyyMMdd'T'HHmmss'Z'}";
        string path = Path.Combine(RecorderPaths.Journals, stem + ".journal");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(RecorderPaths.Journals, $"{stem}_{i}.journal");
        return path;
    }

    private static RecordingSession Start(RunState state, string? journalPath = null)
    {
        Directory.CreateDirectory(RecorderPaths.Journals);
        string path = journalPath ?? Path.Combine(RecorderPaths.Journals, JournalKey(state) + ".journal");
        bool resumed = state.VisitedMapCoords.Count > 0 || state.TotalFloor > 0;
        bool exists = File.Exists(path);

        if (!resumed && exists)
        {
            // A new run with the same seed, character, mode and ascension: the old run can no longer be resumed.
            ModEntry.Log($"Found an unfinished journal for a run that cannot be resumed any more; finalizing it as abandoned.");
            FinalizeJournalFile(path, endInfo: null);
            exists = File.Exists(path);
            if (exists) MoveToFailed(path, "could not be finalized before a new run with the same key");
            exists = false;
        }

        int droppedTail = 0;
        if (resumed && exists) droppedTail = TrimTruncatedTail(path);

        bool startedIncomplete = resumed && !exists;
        var session = new RecordingSession(state, new JournalWriter(path), startedIncomplete);
        // Each play session (a new run or a resume) is a clock segment of its own.
        session._clock.StartSegment();
        if (!resumed || startedIncomplete)
        {
            var preamble = GameFacts.Preamble(state, resumed);
            session._e10ModifierProps = preamble.RunParams.ModifierProps;
            (session._inventoryAtStart, session._unattributedAtStart) = (preamble.ModInventory, preamble.UnattributedPatches);
            session.Emit(TapeRecords.Preamble(preamble));
            session.Emit(TapeRecords.NetIdTable(session.NextAnchor(), GameFacts.NetIdTableText()));
            if (startedIncomplete)
                session.Emit(TapeRecords.Fault(session.NextAnchor(), "resumed a saved run with no journal; the start of the run is missing"));
        }
        else
        {
            (session._inventoryAtStart, session._unattributedAtStart) = GameFacts.ModInventory();
            // E10's values for the ModState skip on a resume (the resumed save restores the same settings).
            session._e10ModifierProps = state.Modifiers.Select(GameFacts.ModifierProps).ToList();
            // Session key 30 (E13): the resumed game's mods, only when they differ from the preamble's.
            var recorded = PreambleInventory(path);
            var changed = recorded != null && ModBuildInfo.SameInventory(recorded, session._inventoryAtStart) ? null : session._inventoryAtStart;
            session.Emit(TapeRecords.Session(session.NextAnchor(), DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                GameFacts.RunRng(state), GameFacts.PlayerRng(state), GameFacts.PlayerUnlocks(state), GameFacts.ConsoleState(state), changed, GameFacts.Acts(state)));
            if (droppedTail > 0)
                session.Emit(TapeRecords.Fault(session.NextAnchor(), $"{TruncatedPrefix} dropped {droppedTail} half-written bytes at the end of the journal"));
        }
        session.WriteBoundary(BoundaryType.RunStart, includeRng: true);
        // Part C: the config the mods declare, as it is when this play session starts (mods read it at launch).
        session.ReadDeclaredState();
        // A resumed run's mod state is the loaded save's (occasion 2), not a run start's.
        if (resumed) session.ReadResumedModState();
        session.Subscribe();
        ModEntry.Log($"Recording {(resumed ? (startedIncomplete ? "resumed run without a journal (tape will be incomplete)" : "resumed run") : "new run")}: {Path.GetFileName(path)}");
        return session;
    }

    internal const string TruncatedPrefix = "journal truncated:";

    /// <summary>The mod inventory (key 30) of a journal's preamble; null when the journal cannot be read.</summary>
    private static List<ModBuildInfo>? PreambleInventory(string journalPath)
    {
        try
        {
            var journal = JournalReader.Read(journalPath);
            if (journal.Maps.Count == 0 || journal.Maps[0].Int(0) != (int)RecordKind.Preamble) return null;
            return TapeRecords.ReadPreamble(journal.Maps[0]).ModInventory;
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not read the journal's mod inventory (the session record carries the live one): {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// E13's run-end check: a Fault record naming the mods (and unattributed Harmony owners) whose patches differ from
    /// the session's start, so a reader knows behaviour changed during the run.
    /// </summary>
    private void CheckPatchDrift() => Guarded("mod patch check", () =>
    {
        if (_inventoryAtStart.Count == 0 && _unattributedAtStart.Count == 0) return;
        var (inventory, unattributed) = GameFacts.ModInventory();
        var ids = GameFacts.LoadedMods().Select(m => m.Id).ToList();
        var changed = PatchDrift.Changed(ids, _inventoryAtStart, inventory, _unattributedAtStart, unattributed);
        if (changed.Count == 0) return;
        ModEntry.Log("Mod patches changed during the run: " + string.Join(", ", changed));
        Emit(TapeRecords.Fault(NextAnchor(), PatchDrift.FaultMessage(changed)));
    });

    /// <summary>Cuts a record that a crash left half-written, so new records are not appended after garbage.</summary>
    private static int TrimTruncatedTail(string path)
    {
        var journal = JournalReader.Read(path);
        if (journal.DroppedTailBytes == 0) return 0;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read);
        stream.SetLength(stream.Length - journal.DroppedTailBytes);
        ModEntry.Log($"Dropped {journal.DroppedTailBytes} truncated bytes from the end of {Path.GetFileName(path)}.");
        return journal.DroppedTailBytes;
    }

    private void Subscribe()
    {
        SubscribeSideData();
        var rm = RunManager.Instance;
        _executor = rm.ActionExecutor;
        _executor.BeforeActionExecuted += OnBeforeActionExecuted;
        _executor.AfterActionExecuted += OnAfterActionExecuted;
        _queues = rm.ActionQueueSet;
        if (_queues != null)
        {
            _queues.ActionResumed += OnActionResumed;
            _queues.ActionEnqueued += OnActionEnqueued;
        }
        _choices = rm.PlayerChoiceSynchronizer;
        _choices.PlayerChoiceReceived += OnPlayerChoiceReceived;
        _restSite = rm.RestSiteSynchronizer;
        _restSite.AfterPlayerOptionChosen += OnRestSiteOptionChosen;
        _treasure = rm.TreasureRoomRelicSynchronizer;
        if (_treasure != null) _treasure.RelicsAwarded += OnRelicsAwarded;
        rm.RoomEntered += OnRoomEntered;
        rm.RoomExited += OnRoomExited;
        rm.ActEntered += OnActEntered;
        if (_modState != null)
        {
            _onSaved ??= OnSaved;
            MegaCrit.Sts2.Core.Saves.SaveManager.Instance.Saved += _onSaved;
        }
        var cm = CombatManager.Instance;
        cm.CombatSetUp += OnCombatSetUp;
        cm.CombatEnded += OnCombatEnded;
        cm.TurnStarted += OnTurnStarted;
        if (RecorderConfig.Current.RecordChecksums && rm.ChecksumTracker is { IsEnabled: true } tracker)
        {
            _checksums = tracker;
            _checksums.ChecksumGenerated += OnChecksumGenerated;
        }
        try { _clock.SetPaused(rm.IsPaused); }
        catch { /* timing only */ }
        _onFocusChanged ??= OnFocusChanged;
        FocusWatch.Start(_onFocusChanged);
    }

    private Action<bool>? _onFocusChanged;

    private void Unsubscribe()
    {
        UnsubscribeSideData();
        try
        {
            var rm = RunManager.Instance;
            if (_executor != null)
            {
                _executor.BeforeActionExecuted -= OnBeforeActionExecuted;
                _executor.AfterActionExecuted -= OnAfterActionExecuted;
            }
            if (_queues != null)
            {
                _queues.ActionResumed -= OnActionResumed;
                _queues.ActionEnqueued -= OnActionEnqueued;
            }
            FocusWatch.Stop(_onFocusChanged);
            if (_choices != null) _choices.PlayerChoiceReceived -= OnPlayerChoiceReceived;
            if (_restSite != null) _restSite.AfterPlayerOptionChosen -= OnRestSiteOptionChosen;
            if (_treasure != null) _treasure.RelicsAwarded -= OnRelicsAwarded;
            if (_checksums != null) _checksums.ChecksumGenerated -= OnChecksumGenerated;
            rm.RoomEntered -= OnRoomEntered;
            rm.RoomExited -= OnRoomExited;
            rm.ActEntered -= OnActEntered;
            if (_onSaved != null) MegaCrit.Sts2.Core.Saves.SaveManager.Instance.Saved -= _onSaved;
            var cm = CombatManager.Instance;
            cm.CombatSetUp -= OnCombatSetUp;
            cm.CombatEnded -= OnCombatEnded;
            cm.TurnStarted -= OnTurnStarted;
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Unsubscribing failed (harmless): {ex.Message}");
        }
    }

    /// <summary>Called after <c>RunManager.OnEnded</c>: writes the run-end boundary and finalizes the tape.</summary>
    public void End(bool isVictory, SerializableRunScore score)
    {
        CloseSideViews();
        if (_ended) return;
        CheckPatchDrift();
        // Write the boundary before marking the session ended: Guarded() skips everything once _ended is set.
        WriteBoundary(BoundaryType.RunEnd, includeRng: true);
        _ended = true;
        Unsubscribe();
        if (Current == this) Current = null;
        var result = isVictory ? TapeResult.Victory : RunManager.Instance.IsAbandoned ? TapeResult.Abandoned : TapeResult.Defeat;
        var end = new RunEndInfo(result, score.Floor ?? _state.TotalFloor, score.Score, score.Act ?? _state.CurrentActIndex,
            _faults, _disarmed || _startedIncomplete || _journal.Degraded);
        string path = _journal.Path;
        var journal = _journal;
        // Finalizing reads the whole journal back; keep it off the game thread.
        Task.Run(() =>
        {
            try
            {
                journal.Drain(TimeSpan.FromSeconds(30));
                bool degraded = journal.Degraded;
                journal.Dispose();
                FinalizeJournalFile(path, end with { Incomplete = end.Incomplete || degraded });
            }
            catch (Exception ex)
            {
                ModEntry.LogError($"Finalizing {Path.GetFileName(path)} failed; the journal is kept. {ex}");
            }
        });
    }

    /// <summary>Called when the run is torn down without ending (save and quit): the journal stays for resume.</summary>
    public void CloseForResume()
    {
        if (_ended) return;
        bool resumable = true;
        try { resumable = !_branched || RunManager.Instance.ShouldSave; }
        catch { /* keep the journal, as for any run */ }
        if (!resumable)
        {
            CloseUnresumable();
            return;
        }
        Guarded("mod choice", FlushModChoices);
        _ended = true;
        Unsubscribe();
        if (Current == this) Current = null;
        var journal = _journal;
        bool incomplete = _disarmed || _startedIncomplete;
        Task.Run(() =>
        {
            journal.Drain(TimeSpan.FromSeconds(30));
            bool degraded = journal.Degraded;
            journal.Dispose();
            // The snapshot at save and quit keeps what happened in the room since its entry, as the final tape will.
            if (RecorderConfig.Current.WriteInProgressTapes) WriteInProgressTape(journal.Path, incomplete || degraded);
        });
        ModEntry.Log($"Run closed without ending; {Path.GetFileName(journal.Path)} is kept for resume.");
    }

    /// <summary>
    /// A branched run left without ending (quit to the menu): the game did not save it, so there is nothing to resume.
    /// Its tape is finalized now as abandoned instead of waiting for the stale-journal sweep.
    /// </summary>
    private void CloseUnresumable()
    {
        Guarded("mod choice", FlushModChoices);
        _ended = true;
        Unsubscribe();
        if (Current == this) Current = null;
        var end = new RunEndInfo(TapeResult.Abandoned, _state.TotalFloor, 0, _state.CurrentActIndex, _faults,
            _disarmed || _startedIncomplete || _journal.Degraded, HasRunEnd: false);
        var journal = _journal;
        Task.Run(() =>
        {
            try
            {
                journal.Drain(TimeSpan.FromSeconds(30));
                bool degraded = journal.Degraded;
                journal.Dispose();
                FinalizeJournalFile(journal.Path, end with { Incomplete = end.Incomplete || degraded });
            }
            catch (Exception ex)
            {
                ModEntry.LogError($"Finalizing {Path.GetFileName(journal.Path)} failed; the journal is kept. {ex}");
            }
        });
        ModEntry.Log($"The handed-over run was left without ending and is not saved; finalizing {Path.GetFileName(journal.Path)} as abandoned.");
    }

    /// <param name="HasRunEnd">False when the run is finalized without a run-end boundary on purpose (an unsaved branched run left early).</param>
    internal sealed record RunEndInfo(TapeResult Result, int Floor, int Score, int Act, int Faults, bool Incomplete, bool HasRunEnd = true);

    internal readonly record struct SerializableRunScore(int Score, int? Floor, int? Act);

    /// <summary>
    /// Turns a journal into a tape in <see cref="RecorderPaths.Tapes"/> and deletes the journal once the tape has
    /// been written and parsed back. <paramref name="endInfo"/> is null for runs that never ended cleanly, which
    /// are written as abandoned and incomplete.
    /// </summary>
    internal static string? FinalizeJournalFile(string journalPath, RunEndInfo? endInfo)
    {
        lock (TapeFilesLock)
        {
            string? tape = FinalizeJournalFileLocked(journalPath, endInfo);
            // The final tape (or nothing, for an empty journal) replaces the run's in-progress snapshot.
            if (!File.Exists(journalPath)) DeleteInProgressTape(journalPath);
            return tape;
        }
    }

    private static string? FinalizeJournalFileLocked(string journalPath, RunEndInfo? endInfo)
    {
        var journal = JournalReader.Read(journalPath);
        if (journal.Maps.Count == 0)
        {
            File.Delete(journalPath);
            return null;
        }
        var (bytes, tape) = TapeBuilder.FromJournal(journal, summary =>
        {
            bool missingRunEnd = endInfo is { HasRunEnd: true } && !summary.HasRunEnd;
            if (missingRunEnd) ModEntry.LogError($"{Path.GetFileName(journalPath)} ended without a run-end boundary; the tape is marked incomplete.");
            return new FinalizeInfo
            {
            Result = endInfo?.Result ?? TapeResult.Abandoned,
            Floor = endInfo?.Floor ?? summary.LastFloor,
            Score = endInfo?.Score ?? 0,
            Act = endInfo?.Act ?? summary.LastAct,
            Sessions = summary.Sessions,
            Rollbacks = summary.Rollbacks,
            DiscardedDecisions = summary.DiscardedDecisions,
            Faults = summary.Faults,
            Incomplete = endInfo == null || endInfo.Incomplete || missingRunEnd || summary.Faults > 0 || journal.DroppedTailBytes > 0,
            };
        });
        Directory.CreateDirectory(RecorderPaths.Tapes);
        string name = TapeBuilder.FileName(tape.Header.Seed, DateTime.UtcNow, tape.Header.Result ?? TapeResult.Abandoned);
        string target = Path.Combine(RecorderPaths.Tapes, name);
        for (int i = 2; File.Exists(target); i++)
            target = Path.Combine(RecorderPaths.Tapes, Path.GetFileNameWithoutExtension(name) + $"_{i}.spgn");
        string temp = target + ".partial";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, target);
        File.Delete(journalPath);
        ModEntry.Log($"Tape written: {target} ({tape.Records.Count} records, {bytes.Length / 1024} KB, result {tape.Header.Result}).");
        return target;
    }

    private static void MoveToFailed(string path, string reason)
    {
        try
        {
            Directory.CreateDirectory(RecorderPaths.Failed);
            string target = Path.Combine(RecorderPaths.Failed, Path.GetFileName(path) + $".{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}");
            File.Move(path, target);
            ModEntry.LogError($"Moved {Path.GetFileName(path)} to {target}: {reason}.");
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not move {path} aside: {ex.Message}");
        }
    }

    /// <summary>Finalizes journals of saved runs that have not been resumed for a long time.</summary>
    public static void FinalizeStaleJournals(TimeSpan age)
    {
        try
        {
            if (!Directory.Exists(RecorderPaths.Journals) || age <= TimeSpan.Zero) return;
            foreach (string path in Directory.GetFiles(RecorderPaths.Journals, "*.journal"))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < age) continue;
                try
                {
                    ModEntry.Log($"{Path.GetFileName(path)} was not resumed for {age.TotalDays:0} days; finalizing it as abandoned.");
                    FinalizeJournalFile(path, endInfo: null);
                }
                catch (Exception ex)
                {
                    MoveToFailed(path, ex.Message);
                }
            }
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Stale journal sweep failed (harmless): {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ writing

    private long NextAnchor() => ++_anchor;

    /// <summary>
    /// The game speed (E12 key 28): the fast-mode setting, which the player can change mid-run, and the engine time
    /// scale (a debug control, also open to other mods). Both change how long the game's animations take.
    /// </summary>
    private void ReadSpeed()
    {
        try
        {
            string fastMode = MegaCrit.Sts2.Core.Saves.SaveManager.Instance.PrefsSave.FastMode.ToString();
            _clock.SetSpeed(fastMode, (long)Math.Round(Godot.Engine.TimeScale * 1000));
        }
        catch { /* timing only: the last known speed stays */ }
    }

    /// <param name="input">The local player's input this record stands for (think time and lag, spgn-spec E12).</param>
    /// <param name="inputAtMs">For other records, the clock time of the request the record stands for (lag only).</param>
    private void Emit(CMap record, TapeClock.Input? input = null, long? inputAtMs = null)
    {
        // A pick on a mod's screen waits for a Choice that would cover it; any other record comes after it.
        FlushModChoices();
        ReadSpeed();
        _clock.Stamp(record, input, inputAtMs);
        AttachSideData(record);
        if (!_journal.Append(CborEncoder.Encode(record)) && !_disarmed)
        {
            _disarmed = true;
            ModEntry.LogError($"Journal stopped accepting records ({_journal.LastError}); the tape will be incomplete.");
        }
    }

    private void Guarded(string what, Action body)
    {
        if (_disarmed || _ended) return;
        try
        {
            body();
        }
        catch (Exception ex)
        {
            _faults++;
            _disarmed = true;
            ModEntry.LogError($"Recorder fault in {what}; recording stops for this session and the tape will be marked incomplete. {ex}");
            try
            {
                var fault = TapeRecords.Fault(_anchor, $"{what}: {ex.GetType().Name}: {ex.Message}");
                _clock.Stamp(fault);
                _journal.Append(CborEncoder.Encode(fault));
            }
            catch { /* nothing more to do */ }
        }
    }

    private void WriteBoundary(BoundaryType type, bool includeRng, string? data = null, uint? modStateDigest = null,
        RngSnapshot? rng = null) => Guarded($"boundary {type}", () =>
    {
        var player = type == BoundaryType.TurnStart ? null : GameFacts.AnchorPlayer(_state);
        bool roomEnter = type == BoundaryType.RoomEnter;
        bool runEnd = type == BoundaryType.RunEnd;
        Emit(TapeRecords.Boundary(
            NextAnchor(), type,
            includeRng ? rng?.Run ?? GameFacts.RunRng(_state) : null,
            includeRng ? rng?.Players ?? GameFacts.PlayerRng(_state) : null,
            _state.TotalFloor, _state.CurrentActIndex, GameFacts.RoomName(_state), data,
            player == null ? null : GameFacts.StateAnchor(player, includeRelics: runEnd),
            roomEnter ? GameFacts.CurrentEventId(_state) : null,
            roomEnter ? GameFacts.CurrentRestOptions(_state) : null,
            player == null ? null : GameFacts.PlayerStates(_state, includeRelics: runEnd),
            roomEnter ? modStateDigest : null));
        if (type is BoundaryType.RoomEnter or BoundaryType.RoomExit) ResetRoomContext();
        // A boundary changes what the player can do next (a turn, a room, rewards): the game waits on them from here.
        _clock.MarkReady();
        if (roomEnter) ScheduleInProgressTape();
    });

    // ------------------------------------------------------------------ in-progress tape

    /// <summary>Serializes in-progress tape writes with each other and with finalizing, which removes the file.</summary>
    private static readonly object TapeFilesLock = new();

    private static string InProgressPath(string journalPath) =>
        Path.Combine(RecorderPaths.Tapes, TapeBuilder.InProgressFileName(journalPath));

    /// <summary>
    /// Rewrites the in-progress tape off the game thread once the journal has caught up. Each write reads the whole
    /// journal as it is then, so a write that runs late is never older than one that ran before it.
    /// </summary>
    private void ScheduleInProgressTape()
    {
        if (!RecorderConfig.Current.WriteInProgressTapes) return;
        var journal = _journal;
        bool incomplete = _disarmed || _startedIncomplete;
        Task.Run(() =>
        {
            journal.Drain(TimeSpan.FromSeconds(10));
            WriteInProgressTape(journal.Path, incomplete || journal.Degraded);
        });
    }

    private static void WriteInProgressTape(string journalPath, bool incomplete)
    {
        lock (TapeFilesLock)
        {
            try
            {
                // Gone when the run was finalized meanwhile; its final tape replaces the snapshot.
                if (!File.Exists(journalPath)) return;
                var journal = JournalReader.Read(journalPath);
                if (journal.Maps.Count == 0) return;
                var (bytes, _) = TapeBuilder.InProgressFromJournal(journal, incomplete);
                Directory.CreateDirectory(RecorderPaths.Tapes);
                string target = InProgressPath(journalPath);
                string temp = target + ".partial";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, target, overwrite: true);
            }
            catch (Exception ex)
            {
                ModEntry.LogError($"Could not write the in-progress tape (the journal and the run are unaffected): {ex.Message}");
            }
        }
    }

    private static void DeleteInProgressTape(string journalPath)
    {
        try
        {
            string path = InProgressPath(journalPath);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ModEntry.LogError($"Could not remove the in-progress tape: {ex.Message}");
        }
    }

    private void ResetRoomContext()
    {
        _deckIndices.Clear();
        _pendingCardRewards.Clear();
        _pendingDeckRewards.Clear();
        _pendingChoiceIds.Clear();
        _pendingShops.Clear();
        _skippedRewards.Clear();
        _actionOwners.Clear();
        _enqueuedAt.Clear();
        _requests.Clear();
    }

    private List<int> DeckIndices(ulong owner)
    {
        if (!_deckIndices.TryGetValue(owner, out var list)) _deckIndices[owner] = list = new List<int>();
        return list;
    }

    private static ulong? OwnerOf(Reward reward)
    {
        try { return reward.Player?.NetId; }
        catch { return null; }
    }

    private ulong RewardOwner(Reward reward) => OwnerOf(reward) ?? GameFacts.LocalOwner(_state);

#if !STS2_0113_OR_LATER
    // v0.111's MerchantEntry has no public Player property; the field is the same.
    private static readonly FieldInfo? MerchantEntryPlayer = typeof(MerchantEntry).GetField("_player", BindingFlags.Instance | BindingFlags.NonPublic);
#endif

    private ulong EntryOwner(MerchantEntry entry)
    {
        try
        {
#if !STS2_0113_OR_LATER
            if (MerchantEntryPlayer?.GetValue(entry) is Player p) return p.NetId;
#else
            if (entry.Player is { } p) return p.NetId;
#endif
        }
        catch { /* fall back to the local player */ }
        return GameFacts.LocalOwner(_state);
    }

    private byte[] Serialize(IPacketSerializable value)
    {
        _packet.Reset();
        value.Serialize(_packet);
        return _packet.Buffer.AsSpan(0, _packet.BytePosition).ToArray();
    }

    private void WriteAux(string type, ulong owner, string? data = null, string? data2 = null, int? index = null, int? gold = null,
        TapeClock.Input? input = null) =>
        Emit(TapeRecords.Aux(NextAnchor(), type, owner, data, data2, index, gold), input);

    /// <summary>The input of a decision by <paramref name="owner"/>, when that is the local player (E12 think time).</summary>
    private TapeClock.Input? LocalInput(ulong owner) => owner == GameFacts.LocalOwner(_state) ? _clock.TakeInput() : null;

    // ------------------------------------------------------------------ game events

    private void OnRoomEntered()
    {
        // The game saves on the way into a room (RunManager.EnterMapPointInternal), so the last save is this room's
        // entry save. A reload enters its room without saving: the resumed save stands in for it.
        uint? digest = _savedSinceRoom && !_modStateOff ? _lastModState?.Digest : null;
        _savedSinceRoom = false;
        WriteBoundary(BoundaryType.RoomEnter, includeRng: true, modStateDigest: digest);
        ModStateGuarded("mod state at room entry", () =>
        {
            if (_pendingResumeModState is { } resumed)
            {
                _pendingResumeModState = null;
                WriteModState(ModStateRecord.OccasionResume, resumed);
                // A save between the reload and its room entry (none is known) is not lost.
                if (_lastModState is { } last && !ReferenceEquals(last, resumed)) WriteModStateChanges(last);
            }
        });
    }

    // ------------------------------------------------------------------ mod state (spgn-spec E13)

    // Set when reading mod state failed: the rest of the session goes on without it.
    private bool _modStateOff;

    /// <summary>Like <see cref="Guarded"/>, but a failure only stops mod state, with a Fault record saying so.</summary>
    private void ModStateGuarded(string what, Action body)
    {
        if (_modState == null || _modStateOff || _disarmed || _ended) return;
        try
        {
            body();
        }
        catch (Exception ex)
        {
            _modStateOff = true;
            ModEntry.LogError($"Recorder fault in {what}; mod state is not recorded for the rest of this session (the rest is). {ex}");
            Emit(TapeRecords.Fault(NextAnchor(), $"{what}: {ex.GetType().Name}: {ex.Message}; mod state not recorded from here"));
        }
    }

    /// <summary>
    /// <c>SaveManager.Saved</c>: the game wrote the run save. Its mod state is kept for the next room entry's digest;
    /// the first save of a new run that has any is written as the run-start ModState (occasion 1), and every later save
    /// whose mod state differs from the built-up state as a change record (occasion 3).
    /// </summary>
    private void OnSaved() => ModStateGuarded("mod state after a save", () =>
    {
        if (_modState!.ReadSave() is not { } snapshot) return;
        _lastModState = snapshot;
        _savedSinceRoom = true;
        if (_modStateStarted)
        {
            // Before a resume's occasion 2 is written there is no built-up state; that record catches up.
            if (_pendingResumeModState == null) WriteModStateChanges(snapshot);
            return;
        }
        if (snapshot.IsEmpty && _declared is not { IsEmpty: false }) return;
        _modStateStarted = true;
        WriteModState(ModStateRecord.OccasionRunStart, snapshot);
    });

    /// <summary>
    /// Occasion 3: what changed from the built-up state to this save's mod state, when anything did and the recorder
    /// config's <c>mod_state_changes</c> is on.
    /// </summary>
    private void WriteModStateChanges(ModStateSnapshot snapshot)
    {
        if (!RecorderConfig.Current.ModStateChanges) return;
        if (_modStateChanges.Next(_anchor + 1, snapshot.Entries, snapshot.Omitted) is not { } record) return;
        NextAnchor();
        if (record.FirstOrDefault(kv => kv.Key == 6).Value is List<string> left)
            foreach (string l in left) ModEntry.Log($"Mod state: {l}; left out.");
        Emit(record);
    }

    /// <summary>Part C and the excluded mods (spgn-spec E13 3.2, key 4 and key 6), as this play session starts.</summary>
    private void ReadDeclaredState() => ModStateGuarded("declared mod config", () =>
    {
        _declared = _modState!.ReadDeclared();
        if (_declared.Config is { } config)
            ModEntry.Log($"Mod config of {string.Join(", ", config.Select(m => m.Key))} is recorded"
                         + (_declared.Scanned.Count > 0 ? $" (all BaseLib settings of {string.Join(", ", _declared.Scanned)})." : "."));
    });

    /// <summary>The resumed save's mod state, read when the session starts; written after the reload's room entry.</summary>
    private void ReadResumedModState()
    {
        _modStateStarted = true;
        ModStateGuarded("mod state of the resumed save", () =>
        {
            if (_modState!.ReadSave() is not { } snapshot) return;
            _lastModState = snapshot;
            _savedSinceRoom = true;
            if (!snapshot.IsEmpty || _declared is { IsEmpty: false }) _pendingResumeModState = snapshot;
            // No occasion 2: the changes build on the resumed save's (empty) mod state.
            else _modStateChanges.Reset(snapshot.Entries, snapshot.Omitted);
        });
    }

    private void WriteModState(int occasion, ModStateSnapshot snapshot)
    {
        var entries = snapshot.Entries;
        var omitted = new List<string>(snapshot.Omitted);
        TMap? config = null;
        List<string>? scanned = null;
        if (occasion is ModStateRecord.OccasionRunStart or ModStateRecord.OccasionResume)
        {
            // A modifier whose mod-owned props equal E10's (the preamble's run params key 8) is not stored twice.
            entries = entries.Where(e => !(TryModifierIndex(e.Pointer, out int i) && i < _e10ModifierProps.Count
                                           && ModStateRecord.SameAsE10(e, _e10ModifierProps[i]))).ToList();
            // Declared config and the excluded mods go in the run-start and resume records only.
            if (_declared is { } declared)
            {
                config = declared.Config;
                scanned = declared.Scanned;
                omitted.InsertRange(0, declared.Left);
            }
        }
        // The built-up state starts again here: the whole walked state, E10-skipped modifiers and capped values included,
        // as a reader rebuilds it (skipped modifiers as present with E10's values).
        _modStateChanges.Reset(snapshot.Entries, snapshot.Omitted);
        if (ModStateRecord.Build(_anchor + 1, occasion, entries, omitted, config, scanned: scanned) is not { } record) return;
        NextAnchor();
        foreach (string left in omitted) ModEntry.Log($"Mod state: {left}; left out.");
        Emit(record);
    }

    /// <summary>The index of a top-level modifier pointer, <c>/modifiers/&lt;i&gt;</c>.</summary>
    private static bool TryModifierIndex(string pointer, out int index)
    {
        index = -1;
        const string prefix = "/modifiers/";
        return pointer.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(pointer.AsSpan(prefix.Length), out index);
    }

    private void OnRoomExited() => WriteBoundary(BoundaryType.RoomExit, includeRng: false);

    private void OnActEntered() => WriteBoundary(BoundaryType.ActEnter, includeRng: true);

    private void OnCombatSetUp(CombatState combat)
    {
        _wonRng = null;
        WriteBoundary(BoundaryType.CombatStart, includeRng: true, combat?.Encounter?.Id.ToString());
    }

    /// <summary>The RNG counters of a won combat, taken before <c>CombatWon</c> is raised (<see cref="OnCombatWinning"/>).</summary>
    private RngSnapshot? _wonRng;

    private sealed record RngSnapshot(Dictionary<int, long> Run, Dictionary<ulong, IReadOnlyDictionary<int, long>> Players);

    /// <summary>
    /// A combat is won and <c>CombatWon</c> is about to be raised (<c>CombatManager.EndCombatInternal</c> calls
    /// <c>SaveManager.UpdateProgressAfterCombatWon</c> just before it). The combat end boundary is written later, at
    /// <c>CombatEnded</c>, but its RNG counters are taken here. The combat screen's <c>CombatWon</c> handler rolls the
    /// rewards (<c>NCombatUi.ShowRewards</c>) after a wait that is skipped under the Instant speed setting (so in every
    /// fast replay) and for a boss under Fast with no death animation: then the rewards were rolled before
    /// <c>CombatEnded</c>, and counters taken there depended on the speed setting (3-14 higher on the Rewards stream).
    /// Taken here, a combat end has the counters before the rewards at every speed. A lost combat raises no
    /// <c>CombatWon</c>: its counters are taken at <c>CombatEnded</c>, as before.
    /// </summary>
    internal void OnCombatWinning() => Guarded("combat won", () =>
        _wonRng = new RngSnapshot(GameFacts.RunRng(_state), GameFacts.PlayerRng(_state)));

    private void OnCombatEnded(CombatRoom _)
    {
        var rng = _wonRng;
        _wonRng = null;
        WriteBoundary(BoundaryType.CombatEnd, includeRng: true, rng: rng);
    }

    // Fires for both sides' turns.
    private void OnTurnStarted(CombatState _) => WriteBoundary(BoundaryType.TurnStart, includeRng: false);

    private void OnBeforeActionExecuted(GameAction action) => Guarded("action", () =>
    {
        // The executor also calls this when an action resumes after a player choice; record only the first start.
        if (action.State != GameActionState.WaitingForExecution) return;
        // It runs, so its ID is on the tape: a later cancellation (while it waits on a choice) is no action_cancelled.
        if (_onActionCancelled != null) action.BeforeCancelled -= _onActionCancelled;
        if (action.Id is { } id) _actionOwners[id] = action.OwnerId;
        if (!action.RecordableToReplay)
        {
            Emit(TapeRecords.Aux(NextAnchor(), AuxRecord.HookAction, action.OwnerId, gameActionId: action.Id,
                hookId: (action as GenericHookGameAction)?.HookId, actionType: action.ActionType.ToString()));
            return;
        }
        INetAction net = action.ToNetAction();
        var input = TakeRequest(action);
        long? enqueued = action.Id is { } aid && _enqueuedAt.Remove(aid, out long at) ? at : null;
        Emit(TapeRecords.Action(NextAnchor(), net.ToId(), action.OwnerId, Serialize(net), net.GetType().Name, action.Id),
            input, input == null ? enqueued : null);
    });

    /// <summary>The local player's request for this action, if it was theirs: the same object, or the oldest of its type.</summary>
    private TapeClock.Input? TakeRequest(GameAction action)
    {
        if (_requests.Count == 0 || action.OwnerId != GameFacts.LocalOwner(_state)) return null;
        int i = _requests.FindIndex(r => ReferenceEquals(r.Action, action));
        // On a client the action comes back from the host as a new object of the same type.
        if (i < 0) i = _requests.FindIndex(r => r.Type == action.GetType());
        if (i < 0) return null;
        var input = _requests[i].Input;
        _requests.RemoveAt(i);
        return input;
    }

    /// <summary>
    /// The local player asked for an action (a card play, potion, end of turn, map move, relic pick…). On a client the
    /// action reaches the queue only after the host's echo, so its input moment is taken here, not at the enqueue.
    /// </summary>
    public void OnActionRequested(GameAction action) => Guarded("action request", () =>
    {
        // A request held during the enemy turn is requested again at the player's turn; the first one is the input.
        if (_requests.Any(r => ReferenceEquals(r.Action, action))) return;
        if (_requests.Count >= 64) _requests.RemoveAt(0);
        _requests.Add((action, action.GetType(), _clock.TakeInput()));
    });

    private void OnActionEnqueued(GameAction action) => Guarded("action enqueued", () =>
    {
        if (action.Id is { } id) _enqueuedAt[id] = _clock.NowMs;
        // The game gives the action its ID before it decides whether to cancel it (ActionQueueSet
        // .EnqueueWithoutSynchronizing), and it cancels queued actions later too (combat end, end of turn, a choice that
        // cancels card plays). Such an action never runs, so only this records that its ID was used.
        _onActionCancelled ??= OnActionCancelled;
        action.BeforeCancelled += _onActionCancelled;
    });

    /// <summary>
    /// E18: an action the game enqueued, and so gave an ID, was cancelled before it ran. Its ID is in no other record,
    /// yet it moved the game's action ID counter, which every state checksum holds (<c>lastExecutedActionId</c>).
    /// </summary>
    private void OnActionCancelled(GameAction action) => Guarded("action cancelled", () =>
    {
        if (_onActionCancelled != null) action.BeforeCancelled -= _onActionCancelled;
        if (action.Id is not { } id) return;
        _enqueuedAt.Remove(id);
        Emit(TapeRecords.Aux(NextAnchor(), AuxRecord.ActionCancelled, action.OwnerId, data: action.GetType().Name,
            gameActionId: id, actionType: action.ActionType.ToString()));
    });

    /// <summary>
    /// An action finished. When it was the local player's or no player's (the game's own), the game is ready for the
    /// local player again. A teammate's action finishing does not count: it does not wait on the local player.
    /// </summary>
    private void OnAfterActionExecuted(GameAction action) => Guarded("action finished", () =>
    {
        ulong owner = action.OwnerId;
        if (owner == GameFacts.LocalOwner(_state) || !_state.Players.Any(p => p.NetId == owner)) _clock.MarkReady();
    });

    /// <summary>A screen opened or closed (E12): the game now waits on the local player.</summary>
    public void MarkReady() => Guarded("ready", () => _clock.MarkReady());

    /// <summary>An action paused for its owner's choice (E12): a ready moment when the owner is the local player.</summary>
    public void OnChoiceOffered(ulong owner) => Guarded("choice offered", () =>
    {
        if (owner == GameFacts.LocalOwner(_state)) _clock.MarkReady();
    });

    /// <summary>The game's pause flag changed (E12).</summary>
    public void OnPausedChanged(bool paused) => Guarded("pause", () => _clock.SetPaused(paused));

    private void OnFocusChanged(bool focused) => Guarded("focus", () => _clock.SetUnfocused(!focused));

    /// <summary>A game action resumed after a player choice, as in the game's own combat replay events.</summary>
    private void OnActionResumed(uint actionId) => Guarded("action resumed", () =>
    {
        ulong owner = _actionOwners.TryGetValue(actionId, out var o) ? o : GameFacts.LocalOwner(_state);
        Emit(TapeRecords.Aux(NextAnchor(), AuxRecord.ActionResumed, owner, gameActionId: actionId));
    });

    private void OnPlayerChoiceReceived(Player player, uint choiceId, NetPlayerChoiceResult result) => Guarded("choice", () =>
    {
        CoverModScreens(player.NetId);
        Emit(TapeRecords.Choice(NextAnchor(), choiceId, player.NetId, Serialize(result), (int)result.type,
            GameFacts.CurrentEventPage(_state)), LocalInput(player.NetId));
        if (player.NetId != GameFacts.LocalOwner(_state)) ObserveTeammateChoice(player.NetId, choiceId, result);
        else ObserveChoice(player.NetId, result);
    });

    private bool HasPendingReward(ulong owner) => _pendingCardRewards.ContainsKey(owner) || _pendingDeckRewards.ContainsKey(owner);

    /// <summary>
    /// A teammate's choice, matched to their pending reward by choice ID rather than by order (see
    /// <see cref="RecordRemoteRewardSelected"/>): the pending reward's own pick completes it; a choice with a later ID
    /// means the reward is no longer waiting (its screen was left), and the choice is kept for the reward that will take
    /// it. A pick that leaves the reward open (an alternative such as skip) moves it on to the next ID: if the same screen
    /// asks again, the reward reserves that one.
    /// </summary>
    private void ObserveTeammateChoice(ulong owner, uint choiceId, NetPlayerChoiceResult result)
    {
        if (_pendingChoiceIds.TryGetValue(owner, out uint expected) && HasPendingReward(owner))
        {
            if (choiceId == expected)
            {
                ObserveChoice(owner, result);
                if (HasPendingReward(owner)) _pendingChoiceIds[owner] = expected + 1;
                else _pendingChoiceIds.Remove(owner);
                return;
            }
            if (choiceId > expected)
            {
                _pendingCardRewards.Remove(owner);
                _pendingDeckRewards.Remove(owner);
                _pendingChoiceIds.Remove(owner);
            }
        }
        if (!HasPendingReward(owner)) _earlyChoices[(owner, choiceId)] = result;
        ObserveChoice(owner, result);
    }

    /// <summary>
    /// Uses a choice to complete the same player's pending card reward or card removal, and remembers deck picks.
    /// In co-op both players' choices arrive here, so all pending state is per player.
    /// </summary>
    private void ObserveChoice(ulong owner, NetPlayerChoiceResult result)
    {
        if (result.type == PlayerChoiceType.DeckCard)
        {
            var indices = DeckIndices(owner);
            indices.Clear();
            if (result.deckCards != null)
                foreach (var deckCard in result.deckCards) indices.Add((int)deckCard.DeckIndex);
            // Card removal and card upgrade rewards complete with the deck pick.
            if (_pendingDeckRewards.TryGetValue(owner, out var deckReward) && indices.Count > 0)
            {
                _pendingDeckRewards.Remove(owner);
                Emit(TapeRecords.RewardClaim(NextAnchor(), deckReward.RewardsSetIndex, DeckRewardType(deckReward), deckIndices: indices, owner: owner));
                indices.Clear();
            }
            return;
        }
        if (result.type != PlayerChoiceType.Index || !_pendingCardRewards.TryGetValue(owner, out var reward)) return;
        int index = result.indexes is { Count: > 0 } list ? list[0] : -1;
        if (CardRewardCards?.GetValue(reward) is not List<CardCreationResult> cards || index < 0 || index >= cards.Count) return;
        _pendingCardRewards.Remove(owner);
        if (cards[index]?.Card is { } card)
            Emit(TapeRecords.RewardClaim(NextAnchor(), reward.RewardsSetIndex, RewardType.Card, card.Id.ToString(), card.CurrentUpgradeLevel > 0, owner: owner));
    }

    private void OnRestSiteOptionChosen(RestSiteOption option, bool chosen, ulong playerId) => Guarded("rest option", () =>
    {
        if (option == null) return;
        if (chosen) WriteAux(AuxRecord.RestOption, playerId, option.OptionId, input: LocalInput(playerId));
        var indices = DeckIndices(playerId);
        Emit(TapeRecords.RestOption(NextAnchor(), option.OptionId ?? "", indices, chosen, playerId));
        indices.Clear();
    });

#if !STS2_0113_OR_LATER
    // v0.111's RelicsAwarded has no second argument.
    private void OnRelicsAwarded(List<RelicPickingResult> results) => Guarded("treasure relic", () =>
#else
    private void OnRelicsAwarded(List<RelicPickingResult> results, bool _) => Guarded("treasure relic", () =>
#endif
    {
        if (results == null) return;
        foreach (var r in results)
            WriteAux(AuxRecord.TreasureRelic, r.player?.NetId ?? GameFacts.LocalOwner(_state), r.relic?.Id.ToString() ?? "", r.type.ToString());
    });

    private void OnChecksumGenerated(NetChecksumData data, string context, NetFullCombatState fullState) => Guarded("checksum", () =>
    {
        string? base64 = null, text = null;
        if (fullState != null && RecorderConfig.Current.DumpCombatStates)
        {
            var writer = new PacketWriter();
            writer.Write(fullState);
            writer.ZeroByteRemainder();
            base64 = Convert.ToBase64String(writer.Buffer, 0, writer.BytePosition);
            text = fullState.ToString();
        }
        // Checksums describe the state after the last record, so they share its anchor.
        Emit(TapeRecords.Checksum(_anchor, data.id, data.checksum, context ?? "", base64, text));
    });

    // ------------------------------------------------------------------ Harmony hooks (see Patches.cs)

    public void RecordEventOption(EventSynchronizer sync, int index) => Guarded("event option", () =>
    {
        string? eventId = null, option = null;
        ulong owner = GameFacts.LocalOwner(_state);
        var ev = sync.GetLocalEvent();
        if (ev != null)
        {
            eventId = ev.Id.ToString();
            if (ev.Owner != null) owner = ev.Owner.NetId;
            if (index >= 0 && index < ev.CurrentOptions.Count && ev.CurrentOptions[index] is { } opt)
            {
                option = opt.TextKey ?? "";
                if (opt.Relic != null) option += "|" + opt.Relic.Id;
                if (option.Length == 0) option = null;
            }
        }
        WriteAux(AuxRecord.EventOption, owner, eventId, option, index, input: LocalInput(owner));
    });

    public void RecordCardSelect(IReadOnlyList<CardModel> offer, Player? player, CardModel? chosen) => Guarded("card select", () =>
    {
        if (offer.Count == 0) return;
        int chosenIndex = -1;
        var names = new List<string>(offer.Count);
        for (int i = 0; i < offer.Count; i++)
        {
            var card = offer[i];
            if (card == null) { names.Add("?"); continue; }
            names.Add(card.CurrentUpgradeLevel > 0 ? $"{card.Id}+{card.CurrentUpgradeLevel}" : card.Id.ToString());
            if (ReferenceEquals(card, chosen)) chosenIndex = i;
        }
        if (chosenIndex < 0 && chosen != null)
            chosenIndex = offer.ToList().FindIndex(c => c != null && c.Id == chosen.Id);
        WriteAux(AuxRecord.CardSelect, player?.NetId ?? GameFacts.LocalOwner(_state), chosen?.Id.ToString(), string.Join(",", names), chosenIndex);
    });

    public void RecordRewardModel(string? modelId, string kind, bool obtained) => Guarded("reward", () =>
        WriteAux(obtained ? AuxRecord.RewardObtained : AuxRecord.RewardSkipped, GameFacts.LocalOwner(_state),
            string.IsNullOrEmpty(modelId) ? null : modelId, kind));

    /// <summary>
    /// A reward a teammate selected, applied locally from their <c>RewardSelectedMessage</c>. The local player's
    /// selections are recorded from <c>SelectLocalReward</c> and ignored here.
    /// </summary>
    /// <remarks>
    /// The teammate's pick for a card, removal or upgrade reward is a player choice. It can reach this machine before
    /// the selection itself: <c>RunLocationTargetedMessageBuffer</c> holds a <c>RewardSelectedMessage</c> until this
    /// player reaches the teammate's location, while <c>PlayerChoiceMessage</c>s are handled at once (and a replay
    /// feeds them in its own order). The game keeps such a choice by ID (<c>PlayerChoiceSynchronizer</c>) and the reward
    /// takes it when it reserves that player's next choice ID (each pass of a card reward's screen reserves a new one).
    /// So the reward waits for the player's next choice ID as it is now, before the reward reserves it, and is completed
    /// at once from a choice already held under that ID (<see cref="ObserveTeammateChoice"/>).
    /// </remarks>
    public void RecordRemoteRewardSelected(Reward reward)
    {
        if (OwnerOf(reward) is not { } owner || owner == GameFacts.LocalOwner(_state)) return;
        RecordRewardSelected(reward);
        Guarded("teammate reward choice", () =>
        {
            if (!HasPendingReward(owner)) return;
            int slot = _state.GetPlayerSlotIndex(owner);
            var ids = _choices?.ChoiceIds;
            uint next = ids != null && slot >= 0 && slot < ids.Count ? ids[slot] : 0u;
            _pendingChoiceIds[owner] = next;
            foreach (var key in _earlyChoices.Keys.Where(k => k.Owner == owner && k.ChoiceId < next).ToList()) _earlyChoices.Remove(key);
            if (_earlyChoices.Remove((owner, next), out var early)) ObserveTeammateChoice(owner, next, early);
        });
    }

    public void RecordRewardSelected(Reward reward) => Guarded("reward claim", () =>
    {
        ulong owner = RewardOwner(reward);
        _pendingCardRewards.Remove(owner);
        _pendingDeckRewards.Remove(owner);
        // Claiming a card, removal or upgrade reward opens a screen; its pick (a Choice record) carries that decision's
        // think time, and the screen opening is the next ready moment.
        var input = LocalInput(owner);
        switch (reward)
        {
            case GoldReward gold:
                Emit(TapeRecords.RewardClaim(NextAnchor(), gold.RewardsSetIndex, RewardType.Gold, gold: gold.Amount, owner: owner), input);
                break;
            case RelicReward relic when relic.Relic != null:
                Emit(TapeRecords.RewardClaim(NextAnchor(), relic.RewardsSetIndex, RewardType.Relic, relic.Relic.Id.ToString(), owner: owner), input);
                break;
            case PotionReward potion when potion.Potion != null:
                Emit(TapeRecords.RewardClaim(NextAnchor(), potion.RewardsSetIndex, RewardType.Potion, potion.Potion.Id.ToString(), owner: owner), input);
                break;
            case SpecialCardReward special:
                var card = special.ToSerializable().SpecialCard;
                if (card?.Id != null)
                    Emit(TapeRecords.RewardClaim(NextAnchor(), special.RewardsSetIndex, RewardType.SpecialCard, card.Id.ToString(), card.CurrentUpgradeLevel > 0, owner: owner), input);
                break;
            case CardRemovalReward removal:
                // Written once the deck pick arrives as a choice.
                _pendingDeckRewards[owner] = removal;
                break;
#if STS2_0113_OR_LATER
            case CardUpgradeReward upgrade:
                // v0.113: also completes with a deck pick.
                _pendingDeckRewards[owner] = upgrade;
                break;
#endif
            case CardReward cards:
                // Written once the pick arrives as an index choice.
                _pendingCardRewards[owner] = cards;
                break;
        }
    });

    public void RecordRewardSkipped(Reward reward) => Guarded("reward skip", () =>
    {
        // Overrides of OnSkipped may call the base method; record each reward once.
        if (!_skippedRewards.Add(reward)) return;
        // Teammates' skipped rewards arrive here too (RewardSetSkippedMessage), so the owner is the reward's player.
        ulong owner = RewardOwner(reward);
        if (_pendingCardRewards.TryGetValue(owner, out var pendingCards) && ReferenceEquals(reward, pendingCards)) _pendingCardRewards.Remove(owner);
        if (_pendingDeckRewards.TryGetValue(owner, out var pendingDeck) && ReferenceEquals(reward, pendingDeck)) _pendingDeckRewards.Remove(owner);
        RewardType? type = reward switch
        {
            GoldReward => RewardType.Gold,
            RelicReward => RewardType.Relic,
            PotionReward => RewardType.Potion,
            SpecialCardReward => RewardType.SpecialCard,
            CardRemovalReward => RewardType.RemoveCard,
#if STS2_0113_OR_LATER
            CardUpgradeReward => TapeRecords.CardUpgradeRewardType,
#endif
            CardReward => RewardType.Card,
            _ => null,
        };
        if (type is { } t) Emit(TapeRecords.RewardClaim(NextAnchor(), reward.RewardsSetIndex, t, skipped: true, owner: owner), LocalInput(owner));
    });

    private static RewardType DeckRewardType(Reward reward) =>
#if STS2_0113_OR_LATER
        reward is CardUpgradeReward ? TapeRecords.CardUpgradeRewardType :
#endif
        RewardType.RemoveCard;

    /// <summary>Before a purchase: remembers which slot is being bought, while the entry still shows it.</summary>
    public void RecordShopAttempt(MerchantEntry entry, MerchantInventory? inventory, bool ignoreCost) => Guarded("shop attempt", () =>
    {
        // Teammates' purchases run here too (MerchantEntryPurchasedMessage), on their own entries and inventory.
        ulong owner = EntryOwner(entry);
        if (inventory == null && _state.CurrentRoom is MerchantRoom room)
        {
#if !STS2_0113_OR_LATER
            try { inventory = room.Inventories.FirstOrDefault(i => i.Player?.NetId == owner) ?? room.GetLocalInventory(); }
#else
            try
            {
                var merchant = RunManager.Instance.MerchantSynchronizer;
                inventory = _state.Players.FirstOrDefault(p => p.NetId == owner) is { } buyer
                    ? merchant.GetInventoryFor(buyer)
                    : merchant.GetLocalInventory();
            }
#endif
            catch { inventory = null; }
        }
        ShopEntryKind kind;
        string? model = null;
        bool? upgraded = null;
        switch (entry)
        {
            case MerchantRelicEntry relic: kind = ShopEntryKind.Relic; model = relic.Model?.Id.ToString(); break;
            case MerchantPotionEntry potion: kind = ShopEntryKind.Potion; model = potion.Model?.Id.ToString(); break;
            case MerchantCardRemovalEntry: kind = ShopEntryKind.CardRemoval; break;
            case MerchantCardEntry card:
                kind = ShopEntryKind.CharacterCard;
                if (card.CreationResult?.Card is { } c)
                {
                    model = c.Id.ToString();
                    upgraded = c.CurrentUpgradeLevel > 0;
                }
                break;
            default:
                _pendingShops.Remove(owner);
                return;
        }
        int slot = 0;
        if (inventory != null)
        {
            int i;
            if ((i = IndexOf(inventory.CharacterCardEntries, entry)) >= 0) { kind = ShopEntryKind.CharacterCard; slot = i; }
            else if ((i = IndexOf(inventory.ColorlessCardEntries, entry)) >= 0) { kind = ShopEntryKind.ColorlessCard; slot = i; }
            else if ((i = IndexOf(inventory.RelicEntries, entry)) >= 0) { kind = ShopEntryKind.Relic; slot = i; }
            else if ((i = IndexOf(inventory.PotionEntries, entry)) >= 0) { kind = ShopEntryKind.Potion; slot = i; }
        }
        _pendingShops[owner] = new PendingShopBuy(entry, kind, slot, model, ignoreCost ? 0 : entry.Cost, upgraded, LocalInput(owner));
    });

    private static int IndexOf<T>(IReadOnlyList<T>? list, MerchantEntry entry) where T : MerchantEntry
    {
        if (list == null) return -1;
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], entry)) return i;
        return -1;
    }

    /// <summary>After a purchase succeeded: the aux summary and the ShopBuy record.</summary>
    public void RecordShopPurchase(MerchantEntry entry) => Guarded("shop purchase", () =>
    {
        ulong owner = EntryOwner(entry);
        var pending = _pendingShops.TryGetValue(owner, out var p) && ReferenceEquals(p.Entry, entry) ? p : null;
        _pendingShops.Remove(owner);
        string kindName = entry switch
        {
            MerchantRelicEntry => "relic",
            MerchantPotionEntry => "potion",
            MerchantCardRemovalEntry => "card_removal",
            MerchantCardEntry => "card",
            _ => entry.GetType().Name,
        };
        WriteAux(AuxRecord.ShopPurchase, owner, pending?.Model, kindName, gold: pending?.Price ?? entry.Cost);
        if (pending == null) return;
        if (pending.Kind == ShopEntryKind.CardRemoval)
        {
            var indices = DeckIndices(owner);
            if (indices.Count == 0) return;
            Emit(TapeRecords.ShopBuy(NextAnchor(), pending.Kind, pending.Slot, null, pending.Price, null, indices, owner), pending.Input);
            indices.Clear();
            return;
        }
        if (pending.Model == null) return;
        Emit(TapeRecords.ShopBuy(NextAnchor(), pending.Kind, pending.Slot, pending.Model, pending.Price, pending.Upgraded, null, owner), pending.Input);
    });

    /// <summary>Cards removed from the deck at a rest site (deck indices for the rest-option record).</summary>
    public void RecordDeckRemoval(IReadOnlyList<CardModel> cards) => Guarded("deck removal", () =>
    {
        if (_state.CurrentRoom is not RestSiteRoom) return;
        foreach (var card in cards)
        {
            var pile = card?.Pile?.Cards;
            if (pile == null) continue;
            ulong owner;
            try { owner = card!.Owner?.NetId ?? GameFacts.LocalOwner(_state); }
            catch { owner = GameFacts.LocalOwner(_state); }
            for (int i = 0; i < pile.Count; i++)
                if (ReferenceEquals(pile[i], card)) { DeckIndices(owner).Add(i); break; }
        }
    });

    /// <summary>
    /// Message types that pass through the run-location buffer but are not recorded: cosmetic messages (hover
    /// highlights, in the game's <c>Messages.Game.Flavor</c> namespace) and the combat action-queue messages, whose
    /// effect is already recorded as Action, aux <c>hook_action</c>, <c>action_resumed</c> and Choice records.
    /// </summary>
    internal static readonly IReadOnlySet<string> SkippedMessageTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "RequestEnqueueActionMessage",
        "ActionEnqueuedMessage",
        "RequestEnqueueHookActionMessage",
        "HookActionEnqueuedMessage",
        "RequestResumeActionAfterPlayerChoiceMessage",
        "ResumeActionAfterPlayerChoiceMessage",
    };

    internal static bool IsRecordedMessage(Type type) =>
        !SkippedMessageTypes.Contains(type.Name) && type.Namespace?.EndsWith(".Flavor", StringComparison.Ordinal) != true;

    /// <summary>
    /// A message from another player as the game hands it to its handlers. The game never routes the local
    /// player's own messages here (the host sends to peers only and rebroadcasts a client's message to the other
    /// clients, not back to the sender), so every record is a teammate's. <paramref name="deferred"/> is true when
    /// the game held the message until this player reached the message's location.
    /// </summary>
    public void RecordNetMessage(INetMessage message, ulong senderId, bool deferred) => Guarded("net message", () =>
    {
        var type = message.GetType();
        if (!IsRecordedMessage(type)) return;
        Emit(TapeRecords.NetMessage(NextAnchor(), senderId, type.Name, Serialize(message), message.ToId(), deferred));
    });

    /// <summary>
    /// E1 key 7: a teammate's message of a type a mod declares, as the game's message bus hands it to its handlers
    /// (<see cref="ModNetMessagePatch"/> decides which).
    /// </summary>
    public void RecordModNetMessage(INetMessage message, ulong senderId) => Guarded("mod net message", () =>
    {
        var type = message.GetType();
        Emit(TapeRecords.NetMessage(NextAnchor(), senderId, type.Name, Serialize(message), message.ToId(), deferred: false,
            mod: ModNetMessages.OwnerOf(type)));
    });

    private sealed record HeldMessage(ulong Sender, string TypeName, byte[] Payload, int TypeId, string Mod);
    private static readonly List<HeldMessage> HeldBeforeRun = new();

    /// <summary>
    /// E1 key 8: a mod's message the bus released inside <c>RunManager.Launch</c>, before <c>RunStarted</c> starts the
    /// recording. Serialized now; the next session writes it right after its start records.
    /// </summary>
    public static void HoldBeforeRun(INetMessage message, ulong senderId)
    {
        var type = message.GetType();
        var writer = new PacketWriter();
        message.Serialize(writer);
        var payload = writer.Buffer.AsSpan(0, writer.BytePosition).ToArray();
        lock (HeldBeforeRun) HeldBeforeRun.Add(new HeldMessage(senderId, type.Name, payload, message.ToId(), ModNetMessages.OwnerOf(type)));
    }

    public static void ClearHeldBeforeRun()
    {
        lock (HeldBeforeRun) HeldBeforeRun.Clear();
    }

    private void WriteHeldBeforeRun()
    {
        List<HeldMessage> held;
        lock (HeldBeforeRun) { held = HeldBeforeRun.ToList(); HeldBeforeRun.Clear(); }
        foreach (var m in held)
            Guarded("mod net message", () => Emit(TapeRecords.NetMessage(NextAnchor(), m.Sender, m.TypeName, m.Payload, m.TypeId,
                deferred: false, mod: m.Mod, beforeRun: true)));
    }

    /// <summary>
    /// A dev console command as the game runs it (E14), before its effects. <paramref name="gameActionId"/> is set when
    /// a co-op <c>ConsoleCmdGameAction</c> runs it; that action has its own action record.
    /// </summary>
    public void RecordConsoleCommand(string command, IReadOnlyList<string> args, ulong? issuer, uint? gameActionId,
        bool? networked, bool? debugOnly) => Guarded("console command", () =>
        Emit(TapeRecords.ConsoleCommand(NextAnchor(), command, args, issuer, gameActionId, networked, debugOnly)));

    /// <summary>
    /// The game's answer to the console command recorded last (E14 part B), when <c>DevConsole.ProcessCommand</c> returned
    /// or threw: <paramref name="success"/> is null when it threw.
    /// </summary>
    public void RecordConsoleResult(bool? success, string? message, ulong? encounterSeed, string? threw) =>
        Guarded("console result", () => Emit(TapeRecords.ConsoleResult(NextAnchor(), success, message, encounterSeed, threw)));

    /// <summary>
    /// A card the game plays by itself from a blocking choice (auto-play). It is written as the play-card action the
    /// player would have sent, followed by a PlayResolved record once the play finishes.
    /// </summary>
    public void RecordAutoPlay(PlayerChoiceContext context, CardModel card, Creature? target, AutoPlayType type) => Guarded("auto-play", () =>
    {
        if (!IsRecordedAutoPlay(context, card, type) || card.Pile is not { IsCombatPile: true }) return;
        var net = new NetPlayCardAction
        {
            card = NetCombatCard.FromModel(card),
            modelId = card.Id,
            targetId = target?.CombatId,
        };
        Emit(TapeRecords.Action(NextAnchor(), ((INetAction)net).ToId(), GameFacts.LocalOwner(_state), Serialize(net), net.GetType().Name));
    });

    public void RecordAutoPlayResolved(PlayerChoiceContext context, CardModel card, AutoPlayType type) => Guarded("auto-play resolved", () =>
    {
        if (!IsRecordedAutoPlay(context, card, type)) return;
        int index = -1;
        try
        {
            if (card.Pile is { IsCombatPile: true }) index = (int)NetCombatCard.FromModel(card).CombatCardIndex;
        }
        catch { /* the card may have left combat piles */ }
        Emit(TapeRecords.PlayResolved(NextAnchor(), index, card.Id.Entry ?? ""));
    });

    private static bool IsRecordedAutoPlay(PlayerChoiceContext context, CardModel? card, AutoPlayType type) =>
        type == AutoPlayType.Default && context is BlockingPlayerChoiceContext && card != null && card.IsMutable;

    /// <summary>
    /// The Crystal Sphere board once it is generated: <c>Type[detail]@x,y+WxH</c> per item, separated by <c>;</c>.
    /// Detail is the card or potion rarity, or <c>big</c>/<c>small</c> for gold. Data2 is <c>incomplete</c> when the
    /// game could not place every item; the index is the number of divinations available.
    /// </summary>
    public void RecordCrystalSphereBoard(CrystalSphereMinigame game) => Guarded("crystal sphere board", () =>
    {
        var items = game.Items.Select(item =>
        {
            var s = item.ToSerializable();
            string detail = s.type switch
            {
                CrystalSphereItemType.CardReward => $"[{s.cardRarity}]",
                CrystalSphereItemType.Potion => $"[{s.potionRarity}]",
                CrystalSphereItemType.Gold => s.isBigGold ? "[big]" : "[small]",
                _ => "",
            };
            return $"{s.type}{detail}@{item.Position.X},{item.Position.Y}+{item.Size.X}x{item.Size.Y}";
        });
        WriteAux(AuxRecord.CrystalSphereBoard, GameFacts.LocalOwner(_state), string.Join(";", items),
            game.PlacedAllItems ? null : "incomplete", game.DivinationCount);
    });

    /// <summary>A Crystal Sphere cell click: <c>x,y</c>, the tool in use, and the divinations left after it.</summary>
    public void RecordCrystalSphereClick(CrystalSphereMinigame game, CrystalSphereCell cell) => Guarded("crystal sphere click", () =>
        WriteAux(AuxRecord.CrystalSphereClick, GameFacts.LocalOwner(_state), $"{cell.X},{cell.Y}",
            game.CrystalSphereTool.ToString(), game.DivinationCount - 1, input: _clock.TakeInput()));
}
