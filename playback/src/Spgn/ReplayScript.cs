namespace Spgn;

/// <summary>What the replayer does with a record.</summary>
public enum StepRole
{
    /// <summary>A player input the replayer must perform, such as playing a card or picking an event option.</summary>
    Input,
    /// <summary>A player choice result handed to whatever the game is waiting on (card selection, card reward).</summary>
    Choice,
    /// <summary>Something the game does by itself after an input; the replayer waits for it and checks it.</summary>
    Expected,
    /// <summary>Recorded ground truth (boundary or checksum) to compare against the game's state.</summary>
    Checkpoint,
    /// <summary>Metadata with nothing to do, such as the ID table or a duplicate summary of an input.</summary>
    Info,
    /// <summary>
    /// Recorded in a room the player then left by save and exit. The game restarts the room from its entry save on
    /// resume, so these records were undone in the real run and the replayer skips them.
    /// </summary>
    Discarded,
    /// <summary>Boundaries the game re-emits while resuming a saved run; the replayed run never left the room.</summary>
    ResumeEcho,
}

public sealed record ReplayStep(int Number, TapeRecord Record, StepRole Role)
{
    /// <summary>True when the step counts as "one recorded action or decision" for stepping.</summary>
    public bool IsDecision => Role is StepRole.Input or StepRole.Choice;
}

/// <summary>
/// Turns a tape's records into an ordered replay script. Classification is by record kind and, for actions,
/// by net action type name: types the game enqueues on its own after an input are <see cref="StepRole.Expected"/>.
/// </summary>
public sealed class ReplayScript
{
    /// <summary>Actions the game issues by itself: the move after a map vote, the enemy-turn handshake.</summary>
    public static readonly IReadOnlySet<string> DerivedActionTypes = new HashSet<string>
    {
        "NetMoveToMapCoordAction",
        "NetReadyToBeginEnemyTurnAction",
    };

    /// <summary>
    /// Aux records that repeat what another record already drives: the treasure pick is the
    /// <c>NetPickRelicAction</c>, a shop purchase is the following ShopBuy record, a card select repeats a choice,
    /// and reward aux records repeat RewardClaim records.
    /// </summary>
    public static readonly IReadOnlySet<string> InfoAuxTypes = new HashSet<string>
    {
        AuxRecord.TreasureRelic,
        AuxRecord.ShopPurchase,
        AuxRecord.CardSelect,
        AuxRecord.RewardObtained,
        AuxRecord.RewardSkipped,
        // spgn-recorder extension: the resume follows from the choice record before it.
        AuxRecord.ActionResumed,
        // Cairn E18: the replay skips the cancelled action's ID itself (CairnPlayback.CancelledActionIds).
        AuxRecord.ActionCancelled,
    };

    private ReplayScript(ReplaySource source, SpgnTape? tape, List<ReplayStep> steps, ulong? viewPlayerId = null)
    {
        Source = source;
        Tape = tape;
        Steps = steps;
        DecisionCount = steps.Count(s => s.IsDecision);
        PlayerIds = tape?.PlayerIds ?? Array.Empty<ulong>();
        RecordingPlayerId = tape?.LocalPlayerId;
        LocalPlayerId = viewPlayerId ?? RecordingPlayerId;
    }

    /// <summary>The run's players by net ID, in slot order (empty for formats that do not list them).</summary>
    public IReadOnlyList<ulong> PlayerIds { get; }

    /// <summary>The player whose machine recorded the tape, when known.</summary>
    public ulong? RecordingPlayerId { get; }

    /// <summary>
    /// The replay's local player, whose view it shows and whom it drives through the game's screens: the recording
    /// player unless the script was built to view the run as another player.
    /// </summary>
    public ulong? LocalPlayerId { get; }

    /// <summary>True when the replay shows the run from a player other than the one who recorded it.</summary>
    public bool ViewsAnotherPlayer => IsCoop && LocalPlayerId != RecordingPlayerId;

    /// <summary>
    /// A co-op tape replayed with every player's inputs (docs/COOP-PLAN.md): teammates' records are inputs of their
    /// owner instead of information.
    /// </summary>
    public bool IsCoop => PlayerIds.Count > 1 && LocalPlayerId != null;

