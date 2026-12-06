using Spgn;
using Xunit;

namespace CairnPlayback.Tests;

/// <summary>
/// A mod that saves the run right after a pick on its own screen (E13 part E): a save and exit after that resumes with
/// the pick made, so the pick is not discarded. The ModState change record (kind 14, occasion 3) the recorder writes after
/// that save marks it. Copies the record sequence of VW1VLVVB5EQU #643-#649 (ARAM: Mayhem's act-2 rune pick, then a save
/// and exit).
/// </summary>
public class ModChoiceResumeTests
{
    private static Dictionary<object, object?> Pick() => new()
    {
        [0L] = (long)RecordKind.ModChoice, [2L] = 1L, [5L] = "Some.Mod.PickScreen",
        [8L] = new Dictionary<object, object?> { [1L] = 1L, [2L] = new List<object?> { "RELIC.SOME_RELIC" } },
    };

    private static Dictionary<object, object?> ChangedAfterSave() => new() { [0L] = 14L, [2L] = 3L };

    private static ReplayScript Build(bool changeRecord)
    {
        var records = new List<Dictionary<object, object?>>
        {
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 17, "MapRoom"),
            SyntheticTape.Boundary(BoundaryType.ActEnter, 17, "MapRoom"),
            Pick(),
        };
        if (changeRecord) records.Add(ChangedAfterSave());
        records.Add(SyntheticTape.Session());
        records.Add(SyntheticTape.Boundary(BoundaryType.RunStart, 17));
        records.Add(SyntheticTape.Boundary(BoundaryType.RoomEnter, 17, "MapRoom"));
        return ReplayScript.Build(SyntheticTape.Build(records.ToArray()));
    }

    [Fact]
    public void APickTheModSavedStandsAfterTheResume()
    {
        var script = Build(changeRecord: true);
        Assert.Equal(StepRole.Input, script.Steps.Single(s => s.Record is ModChoiceRecord).Role);
        Assert.NotEqual(StepRole.Discarded, script.Steps.Single(s => s.Record.KindValue == 14).Role);
    }

    [Fact]
    public void WithoutASaveAfterThePickTheResumeDiscardsIt()
    {
        var script = Build(changeRecord: false);
        Assert.Equal(StepRole.Discarded, script.Steps.Single(s => s.Record is ModChoiceRecord).Role);
    }
}
