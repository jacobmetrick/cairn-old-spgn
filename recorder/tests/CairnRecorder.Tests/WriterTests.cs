using Spgn;
using SpgnWriter;
using Xunit;

public class CborEncoderTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(23L)]
    [InlineData(24L)]
    [InlineData(255L)]
    [InlineData(256L)]
    [InlineData(65535L)]
    [InlineData(65536L)]
    [InlineData(4294967295L)]
    [InlineData(4294967296L)]
    [InlineData(long.MaxValue)]
    [InlineData(-1L)]
    [InlineData(-24L)]
    [InlineData(-25L)]
    [InlineData(-100000L)]
    public void IntegersRoundTrip(long value)
    {
        Assert.Equal(value, new CborReader(CborEncoder.Encode(value), 0).Read());
    }

    [Fact]
    public void UsesShortestHeads()
    {
        Assert.Equal(new byte[] { 0x17 }, CborEncoder.Encode(23));
        Assert.Equal(new byte[] { 0x18, 0x18 }, CborEncoder.Encode(24));
        Assert.Equal(new byte[] { 0x19, 0x01, 0x00 }, CborEncoder.Encode(256));
        Assert.Equal(new byte[] { 0x1A, 0x00, 0x01, 0x00, 0x00 }, CborEncoder.Encode(65536));
        Assert.Equal(new byte[] { 0x20 }, CborEncoder.Encode(-1));
        Assert.Equal(new byte[] { 0xF5 }, CborEncoder.Encode(true));
        Assert.Equal(new byte[] { 0xF6 }, CborEncoder.Encode(null));
    }

    [Fact]
    public void NestedValuesRoundTrip()
    {
        var map = new CMap
        {
            { 1, "text ✓" },
            { 2, new byte[] { 1, 2, 3 } },
            { 3, new List<string> { "a", "b" } },
            { 4, new CMap { { 9, false } } },
            { 5, new Dictionary<long, long> { { 0, 410 }, { 11, 3 } } },
            { 6, uint.MaxValue },
        };
        var decoded = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(map), 0).Read()!);
        Assert.Equal("text ✓", decoded.String(1));
        Assert.Equal(new byte[] { 1, 2, 3 }, decoded.Bytes(2));
        Assert.Equal(new[] { "a", "b" }, decoded.Strings(3));
        Assert.False(decoded.Map(4)!.Bool(9));
        Assert.Equal(410, decoded.LongMap(5)[0]);
        Assert.Equal(uint.MaxValue, (uint)decoded.Long(6)!.Value);
    }
}

public class TapeRoundTripTests
{
    private static PreambleInfo SamplePreamble() => new()
    {
        Seed = "TESTSEED1234",
        GameVersion = "v0.113.0",
        GitCommit = "abc12345",
        Mods = new() { new("CairnRecorder", "0.1.0"), new("UltimateCustomRun", "1.99.0") },
        RunParams = new RunParamsInfo
        {
            Characters = new() { "CHARACTER.DEFECT" },
            Ascension = 5,
            GameMode = 1,
            Modifiers = new() { "MODIFIER.SEALED_DECK" },
            Daily = false,
            PlayerCount = 1,
            IsCustom = true,
        },
        ModelIdHash = 0xAF1EFD73,
        StartUnix = 1_790_000_000,
        LockedEpochs = new() { "EPOCH.A" },
        UnseenEncounters = new() { "ENCOUNTER.X", "ENCOUNTER.Y" },
        FirstRunProfile = true,
    };

    private const string IdTable =
        "# cairn-recorder 0.1.0 net-id table\n# game_version=v0.113.0\n# hash=0xAF1EFD73\n# entry_id_bits=11 max_entry_id=2\n" +
        "# category_id_bits=4 max_category_id=1\n# epoch_id_bits=3 max_epoch_id=0\n\nCATEGORIES\n0 : CARD\n1 : RELIC\n\nENTRIES\n" +
        "0 : STRIKE\n1 : DEFEND\n2 : ZAP\n\nEPOCHS\n0 : EPOCH.A\n";

