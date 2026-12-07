using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Spgn;
using Xunit;

/// <summary>
/// An Ancient event saves the run when it finishes, so an option taken before a save and exit stands after the resume
/// (WY8S4RELNUH2 floor 34, Tanx's WAR_HAMMER, Spirebird v0.111.0). Other events restart on reload, and their options
/// are recorded again (GF3JAA623YPV floor 10). See <c>ReplayScript.KeptEventOptions</c>. The synthetic tapes below
/// copy those record sequences, so the rule is tested without the user's tapes.
/// </summary>
public class AncientSaveTests
{
    [TapeFact("WY8S4RELNUH2")]
    public void AnAncientOptionBeforeSaveAndExitIsReplayed()
    {
        var script = ReplayScript.Build(SpgnTape.Load(TestTapes.Find("WY8S4RELNUH2")!));
        var option = script.Steps.Single(s => s.Record is AuxRecord { AuxType: AuxRecord.EventOption } a && a.DataText == "EVENT.TANX");
        Assert.Equal(StepRole.Input, option.Role);
    }

    [Fact]
    public void OptionStandsWhenTheResumeShowsNoOption()
    {
        // WY8S4RELNUH2 #2322-#2331.
        var script = ReplayScript.Build(SyntheticTape.Build(
            SyntheticTape.Boundary(BoundaryType.RoomExit, 33),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 34, "EventRoom"),
            SyntheticTape.EventOption("EVENT.TANX", 1),
            SyntheticTape.Session(),
            SyntheticTape.Boundary(BoundaryType.RunStart, 34),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 34, "EventRoom"),
            SyntheticTape.Boundary(BoundaryType.RoomExit, 34)));
        Assert.Equal(StepRole.Input, script.Steps[2].Role);
        Assert.Equal(StepRole.ResumeEcho, script.Steps[5].Role);
    }

    [Fact]
    public void OptionsRecordedAgainAfterTheResumeReplaceTheFirstPass()
    {
        var script = ReplayScript.Build(SyntheticTape.Build(
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 10, "EventRoom"),
            SyntheticTape.EventOption("EVENT.DENSE_VEGETATION", 0),
            SyntheticTape.Session(),
            SyntheticTape.Boundary(BoundaryType.RunStart, 10),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 10, "EventRoom"),
            SyntheticTape.EventOption("EVENT.DENSE_VEGETATION", 0),
            SyntheticTape.Boundary(BoundaryType.RoomExit, 10)));
        Assert.Equal(StepRole.Discarded, script.Steps[1].Role);
        Assert.Equal(StepRole.Input, script.Steps[5].Role);
    }

    [Fact]
    public void QuittingInAnEventCombatStillReloadsTheEvent()
    {
        // GF3JAA623YPV floor 10: an event's fight, quit during the combat; the resume echoes the event room.
        var script = ReplayScript.Build(SyntheticTape.Build(
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 10, "EventRoom"),
            SyntheticTape.EventOption("EVENT.DENSE_VEGETATION", 1),
            SyntheticTape.Boundary(BoundaryType.CombatStart, 10, "CombatRoom"),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 10, "CombatRoom"),
            SyntheticTape.Session(),
            SyntheticTape.Boundary(BoundaryType.RunStart, 10),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 10, "EventRoom"),
            SyntheticTape.Boundary(BoundaryType.RoomExit, 10)));
        Assert.Equal(StepRole.Discarded, script.Steps[1].Role);
    }

    [Fact]
    public void AnOtherRoomAfterTheResumeDiscardsAsBefore()
    {
        // Quitting in a combat room reloads that room: the event option of an earlier floor is not involved.
        var script = ReplayScript.Build(SyntheticTape.Build(
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 5, "CombatRoom"),
            SyntheticTape.EventOption("EVENT.X", 0),
            SyntheticTape.Session(),
            SyntheticTape.Boundary(BoundaryType.RunStart, 5),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 5, "CombatRoom")));
        Assert.Equal(StepRole.Discarded, script.Steps[1].Role);
    }
}

/// <summary>A tape with the header of a committed test vector and a body of hand-written records.</summary>
internal static class SyntheticTape
{
    public static SpgnTape Build(params Dictionary<object, object?>[] records) => Build(null, records);

    /// <param name="editHeader">Changes the vector's header before the tape is written.</param>
    public static SpgnTape Build(Action<Dictionary<object, object?>>? editHeader, params Dictionary<object, object?>[] records) =>
        SpgnTape.Parse(Bytes(editHeader, records));

    /// <summary>The file bytes of the tape <c>Build</c> returns, to write it to disk.</summary>
    public static byte[] Bytes(Action<Dictionary<object, object?>>? editHeader, params Dictionary<object, object?>[] records)
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Vectors", "cairn-console.spgn"));
        int headerLength = (int)BitConverter.ToUInt32(bytes, 6);
        var body = Cbor.Encode(records.Cast<object?>().ToList());
        var header = (Dictionary<object, object?>)new CborReader(bytes, 10).Read()!;
        editHeader?.Invoke(header);
        var encoded = Cbor.Encode(header);
        var output = new List<byte>(bytes.AsSpan(0, 6).ToArray());
        output.AddRange(BitConverter.GetBytes((uint)encoded.Length));
        output.AddRange(encoded);
        output.Add((byte)'V');
        output.AddRange(BitConverter.GetBytes((uint)body.Length));
        output.AddRange(body);
        output.AddRange(BitConverter.GetBytes(Crc32C.Compute(output.ToArray())));
        return output.ToArray();
    }

    public static Dictionary<object, object?> Boundary(BoundaryType type, int floor, string? room = null)
    {
        var r = new Dictionary<object, object?> { [0L] = (long)RecordKind.Boundary, [2L] = (long)type, [5L] = (long)floor };
        if (room != null) r[7L] = room;
        return r;
    }

    public static Dictionary<object, object?> EventOption(string evt, int option) => new()
    {
        [0L] = (long)RecordKind.Aux, [2L] = AuxRecord.EventOption, [3L] = 1L, [4L] = evt, [5L] = (long)option,
    };

    public static Dictionary<object, object?> Session() => new()
    {
        [0L] = (long)RecordKind.Session, [2L] = 0L, [3L] = new Dictionary<object, object?>(),
    };
}
