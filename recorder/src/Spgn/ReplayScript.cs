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
        AuxRecord.CrystalSphereBoard,
        // spgn-recorder extension: the resume follows from the choice record before it.
        AuxRecord.ActionResumed,
    };

    private ReplayScript(SpgnTape tape, List<ReplayStep> steps)
    {
        Tape = tape;
        Steps = steps;
        DecisionCount = steps.Count(s => s.IsDecision);
    }

    public SpgnTape Tape { get; }

    public IReadOnlyList<ReplayStep> Steps { get; }

    public int DecisionCount { get; }

    public static ReplayScript Build(SpgnTape tape)
    {
        var roles = tape.Records.Select(Classify).ToArray();
        MarkSaveAndResume(tape.Records, roles);
        MarkInProgressTail(tape, roles);
        var steps = new List<ReplayStep>(tape.Records.Count);
        int decision = 0;
        for (int i = 0; i < roles.Length; i++)
        {
            int number = roles[i] is StepRole.Input or StepRole.Choice ? ++decision : decision;
            steps.Add(new ReplayStep(number, tape.Records[i], roles[i]));
        }
        return new ReplayScript(tape, steps);
    }

    /// <summary>
    /// The game saves at room entry. After save and exit it reloads that save, so everything recorded between the
    /// last room-entry boundary and the session record was undone (inferred from the game's save points; the
    /// tape's integrity field "discarded decisions" counts the same thing). The boundaries the game emits while
    /// loading back into the room (run start, combat start, room enter, act enter) are echoes.
    /// </summary>
    private static void MarkSaveAndResume(IReadOnlyList<TapeRecord> records, StepRole[] roles)
    {
        for (int s = 0; s < records.Count; s++)
        {
            if (records[s] is not SessionRecord) continue;
            int roomEnter = -1;
            for (int i = s - 1; i >= 0 && records[i] is not SessionRecord; i--)
                if (records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter }) { roomEnter = i; break; }
            if (roomEnter >= 0)
                for (int i = roomEnter + 1; i < s; i++)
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
    /// An in-progress tape (spgn-recorder extension) ends where the run is now, which can be past its save point.
    /// Resuming the run would restart the room from the resume anchor, so the records after it are discarded the same
    /// way as before a session record. Without an anchor nothing is marked.
    /// </summary>
    private static void MarkInProgressTail(SpgnTape tape, StepRole[] roles)
    {
        if (tape.Header.Result != TapeResult.InProgress || tape.Header.ResumeAnchor is not { } anchor) return;
        int resume = -1;
        for (int i = tape.Records.Count - 1; i >= 0; i--)
            if (tape.Records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter } b && b.Anchor == anchor) { resume = i; break; }
        if (resume < 0) return;
        for (int i = resume + 1; i < roles.Length; i++)
            roles[i] = StepRole.Discarded;
    }

    public static StepRole Classify(TapeRecord record) => record switch
    {
        ActionRecord a => DerivedActionTypes.Contains(a.TypeName) ? StepRole.Expected : StepRole.Input,
        ChoiceRecord => StepRole.Choice,
        // Hook actions are not replayable inputs and have no net form to compare against.
        AuxRecord { AuxType: AuxRecord.HookAction } => StepRole.Info,
        AuxRecord x when InfoAuxTypes.Contains(x.AuxType) => StepRole.Info,
        AuxRecord => StepRole.Input,
        // A rest option is recorded twice (aux rest_option and kind 10); the aux record drives it.
        RestOptionRecord => StepRole.Info,
        RewardClaimRecord { Type: RewardType.Card } => StepRole.Expected,
        RewardClaimRecord { Skipped: true } => StepRole.Expected,
        RewardClaimRecord => StepRole.Input,
        ShopBuyRecord => StepRole.Input,
        BoundaryRecord or ChecksumRecord => StepRole.Checkpoint,
        // A teammate's message (spgn-recorder extension). A replayer that drives both players turns these into the
        // teammate's inputs itself; for a one-player replay they are what the teammate did.
        NetMessageRecord => StepRole.Info,
        _ => StepRole.Info,
    };
}