    /// <summary>A payload laid out like the game writes an Index choice: 4-bit type 6, 32-bit count, 32-bit indexes.</summary>
    private static byte[] IndexChoicePayload(params int[] indexes)
    {
        var bits = new List<bool>();
        void Put(ulong v, int n) { for (int i = 0; i < n; i++) bits.Add(((v >> i) & 1) != 0); }
        Put(6, 4);
        Put((uint)indexes.Length, 32);
        foreach (int i in indexes) Put((uint)i, 32);
        var bytes = new byte[(bits.Count + 7) / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) bytes[i >> 3] |= (byte)(1 << (i & 7));
        return bytes;
    }

    private static List<CMap> SampleRecords()
    {
        var rng = new Dictionary<int, long> { { 0, 410 }, { 1, 11 }, { 9, 1 } };
        var players = new Dictionary<ulong, IReadOnlyDictionary<int, long>> { { 1, new Dictionary<int, long> { { 0, 120 }, { 1, 0 } } } };
        long a = 0;
        return new List<CMap>
        {
            TapeRecords.Preamble(SamplePreamble()),
            TapeRecords.NetIdTable(++a, IdTable),
            TapeRecords.Boundary(++a, BoundaryType.RunStart, rng, players, 0, 0, "", state: TapeRecords.StateAnchor(75, 75, 99, 0, new List<string>(), 1)),
            TapeRecords.Boundary(++a, BoundaryType.RoomEnter, rng, players, 1, 0, "EventRoom", eventId: "EVENT.NEOW",
                state: TapeRecords.StateAnchor(75, 75, 99, 0x1234, new List<string> { "POTION.X" }, 1)),
            TapeRecords.Aux(++a, AuxRecord.EventOption, 1, "EVENT.NEOW", "NEOW.pages.INITIAL.options.X|RELIC.Y", 2),
            TapeRecords.Choice(++a, 7, 1, IndexChoicePayload(2), 6, "NEOW.EVENT.description"),
            TapeRecords.Action(++a, 11, 1, new byte[] { 0x70, 0x00, 0x60, 0x10, 0x04, 0x00 }, "NetVoteForMapCoordAction"),
            TapeRecords.Boundary(++a, BoundaryType.RoomExit, null, null, 1, 0, "EventRoom", state: TapeRecords.StateAnchor(75, 75, 99, 0x1234, new List<string>(), 1)),
            TapeRecords.Boundary(++a, BoundaryType.CombatStart, rng, players, 2, 0, "CombatRoom", data: "ENCOUNTER.SEAPUNK_WEAK"),
            TapeRecords.Boundary(++a, BoundaryType.TurnStart, null, null, 2, 0, "CombatRoom"),
            TapeRecords.Checksum(a, 3, 1761626662, "After player turn start"),
            TapeRecords.Aux(++a, AuxRecord.HookAction, 1),
            TapeRecords.RewardClaim(++a, 1, Spgn.RewardType.Gold, gold: 17),
            TapeRecords.RewardClaim(++a, 2, Spgn.RewardType.Card, "CARD.ZAP", upgraded: true),
            TapeRecords.RewardClaim(++a, 3, Spgn.RewardType.Potion, skipped: true),
            TapeRecords.RewardClaim(++a, 4, Spgn.RewardType.RemoveCard, deckIndices: new[] { 4 }),
            TapeRecords.Aux(++a, AuxRecord.ShopPurchase, 1, "CARD.CHARGE", "card", gold: 78),
            TapeRecords.ShopBuy(++a, ShopEntryKind.CharacterCard, 3, "CARD.CHARGE", 78, false, null),
            TapeRecords.ShopBuy(++a, ShopEntryKind.CardRemoval, 0, null, 75, null, new[] { 0 }),
            TapeRecords.Aux(++a, AuxRecord.RestOption, 1, "SMITH"),
            TapeRecords.RestOption(++a, "SMITH", new[] { 13 }, true),
            TapeRecords.PlayResolved(++a, 5, "ZAP"),
            TapeRecords.Fault(++a, "test fault"),
            TapeRecords.Session(1, 1_790_000_100, rng, players),
            TapeRecords.Boundary(2, BoundaryType.RunEnd, rng, players, 2, 0, "CombatRoom",
                state: TapeRecords.StateAnchor(0, 80, 116, 0x1234, new List<string>(), 2, new List<string> { "RELIC.A", "RELIC.B" })),
        };
    }

