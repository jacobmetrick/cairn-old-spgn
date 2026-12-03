using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using Spgn;
using CairnPlayback;
using Xunit;

/// <summary>
/// Co-op tapes written by spgn-recorder's co-op build (386346d, v0.114.0, host side): XR89EH8MLT1J and 4G3Q4R4AM4TA
/// (2 players, abandoned on floor 11) and ULVJWWA3VLAL (3 players, a win on floor 45). Players are referred to by slot,
/// never by net ID: on a Steam run those are the players' Steam IDs.
/// </summary>
[Collection("ModelIdCache")]
public class CoopTapeTests
{
    public static IEnumerable<object[]> Tapes => new[]
    {
        new object[] { "XR89EH8MLT1J", 2, 17 },
        new object[] { "4G3Q4R4AM4TA", 2, 20 },
        new object[] { "ULVJWWA3VLAL", 3, 216 },
    };

    private static SpgnTape Load(string seed) => SpgnTape.Load(TestTapes.Path(seed));

    [CoopTapeTheory]
    [MemberData(nameof(Tapes))]
    public void PlayersAndTheLocalPlayerAreFound(string seed, int players, int _)
    {
        var tape = Load(seed);
        Assert.True(tape.CrcValid);
        Assert.True(tape.Header.Multiplayer);
        Assert.Equal(players, tape.Header.RunParams.Characters.Count);
        Assert.Equal(players, tape.PlayerIds.Count);
        Assert.Equal(players, tape.PlayerIds.Distinct().Count());
        // All three were recorded on the host's machine, and the host is slot 0.
        Assert.Equal(tape.PlayerIds[0], tape.LocalPlayerId);
    }

    [CoopTapeTheory]
    [MemberData(nameof(Tapes))]
    public void EveryRecordHasAPlayerOfTheRun(string seed, int _, int messages)
    {
        var tape = Load(seed);
        var ids = tape.PlayerIds.ToHashSet();
        Assert.All(tape.Records.OfType<ActionRecord>(), a => Assert.Contains(a.Owner, ids));
        Assert.All(tape.Records.OfType<ChoiceRecord>(), c => Assert.Contains(c.Owner, ids));
        Assert.All(tape.Records.OfType<RewardClaimRecord>(), r => Assert.Contains(r.Owner!.Value, ids));
        Assert.All(tape.Records.OfType<ShopBuyRecord>(), b => Assert.Contains(b.Owner!.Value, ids));
        Assert.All(tape.Records.OfType<RestOptionRecord>(), r => Assert.Contains(r.Owner!.Value, ids));
        var netMessages = tape.Records.OfType<NetMessageRecord>().ToList();
        Assert.Equal(messages, netMessages.Count);
        // The local player's own messages never reach the buffer the recorder hooks: every message is a teammate's.
        Assert.All(netMessages, m => Assert.Contains(m.Sender, ids));
        Assert.All(netMessages, m => Assert.NotEqual(tape.LocalPlayerId, m.Sender));
        // Teammates act on these tapes: actions, choices and claims of every slot appear.
        foreach (var id in ids)
            Assert.Contains(tape.Records.OfType<ActionRecord>(), a => a.Owner == id);
    }

    /// <summary>Every boundary with the local anchor (key 9) has a state for every player (key 12), the local one equal to key 9.</summary>
    [CoopTapeTheory]
    [MemberData(nameof(Tapes))]
    public void AnchoredBoundariesHaveEveryPlayersState(string seed, int players, int _)
    {
        var tape = Load(seed);
        var anchored = tape.Records.OfType<BoundaryRecord>().Where(b => b.State != null).ToList();
        Assert.NotEmpty(anchored);
        Assert.All(anchored, b =>
        {
            Assert.NotNull(b.PlayerStates);
            Assert.Equal(tape.PlayerIds.ToHashSet(), b.PlayerStates!.Keys.ToHashSet());
            var local = b.PlayerStates[tape.LocalPlayerId!.Value];
            Assert.Equal(b.State!.Hp, local.Hp);
            Assert.Equal(b.State.Gold, local.Gold);
            Assert.Equal(b.State.DeckCrc, local.DeckCrc);
        });
        // Turn starts carry no state for anyone, by design.
        Assert.All(tape.Records.OfType<BoundaryRecord>().Where(b => b.Type == BoundaryType.TurnStart), b => Assert.Null(b.PlayerStates));
    }
#if STS2_0114_OR_LATER // These co-op tapes were recorded on v0.113/v0.114; the v0.111 build has other message types.

