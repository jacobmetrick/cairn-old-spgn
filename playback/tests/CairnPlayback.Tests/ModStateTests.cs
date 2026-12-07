using System.Text.Json.Nodes;
using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// Cairn E13 part B in Playback: reading ModState records (kind 14), the replay's room-entry digest, and how a
/// difference is described. The live checks use a tape and a save recorded in the e13-aram test environment (ARAM:
/// Mayhem 0.10.3), copied into <c>tapes/e13-live/</c> (git-ignored); they are skipped without them.
/// </summary>
public class ModStateTests
{
    internal static string? Live(string name)
    {
        if (TestTapes.Directory.Length == 0) return null;
        string dir = Path.Combine(TestTapes.Directory, "e13-live");
        return Directory.Exists(dir) ? Directory.GetFiles(dir, name).FirstOrDefault() : null;
    }

    /// <summary>
    /// Models looked up by type name in <c>sts2.dll</c>, standing in for <c>ModelDb</c> outside the game (as the
    /// recorder's tests do): a name the game has is a game model; any other is taken as added by ARAM: Mayhem.
    /// </summary>
    private static ModSaveWalker Walker()
    {
        var gameAssembly = typeof(MegaCrit.Sts2.Core.Models.AbstractModel).Assembly;
        var gameModels = gameAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(MegaCrit.Sts2.Core.Models.AbstractModel).IsAssignableFrom(t))
            .GroupBy(t => MegaCrit.Sts2.Core.Helpers.StringHelper.Slugify(t.Name))
            .ToDictionary(g => g.Key, g => g.First());
        return new ModSaveWalker(id =>
        {
            string entry = id[(id.IndexOf('.') + 1)..];
            return gameModels.TryGetValue(entry, out var type)
                ? new SavedModel(null, false, ModSaveWalker.GameSavedPropertyNames(type, gameAssembly))
                : new SavedModel("HextechRunes", true, new HashSet<string>());
        });
    }

    private static ModStatePrivacy Privacy() => new(new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });

    /// <summary>
    /// A played ARAM: Mayhem run with a save and quit, then Continue (BC4CTTQ7JP0D). Occasion 1 and 2 hold the mod's
    /// modifier; the save taken just before Continue gives, through Playback's copy of the walker and digest, the
    /// digest the recorder wrote on every room entry from floor 2 on, and the same entry as occasion 2.
    /// </summary>
#if STS2_0113_OR_LATER // A v0.114 save: the v0.111 build's game types walk it to another digest (so since 0.9.21).
    [LiveFact("BC4CTTQ7JP0D_*.spgn", "before-continue.save")]
#else
    [Fact(Skip = "Not a bug: a v0.114 save walked with v0.111's game types gives another digest; runs on v0.113 and later (sts2-envs TESTING.md, T0)")]
