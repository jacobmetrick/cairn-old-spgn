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
    };

    private ReplayScript(ReplaySource source, SpgnTape? tape, List<ReplayStep> steps)
    {
        Source = source;
        Tape = tape;
        Steps = steps;
        DecisionCount = steps.Count(s => s.IsDecision);
    }

    /// <summary>The recorded run, whatever format it came from.</summary>
    public ReplaySource Source { get; }

    /// <summary>The .spgn tape, or null when the script was built from another format.</summary>
    public SpgnTape? Tape { get; }

    public IReadOnlyList<ReplayStep> Steps { get; }

    public int DecisionCount { get; }

    public static ReplayScript Build(SpgnTape tape)
    {
        var roles = tape.Records.Select(Classify).ToArray();
        MarkSaveAndResume(tape.Records, roles);
        var steps = new List<ReplayStep>(tape.Records.Count);
        int decision = 0;
        for (int i = 0; i < roles.Length; i++)
        {
            int number = roles[i] is StepRole.Input or StepRole.Choice ? ++decision : decision;
            steps.Add(new ReplayStep(number, tape.Records[i], roles[i]));
        }
        return new ReplayScript(ReplaySource.FromTape(tape), tape, steps);
    }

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
    private static void MarkSaveAndResume(IReadOnlyList<TapeRecord> records, StepRole[] roles)
    {
        for (int s = 0; s < records.Count; s++)
        {
            if (records[s] is not SessionRecord) continue;
            int savePoint = -1;
            for (int i = s - 1; i >= 0 && records[i] is not SessionRecord; i--)
                if (records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter or BoundaryType.CombatEnd }) { savePoint = i; break; }
            if (savePoint >= 0)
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

    public static StepRole Classify(TapeRecord record) => record switch
    {
        ActionRecord a => DerivedActionTypes.Contains(a.TypeName) ? StepRole.Expected : StepRole.Input,
        ChoiceRecord => StepRole.Choice,
        // Hook actions are not replayable inputs and have no net form to compare against.
        AuxRecord { AuxType: AuxRecord.HookAction } => StepRole.Info,
        // The generated Crystal Sphere board is ground truth to compare; each cell click is an input.
        AuxRecord { AuxType: AuxRecord.CrystalSphereBoard } => StepRole.Checkpoint,
        AuxRecord x when InfoAuxTypes.Contains(x.AuxType) => StepRole.Info,
        AuxRecord => StepRole.Input,
        // A rest option is recorded twice (aux rest_option and kind 10); the aux record drives it.
        RestOptionRecord => StepRole.Info,
        RewardClaimRecord { Type: RewardType.Card } => StepRole.Expected,
        RewardClaimRecord { Skipped: true } => StepRole.Expected,
        RewardClaimRecord => StepRole.Input,
        ShopBuyRecord => StepRole.Input,
        BoundaryRecord or ChecksumRecord => StepRole.Checkpoint,
        _ => StepRole.Info,
    };
}
