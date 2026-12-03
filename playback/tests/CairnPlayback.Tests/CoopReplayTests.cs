using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// Co-op replay scripts on the 2026-11-30 test runs (v0.114.0, two Silents, test environment): GF3JAA623YPV (run A:
/// 10 floors, shop, treasure contest, two save and quits, host abandon) and 0HMKWXD21573 (run D: one mid-combat
/// resume, host abandon). Each run has a Cairn Recorder and a Spirebird tape from the host's and the joiner's side,
/// copied into <c>tapes/coop/</c> as <c>SEED_side_recorder.spgn</c>. Players are named by slot, never by net ID.
/// </summary>
[Collection("ModelIdCache")]
public class CoopReplayTests
{
    private const string RunA = "GF3JAA623YPV";
    private const string RunD = "0HMKWXD21573";

    public static IEnumerable<object[]> CairnTapes => new[]
    {
        new object[] { RunA, "host" }, new object[] { RunA, "joiner" },
        new object[] { RunD, "host" }, new object[] { RunD, "joiner" },
    };

    internal static string? Find(string seed, string side, string recorder)
    {
        if (TestTapes.Directory.Length == 0) return null;
        string path = Path.Combine(TestTapes.Directory, "coop", $"{seed}_{side}_{recorder}.spgn");
        return File.Exists(path) ? path : null;
    }

    private static SpgnTape Load(string seed, string side, string recorder = "cairn") =>
        SpgnTape.Load(Find(seed, side, recorder) ?? throw new FileNotFoundException($"tapes/coop/{seed}_{side}_{recorder}.spgn"));

    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void TheRecordingPlayerIsTheSidesSlot(string seed, string side)
    {
        var script = ReplayScript.Build(Load(seed, side));
        Assert.True(script.IsCoop);
        Assert.Equal(2, script.PlayerIds.Count);
        Assert.Equal(side == "host" ? 0 : 1, script.SlotOf(script.LocalPlayerId!.Value));
        RunSetup.RequireCoopReplayable(script);
    }

    /// <summary>
    /// Every teammate input is driven, and none of the recording player's single-player rules change: their own
    /// actions are inputs, their ready-to-begin-enemy-turn is the game's, and the host issues every map move.
    /// </summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void EveryPlayersInputsAreDriven(string seed, string side)
    {
        var script = ReplayScript.Build(Load(seed, side));
        var live = script.Steps.Where(s => s.Role is not (StepRole.Discarded or StepRole.ResumeEcho)).ToList();
        foreach (var s in live)
        {
            bool teammate = script.IsTeammates(s.Record);
            StepRole expected = s.Record switch
            {
                ActionRecord { TypeName: "NetMoveToMapCoordAction" } => StepRole.Expected,
                ActionRecord { TypeName: "NetReadyToBeginEnemyTurnAction" } => teammate ? StepRole.Input : StepRole.Expected,
                ActionRecord => StepRole.Input,
                ChoiceRecord => StepRole.Choice,
                NetMessageRecord m when ReplayScript.HostDecidedMessages.Contains(m.TypeName) => StepRole.Expected,
                NetMessageRecord => StepRole.Input,
                AuxRecord { AuxType: AuxRecord.ActionResumed } => teammate ? StepRole.Input : StepRole.Info,
                RewardClaimRecord or ShopBuyRecord or RestOptionRecord or AuxRecord when teammate => StepRole.Info,
                _ => s.Role,
            };
            Assert.True(expected == s.Role, $"{seed} {side} #{s.Record.Index} {s.Record.Describe()}: {s.Role}, expected {expected}");
        }
        // Both players act on every tape.
        foreach (var id in script.PlayerIds)
            Assert.Contains(live, s => s.Role == StepRole.Input && s.Record is ActionRecord a && a.Owner == id);
        // Every kind-13 record is a teammate's.
        Assert.All(live.Where(s => s.Record is NetMessageRecord), s => Assert.True(script.IsTeammates(s.Record)));
    }

