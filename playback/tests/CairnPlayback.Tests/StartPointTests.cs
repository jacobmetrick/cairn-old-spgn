using Spgn;
using Xunit;

/// <summary>
/// Starting a replay from a save (<see cref="StartPoint"/>, <see cref="ReplayScript.StartingAt"/>): the save belongs
/// inside a map move, so the replay starts at the new room's first record, the one after the old room's RoomExit.
/// </summary>
public class StartPointTests
{
    private const string Solo = "N5WQALPVD6BR";

    /// <summary>The first record of each room entered by a map move: the one after the RoomExit that follows the move.</summary>
    private static List<int> RoomStarts(SpgnTape tape)
    {
        var starts = new List<int>();
        var records = tape.Records;
        for (int i = 0; i < records.Count; i++)
        {
            if (records[i] is not ActionRecord { TypeName: "NetMoveToMapCoordAction" }) continue;
            for (int j = i + 1; j < records.Count && j < i + 16; j++)
            {
                if (records[j] is BoundaryRecord { Type: BoundaryType.RoomExit }) { starts.Add(records[j + 1].Index); break; }
                if (records[j] is BoundaryRecord { Type: BoundaryType.RoomEnter }) break;
            }
        }
        return starts;
    }

    [TapeFact(Solo)]
    public void StepsBeforeTheStartAreDiscardedAndTheRestKeepTheirRoles()
    {
        var full = ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Solo)));
        int start = RoomStarts(full.Tape!)[10];
        var script = full.StartingAt(start);
        Assert.Equal(start, script.StartRecord);
        Assert.Null(full.StartRecord);
        Assert.Equal(full.DecisionCount, script.DecisionCount);
        Assert.Equal(full.Steps.Count, script.Steps.Count);
        for (int i = 0; i < full.Steps.Count; i++)
        {
            var (before, after) = (full.Steps[i], script.Steps[i]);
            Assert.Same(before.Record, after.Record);
            Assert.Equal(before.Number, after.Number);
            Assert.Equal(before.Record.Index < start ? StepRole.Discarded : before.Role, after.Role);
        }
        Assert.Contains(script.Steps, s => s.Record.Index >= start && s.IsDecision);
    }

    [TapeFact(Solo)]
    public void AStartInsideARoomIsRefused()
    {
        var full = ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Solo)));
        // The first decision after a room's entry boundary is inside that room.
        int start = RoomStarts(full.Tape!)[10];
        var inside = full.Steps.First(s => s.Record.Index > start && s.IsDecision).Record.Index;
        var next = full.Steps.First(s => s.Record.Index > inside && s.IsDecision).Record.Index;
        Assert.Throws<ArgumentException>(() => full.StartingAt(next));
        Assert.Throws<ArgumentOutOfRangeException>(() => full.StartingAt(full.Tape!.Records[^1].Index + 1000));
    }

    private const string Blitz = "BHZSEBQ0SHYG";

    /// <summary>
    /// Blitz (BHZSEBQ0SHYG, v0.114.0): EnterAct moves to the act's Ancient itself, so the act entry is recorded after
    /// the Ancient's room entry, where a start from the save made in that move begins. A load never runs EnterAct.
    /// </summary>
    [TapeFact(Blitz)]
    public void ABlitzAncientStartDropsTheActEntryALoadDoesNotRepeat()
    {
        var full = ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Blitz)));
        var records = full.Tape!.Records;
        var starts = new List<int>();
        for (int i = 0; i + 1 < records.Count; i++)
            if (records[i] is BoundaryRecord { Type: BoundaryType.RoomEnter, Room: "EventRoom" }
                && records[i + 1] is BoundaryRecord { Type: BoundaryType.ActEnter } && i > 10)
                starts.Add(records[i].Index);
        Assert.Equal(2, starts.Count);
        foreach (int start in starts)
        {
            var script = full.StartingAt(start);
            int firstDecision = script.Steps.First(s => s.Record.Index >= start && s.IsDecision).Record.Index;
            var actEnter = script.Steps.Single(s => s.Record.Index > start && s.Record.Index < firstDecision
                && s.Record is BoundaryRecord { Type: BoundaryType.ActEnter });
            Assert.Equal(StepRole.Discarded, actEnter.Role);
            Assert.NotEqual(StepRole.Discarded, script.Steps.Single(s => s.Record.Index == start).Role);
            for (int i = 0; i < full.Steps.Count; i++)
                if (full.Steps[i].Record.Index > firstDecision)
                    Assert.Equal(full.Steps[i].Role, script.Steps[i].Role);
        }
    }

    [Fact]
    public void AStartFileRoundTrips()
    {
        string dir = Directory.CreateTempSubdirectory("cairnstart").FullName;
        try
        {
            string tape = Path.Combine(dir, "SEED_20261203T000000Z_defeat.spgn");
            File.WriteAllBytes(tape, Array.Empty<byte>());
            string file = Path.Combine(dir, "SEED_floor2" + StartPoint.Suffix);
            var start = new StartPoint(10, """{"schema_version":22,"players":[{"net_id":1}]}""", "a test");
            StartPoint.Save(file, Path.GetFileName(tape), start);
            var (tapePath, read) = StartPoint.Load(file);
            Assert.Equal(Path.GetFullPath(tape), tapePath);
            Assert.Equal(10, read.Record);
            Assert.Equal("a test", read.Source);
            Assert.Contains("\"schema_version\":22", read.SaveJson);
            File.WriteAllText(file, """{"format":"other","tape":"x.spgn","record":1,"save":{}}""");
            Assert.Throws<InvalidDataException>(() => StartPoint.Load(file));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>A save at a fight's end (the room finished) puts the run on the reward screen: a replay can start at the
    /// record after the fight's CombatEnd, and the reward decisions after it stay decisions (§8.11).</summary>
    [TapeFact(Solo)]
    public void AStartRightAfterAFightsEndIsAllowed()
    {
        var full = ReplayScript.Build(SpgnTape.Load(TestTapes.Path(Solo)), null);
        var records = full.Tape!.Records;
        int k = records.ToList().FindIndex(r => r is BoundaryRecord { Type: BoundaryType.CombatEnd });
        Assert.True(k >= 0 && k + 1 < records.Count);
        int start = records[k + 1].Index;
        Assert.True(full.AfterFightEnd(start));
        Assert.False(full.AfterFightEnd(records[k].Index));
        var script = full.StartingAt(start);
        Assert.Equal(start, script.StartRecord);
        Assert.All(script.Steps.Where(s => s.Record.Index < start), s => Assert.Equal(StepRole.Discarded, s.Role));
        Assert.Contains(script.Steps, s => s.Record.Index >= start && s.IsDecision);
    }
}