    /// <summary>True when the record belongs to a teammate of the replay's local player on a co-op script.</summary>
    public bool IsTeammates(TapeRecord record) => IsCoop && OwnerOf(record) is { } o && o != LocalPlayerId;

    /// <summary>True when the record belongs to the recording player and the replay views another player.</summary>
    public bool IsRecordingPlayersAsTeammate(TapeRecord record) => ViewsAnotherPlayer && OwnerOf(record) == RecordingPlayerId;

    /// <summary>A player's slot (0 = host) for labels. Never print net IDs: on Steam runs they are Steam IDs.</summary>
    public int SlotOf(ulong netId)
    {
        for (int i = 0; i < PlayerIds.Count; i++) if (PlayerIds[i] == netId) return i;
        return -1;
    }

    /// <summary>
    /// The player a record belongs to: actions, choices and aux records by key 3, reward claims, purchases and rest
    /// options by their Cairn owner keys (E2), a teammate's message by its sender. Null for records with no player.
    /// </summary>
    public static ulong? OwnerOf(TapeRecord record) => record switch
    {
        ActionRecord a => a.Owner,
        ChoiceRecord c => c.Owner,
        AuxRecord x => x.Owner,
        RewardClaimRecord rc => rc.Owner,
        ShopBuyRecord sb => sb.Owner,
        RestOptionRecord ro => ro.Owner,
        NetMessageRecord m => m.Sender,
        ModChoiceRecord mc => mc.Owner,
        _ => null,
    };

    /// <summary>The recorded run, whatever format it came from.</summary>
    public ReplaySource Source { get; }

    /// <summary>The .spgn tape, or null when the script was built from another format.</summary>
    public SpgnTape? Tape { get; }

    public IReadOnlyList<ReplayStep> Steps { get; }

    public int DecisionCount { get; private init; }

    /// <summary>
    /// The record a replay started from a save begins at (<see cref="StartingAt"/>), or null when it starts with the
    /// run.
    /// </summary>
    public int? StartRecord { get; private init; }

    /// <summary>
    /// This script for a replay that starts from a save at tape record <paramref name="record"/> (see
    /// <see cref="StartPoint"/>): every step before it becomes <see cref="StepRole.Discarded"/>, as the records a
    /// save-and-quit undid are, and the rest keep their roles. Decision numbers stay the whole tape's. The record must
    /// begin a room: no player input or choice may come before the room's entry boundary. Or it comes right after a
    /// fight's end (<see cref="AfterFightEnd"/>): a save with the room finished, which a load puts back on the fight's
    /// reward screen.
    /// </summary>
    /// <summary>True when the tape's record before <paramref name="record"/> is a fight's CombatEnd boundary.</summary>
    public bool AfterFightEnd(int record)
    {
        if (Tape == null) return false;
        var records = Tape.Records;
        for (int i = 1; i < records.Count; i++)
            if (records[i].Index == record) return records[i - 1] is BoundaryRecord { Type: BoundaryType.CombatEnd };
        return false;
    }