    /// <summary>Teammates' messages decode with the installed game's types, on both sides of both runs.</summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void TeammatesMessagesDecode(string seed, string side)
    {
        var tape = Load(seed, side);
        var messages = TapeDecoder.DecodeMessages(tape);
        Assert.NotEmpty(messages);
        Assert.All(messages, m => Assert.True(m.Ok && m.LeftoverBits < 8, $"#{m.Record.Index} {m.Record.TypeName}: {m.Error}"));
        var (actions, choices) = TapeDecoder.DecodeAll(tape);
        Assert.All(actions, a => Assert.True(a.Ok, $"#{a.Record.Index} {a.Record.TypeName}: {a.Error}"));
        Assert.All(choices, c => Assert.True(c.Ok, $"#{c.Record.Index}: {c.Error}"));
    }

    /// <summary>
    /// Run A's second save and quit came in the combat that Dense Vegetation's Fight option starts (floor 10). The
    /// resume reloaded the event room, so the event options picked before the quit were undone and picked again:
    /// the first pass is discarded, the second replayed.
    /// </summary>
    [CoopRunFact(RunA)]
    public void QuittingInAnEventCombatUndoesTheEventOptions()
    {
        var tape = Load(RunA, "host");
        var script = ReplayScript.Build(tape);
        var sessions = tape.Records.OfType<SessionRecord>().Select(r => r.Index).ToList();
        Assert.Equal(2, sessions.Count);
        var options = script.Steps.Where(s => s.Record is AuxRecord { AuxType: AuxRecord.EventOption } a && a.DataText == "EVENT.DENSE_VEGETATION").ToList();
        Assert.Equal(4, options.Count);
        Assert.All(options.Where(s => s.Record.Index < sessions[1]), s => Assert.Equal(StepRole.Discarded, s.Role));
        Assert.All(options.Where(s => s.Record.Index > sessions[1]), s => Assert.Equal(StepRole.Input, s.Role));
        // The teammate's votes follow the same rule.
        var votes = script.Steps.Where(s => s.Record is NetMessageRecord { TypeName: "VotedForSharedEventOptionMessage" }).ToList();
        Assert.Equal(4, votes.Count);
        Assert.All(votes.Where(s => s.Record.Index < sessions[1]), s => Assert.Equal(StepRole.Discarded, s.Role));
        Assert.All(votes.Where(s => s.Record.Index > sessions[1]), s => Assert.Equal(StepRole.Input, s.Role));
    }

    /// <summary>
    /// On the joiner's tape of run A, the host's announcement of the shared event's outcome (Dense Vegetation, floor
    /// 10) is the replaying host's own decision, not an input: a host that receives one throws.
    /// </summary>
    [CoopRunFact(RunA)]
    public void TheHostsSharedEventDecisionIsNotHandedOver()
    {
        var script = ReplayScript.Build(Load(RunA, "joiner"));
        var outcomes = script.Steps.Where(s => s.Record is NetMessageRecord { TypeName: "SharedEventOptionChosenMessage" }).ToList();
        Assert.Equal(4, outcomes.Count);
        Assert.All(outcomes, s => Assert.True(s.Role is StepRole.Expected or StepRole.Discarded, s.Record.Describe()));
        Assert.Contains(outcomes, s => s.Role == StepRole.Expected);
        // The votes themselves are the host's inputs.
        Assert.Contains(script.Steps, s => s.Record is NetMessageRecord { TypeName: "VotedForSharedEventOptionMessage" } && s.Role == StepRole.Input);
    }

    /// <summary>
    /// A teammate's choice IDs restart at 0 on the tape after a resume, while the replay, which never reloads, keeps
    /// counting. The replayer hands each choice over with the number of that teammate's choices so far; before the
    /// first resume that equals the recorded ID.
    /// </summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void TeammateChoiceIdsCountUpUntilTheFirstResume(string seed, string side)
    {
        var tape = Load(seed, side);
        var script = ReplayScript.Build(tape);
        int firstSession = tape.Records.OfType<SessionRecord>().Select(r => r.Index).DefaultIfEmpty(int.MaxValue).First();
        var counts = new Dictionary<ulong, uint>();
        foreach (var s in script.Steps.Where(s => s.Role == StepRole.Choice && script.IsTeammates(s.Record)))
        {
            var c = (ChoiceRecord)s.Record;
            uint live = counts.GetValueOrDefault(c.Owner);
            counts[c.Owner] = live + 1;
            if (c.Index < firstSession) Assert.Equal(c.ChoiceId, live);
        }
        Assert.NotEmpty(counts);
    }

