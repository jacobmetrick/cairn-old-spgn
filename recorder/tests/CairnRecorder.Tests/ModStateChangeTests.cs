using System.Diagnostics;
using System.Text.Json.Nodes;
using CairnRecorder;
using Spgn;
using SpgnWriter;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// E13 part B, occasion 3: only what changed since the built-up state (key 3) and what disappeared (key 7), after
/// every save whose mod state differs from it.
/// </summary>
public class ModStateChangeTests
{
    private readonly ITestOutputHelper _output;

    public ModStateChangeTests(ITestOutputHelper output) => _output = output;

    private static SaveEntry E(string pointer, string json, string? mod = null) => new(pointer, mod, JsonNode.Parse(json)!.AsObject());

    private static string Json(IEnumerable<SaveEntry> entries) =>
        string.Join("\n", entries.OrderBy(e => e.Pointer, StringComparer.Ordinal).Select(e => e.DigestLine));

    /// <summary>The same state, whatever the order of entries, members and saved properties within a group.</summary>
    private static void AssertSameState(IEnumerable<SaveEntry> expected, IEnumerable<SaveEntry> actual)
    {
        static string Canon(SaveEntry e)
        {
            var members = e.Members.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv =>
            {
                if (kv.Key == "props" && kv.Value is JsonObject props && ModStateChanges.IsProps(props))
                    return "props=" + string.Join(";", props.OrderBy(g => g.Key, StringComparer.Ordinal).Select(g =>
                        g.Key + ":" + string.Join(",", ((JsonArray)g.Value!).Select(i => i!.ToJsonString()).OrderBy(s => s, StringComparer.Ordinal))));
                return kv.Key + "=" + kv.Value?.ToJsonString();
            });
            return e.Pointer + "\t" + string.Join("|", members);
        }
        Assert.Equal(expected.Select(Canon).OrderBy(s => s, StringComparer.Ordinal), actual.Select(Canon).OrderBy(s => s, StringComparer.Ordinal));
    }

    private static readonly SaveEntry[] Before =
    {
        E("/modifiers/0", """{"props":{"ints":[{"name":"ActState","value":1},{"name":"Gone","value":5}],"strings":[{"name":"Config","value":"a"}]}}""", "HextechRunes"),
        E("/players/0/relics/1", """{"props":{"ints":[{"name":"Charges","value":2}]},"_extra":{"x":1},"_old":true}""", "SomeContentMod"),
        E("", """{"_ritsulib":{"version":1}}"""),
        E("/players/0/relics/2", """{"props":{"ints":[{"name":"Charges","value":9}]}}""", "SomeContentMod"),
    };

    private static readonly SaveEntry[] After =
    {
        // ActState changed, Gone disappeared, Config unchanged, Picked new.
        E("/modifiers/0", """{"props":{"ints":[{"name":"ActState","value":2}],"strings":[{"name":"Config","value":"a"}],"bools":[{"name":"Picked","value":true}]}}""", "HextechRunes"),
        // Charges unchanged, _extra changed, _old disappeared, _new added.
        E("/players/0/relics/1", """{"props":{"ints":[{"name":"Charges","value":2}]},"_extra":{"x":2},"_new":[1,2]}""", "SomeContentMod"),
        // Unchanged.
        E("", """{"_ritsulib":{"version":1}}"""),
        // /players/0/relics/2 disappeared; a new entry.
        E("/players/0/relics/3", """{"props":{"ints":[{"name":"Charges","value":1}]}}""", "SomeContentMod"),
    };

    [Fact]
    public void DiffHoldsOnlyWhatChangedAndWhatDisappeared()
    {
        var (changed, removed) = ModStateChanges.Diff(Before, After);
        Assert.Equal(new[]
        {
            "/modifiers/0\t" + """{"props":{"ints":[{"name":"ActState","value":2}],"bools":[{"name":"Picked","value":true}]}}""",
            "/players/0/relics/1\t" + """{"_extra":{"x":2},"_new":[1,2]}""",
            "/players/0/relics/3\t" + """{"props":{"ints":[{"name":"Charges","value":1}]}}""",
        }, changed.Select(e => e.DigestLine));
        Assert.Equal("SomeContentMod", changed[2].Mod);
        Assert.Equal(new[] { "/modifiers/0|props|Gone", "/players/0/relics/1|_old", "/players/0/relics/2" },
            removed.Select(r => string.Join("|", r)));

        // Applying the difference to the built-up state gives the save's mod state, and so its digest.
        var applied = ModStateChanges.Apply(Before, changed, removed);
        AssertSameState(After, applied);
        Assert.Equal(ModStateDigest.Compute(After), ModStateDigest.Compute(applied));
    }

    [Fact]
    public void RecordCarriesKey3AndKey7AndParses()
    {
        var tracker = new ModStateChangeTracker();
        tracker.Reset(Before, new List<string>());
        var record = tracker.Next(5, After, new List<string>())!;
        var bytes = CborEncoder.Encode(record);
        var map = new CborMap((Dictionary<object, object?>)new CborReader(bytes, 0).Read()!);
        Assert.Equal(ModStateRecord.Kind, map.Int(0));
        Assert.Equal(ModStateRecord.OccasionChanged, map.Int(2));
        Assert.Equal(3, map.List(3)!.Count);
        var key7 = map.List(7)!.Select(r => string.Join("|", ((List<object?>)r!).Cast<string>())).ToList();
        Assert.Equal(new[] { "/modifiers/0|props|Gone", "/players/0/relics/1|_old", "/players/0/relics/2" }, key7);
        Assert.False(map.Has(4));
        Assert.False(map.Has(6));

        var preamble = TapeRecords.Preamble(new PreambleInfo { Seed = "S" });
        var read = TapeRecords.ReadPreamble(new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(preamble), 0).Read()!));
        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(read, new FinalizeInfo()),
            new List<byte[]> { CborEncoder.Encode(preamble), bytes }));
        Assert.True(tape.CrcValid);
    }

    [Fact]
    public void SavesThatChangeNothingWriteNothing()
    {
        var tracker = new ModStateChangeTracker();
        // No built-up state yet (before occasion 1): nothing.
        Assert.Null(tracker.Next(1, After, new List<string>()));
        tracker.Reset(Before, new List<string> { "/x/token: private name" });
        // The same state again, in new JSON objects and another entry order, with the same privacy omission.
        var same = Before.Reverse().Select(e => new SaveEntry(e.Pointer, e.Mod, (JsonObject)e.Members.DeepClone())).ToList();
        Assert.Null(tracker.Next(1, same, new List<string> { "/x/token: private name" }));
        Assert.NotNull(tracker.Next(1, After, new List<string> { "/x/token: private name" }));
        // The built-up state is now the last save's.
        Assert.Null(tracker.Next(1, After, new List<string> { "/x/token: private name" }));
        // Only a new privacy omission: named once in key 6.
        var record = tracker.Next(1, After, new List<string> { "/x/token: private name", "/y/password: private name" })!;
        Assert.Equal(new[] { "/y/password: private name" }, new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(record), 0).Read()!).Strings(6));
        Assert.Null(tracker.Next(1, After, new List<string> { "/x/token: private name", "/y/password: private name" }));
        // A whole state that disappears is one key 7 item per entry.
        var gone = tracker.Next(1, Array.Empty<SaveEntry>(), new List<string>())!;
        Assert.Equal(4, new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(gone), 0).Read()!).List(7)!.Count);
    }

    [Fact]
    public void APropertyThatMovesGroupIsChangedAndLeavesItsOldGroup()
    {
        var before = new[] { E("/modifiers/0", """{"props":{"ints":[{"name":"P","value":1},{"name":"Q","value":2}]}}""") };
        var after = new[] { E("/modifiers/0", """{"props":{"ints":[{"name":"Q","value":2}],"strings":[{"name":"P","value":"1"}]}}""") };
        var (changed, removed) = ModStateChanges.Diff(before, after);
        Assert.Empty(removed);
        Assert.Equal("""{"props":{"strings":[{"name":"P","value":"1"}]}}""", changed.Single().Members.ToJsonString());
        AssertSameState(after, ModStateChanges.Apply(before, changed, removed));
        // A props member that is gone whole is one [pointer, member] item.
        var (_, allGone) = ModStateChanges.Diff(before, new[] { E("/modifiers/0", """{"_x":1}""") });
        Assert.Equal(new[] { "/modifiers/0|props" }, allGone.Select(r => string.Join("|", r)));
    }

    /// <summary>
    /// The difference is taken before the size cap: a changed saved property over the cap is left out and named in key 6
    /// by its index in the save's entry, the others that changed are written, and applying the record to the built-up
    /// state gives the save's state except what key 6 names.
    /// </summary>
    [Fact]
    public void CapAppliesInsideTheDifference()
    {
        string big = new('x', ModStateRecord.MaxValueBytes + 10);
        var before = new[] { E("/modifiers/0", """{"props":{"strings":[{"name":"A","value":"a"},{"name":"Big","value":"b"},{"name":"C","value":"c"}]},"_m":1}""") };
        var after = new[] { E("/modifiers/0", $$"""{"props":{"strings":[{"name":"A","value":"a"},{"name":"Big","value":"{{big}}"},{"name":"C","value":"c2"}]},"_m":"{{big}}"}""") };
        var tracker = new ModStateChangeTracker();
        tracker.Reset(before, new List<string>());
        var map = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(tracker.Next(1, after, new List<string>())!), 0).Read()!);
        var left = map.Strings(6);
        Assert.Equal(2, left.Count);
        Assert.StartsWith("/modifiers/0/props/strings/1: too large (", left[0]); // index 1 in the save, 0 in the change
        Assert.StartsWith("/modifiers/0/_m: too large (", left[1]);
        var entry = new CborMap((Dictionary<object, object?>)map.List(3)!.Single()!);
        var members = (Dictionary<object, object?>)entry.Get(3)!;
        Assert.Equal(new object[] { "props" }, members.Keys);
        var strings = (List<object?>)((Dictionary<object, object?>)members["props"]!)["strings"]!;
        Assert.Equal("C", ((Dictionary<object, object?>)strings.Single()!)["name"]);

        // A later save that changes nothing writes nothing: the built-up state has the capped values.
        Assert.Null(tracker.Next(1, after, new List<string>()));
        // One that shrinks the big value back writes it.
        var smaller = new[] { E("/modifiers/0", $$"""{"props":{"strings":[{"name":"A","value":"a"},{"name":"Big","value":"b"},{"name":"C","value":"c2"}]},"_m":"{{big}}"}""") };
        var again = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(tracker.Next(1, smaller, new List<string>())!), 0).Read()!);
        Assert.False(again.Has(6));
        var shrunk = (List<object?>)((Dictionary<object, object?>)((Dictionary<object, object?>)new CborMap(
            (Dictionary<object, object?>)again.List(3)!.Single()!).Get(3)!)["props"]!)["strings"]!;
        Assert.Equal("b", ((Dictionary<object, object?>)shrunk.Single()!)["value"]);
    }

    /// <summary>
    /// Occasion 1 leaves out a modifier equal to E10's; the built-up state still has it (a reader takes it as present
    /// with E10's values), so a later save that changes one of its saved properties writes only that property.
    /// </summary>
    [Fact]
    public void AModifierSkippedForE10IsInTheBuiltUpState()
    {
        var modifier = E("/modifiers/0", """{"props":{"ints":[{"name":"ActState","value":1}],"strings":[{"name":"Config","value":"{\"hex\":3}"}]}}""", "HextechRunes");
        var e10 = new ModifierPropsInfo();
        e10.Ints["ActState"] = 1;
        e10.Strings["Config"] = "{\"hex\":3}";
        Assert.True(ModStateRecord.SameAsE10(modifier, e10));
        var relic = E("/players/0/relics/1", """{"props":{"ints":[{"name":"Charges","value":2}]}}""", "SomeContentMod");

        // What the session does at occasion 1: the record leaves the modifier out, the built-up state keeps it.
        var state = new List<SaveEntry> { modifier, relic };
        var written = state.Where(e => !ModStateRecord.SameAsE10(e, e10)).ToList();
        Assert.Equal(new[] { "/players/0/relics/1" }, written.Select(e => e.Pointer));
        var tracker = new ModStateChangeTracker();
        tracker.Reset(state, new List<string>());

        var next = new List<SaveEntry>
        {
            E("/modifiers/0", """{"props":{"ints":[{"name":"ActState","value":2}],"strings":[{"name":"Config","value":"{\"hex\":3}"}]}}""", "HextechRunes"),
            relic,
        };
        var record = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(tracker.Next(1, next, new List<string>())!), 0).Read()!);
        var entry = new CborMap((Dictionary<object, object?>)record.List(3)!.Single()!);
        Assert.Equal("/modifiers/0", entry.String(1));
        var props = (Dictionary<object, object?>)((Dictionary<object, object?>)entry.Get(3)!)["props"]!;
        Assert.Equal(new object[] { "ints" }, props.Keys);
        Assert.False(record.Has(7));

        // A reader's built-up state: occasion 1's entries plus the skipped modifier from E10, then the change.
        var fromE10 = E("/modifiers/0", """{"props":{"ints":[{"name":"ActState","value":1}],"strings":[{"name":"Config","value":"{\"hex\":3}"}]}}""");
        var diff = ModStateChanges.Diff(state, next);
        AssertSameState(next, ModStateChanges.Apply(written.Append(fromE10), diff.Changed, diff.Removed));
    }

    /// <summary>
    /// What reading the run save after every save costs (spgn-spec design/mid-room-saves.md §4.5): reading the file,
    /// walking it, the privacy rules, the digest and the difference, on the real saves in <c>tapes/saves/</c>. Prints
    /// times only; skips when there are none.
    /// </summary>
    [Fact]
    public void CostOfReadingTheSaveAfterEverySave()
    {
        string dir = TestTapes.Directory.Length == 0 ? "" : Path.Combine(TestTapes.Directory, "saves");
        if (!Directory.Exists(dir)) return;
        var gameAssembly = typeof(MegaCrit.Sts2.Core.Models.AbstractModel).Assembly;
        var gameModels = gameAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(MegaCrit.Sts2.Core.Models.AbstractModel).IsAssignableFrom(t))
            .GroupBy(t => MegaCrit.Sts2.Core.Helpers.StringHelper.Slugify(t.Name))
            .ToDictionary(g => g.Key, g => g.First());
        var cache = new Dictionary<string, SavedModel?>();
        SavedModel? Lookup(string id)
        {
            if (cache.TryGetValue(id, out var m)) return m;
            string entry = id[(id.IndexOf('.') + 1)..];
            return cache[id] = gameModels.TryGetValue(entry, out var type)
                ? new SavedModel(null, false, ModSaveWalker.GameSavedPropertyNames(type, gameAssembly))
                : new SavedModel(null, true, new HashSet<string>());
        }
        var walker = new ModSaveWalker(Lookup);
        var privacy = new ModStatePrivacy(new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
        foreach (string file in Directory.GetFiles(dir))
        {
            List<SaveEntry> Once()
            {
                var root = JsonNode.Parse(File.ReadAllText(file), documentOptions: new System.Text.Json.JsonDocumentOptions { MaxDepth = 256 })!;
                var omitted = new List<string>();
                var entries = walker.Walk(root).Select(e => privacy.Filter(e, omitted)).OfType<SaveEntry>().ToList();
                ModStateDigest.Compute(entries);
                return entries;
            }
            var builtUp = Once(); // warm-up: JIT and the model cache, as after the run's first save
            const int runs = 200;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < runs; i++)
            {
                var entries = Once();
                var tracker = new ModStateChangeTracker();
                tracker.Reset(builtUp, new List<string>());
                Assert.Null(tracker.Next(1, entries, new List<string>()));
            }
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds / runs;
            _output.WriteLine($"{Path.GetFileName(file)}: {new FileInfo(file).Length / 1024} KB, {builtUp.Count} entries, " +
                              $"{ms:F2} ms per save read, walk, digest and diff; x31 saves = {ms * 31:F0} ms per run");
        }
    }
}