    public ReplayScript StartingAt(int record)
    {
        if (Tape == null) throw new InvalidOperationException("Only a tape can start from a save.");
        if (!Steps.Any(s => s.Record.Index == record)) throw new ArgumentOutOfRangeException(nameof(record), $"No record #{record} on the tape.");
        foreach (var s in Steps.Where(s => !AfterFightEnd(record) && s.Record.Index >= record && s.Role is not (StepRole.Discarded or StepRole.ResumeEcho)).OrderBy(s => s.Record.Index))
        {
            if (s.Record is BoundaryRecord { Type: BoundaryType.RoomEnter }) break;
            if (s.IsDecision)
                throw new ArgumentException($"Record #{record} does not begin a room: {s.Record} comes before the room's entry.", nameof(record));
        }
        var steps = Steps.Select(s => s.Record.Index < record && s.Role != StepRole.Discarded ? s with { Role = StepRole.Discarded } : s).ToList();
        // A load enters the saved room through RunManager.LoadIntoLatestMapCoord and never runs EnterAct, so an act
        // entry recorded between the start and the room's first decision does not come again. In Blitz, EnterAct moves
        // to the act's first point (its Ancient) itself and records ActEnter after that room's entry (v0.114.0).
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s.Record.Index < record || s.Role is StepRole.Discarded or StepRole.ResumeEcho) continue;
            if (s.IsDecision) break;
            if (s.Record is BoundaryRecord { Type: BoundaryType.ActEnter }) steps[i] = s with { Role = StepRole.Discarded };
        }
        return new ReplayScript(Source, Tape, steps, LocalPlayerId)
        {
            ResumePoint = ResumePoint,
            DecisionCount = DecisionCount,
            StartRecord = record,
        };
    }

    /// <summary>
    /// On an in-progress tape, the room-entry boundary the run would resume from: the replay ends there. Null on
    /// finished tapes and on in-progress tapes without a resume anchor (none before the first room entry).
    /// </summary>
    public TapeRecord? ResumePoint { get; private init; }

    /// <summary>
    /// An in-progress tape (spgn-recorder extension, result 3) ends where the run is now, which can be past its save
    /// point. Resuming would restart the room from the resume anchor (integrity key 8), so the records after the last
    /// RoomEnter boundary with that anchor are discarded, as before a session record. Anchors are not unique on a tape
    /// (checksums, actions and claims share their room entry's anchor), hence the RoomEnter match. Returns that
    /// boundary's index, or -1. Logic from spgn-recorder c617d78, ported by hand.
    /// </summary>
    public static int MarkInProgressTail(SpgnTape tape, StepRole[] roles)
    {
        if (tape.Header.Result != TapeResult.InProgress || tape.Header.ResumeAnchor is not { } anchor) return -1;
        int resume = -1;
        for (int i = tape.Records.Count - 1; i >= 0; i--)
            if (tape.Records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter } b && b.Anchor == anchor) { resume = i; break; }
        if (resume < 0) return -1;
        for (int i = resume + 1; i < roles.Length; i++)
            roles[i] = StepRole.Discarded;
        return resume;
    }

    /// <param name="viewPlayerId">Co-op only: the player whose view the replay shows (default: the recording player).</param>
    public static ReplayScript Build(SpgnTape tape, ulong? viewPlayerId = null)
    {
        var roles = tape.Records.Select(Classify).ToArray();
        // A co-op tape replays every player's inputs.
        ulong? recording = tape.PlayerIds.Count > 1 ? tape.LocalPlayerId : null;
        if (viewPlayerId is { } v && (recording == null || !tape.PlayerIds.Contains(v)))
            throw new ArgumentException("The view can be chosen only among the players of a co-op tape that says who recorded it.", nameof(viewPlayerId));
        ulong? local = recording == null ? null : viewPlayerId ?? recording;
        if (local is { } me)
            for (int i = 0; i < roles.Length; i++)
                roles[i] = ClassifyCoop(tape.Records[i], roles[i], me, recording!.Value);
        MarkSaveAndResume(tape.Records, roles);
        int resume = MarkInProgressTail(tape, roles);
        MarkLordsParasolPurchases(tape.Records, roles, local);
        // The recording player's Lord's Parasol purchases are the game's too when another player is viewed.
        if (local != recording) MarkLordsParasolPurchases(tape.Records, roles, recording);
        var order = MovePurchasesBeforeTheirEffects(tape.Records, roles, local);
        var steps = new List<ReplayStep>(tape.Records.Count);
        int decision = 0;
        foreach (int i in order)
        {
            int number = roles[i] is StepRole.Input or StepRole.Choice ? ++decision : decision;
            steps.Add(new ReplayStep(number, tape.Records[i], roles[i]));
        }
        return new ReplayScript(ReplaySource.FromTape(tape), tape, steps, local) { ResumePoint = resume >= 0 ? tape.Records[resume] : null };
    }

    /// <summary>A Blitz merchant purchase (v0.113): an aux shop_purchase naming the entry type, with no ShopBuy record.</summary>
    public static bool IsBlitzPurchase(TapeRecord record) =>
        BlitzEntryType(record) != null;

    /// <summary>The Blitz merchant entry type a shop_purchase aux record names, or null.</summary>
    public static string? BlitzEntryType(TapeRecord record) =>
        record is AuxRecord { AuxType: AuxRecord.ShopPurchase } aux
            ? new[] { aux.DataText, aux.Data2Text }.FirstOrDefault(t => t?.StartsWith("BlitzMerchant", StringComparison.Ordinal) == true)
            : null;

    /// <summary>
    /// A Blitz purchase is written when it completes, after the card reward pick, relic claims or deck selection it
    /// led to (seen on 5N4GN1NF8L8Y). The replayer has to buy first, so each purchase moves in front of the reward
    /// claims, choices and checksums recorded just before it, back to the previous purchase or other input.
    /// </summary>
    public static List<int> MovePurchasesBeforeTheirEffects(IReadOnlyList<TapeRecord> records, StepRole[] roles, ulong? local = null)
    {
        var order = Enumerable.Range(0, records.Count).ToList();
        var previous = new Dictionary<ulong, int>();
        // On a co-op tape only purchases the replay drives are moved: the viewed player's, and the recording player's
        // when another player is viewed (sent as their message). A teammate's purchase arrives as their own message
        // in recorded order. Only the buyer's own records are its effects.
        bool Driven(int i) => local == null || OwnerOf(records[i]) is not { } o || o == local || roles[i] == StepRole.Input;
        for (int p = 0; p < order.Count; p++)
        {
            int original = order[p];
            if (!IsBlitzPurchase(records[original]) || !Driven(original)) continue;
            ulong buyer = OwnerOf(records[original]) ?? 0;
            bool Same(TapeRecord r) => local == null || OwnerOf(r) is not { } o || o == buyer;
            // Only the records written after the buyer's previous purchase can belong to this one.
            int last = previous.GetValueOrDefault(buyer, -1);
            int start = p;
            while (start > 0 && order[start - 1] > last && IsPurchaseEffect(records[order[start - 1]]) && Same(records[order[start - 1]])) start--;
            previous[buyer] = original;
            if (start == p) continue;
            order.RemoveAt(p);
            order.Insert(start, original);
        }
        return order;
    }

    private static bool IsPurchaseEffect(TapeRecord r) => r switch
    {
        RewardClaimRecord or ChoiceRecord or ChecksumRecord or RestOptionRecord => true,
        // A potion discarded to make room for the potions a purchase offers, between their claims (EJQXA03K2YT8 #1183).
        ActionRecord { TypeName: "NetDiscardPotionGameAction" } => true,
        // On a joiner's tape the host's reward picks and the purchase itself are the host's messages (UKZK8EKNGQ67).
        NetMessageRecord { TypeName: "RewardSelectedMessage" or "RewardSetSkippedMessage" or "MerchantEntryPurchasedMessage" } => true,
        AuxRecord { AuxType: AuxRecord.CardSelect or AuxRecord.RewardObtained or AuxRecord.RewardSkipped or AuxRecord.HookAction } => true,
        _ => false,
    };

    /// <summary>Builds a script from records and roles produced by another importer (Spire Codex).</summary>
    public static ReplayScript FromRecords(ReplaySource source, IReadOnlyList<TapeRecord> records, IReadOnlyList<StepRole> roles)
    {
        var steps = new List<ReplayStep>(records.Count);
        int decision = 0;
        for (int i = 0; i < records.Count; i++)
        {
            int number = roles[i] is StepRole.Input or StepRole.Choice ? ++decision : decision;
            steps.Add(new ReplayStep(number, records[i], roles[i]));
        }
        return new ReplayScript(source, null, steps);
    }

    /// <summary>
    /// The game saves at room entry and again when a combat ends. After save and exit it reloads the latest save,
    /// so everything recorded between the last room-entry or combat-end boundary and the session record was undone.
    /// Confirmed on YZG7Z1T6S8HN: after quitting on the floor-13 rewards screen, the reload offered the same rewards
    /// again without replaying the combat (its Spire Codex journal shows the same). The boundaries the game emits
    /// while loading back into the room (run start, combat start, room enter, act enter) are echoes.
    /// </summary>
    /// <remarks>
    /// A combat started from an event (Dense Vegetation's Fight) enters a combat room without saving. Quitting in that
    /// combat reloads the event room (confirmed on GF3JAA623YPV floor 10: the resume echoes the EventRoom entry and the
    /// event options are recorded again), so the save point is the entry of the room the resume echoes.
    /// </remarks>
    /// <summary>A ModState record (Cairn E13, kind 14) of occasion 3 (key 2): written right after a save.</summary>
    private static bool IsSaveChangeRecord(TapeRecord record) =>
        record.KindValue == 14 && record.Producer == TapeProducer.Ours && record.Raw.Int(2) == 3;

    internal static void MarkSaveAndResume(IReadOnlyList<TapeRecord> records, StepRole[] roles)
    {
        for (int s = 0; s < records.Count; s++)
        {
            if (records[s] is not SessionRecord) continue;
            int savePoint = -1;
            for (int i = s - 1; i >= 0 && records[i] is not SessionRecord; i--)
                if (records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter or BoundaryType.CombatEnd }) { savePoint = i; break; }
            if (savePoint >= 0 && records[savePoint] is BoundaryRecord { Type: BoundaryType.RoomEnter } last
                && EchoedRoomEntry(records, s) is { } echo && echo.Room != last.Room && echo.TotalFloor == last.TotalFloor)
            {
                for (int i = savePoint - 1; i >= 0 && records[i] is not SessionRecord; i--)
                {
                    if (records[i] is not BoundaryRecord { Type: BoundaryType.RoomEnter } b) continue;
                    if (b.TotalFloor != last.TotalFloor) break;
                    if (b.Room == echo.Room) { savePoint = i; break; }
                }
            }
            // A ModState change record (E13 part B, kind 14 occasion 3) is written right after a save that changed a mod's
            // state, so the run was saved there: what came before it stands. Seen: a mod saves the run right after a pick on
            // its own screen (E13 part E), and a save and exit after that resumes with the pick made [source].
            if (savePoint >= 0)
                for (int i = s - 1; i > savePoint; i--)
                    if (IsSaveChangeRecord(records[i])) { savePoint = i; break; }
            if (savePoint >= 0 && !KeptEventOptions(records, savePoint, s))
                for (int i = savePoint + 1; i < s; i++)
                    roles[i] = StepRole.Discarded;
            for (int i = s + 1; i < records.Count; i++)
            {
                if (records[i] is ChecksumRecord) continue;
                if (records[i] is BoundaryRecord { Type: BoundaryType.RunStart or BoundaryType.CombatStart or BoundaryType.RoomEnter or BoundaryType.ActEnter })
                    roles[i] = StepRole.ResumeEcho;
                else break;
            }
        }
    }

    /// <summary>
    /// True when the records between an event room's entry (the save point) and a save and exit stand: an event option
    /// was chosen there, the resume echoes the same event room, and no event option is recorded after the resume before
    /// the room is left. An Ancient event saves the run when it finishes (<c>EventRoom.OnEventStateChanged</c>, v0.111.0),
    /// as a pre-finished room that a reload opens on its DONE page with the option's relic kept; other events save only
    /// on the map move into them, and a reload restarts them. WY8S4RELNUH2 floor 34 (Spirebird, v0.111.0) took Tanx's
    /// WAR_HAMMER (an Ancient option that finishes the event), quit, and after the resume went straight to the map, with
    /// War Hammer among the relics at the room exit. When options are recorded again after the resume (GF3JAA623YPV
    /// floor 10, Dense Vegetation), the reload restarted the event and the first pass stays discarded. The tape does not
    /// say whether an event is an Ancient, so "no option after the resume" stands in for it.
    /// </summary>
    private static bool KeptEventOptions(IReadOnlyList<TapeRecord> records, int savePoint, int session)
    {
        if (records[savePoint] is not BoundaryRecord { Type: BoundaryType.RoomEnter, Room: "EventRoom" } entry) return false;
        if (EchoedRoomEntry(records, session) is not { } echo || echo.Room != entry.Room || echo.TotalFloor != entry.TotalFloor) return false;
        bool chose = false;
        for (int i = savePoint + 1; i < session; i++)
        {
            if (records[i] is BoundaryRecord) return false;
            if (IsEventOption(records[i])) chose = true;
        }
        if (!chose) return false;
        for (int i = session + 1; i < records.Count; i++)
        {
            if (records[i] is SessionRecord || records[i] is BoundaryRecord { Type: BoundaryType.RoomExit }) break;
            if (IsEventOption(records[i])) return false;
        }
        return true;
    }

    private static bool IsEventOption(TapeRecord r) =>
        r is AuxRecord { AuxType: AuxRecord.EventOption }
        || r is NetMessageRecord { TypeName: "VotedForSharedEventOptionMessage" or "SharedEventOptionChosenMessage" or "OptionIndexChosenMessage" };

    /// <summary>
    /// Lord's Parasol buys every stocked entry by itself, for 0 gold, when a merchant room is entered
    /// (<c>LordsParasol.AfterRoomEntered</c>, v0.114.0). The tape records those as ordinary ShopBuy records at price 0
    /// right after the room entry (9LJM56441HVB floors 37 and 46; the Spire Codex journal of the run marks them
    /// <c>ignore_cost</c>). They are the game's doing, so they become <see cref="StepRole.Expected"/>: the replayer
    /// waits for the entry to sell out instead of buying it. The run ends at the first player input or paid purchase.
    /// The removal's deck selection (a choice) stays a choice.
    /// </summary>
    public static void MarkLordsParasolPurchases(IReadOnlyList<TapeRecord> records, StepRole[] roles, ulong? local = null)
    {
        for (int r = 0; r < records.Count; r++)
        {
            if (records[r] is not BoundaryRecord { Type: BoundaryType.RoomEnter } room || room.Room != "MerchantRoom") continue;
            for (int i = r + 1; i < records.Count; i++)
            {
                if (roles[i] is StepRole.Discarded or StepRole.ResumeEcho) continue;
                // On a co-op tape a teammate's purchases arrive as their messages; only the recording player's count.
                if (local != null && OwnerOf(records[i]) is { } owner && owner != local) continue;
                if (records[i] is ShopBuyRecord { Price: 0 }) { roles[i] = StepRole.Expected; continue; }
                if (records[i] is ShopBuyRecord || records[i] is BoundaryRecord) break;
                if (roles[i] == StepRole.Input) break;
            }
        }
    }

    /// <summary>
    /// Roles on a co-op tape, replayed with every player's inputs, from the view of <paramref name="local"/>.
    /// <para>
    /// A teammate's inputs reached the recording machine as network messages, and the replayer hands them to the game
    /// the same way: their actions, choices, resumes and hook actions, and their kind-13 messages (reward picks,
    /// purchases, event and rest options). What those messages then did (the teammate's reward claims, purchases, rest
    /// options and aux records) is information. The host issues the map move itself.
    /// </para>
    /// <para>
    /// The local player's records keep their single-player role. When the local player is not the one who recorded the
    /// tape, two things change (docs/COOP-PLAN.md, "Viewing another player"): the local player's own messages become
    /// inputs the replayer performs through the game's screens where the tape has no other record of them (event
    /// options, shared-event votes, opening the chest), while their reward picks, skips and purchases are driven from
    /// their reward-claim and purchase records instead; and the recording player's out-of-combat records (event and
    /// rest options, reward claims, purchases) become inputs the replayer sends as that player's messages.
    /// </para>
    /// </summary>
    public static StepRole ClassifyCoop(TapeRecord record, StepRole single, ulong local, ulong recording)
    {
        ulong? owner = OwnerOf(record);
        bool mine = owner is null || owner == local;
        bool recorderAsTeammate = local != recording && owner == recording;
        return record switch
        {
            NetMessageRecord { TypeName: var name } when HostDecidedMessages.Contains(name) => StepRole.Expected,
            // Cairn E1 key 7: the viewed player's own mod sends its message itself in the replay.
            NetMessageRecord { Mod: not null } when mine => StepRole.Info,
            NetMessageRecord { TypeName: var name } when mine => DrivenByClaimRecords.Contains(name) ? StepRole.Info : StepRole.Input,
            NetMessageRecord => StepRole.Input,
            ActionRecord { TypeName: "NetMoveToMapCoordAction" } => StepRole.Expected,
            ActionRecord { TypeName: "NetReadyToBeginEnemyTurnAction" } when mine => StepRole.Expected,
            ActionRecord => StepRole.Input,
            AuxRecord { AuxType: AuxRecord.ActionResumed or AuxRecord.HookAction } => mine ? StepRole.Info : StepRole.Input,
            ChoiceRecord => StepRole.Choice,
            _ when mine => single,
            AuxRecord { AuxType: AuxRecord.EventOption or AuxRecord.RestOption or AuxRecord.CrystalSphereClick } when recorderAsTeammate => StepRole.Input,
            AuxRecord a when recorderAsTeammate && IsBlitzPurchase(a) => StepRole.Input,
            RewardClaimRecord or ShopBuyRecord when recorderAsTeammate => StepRole.Input,
            _ => StepRole.Info,
        };
    }

    /// <summary>
    /// The viewed player's own messages whose effect the tape also records as reward-claim and purchase records (Cairn
    /// extension E2). When that player is the replay's local player, those records drive the screens and the messages
    /// are information.
    /// </summary>
    public static readonly IReadOnlySet<string> DrivenByClaimRecords = new HashSet<string>
    {
        "RewardSelectedMessage",
        "RewardSetSkippedMessage",
        "MerchantEntryPurchasedMessage",
    };

    /// <summary>
    /// Messages only a joining player receives: the host's decision from everyone's inputs. On a joiner's tape they
    /// come from the host; the replaying game is the host and makes the decision itself (the game throws if a host
    /// receives one). Seen on GF3JAA623YPV's joiner tape: the outcome of a shared event vote.
    /// </summary>
    public static readonly IReadOnlySet<string> HostDecidedMessages = new HashSet<string>
    {
        "SharedEventOptionChosenMessage",
    };

    /// <summary>The room entry a resume re-emits right after a session record, or null.</summary>
    private static BoundaryRecord? EchoedRoomEntry(IReadOnlyList<TapeRecord> records, int session)
    {
        for (int i = session + 1; i < records.Count; i++)
        {
            if (records[i] is ChecksumRecord) continue;
            if (records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter } room) return room;
            if (records[i] is not BoundaryRecord { Type: BoundaryType.RunStart or BoundaryType.CombatStart or BoundaryType.ActEnter }) return null;
        }
        return null;
    }

    public static StepRole Classify(TapeRecord record) => record switch
    {
        ActionRecord a => DerivedActionTypes.Contains(a.TypeName) ? StepRole.Expected : StepRole.Input,
        ChoiceRecord => StepRole.Choice,
        // Hook actions are not replayable inputs and have no net form to compare against.
        AuxRecord { AuxType: AuxRecord.HookAction } => StepRole.Info,
        // The generated Crystal Sphere board is ground truth to compare; each cell click is an input.
        AuxRecord { AuxType: AuxRecord.CrystalSphereBoard } => StepRole.Checkpoint,
        // Blitz merchants have no ShopBuy record; the aux record names the entry bought, so it drives the purchase.
        AuxRecord x when IsBlitzPurchase(x) => StepRole.Input,
        AuxRecord x when InfoAuxTypes.Contains(x.AuxType) => StepRole.Info,
        AuxRecord => StepRole.Input,
        // A rest option is recorded twice (aux rest_option and kind 10); the aux record drives it.
        RestOptionRecord => StepRole.Info,
        RewardClaimRecord { Type: RewardType.Card } => StepRole.Expected,
        RewardClaimRecord { Skipped: true } => StepRole.Expected,
        RewardClaimRecord => StepRole.Input,
        ShopBuyRecord => StepRole.Input,
        BoundaryRecord or ChecksumRecord => StepRole.Checkpoint,
        // A teammate's message (spgn-recorder co-op extension). A replayer that drives every player turns these into
        // the teammate's inputs itself (docs/COOP-PLAN.md); in the script they are what the teammate did.
        NetMessageRecord => StepRole.Info,
        // A console command that changes the run (E14) is an input the replayer issues, unless a co-op
        // ConsoleCmdGameAction ran it: then that action record is the input. Other commands touch only the
        // recording machine (progress, settings, UI) and must not be replayed.
        ConsoleCommandRecord { ChangesRun: true, GameActionId: null } => StepRole.Input,
        // A pick on a mod's own screen (E13 part E) is an input the replayer gives the screen; one that did not complete
        // (cancelled, faulted, no task) is information.
        ModChoiceRecord { Completed: true } => StepRole.Input,
        _ => StepRole.Info,
    };
}