    /// <summary>Actions, choices and teammates' messages decode with the installed game's own types and serializers.</summary>
    [CoopTapeTheory]
    [MemberData(nameof(Tapes))]
    public void EveryPayloadDecodesWithTheGamesTypes(string seed, int _, int messages)
    {
        var tape = Load(seed);
        var (actions, choices) = TapeDecoder.DecodeAll(tape);
        Assert.All(actions, a => Assert.True(a.Ok && a.LeftoverBits < 8, $"{seed} #{a.Record.Index} {a.Record.TypeName}: {a.Error} leftover {a.LeftoverBits}"));
        Assert.All(choices, c => Assert.True(c.Ok, $"{seed} #{c.Record.Index}: {c.Error}"));
        Assert.All(choices, c => Assert.Equal(c.Record.ChoiceType, (int)c.Result!.Value.type));
        var decoded = TapeDecoder.DecodeMessages(tape);
        Assert.Equal(messages, decoded.Count);
        Assert.All(decoded, m => Assert.True(m.Ok && m.LeftoverBits < 8, $"{seed} #{m.Record.Index} {m.Record.TypeName}: {m.Error} leftover {m.LeftoverBits}"));
        Assert.All(decoded, m => Assert.Equal(m.Record.TypeName, m.Message!.GetType().Name));
    }
#endif

    /// <summary>A teammate's reward pick names a reward set and an index the game's handler can apply.</summary>
    [CoopTapeFact("ULVJWWA3VLAL")]
    public void RewardPicksDecodeToTheirSetAndIndex()
    {
        var picks = TapeDecoder.DecodeMessages(Load("ULVJWWA3VLAL"))
            .Select(m => m.Message).OfType<RewardSelectedMessage>().ToList();
        Assert.NotEmpty(picks);
        Assert.All(picks, p => Assert.InRange(p.rewardIndex, 0, 20));
        Assert.All(picks, p => Assert.True(p.setId >= 0));
    }

    /// <summary>
    /// In co-op every player is replayed: teammates' messages and resumes are inputs, the recording player's resumes
    /// stay information (the game resumes its own player's actions).
    /// </summary>
    [CoopTapeTheory]
    [MemberData(nameof(Tapes))]
    public void TeammatesMessagesAndResumesAreInputs(string seed, int _, int __)
    {
        var script = ReplayScript.Build(Load(seed));
        Assert.True(script.IsCoop);
        bool Undone(StepRole r) => r is StepRole.Discarded;
        Assert.All(script.Steps.Where(s => s.Record is NetMessageRecord m && !ReplayScript.HostDecidedMessages.Contains(m.TypeName) && !Undone(s.Role)), s => Assert.Equal(StepRole.Input, s.Role));
        var resumes = script.Steps.Where(s => s.Record is AuxRecord { AuxType: AuxRecord.ActionResumed } && !Undone(s.Role)).ToList();
        Assert.NotEmpty(resumes);
        Assert.All(resumes, s => Assert.Equal(script.IsTeammates(s.Record) ? StepRole.Input : StepRole.Info, s.Role));
        Assert.All(resumes, s => Assert.NotNull(((AuxRecord)s.Record).GameActionId));
    }

    /// <summary>A spgn-recorder co-op tape passes the replay-start check (it is the Cairn Recorder format).</summary>
    [CoopTapeFact("XR89EH8MLT1J")]
    public void ReplaySetupAcceptsCoopTapes()
    {
        var script = ReplayScript.Build(Load("XR89EH8MLT1J"));
        Assert.True(script.Source.Multiplayer);
        RunSetup.RequireCoopReplayable(script);
    }
}

/// <summary>A theory skipped unless the co-op tapes are in <c>tapes/</c>.</summary>
public sealed class CoopTapeTheoryAttribute : TheoryAttribute
{
    public CoopTapeTheoryAttribute()
    {
        var missing = new[] { "XR89EH8MLT1J", "4G3Q4R4AM4TA", "ULVJWWA3VLAL" }.Where(s => TestTapes.Find(s) == null).ToList();
        if (missing.Count > 0) Skip = $"Copy the co-op tape(s) {string.Join(", ", missing)} into tapes/ to run this test.";
    }
}

/// <summary>A fact skipped unless this co-op tape is in <c>tapes/</c>.</summary>
public sealed class CoopTapeFactAttribute : FactAttribute
{
    public CoopTapeFactAttribute(string seed)
    {
        if (TestTapes.Find(seed) == null) Skip = $"Copy the co-op tape {seed}_*.spgn into tapes/ to run this test.";
    }
}