    /// <summary>Choosing the recording player as the view changes nothing.</summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void ViewingTheRecordingPlayerIsTheDefault(string seed, string side)
    {
        var tape = Load(seed, side);
        var byDefault = ReplayScript.Build(tape);
        var explicitly = ReplayScript.Build(tape, tape.LocalPlayerId);
        Assert.False(explicitly.ViewsAnotherPlayer);
        Assert.Equal(byDefault.Steps.Select(s => (s.Record.Index, s.Role)), explicitly.Steps.Select(s => (s.Record.Index, s.Role)));
    }

    /// <summary>
    /// Watching the run as the other player: the viewed player's decisions are driven through the screens (their
    /// claims and purchases from their claim and purchase records, their event options, votes and chest openings from
    /// their messages), and the recording player's out-of-combat decisions become inputs sent as that player's messages.
    /// </summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void WatchingTheOtherPlayerSwapsWhoIsDrivenHow(string seed, string side)
    {
        var tape = Load(seed, side);
        ulong recording = tape.LocalPlayerId!.Value;
        ulong other = tape.PlayerIds.Single(id => id != recording);
        var script = ReplayScript.Build(tape, other);
        Assert.True(script.ViewsAnotherPlayer);
        Assert.Equal(other, script.LocalPlayerId);
        Assert.Equal(recording, script.RecordingPlayerId);
        var live = script.Steps.Where(s => s.Role is not (StepRole.Discarded or StepRole.ResumeEcho)).ToList();
        foreach (var s in live)
        {
            ulong? owner = ReplayScript.OwnerOf(s.Record);
            bool viewed = owner == other, recorder = owner == recording;
            StepRole? expected = s.Record switch
            {
                ActionRecord { TypeName: "NetMoveToMapCoordAction" } => StepRole.Expected,
                ActionRecord { TypeName: "NetReadyToBeginEnemyTurnAction" } => viewed ? StepRole.Expected : StepRole.Input,
                ActionRecord => StepRole.Input,
                ChoiceRecord => StepRole.Choice,
                NetMessageRecord m when ReplayScript.HostDecidedMessages.Contains(m.TypeName) => StepRole.Expected,
                NetMessageRecord m when viewed => ReplayScript.DrivenByClaimRecords.Contains(m.TypeName) ? StepRole.Info : StepRole.Input,
                NetMessageRecord => StepRole.Input,
                AuxRecord { AuxType: AuxRecord.ActionResumed } => viewed ? StepRole.Info : StepRole.Input,
                AuxRecord { AuxType: AuxRecord.EventOption or AuxRecord.RestOption } when recorder => StepRole.Input,
                RewardClaimRecord when recorder => StepRole.Input,
                ShopBuyRecord { Price: > 0 } when recorder => StepRole.Input,
                RestOptionRecord when recorder => StepRole.Info,
                RewardClaimRecord { Type: RewardType.Card } when viewed => StepRole.Expected,
                RewardClaimRecord { Skipped: true } when viewed => StepRole.Expected,
                RewardClaimRecord when viewed => StepRole.Input,
                ShopBuyRecord { Price: > 0 } when viewed => StepRole.Input,
                AuxRecord { AuxType: AuxRecord.RestOption } when viewed => StepRole.Input,
                _ => null,
            };
            if (expected is { } e) Assert.True(e == s.Role, $"{seed} {side} #{s.Record.Index} {s.Record.Describe()}: {s.Role}, expected {e}");
        }
        // Something drives each of the viewed player's reward claims, purchases and event options.
        Assert.Contains(live, s => ReplayScript.OwnerOf(s.Record) == other && s.Record is RewardClaimRecord && s.Role == StepRole.Input);
        Assert.Contains(live, s => s.Record is NetMessageRecord { TypeName: "OptionIndexChosenMessage" } m && m.Sender == other && s.Role == StepRole.Input);
        // And the recording player's become messages.
        Assert.Contains(live, s => ReplayScript.OwnerOf(s.Record) == recording && s.Record is RewardClaimRecord && s.Role == StepRole.Input);
        Assert.Contains(live, s => s.Record is AuxRecord { AuxType: AuxRecord.EventOption } a && a.Owner == recording && s.Role == StepRole.Input);
    }