#endif
    public void LiveTapeAndSaveAgreeWithPlaybacksDigest()
    {
        string tapePath = Live("BC4CTTQ7JP0D_*.spgn")!, savePath = Live("before-continue.save")!;
        var tape = SpgnTape.Load(tapePath);
        Assert.True(tape.CrcValid);
        var records = tape.Records.Select(TapeModState.From).OfType<TapeModState>().ToList();
        Assert.Equal(new[] { TapeModState.OccasionRunStart, TapeModState.OccasionResume }, records.Select(r => r.Occasion));
        Assert.All(records, r => Assert.Equal("/modifiers/0", Assert.Single(r.Entries).Pointer));
        Assert.All(records, r => Assert.Equal(new[] { "HextechRunes" }, r.Mods));
        Assert.All(records, r => Assert.Empty(r.Left));

        var digests = tape.Records.OfType<BoundaryRecord>().Where(b => b.Type == BoundaryType.RoomEnter && b.Raw.Has(30))
            .Select(b => (uint)b.Raw.Long(30)!.Value).Distinct().ToList();
        uint recorded = Assert.Single(digests);

        var live = ModStateReplay.EntriesOf(File.ReadAllText(savePath), Walker(), Privacy());
        Assert.Equal(recorded, ModStateDigest.Compute(live));
        // Occasion 2 is the resumed save, nothing capped: its entries turned back into JSON give the same digest.
        Assert.Equal(recorded, ModStateDigest.Compute(records[1].Entries));
        Assert.Null(ModStateReplay.FirstDifference(records[1].Entries, live));
        // Occasion 1 was taken in the Neow room, before ARAM's state changed: the difference is named by property.
        Assert.Contains("/modifiers/0 saved properties", ModStateReplay.FirstDifference(records[0].Entries, live));
    }

    [Fact]
    public void CborTurnsBackIntoTheSameJson()
    {
        var cbor = new Dictionary<object, object?>
        {
            ["props"] = new Dictionary<object, object?>
            {
                ["ints"] = new List<object?> { new Dictionary<object, object?> { ["name"] = "Count", ["value"] = 3L } },
                ["strings"] = new List<object?> { new Dictionary<object, object?> { ["name"] = "Json", ["value"] = "{\"a\":\"é<>\"}" } },
            },
            ["ratio"] = 0.5,
            ["flag"] = true,
            ["none"] = null,
        };
        var json = Assert.IsType<JsonObject>(ModStateJson.FromCbor(cbor));
        Assert.Equal("{\"props\":{\"ints\":[{\"name\":\"Count\",\"value\":3}],\"strings\":[{\"name\":\"Json\",\"value\":\"{\\\"a\\\":\\\"é<>\\\"}\"}]},\"ratio\":0.5,\"flag\":true,\"none\":null}",
            json.ToJsonString(ModStateJson.Options));
    }

    [Fact]
    public void UnequalPropsNamesOnlyTheRecordedOnesThatDiffer()
    {
        var recorded = JsonNode.Parse("""{"ints":[{"name":"A","value":1},{"name":"B","value":2}],"strings":[{"name":"C","value":"x"}]}""")!.AsObject();
        var live = JsonNode.Parse("""{"ints":[{"name":"A","value":1},{"name":"B","value":5},{"name":"Extra","value":9}]}""")!.AsObject();
        Assert.Equal(new[] { "B", "C" }, ModStateReplay.UnequalProps(recorded, live));
        Assert.Empty(ModStateReplay.UnequalProps(recorded, recorded));
        Assert.Equal(new[] { "A", "B", "C" }, ModStateReplay.UnequalProps(recorded, null));
    }

    [Fact]
    public void FirstDifferenceNamesMissingEntriesAndMembers()
    {
        static SaveEntry E(string pointer, string json) => new(pointer, null, JsonNode.Parse(json)!.AsObject());
        var recorded = new[] { E("/modifiers/0", """{"props":{"ints":[{"name":"A","value":1}]}}"""), E("", """{"_mod":{"x":1}}""") };
        Assert.Equal("/modifiers/0 is missing in the replay", ModStateReplay.FirstDifference(recorded, new[] { E("", """{"_mod":{"x":1}}""") }));
        Assert.Equal("/_mod differs", ModStateReplay.FirstDifference(recorded,
            new[] { E("/modifiers/0", """{"props":{"ints":[{"name":"A","value":1}]}}"""), E("", """{"_mod":{"x":2}}""") }));
        Assert.Null(ModStateReplay.FirstDifference(recorded, recorded));
    }

    /// <summary>Playback's copy of the digest gives the recorder's: the spgn-spec rule, checked by hand here.</summary>
    [Fact]
    public void DigestSortsLinesAndUsesTheGamesEscaping()
    {
        static SaveEntry E(string pointer, string json) => new(pointer, null, JsonNode.Parse(json)!.AsObject());
        var entries = new[] { E("/players/0/relics/1", """{"props":{"strings":[{"name":"N","value":"<é>"}]}}"""), E("", """{"_x":1}""") };
        string text = "\t{\"_x\":1}\n/players/0/relics/1\t{\"props\":{\"strings\":[{\"name\":\"N\",\"value\":\"<é>\"}]}}";
        Assert.Equal(Crc32C.Compute(System.Text.Encoding.UTF8.GetBytes(text)), ModStateDigest.Compute(entries));
        Assert.Null(ModStateDigest.Compute(Array.Empty<SaveEntry>()));
    }
}

/// <summary>A fact that is skipped unless the named files are in <c>tapes/e13-live/</c>.</summary>
public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute(params string[] files)
    {
        var missing = files.Where(f => ModStateTests.Live(f) == null).ToList();
        if (missing.Count > 0) Skip = $"Not in tapes/e13-live/: {string.Join(", ", missing)}";
    }
}
