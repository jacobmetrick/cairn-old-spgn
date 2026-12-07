using System.Text.Json;
using System.Text.Json.Nodes;
using CairnPlayback;
using MegaCrit.Sts2.Core.Saves.Runs;
using Spgn;
using Xunit;

/// <summary>
/// Cairn E13 part B, occasion 3 in Playback: a tape with an occasion 1 record and several change records builds up the
/// recorded mod state (key 3 changes, key 7 removals, modifiers left out for E10 taken from E10), and a disappeared
/// saved property is cleared to the value at which the game leaves it out of the save.
/// </summary>
public class ModStateChangeTests
{
    private static object? ToCbor(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => o.ToDictionary(kv => (object)kv.Key, kv => ToCbor(kv.Value)),
        JsonArray a => a.Select(ToCbor).ToList(),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when v.TryGetValue(out long l) => l,
            JsonValueKind.Number => v.GetValue<double>(),
            _ => null,
        },
        _ => null,
    };

    private static Dictionary<object, object?> ModState(long anchor, int occasion, (string Pointer, string Json)[] entries, string[][]? removed = null)
    {
        var record = new Dictionary<object, object?> { [0L] = 14L, [1L] = anchor, [2L] = (long)occasion };
        if (entries.Length > 0)
            record[3L] = entries.Select(e => (object?)new Dictionary<object, object?> { [1L] = e.Pointer, [3L] = ToCbor(JsonNode.Parse(e.Json)) }).ToList();
        if (removed != null) record[7L] = removed.Select(r => (object?)r.Cast<object?>().ToList()).ToList();
        return record;
    }

    /// <summary>Two modifiers; E10 has settings for the first (ARAM: Mayhem's, here made up).</summary>
    private static void WithModifierSettings(Dictionary<object, object?> header)
    {
        var runParams = (Dictionary<object, object?>)header[5L]!;
        runParams[4L] = new List<object?> { "MODIFIER.HEXTECH_MAYHEM_MODIFIER", "MODIFIER.SEALED_DECK" };
        runParams[8L] = new List<object?>
        {
            new Dictionary<object, object?>
            {
                [1L] = new Dictionary<object, object?> { ["ActState"] = 1L },
                [3L] = new Dictionary<object, object?> { ["Config"] = "{\"hex\":3}" },
            },
            null,
        };
    }

    private static string Canon(IEnumerable<SaveEntry> state) =>
        string.Join("\n", state.OrderBy(e => e.Pointer, StringComparer.Ordinal).Select(e => e.DigestLine));

    [Fact]
    public void OccasionOneThenChangesBuildUpTheRecordedState()
    {
        var tape = SyntheticTape.Build(WithModifierSettings,
            // Occasion 1: the modifier equal to E10 is left out; one mod relic.
            ModState(1, 1, new[] { ("/players/0/relics/1", """{"props":{"ints":[{"name":"Charges","value":2},{"name":"Gone","value":7}]},"_old":true}""") }),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 1, "MonsterRoom"),
            // A change to the skipped modifier: only that saved property.
            ModState(2, 3, new[] { ("/modifiers/0", """{"props":{"ints":[{"name":"ActState","value":2}]}}""") }),
            // A mid-room save: a new relic, a saved property and a member gone.
            ModState(3, 3, new[] { ("/players/0/relics/3", """{"props":{"bools":[{"name":"Used","value":false}]}}""") },
                new[] { new[] { "/players/0/relics/1", "props", "Gone" }, new[] { "/players/0/relics/1", "_old" } }),
            SyntheticTape.Boundary(BoundaryType.RoomEnter, 2, "MonsterRoom"),
            // The new relic changes and the modifier's string property disappears; a whole entry is gone.
            ModState(4, 3, new[] { ("/players/0/relics/3", """{"props":{"bools":[{"name":"Used","value":true}]}}""") },
                new[] { new[] { "/modifiers/0", "props", "Config" }, new[] { "/players/0/relics/1" } }));

        var records = tape.Records.Select(TapeModState.From).OfType<TapeModState>().ToList();
        Assert.Equal(new[] { 1, 3, 3, 3 }, records.Select(r => r.Occasion));
        Assert.Equal(new[] { "/players/0/relics/1|props|Gone", "/players/0/relics/1|_old" }, records[2].Removed.Select(r => string.Join("|", r)));

        var builtUp = new ModStateBuiltUp(tape.Header.RunParams.ModifierProps);
        builtUp.Apply(records[0]);
        Assert.Equal(
            "/modifiers/0\t" + """{"props":{"ints":[{"name":"ActState","value":1}],"strings":[{"name":"Config","value":"{\"hex\":3}"}]}}""" + "\n" +
            "/players/0/relics/1\t" + """{"props":{"ints":[{"name":"Charges","value":2},{"name":"Gone","value":7}]},"_old":true}""",
            Canon(builtUp.State));
        builtUp.Apply(records[1]);
        Assert.Contains("""{"name":"ActState","value":2}],"strings":[{"name":"Config""", Canon(builtUp.State));
        builtUp.Apply(records[2]);
        Assert.Equal(
            "/modifiers/0\t" + """{"props":{"ints":[{"name":"ActState","value":2}],"strings":[{"name":"Config","value":"{\"hex\":3}"}]}}""" + "\n" +
            "/players/0/relics/1\t" + """{"props":{"ints":[{"name":"Charges","value":2}]}}""" + "\n" +
            "/players/0/relics/3\t" + """{"props":{"bools":[{"name":"Used","value":false}]}}""",
            Canon(builtUp.State));
        builtUp.Apply(records[3]);
        Assert.Equal(
            "/modifiers/0\t" + """{"props":{"ints":[{"name":"ActState","value":2}]}}""" + "\n" +
            "/players/0/relics/3\t" + """{"props":{"bools":[{"name":"Used","value":true}]}}""",
            Canon(builtUp.State));

        // A resume (occasion 2) starts the state again from its own entries, E10's modifier included.
        var resume = SyntheticTape.Build(WithModifierSettings, ModState(1, 1, Array.Empty<(string, string)>()),
            ModState(2, 3, new[] { ("", """{"_x":1}""") }), ModState(3, 2, new[] { ("", """{"_x":2}""") }));
        var again = new ModStateBuiltUp(resume.Header.RunParams.ModifierProps);
        foreach (var r in resume.Records.Select(TapeModState.From).OfType<TapeModState>()) again.Apply(r);
        Assert.Equal(new[] { "", "/modifiers/0" }, again.State.Select(e => e.Pointer));
        Assert.Equal("""{"_x":2}""", again.State[0].Members.ToJsonString());
    }

    [Fact]
    public void Key7ItemsOfAnotherShapeAreSkipped()
    {
        var removed = TapeModState.RemovedIn(new List<object?>
        {
            new List<object?> { "/a" }, new List<object?> { "/a", "m" }, new List<object?> { "/a", "props", "P" },
            new List<object?> { "/a", "other", "P" }, new List<object?>(), new List<object?> { "/a", 3L }, "not a list",
            new List<object?> { "/a", "props", "P", "extra" },
        });
        Assert.Equal(new[] { "/a", "/a|m", "/a|props|P" }, removed.Select(r => string.Join("|", r)));
    }

    [Fact]
    public void ApplyingTakesRemovalsThenChangesAndMovesAPropertyBetweenGroups()
    {
        static SaveEntry E(string pointer, string json) => new(pointer, null, JsonNode.Parse(json)!.AsObject());
        var state = new[] { E("/modifiers/0", """{"props":{"ints":[{"name":"P","value":1},{"name":"Q","value":2}]}}""") };
        var applied = ModStateChanges.Apply(state, new[] { E("/modifiers/0", """{"props":{"strings":[{"name":"P","value":"1"}]}}""") },
            new IReadOnlyList<string>[] { new[] { "/missing" } });
        Assert.Equal("""{"props":{"ints":[{"name":"Q","value":2}],"strings":[{"name":"P","value":"1"}]}}""", applied.Single().Members.ToJsonString());
        // The input is not changed; a removed whole props member and an entry left empty go.
        Assert.Equal(2, ((JsonArray)state[0].Members["props"]!["ints"]!).Count);
        Assert.Empty(ModStateChanges.Apply(state, Array.Empty<SaveEntry>(), new IReadOnlyList<string>[] { new[] { "/modifiers/0", "props" } }));
        Assert.Equal(new[] { "P", "Q" }, ModStateChanges.PropNames(state[0].Members["props"]));
    }

    [Fact]
    public void OnlyPropsKeepsTheNamedOnes()
    {
        var props = JsonNode.Parse("""{"ints":[{"name":"A","value":1},{"name":"B","value":2}],"strings":[{"name":"C","value":"x"}]}""")!.AsObject();
        Assert.Equal("""{"ints":[{"name":"B","value":2}]}""", ModStateReplay.OnlyProps(props, new[] { "B" }).ToJsonString());
    }

    [Fact]
    public void FromE10GivesTheSavesPropsShape()
    {
        var p = new TapeModifierProps
        {
            Ints = new Dictionary<string, int> { ["A"] = 1 },
            IntArrays = new Dictionary<string, IReadOnlyList<int>> { ["L"] = new[] { 1, 2 } },
            ModelIds = new Dictionary<string, string> { ["CharacterModel"] = "CHARACTER.REGENT" },
        };
        Assert.Equal("/modifiers/2\t" + """{"props":{"ints":[{"name":"A","value":1}],"int_arrays":[{"name":"L","value":[1,2]}],"model_ids":[{"name":"CharacterModel","value":"CHARACTER.REGENT"}]}}""",
            ModStateBuiltUp.FromE10(2, p)!.DigestLine);
        Assert.Null(ModStateBuiltUp.FromE10(0, new TapeModifierProps { Omitted = new[] { "Cards" } }));
    }

    private sealed class FakeModel
    {
        [SavedProperty(SerializationCondition.SaveIfNotTypeDefault)] public int Counter { get; set; } = 3;
        [SavedProperty(SerializationCondition.SaveIfNotPropertyDefault)] public int Level { get; set; } = 5;
        [SavedProperty(SerializationCondition.SaveIfNotCollectionEmptyOrNull)] public int[] Picks { get; set; } = { 1, 2 };
        [SavedProperty(SerializationCondition.SaveIfNotTypeDefault)] public string? Name { get; set; }
        [SavedProperty] public bool Always { get; set; } = true;
        public int NotSaved { get; set; }
    }

    [Fact]
    public void ADisappearedSavedPropertyIsClearedAsItsConditionSays()
    {
        var model = new FakeModel { Counter = 9, Level = 8, Picks = new[] { 4 }, Name = "x" };
        Assert.Null(ModStateReplay.ClearSavedProperty(model, nameof(FakeModel.Counter)));
        Assert.Equal(0, model.Counter);
        Assert.Null(ModStateReplay.ClearSavedProperty(model, nameof(FakeModel.Level)));
        Assert.Equal(5, model.Level); // the default of a new instance
        Assert.Null(ModStateReplay.ClearSavedProperty(model, nameof(FakeModel.Picks)));
        Assert.Empty(model.Picks);
        Assert.Null(ModStateReplay.ClearSavedProperty(model, nameof(FakeModel.Name)));
        Assert.Null(model.Name);
        Assert.Equal("the game always saves it", ModStateReplay.ClearSavedProperty(model, nameof(FakeModel.Always)));
        Assert.Equal("not a saved property", ModStateReplay.ClearSavedProperty(model, nameof(FakeModel.NotSaved)));
        Assert.Equal("no settable property by that name", ModStateReplay.ClearSavedProperty(model, "Missing"));
    }
}