    /// <summary>
    /// Watching as another player sends the recording player's event options with the aux record's option index. The
    /// two sides' tapes of one run say whether that is the index the game sends: the host's own event options are aux
    /// records on the host's tape, and the same choices are the host's messages on the joiner's tape (and the other
    /// way round). Non-shared choices are <c>OptionIndexChosenMessage</c> of type Event, shared ones
    /// <c>VotedForSharedEventOptionMessage</c>, both in the same order as the aux records.
    /// </summary>
    [CoopRunTheory]
    [InlineData("GF3JAA623YPV", "host", "joiner")]
    [InlineData("GF3JAA623YPV", "joiner", "host")]
    [InlineData("0HMKWXD21573", "host", "joiner")]
    [InlineData("0HMKWXD21573", "joiner", "host")]
    public void EventOptionIndexesMatchTheMessagesTheOtherSideReceived(string seed, string recordedOn, string otherSide)
    {
        var own = Load(seed, recordedOn);
        var other = Load(seed, otherSide);
        ulong player = own.LocalPlayerId!.Value;
        bool Live(SpgnTape t, TapeRecord r) => ReplayScript.Build(t).Steps.First(s => s.Record.Index == r.Index).Role != StepRole.Discarded;
        var options = own.Records.OfType<AuxRecord>()
            .Where(a => a.AuxType == AuxRecord.EventOption && a.Owner == player && !(a.Data2Text ?? "").Contains(".dialogue.") && Live(own, a))
            .Select(a => a.OptionIndex!.Value).ToList();
        var decoded = TapeDecoder.DecodeMessages(other).Where(m => m.Record.Sender == player && Live(other, m.Record)).Select(m => m.Message).ToList();
        var sent = decoded.Select(m => m switch
        {
            MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.OptionIndexChosenMessage { type: MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.OptionIndexType.Event } o => (int?)o.optionIndex,
            MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.VotedForSharedEventOptionMessage v => (int?)v.optionIndex,
            _ => null,
        }).Where(i => i != null).Select(i => i!.Value).ToList();
        Assert.NotEmpty(options);
        Assert.Equal(options, sent);
    }

    /// <summary>
    /// A card reward the recording player opened is followed by their choice and then their claim, so watching as
    /// another player can tell a card reward picked or skipped on its own screen (select it) from one left on the rewards
    /// screen (leave the set). On every Cairn co-op tape, each non-skipped card claim of the recording player has that
    /// player's choice as their previous record.
    /// </summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void TheRecordingPlayersCardClaimsFollowTheirChoice(string seed, string side)
    {
        var tape = Load(seed, side);
        ulong player = tape.LocalPlayerId!.Value;
        var mine = tape.Records.Where(r => ReplayScript.OwnerOf(r) == player).ToList();
        var claims = mine.Select((r, i) => (r, i)).Where(x => x.r is RewardClaimRecord { Type: RewardType.Card, Skipped: false }).ToList();
        Assert.NotEmpty(claims);
        Assert.All(claims, x => Assert.True(x.i > 0 && mine[x.i - 1] is ChoiceRecord, $"#{x.r.Index}: previous record of the player is {(x.i > 0 ? mine[x.i - 1].Describe() : "none")}"));
    }

    /// <summary>
    /// What player 1's game really sent in run D, from the joiner's tape. Watching the host's tape as player 2 in the
    /// game (0.8.0, 2026-11-30, no divergence) the replay sent player 1's decisions as exactly these: Neow option 0,
    /// rewards (set 0: 0 and 1; set 1: 0 and 1) and the card removal as shop entry 13.
    /// </summary>
    [CoopRunFact(RunD)]
    public void TheHostsMessagesInRunDAreWhatWatchingAsPlayer2Sent()
    {
        var joiner = Load(RunD, "joiner");
        ulong host = joiner.PlayerIds[0];
        var sent = TapeDecoder.DecodeMessages(joiner).Where(m => m.Record.Sender == host).Select(m => m.Message switch
        {
            MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.OptionIndexChosenMessage o => $"option {o.type} {o.optionIndex}",
            MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.RewardSelectedMessage r => $"reward set {r.setId} index {r.rewardIndex}",
#if STS2_0114_OR_LATER
            MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync.MerchantEntryPurchasedMessage p => $"entry {p.id}",
#endif
            var other => other?.GetType().Name ?? "?",
        }).ToList();
        Assert.Equal(new[]
        {
            "option Event 0", "reward set 0 index 0", "reward set 0 index 1", "reward set 1 index 0", "reward set 1 index 1", "entry 13",
        }, sent);
    }