    private static readonly FinalizeInfo SampleEnd = new()
    {
        Result = TapeResult.Defeat, Floor = 2, Score = 22, Act = 0, Sessions = 2, Rollbacks = 0, Faults = 1, Incomplete = true,
    };

    private static SpgnTape BuildSample(out byte[] bytes)
    {
        var records = SampleRecords().Select(r => CborEncoder.Encode(r)).ToList();
        bytes = TapeBuilder.Build(TapeBuilder.Header(SamplePreamble(), SampleEnd), records);
        return SpgnTape.Parse(bytes);
    }

    [Fact]
    public void ContainerParsesWithValidCrc()
    {
        var tape = BuildSample(out byte[] bytes);
        Assert.True(tape.CrcValid);
        Assert.Equal(0, tape.FormatMajor);
        Assert.Equal(2, tape.FormatMinor);
        Assert.Equal("SPGN", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(SampleRecords().Count, tape.Records.Count);

        bytes[20] ^= 0xFF; // flip a header byte
        Assert.False(SpgnTape.Parse(bytes).CrcValid);
    }

    [Fact]
    public void HeaderFieldsRoundTrip()
    {
        var h = BuildSample(out _).Header;
        Assert.Equal("TESTSEED1234", h.Seed);
        Assert.Equal("v0.113.0", h.GameVersion);
        Assert.Equal(new[] { new TapeMod("CairnRecorder", "0.1.0"), new TapeMod("UltimateCustomRun", "1.99.0") }, h.Mods);
        Assert.Equal(new[] { "CHARACTER.DEFECT" }, h.RunParams.Characters);
        Assert.Equal(5, h.RunParams.Ascension);
        Assert.Equal(1, h.RunParams.GameMode);
        Assert.Equal(new[] { "MODIFIER.SEALED_DECK" }, h.RunParams.Modifiers);
        Assert.True(h.Raw.Map(5)!.Bool(7));
        Assert.Equal(TapeResult.Defeat, h.Result);
        Assert.Equal(2, h.ClaimedFloor);
        Assert.Equal(22, h.ClaimedScore);
        Assert.Equal(2, h.Sessions);
        Assert.Equal(1, h.Faults);
        Assert.True(h.Incomplete);
        Assert.False(h.Multiplayer);
        Assert.Equal(0xAF1EFD73u, h.ModelIdHash);
        Assert.Equal("abc12345", h.GitCommit);
        Assert.Equal(new[] { "EPOCH.A" }, h.LockedEpochs);
        Assert.Equal(new[] { "ENCOUNTER.X", "ENCOUNTER.Y" }, h.UnseenEncounters);
        Assert.Equal("net:v0.113.0", h.Raw.String(103));
        Assert.False(h.Raw.Map(9)!.Bool(7));
        Assert.Equal(new object[] { Recorder.Name, Recorder.Version }, h.Raw.List(6)!.ToArray());
    }

    [Fact]
    public void EveryRecordKindReadsBackAsItsTypedRecord()
    {
        var r = BuildSample(out _).Records;
        Assert.Equal(RecordKind.Preamble, r[0].Kind);
        Assert.Equal("TESTSEED1234", r[0].Raw.String(1));

        var ids = Assert.IsType<NetIdTableRecord>(r[1]);
        Assert.Equal(new[] { "CARD", "RELIC" }, ids.Table.Categories);
        Assert.Equal("ZAP", ids.Table.Entry(2));
        Assert.Equal(11, ids.Table.EntryIdBits);
        Assert.Equal(0xAF1EFD73u, ids.Table.Hash);

        var start = Assert.IsType<BoundaryRecord>(r[2]);
        Assert.Equal(BoundaryType.RunStart, start.Type);
        Assert.Equal(410, start.RunRng![0]);
        Assert.Equal(120, start.PlayerRng![1][0]);
        Assert.Equal(75, start.State!.Hp);

        var enter = Assert.IsType<BoundaryRecord>(r[3]);
        Assert.Equal("EVENT.NEOW", enter.Event);
        Assert.Equal(0x1234u, enter.State!.DeckCrc);
        Assert.Equal(new[] { "POTION.X" }, enter.State.Potions);

        var ev = Assert.IsType<AuxRecord>(r[4]);
        Assert.Equal(AuxRecord.EventOption, ev.AuxType);
        Assert.Equal(2, ev.OptionIndex);
        Assert.Equal("NEOW.pages.INITIAL.options.X|RELIC.Y", ev.Data2Text);

        var choice = Assert.IsType<ChoiceRecord>(r[5]);
        Assert.Equal(7u, choice.ChoiceId);
        Assert.Equal(new[] { 2 }, choice.Indexes);
        Assert.Equal("NEOW.EVENT.description", choice.EventPage);

        var action = Assert.IsType<ActionRecord>(r[6]);
        Assert.Equal("NetVoteForMapCoordAction", action.TypeName);
        Assert.Equal(11, action.TypeId);
        Assert.Equal(6, action.Payload.Length);
        Assert.Equal(1ul, action.Owner);

        var exit = Assert.IsType<BoundaryRecord>(r[7]);
        Assert.Null(exit.RunRng);
        Assert.NotNull(exit.State);

        Assert.Equal("ENCOUNTER.SEAPUNK_WEAK", Assert.IsType<BoundaryRecord>(r[8]).Data);
        var turn = Assert.IsType<BoundaryRecord>(r[9]);
        Assert.Equal(BoundaryType.TurnStart, turn.Type);
        Assert.Null(turn.State);

        var checksum = Assert.IsType<ChecksumRecord>(r[10]);
        Assert.Equal(1761626662u, checksum.Value);
        Assert.Equal(r[9].Anchor, checksum.Anchor);

        Assert.Equal(AuxRecord.HookAction, Assert.IsType<AuxRecord>(r[11]).AuxType);
        Assert.Equal(17, Assert.IsType<RewardClaimRecord>(r[12]).Gold);
        var card = Assert.IsType<RewardClaimRecord>(r[13]);
        Assert.Equal(("CARD.ZAP", true), (card.Model, card.Upgraded));
        Assert.True(Assert.IsType<RewardClaimRecord>(r[14]).Skipped);
        Assert.Equal(new[] { 4 }, Assert.IsType<RewardClaimRecord>(r[15]).DeckIndices);
        Assert.Equal(78, Assert.IsType<AuxRecord>(r[16]).Gold);
        var buy = Assert.IsType<ShopBuyRecord>(r[17]);
        Assert.Equal((ShopEntryKind.CharacterCard, 3, "CARD.CHARGE", 78), (buy.EntryKind, buy.Slot, buy.Model, buy.Price));
        Assert.Equal(new[] { 0 }, Assert.IsType<ShopBuyRecord>(r[18]).DeckIndices);
        Assert.Equal("SMITH", Assert.IsType<AuxRecord>(r[19]).DataText);
        var rest = Assert.IsType<RestOptionRecord>(r[20]);
        Assert.Equal(("SMITH", true), (rest.Option, rest.Success));
        Assert.Equal(new[] { 13 }, rest.DeckIndices);
        Assert.Equal("ZAP", Assert.IsType<PlayResolvedRecord>(r[21]).Model);
        Assert.Equal("test fault", Assert.IsType<FaultRecord>(r[22]).Message);
        var session = Assert.IsType<SessionRecord>(r[23]);
        Assert.Equal(1_790_000_100, session.ResumedAtUnix);
        Assert.Equal(1, session.Anchor);
        var end = Assert.IsType<BoundaryRecord>(r[24]);
        Assert.Equal(BoundaryType.RunEnd, end.Type);
        Assert.Equal(new[] { "RELIC.A", "RELIC.B" }, end.State!.Relics);
    }

    [Fact]
    public void ReplayScriptReadsTheSessionAsASaveAndResume()
    {
        // The replayer treats records between the last room entry and a session record as undone by the reload.
        var steps = ReplayScript.Build(BuildSample(out _)).Steps;
        Assert.All(steps.Skip(4).Take(19), s => Assert.Equal(StepRole.Discarded, s.Role));
        Assert.Equal(StepRole.Checkpoint, steps[3].Role);
        Assert.Equal(StepRole.Checkpoint, steps[24].Role);
    }

    [Fact]
    public void FileNameFollowsTheConvention()
    {
        Assert.Equal("ABC123_20261114T220102Z_victory.spgn",
            TapeBuilder.FileName("ABC123", new DateTime(2026, 11, 14, 22, 1, 2, DateTimeKind.Utc), TapeResult.Victory));
    }

    [Fact]
    public void JournalWritesFlushesAndReadsBack()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cairn-recorder-tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "run.journal");
        try
        {
            var records = SampleRecords().Select(r => CborEncoder.Encode(r)).ToList();
            using (var writer = new JournalWriter(path))
            {
                foreach (byte[] rec in records) Assert.True(writer.Append(rec));
                Assert.True(writer.Drain(TimeSpan.FromSeconds(10)));
                // Flushed per record: the file is complete while the writer is still open.
                var live = JournalReader.Read(path);
                Assert.Equal(records.Count, live.Records.Count);
            }
            var journal = JournalReader.Read(path);
            Assert.Equal(0, journal.DroppedTailBytes);
            Assert.Equal(records, journal.Records);

            var (bytes, tape) = TapeBuilder.FromJournal(journal, summary =>
            {
                Assert.Equal(2, summary.Sessions);
                Assert.Equal(1, summary.Faults);
                Assert.True(summary.HasRunEnd);
                Assert.Equal(2, summary.LastFloor);
                return new FinalizeInfo { Result = TapeResult.Defeat, Sessions = summary.Sessions, Faults = summary.Faults, Incomplete = true };
            });
            Assert.True(SpgnTape.Parse(bytes).CrcValid);
            Assert.Equal(records.Count, tape.Records.Count);
            Assert.Equal("TESTSEED1234", tape.Header.Seed);
            Assert.True(tape.Header.Raw.Map(5)!.Bool(7));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void SummaryReportsAMissingRunEndBoundary()
    {
        // Recorder 0.1.0 never wrote the run-end boundary; finalizing uses HasRunEnd to mark such tapes incomplete.
        string dir = Path.Combine(Path.GetTempPath(), "cairn-recorder-tests", Guid.NewGuid().ToString("N"));
        string path = Path.Combine(dir, "run.journal");
        try
        {
            // The run-end boundary is the last sample record.
            var records = SampleRecords().SkipLast(1).Select(r => CborEncoder.Encode(r)).ToList();
            using (var writer = new JournalWriter(path))
            {
                foreach (byte[] rec in records) Assert.True(writer.Append(rec));
                Assert.True(writer.Drain(TimeSpan.FromSeconds(10)));
            }
            Assert.False(JournalSummary.Of(JournalReader.Read(path)).HasRunEnd);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void JournalDropsATruncatedLastRecord()
    {
        var records = SampleRecords().Select(r => CborEncoder.Encode(r)).ToList();
        var all = records.SelectMany(b => b).ToArray();
        // Cut the last record in half, as a crash mid-write would.
        int cut = records[^1].Length / 2;
        var journal = JournalReader.Read(all[..^cut]);
        Assert.Equal(records.Count - 1, journal.Records.Count);
        Assert.Equal(records[^1].Length - cut, journal.DroppedTailBytes);
        var (_, tape) = TapeBuilder.FromJournal(journal, s => new FinalizeInfo { Rollbacks = 1, Incomplete = true });
        Assert.Equal(1, tape.Header.Rollbacks);
    }

    [Fact]
    public void SummaryCountsDiscardedDecisionsWithTheReplayerRules()
    {
        // Between the room entry (#3) and the session (#23): event option, choice, map vote, gold claim,
        // card-removal claim, two shop buys and the rest option are decisions; the rest is information.
        var journal = JournalReader.Read(SampleRecords().SelectMany(r => CborEncoder.Encode(r)).ToArray());
        var summary = JournalSummary.Of(journal);
        Assert.Equal(8, summary.DiscardedDecisions);
        // The session's RNG counters equal the highest recorded ones, so it is not a rollback.
        Assert.Equal(0, summary.Rollbacks);
        var (_, tape) = TapeBuilder.FromJournal(journal, s => new FinalizeInfo { DiscardedDecisions = s.DiscardedDecisions });
        Assert.Equal(8, tape.Header.Raw.Map(9)!.Int(3));
    }

    [Fact]
    public void SummaryCountsResumesThatWentBackInTimeAsRollbacks()
    {
        var player = new Dictionary<ulong, IReadOnlyDictionary<int, long>> { { 1, new Dictionary<int, long> { { 0, 0 } } } };
        var records = new List<CMap>
        {
            TapeRecords.Preamble(SamplePreamble()),
            TapeRecords.Boundary(1, BoundaryType.RoomEnter, new Dictionary<int, long> { { 0, 10 }, { 1, 5 } }, player, 1, 0, "CombatRoom"),
            TapeRecords.Boundary(2, BoundaryType.CombatEnd, new Dictionary<int, long> { { 0, 14 }, { 1, 5 } }, player, 1, 0, "CombatRoom"),
            // Save and quit after the combat: the reload restores the room-entry counters, which is a rollback.
            TapeRecords.Session(1, 1, new Dictionary<int, long> { { 0, 10 }, { 1, 5 } }, player),
            TapeRecords.Boundary(2, BoundaryType.CombatEnd, new Dictionary<int, long> { { 0, 14 }, { 1, 5 } }, player, 1, 0, "CombatRoom"),
            // A resume with nothing undone is not a rollback.
            TapeRecords.Session(1, 2, new Dictionary<int, long> { { 0, 14 }, { 1, 5 } }, player),
        };
        var summary = JournalSummary.Of(JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray()));
        Assert.Equal(1, summary.Rollbacks);
        Assert.Equal(3, summary.Sessions);
    }

    [Theory]
    [InlineData("v0.111.0", true)]
    [InlineData("v0.113.0", true)]
    [InlineData("v0.113.1", true)]
    [InlineData("v0.114.0", true)]
    [InlineData("v0.112.0", false)]
    [InlineData("v0.113.2", false)]
    [InlineData("UNKNOWN", false)]
    public void OnlyBuiltVersionsAreAudited(string version, bool audited)
    {
        Assert.Equal(audited, Recorder.IsAudited(version));
        var preamble = new PreambleInfo { Seed = "S", GameVersion = version, UnauditedVersion = !Recorder.IsAudited(version) };
        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(preamble, new FinalizeInfo()),
            new[] { CborEncoder.Encode(TapeRecords.Preamble(preamble)) }));
        Assert.Equal(!audited, tape.Header.Raw.Map(9)!.Bool(7));
        Assert.Equal(!audited, tape.Records[0].Raw.Bool(11));
    }

    [Fact]
    public void CardUpgradeClaimsUseRewardTypeSeven()
    {
        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(SamplePreamble(), new FinalizeInfo()), new[]
        {
            CborEncoder.Encode(TapeRecords.RewardClaim(1, 8, TapeRecords.CardUpgradeRewardType, deckIndices: new[] { 3 })),
            CborEncoder.Encode(TapeRecords.RewardClaim(2, 8, TapeRecords.CardUpgradeRewardType, skipped: true)),
        }));
        var claim = Assert.IsType<RewardClaimRecord>(tape.Records[0]);
        Assert.Equal(7, (int)claim.Type);
        Assert.Equal(8, claim.SetIndex);
        Assert.Equal(new[] { 3 }, claim.DeckIndices);
        Assert.True(Assert.IsType<RewardClaimRecord>(tape.Records[1]).Skipped);
    }

    [Fact]
    public void JournalWithoutPreambleIsRejected()
    {
        var journal = JournalReader.Read(CborEncoder.Encode(TapeRecords.Fault(1, "x")));
        Assert.Throws<InvalidDataException>(() => TapeBuilder.FromJournal(journal, _ => new FinalizeInfo()));
    }
}