    /// <summary>
    /// UKZK8EKNGQ67 (co-op Blitz, 2026-12-01): the host's Blitz card-rewards purchase is written after the two card
    /// rewards it offered, on both tapes (on the joiner's, after the host's reward messages). From every seat that
    /// drives it (the host's own view, and the host as the recording player watched from the joiner's seat), the
    /// purchase comes first, ahead of every choice, message and claim of the host's that it led to.
    /// </summary>
    [Theory]
    [InlineData("host", false)]
    [InlineData("host", true)]
    [InlineData("joiner", true)]
    public void BlitzCardRewardsPurchaseComesBeforeItsRewardsFromEverySeat(string side, bool viewHost)
    {
        if (Find("UKZK8EKNGQ67", side, "inprogress") is not { } path) return;
        var tape = SpgnTape.Load(path);
        ulong host = tape.PlayerIds[0];
        var script = ReplayScript.Build(tape, viewHost ? host : tape.PlayerIds[1]);
        var steps = script.Steps.Select(s => s.Record).ToList();
        int buy = steps.FindIndex(r => ReplayScript.BlitzEntryType(r) == "BlitzMerchantCardRewardsEntry" && ReplayScript.OwnerOf(r) == host);
        // The host's floor-4 Taunt (an earlier Taunt came from a combat reward).
        int taunt = steps.FindIndex(r => r is RewardClaimRecord { Model: "CARD.TAUNT" } c && c.Owner == host && c.Index > 300);
        Assert.InRange(buy, 0, taunt);
        // Everything of the host's written after the previous purchase (the card transform) now follows this one.
        int transform = steps.Last(r => ReplayScript.BlitzEntryType(r) == "BlitzMerchantCardTransformEntry" && ReplayScript.OwnerOf(r) == host && r.Index < steps[buy].Index).Index;
        for (int i = buy - 1; i >= 0 && !ReplayScript.IsBlitzPurchase(steps[i]); i--)
            Assert.False(ReplayScript.OwnerOf(steps[i]) == host && steps[i].Index > transform && steps[i] is ChoiceRecord or RewardClaimRecord,
                $"{side}: #{steps[i].Index} {steps[i].Describe()} is still before the purchase");
        Assert.Equal(StepRole.Input, script.Steps[buy].Role);
    }

    /// <summary>Spirebird's co-op tapes lack teammates' decisions and are refused with a reason.</summary>
    [CoopRunTheory]
    [MemberData(nameof(CairnTapes))]
    public void SpirebirdCoopTapesAreRefused(string seed, string side)
    {
        var script = ReplayScript.Build(Load(seed, side, "spirebird"));
        var ex = Assert.Throws<NotSupportedException>(() => RunSetup.RequireCoopReplayable(script));
        Assert.Contains("Cairn Recorder", ex.Message);
    }
}

/// <summary>A theory skipped unless runs A and D are in <c>tapes/coop/</c>.</summary>
public sealed class CoopRunTheoryAttribute : TheoryAttribute
{
    public CoopRunTheoryAttribute()
    {
        var missing = new[] { "GF3JAA623YPV", "0HMKWXD21573" }.SelectMany(s => new[] { "host", "joiner" }.Select(side => (s, side)))
            .SelectMany(p => new[] { "cairn", "spirebird" }.Select(r => (p.s, p.side, r)))
            .Where(t => CoopReplayTests.Find(t.s, t.side, t.r) == null).ToList();
        if (missing.Count > 0) Skip = "Copy the 2026-11-30 co-op test tapes into tapes/coop/ (SEED_side_recorder.spgn) to run this test.";
    }
}

/// <summary>A fact skipped unless this run's host Cairn tape is in <c>tapes/coop/</c>.</summary>
public sealed class CoopRunFactAttribute : FactAttribute
{
    public CoopRunFactAttribute(string seed)
    {
        if (CoopReplayTests.Find(seed, "host", "cairn") == null) Skip = $"Copy {seed}_host_cairn.spgn into tapes/coop/ to run this test.";
    }
}
