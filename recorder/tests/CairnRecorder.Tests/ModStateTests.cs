using System.Text;
using System.Text.Json.Nodes;
using CairnRecorder;
using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// E13 part B: the mod-owned parts of the run save (ModState, kind 14) and the room-entry digest (boundary key 30).
/// </summary>
public class ModStateTests
{
    private static readonly SavedModel GameRelic = new(null, false, new HashSet<string> { "Counter" });
    private static readonly SavedModel ModRelic = new("SomeContentMod", true, new HashSet<string>());
    private static readonly SavedModel ModModifier = new("HextechRunes", true, new HashSet<string>());
    private static readonly SavedModel GameCard = new(null, false, new HashSet<string>());

    private static SavedModel? Lookup(string id) => id switch
    {
        "RELIC.BURNING_BLOOD" => GameRelic,
        "RELIC.MOD_CHARM" => ModRelic,
        "MODIFIER.HEXTECH_MAYHEM_MODIFIER" => ModModifier,
        "CARD.STRIKE_IRONCLAD" => GameCard,
        _ => null,
    };

    /// <summary>A run save with every kind of mod-owned data the design names, and game data around it.</summary>
    private const string Save = """
    {
      "schema_version": 9,
      "ascension": 0,
      "modifiers": [
        { "id": "MODIFIER.HEXTECH_MAYHEM_MODIFIER",
          "props": { "strings": [ { "name": "SavedHextechRunConfigurationSnapshotJson", "value": "{\"hex\":3}" } ],
                     "ints": [ { "name": "ActState", "value": 2 } ] } }
      ],
      "players": [
        { "character_id": "CHARACTER.IRONCLAD", "gold": 99, "net_id": 1,
          "deck": [ { "id": "CARD.STRIKE_IRONCLAD", "current_upgrade_level": 0,
                      "save_dict_String": { "k": "v" } } ],
          "relics": [
            { "id": "RELIC.BURNING_BLOOD", "props": { "ints": [ { "name": "Counter", "value": 1 },
                                                                { "name": "somemod_charges", "value": 4 } ] } },
            { "id": "RELIC.MOD_CHARM", "props": { "ints": [ { "name": "Charges", "value": 2 } ] } },
            { "id": "RELIC.UNKNOWN", "props": { "ints": [ { "name": "X", "value": 1 } ] } }
          ],
          "save_dict_Int32": { "somecontentmod_curse_level": 1 }
        }
      ],
      "_ritsulib": { "version": 1, "ratio": 0.5 }
    }
    """;

    private static List<SaveEntry> Walk(string json = Save) =>
        new ModSaveWalker(Lookup).Walk(JsonNode.Parse(json)!);

    [Fact]
    public void WalkerKeepsOnlyModOwnedParts()
    {
        var entries = Walk();
        var byPointer = entries.ToDictionary(e => e.Pointer);
        Assert.Equal(new[] { "", "/modifiers/0", "/players/0", "/players/0/deck/0", "/players/0/relics/0", "/players/0/relics/1" },
            entries.Select(e => e.Pointer).OrderBy(p => p, StringComparer.Ordinal));

        // Rule 3: members the game's types do not declare.
        Assert.Equal("""{"_ritsulib":{"version":1,"ratio":0.5}}""", byPointer[""].Members.ToJsonString());
        Assert.Null(byPointer[""].Mod);
        Assert.Equal("""{"save_dict_Int32":{"somecontentmod_curse_level":1}}""", byPointer["/players/0"].Members.ToJsonString());
        Assert.Equal("""{"save_dict_String":{"k":"v"}}""", byPointer["/players/0/deck/0"].Members.ToJsonString());
        // Rule 2: a prop a mod added to a game relic, not the game's own Counter.
        Assert.Equal("""{"props":{"ints":[{"name":"somemod_charges","value":4}]}}""", byPointer["/players/0/relics/0"].Members.ToJsonString());
        Assert.Null(byPointer["/players/0/relics/0"].Mod);
        // Rule 1: every prop of a mod-added model, with its mod.
        Assert.Equal("SomeContentMod", byPointer["/players/0/relics/1"].Mod);
        Assert.Equal("HextechRunes", byPointer["/modifiers/0"].Mod);
        Assert.Contains("SavedHextechRunConfigurationSnapshotJson", byPointer["/modifiers/0"].Members.ToJsonString());
    }

    [Fact]
    public void AnUnmoddedSaveHasNoModState()
    {
        const string plain = """
        { "schema_version": 9, "players": [ { "character_id": "CHARACTER.IRONCLAD", "net_id": 1,
            "relics": [ { "id": "RELIC.BURNING_BLOOD", "props": { "ints": [ { "name": "Counter", "value": 1 } ] } } ],
            "deck": [ { "id": "CARD.STRIKE_IRONCLAD", "current_upgrade_level": 1 } ] } ] }
        """;
        Assert.Empty(Walk(plain));
        Assert.Null(ModStateDigest.Compute(Walk(plain)));
    }

    [Fact]
    public void PrivacyDropsSecretNamesAndLocalPathsByLocation()
    {
        var entry = new SaveEntry("/players/0", "M", (JsonObject)JsonNode.Parse("""
            { "save_dict_String": { "upload_token": "abc", "SteamId": "765", "art": "C:\\Users\\someone\\AppData\\x.png", "ok": "fine" },
              "props": { "strings": [ { "name": "ApiKey", "value": "k" }, { "name": "Path", "value": "C:/Users/someone/mods" },
                                      { "name": "Kept", "value": "v" } ] },
              "names": [ { "name": "short" } ] }
            """)!);
        var omitted = new List<string>();
        var kept = new ModStatePrivacy(new[] { @"C:\Users\someone" }).Filter(entry, omitted)!;
        Assert.Equal("""{"save_dict_String":{"ok":"fine"},"props":{"strings":[{"name":"Kept","value":"v"}]},"names":[{"name":"short"}]}""",
            kept.Members.ToJsonString());
        Assert.Equal(new[]
        {
            "/players/0/save_dict_String/upload_token: private name",
            "/players/0/save_dict_String/SteamId: private name",
            "/players/0/save_dict_String/art: local path",
            "/players/0/props/strings/0: private name",
            "/players/0/props/strings/1/value: local path",
        }, omitted);
        Assert.DoesNotContain(omitted, o => o.Contains("abc") || o.Contains("765") || o.Contains("someone"));
        // The source entry is unchanged.
        Assert.Contains("upload_token", entry.Members.ToJsonString());

        var allPrivate = new SaveEntry("", null, (JsonObject)JsonNode.Parse("""{ "auth": { "a": 1 } }""")!);
        Assert.Null(new ModStatePrivacy(Array.Empty<string>()).Filter(allPrivate, new List<string>()));
    }

    [Fact]
    public void DenyListMatchesTheDesignsNames()
    {
        foreach (string name in new[] { "token", "MySecret", "password", "PASSWD", "api_key", "ApiKey", "auth", "Cookie",
                     "credentials", "session_id", "SessionId", "email", "steam_id", "SteamID", "user_name", "UserName" })
            Assert.True(ModStatePrivacy.IsPrivateName(name), name);
        foreach (string name in new[] { "Charges", "SavedHextechRunConfigurationSnapshotJson", "PoolSnapshot", "Counter" })
            Assert.False(ModStatePrivacy.IsPrivateName(name), name);
    }

    [Fact]
    public void DigestIsTheCrcOfTheSortedLinesInTheGamesJson()
    {
        var entries = Walk();
        var lines = entries.Select(e => e.Pointer + "\t" + e.Members.ToJsonString(ModStateJson.Options)).ToList();
        // The game's relaxed escaping: a quote in a string is \", not ".
        Assert.Contains(lines, l => l.Contains("\\\"hex\\\""));
        lines.Sort(string.CompareOrdinal);
        uint expected = Crc32C.Compute(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
        Assert.Equal(expected, ModStateDigest.Compute(entries));
        // Order of the entries does not matter; content does.
        Assert.Equal(expected, ModStateDigest.Compute(Enumerable.Reverse(entries)));
        Assert.NotEqual(expected, ModStateDigest.Compute(Walk(Save.Replace("\"value\": 2", "\"value\": 3"))));
        // Relaxed escaping, as the game writes: non-ASCII and quotes in strings are not \u-escaped.
        var e = new SaveEntry("/x", null, (JsonObject)JsonNode.Parse("""{ "a": "é<>\"" }""")!);
        Assert.Equal("/x\t{\"a\":\"é<>\\\"\"}", e.DigestLine);
    }

    [Fact]
    public void CapLeavesOutLargeValuesOneByOne()
    {
        string big = new('y', ModStateRecord.MaxValueBytes);
        var entry = new SaveEntry("/modifiers/0", "M", new JsonObject
        {
            ["props"] = new JsonObject
            {
                ["strings"] = new JsonArray(
                    new JsonObject { ["name"] = "Small", ["value"] = "s" },
                    new JsonObject { ["name"] = "PoolSnapshot", ["value"] = big }),
            },
            ["save_dict_String"] = new JsonObject { ["k"] = big },
        });
        var left = new List<string>();
        var record = ModStateRecord.Build(7, ModStateRecord.OccasionRunStart, new[] { entry }, left)!;
        Assert.Equal(2, left.Count);
        Assert.StartsWith("/modifiers/0/props/strings/1: too large (", left[0]);
        Assert.StartsWith("/modifiers/0/save_dict_String: too large (", left[1]);
        var map = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(record), 0).Read()!);
        Assert.Equal(14, map.Int(0));
        Assert.Equal(1, map.Int(2));
        var entries = map.List(3)!;
        Assert.Single(entries);
        var e = new CborMap((Dictionary<object, object?>)entries[0]!);
        Assert.Equal("/modifiers/0", e.String(1));
        Assert.Equal("M", e.String(2));
        Assert.Equal(left, map.Strings(6));
        Assert.DoesNotContain(big, Encoding.UTF8.GetString(CborEncoder.Encode(record)));
    }

    [Fact]
    public void NothingToWriteMeansNoRecord()
    {
        Assert.Null(ModStateRecord.Build(1, 1, Array.Empty<SaveEntry>(), new List<string>()));
        // Only what was left out: still written, so a reader knows it is missing.
        Assert.NotNull(ModStateRecord.Build(1, 2, Array.Empty<SaveEntry>(), new List<string> { "/x: private name" }));
    }

    [Fact]
    public void JsonBecomesCborWithTextKeysIntegersAndFloats()
    {
        var node = JsonNode.Parse("""{ "b": 1, "a": [ true, null, -5, 0.25, 18446744073709551615, "t" ], "c": {} }""");
        var decoded = new CborReader(CborEncoder.Encode(ModStateJson.ToCbor(node)), 0).Read();
        var map = Assert.IsType<Dictionary<object, object?>>(decoded);
        Assert.Equal(new object[] { "b", "a", "c" }, map.Keys);
        Assert.Equal(1L, map["b"]);
        var list = Assert.IsType<List<object?>>(map["a"]);
        Assert.Equal(true, list[0]);
        Assert.Null(list[1]);
        Assert.Equal(-5L, list[2]);
        Assert.Equal(0.25, list[3]);
        Assert.Equal("t", list[5]);
    }

    [Fact]
    public void RunStartSkipsAModifierEqualToE10()
    {
        var e10 = new ModifierPropsInfo();
        e10.Ints["ActState"] = 2;
        e10.Strings["SavedHextechRunConfigurationSnapshotJson"] = "{\"hex\":3}";
        var modifier = Walk().Single(e => e.Pointer == "/modifiers/0");
        Assert.True(ModStateRecord.SameAsE10(modifier, e10));
        e10.Ints["ActState"] = 3;
        Assert.False(ModStateRecord.SameAsE10(modifier, e10));
        Assert.False(ModStateRecord.SameAsE10(modifier, null));
    }

    /// <summary>
    /// Real run saves copied into <c>tapes/saves/</c> (git-ignored; for example one from the e13-aram test
    /// environment). Models are looked up by their type name in <c>sts2.dll</c>, standing in for <c>ModelDb</c>: a name
    /// the game has is a game model with its own saved properties; any other is taken as mod-added. Game data must
    /// give no entry, and every record must encode and parse. Skips when there are none.
    /// </summary>
    [Fact]
    public void RealSavesGiveOnlyModEntries()
    {
        string dir = TestTapes.Directory.Length == 0 ? "" : Path.Combine(TestTapes.Directory, "saves");
        if (!Directory.Exists(dir)) return;
        var gameAssembly = typeof(MegaCrit.Sts2.Core.Models.AbstractModel).Assembly;
        var gameModels = gameAssembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(MegaCrit.Sts2.Core.Models.AbstractModel).IsAssignableFrom(t))
            .GroupBy(t => MegaCrit.Sts2.Core.Helpers.StringHelper.Slugify(t.Name))
            .ToDictionary(g => g.Key, g => g.First());
        SavedModel RealLookup(string id)
        {
            string entry = id[(id.IndexOf('.') + 1)..];
            return gameModels.TryGetValue(entry, out var type)
                ? new SavedModel(null, false, ModSaveWalker.GameSavedPropertyNames(type, gameAssembly))
                : new SavedModel(null, true, new HashSet<string>());
        }
        foreach (string file in Directory.GetFiles(dir))
        {
            var entries = new ModSaveWalker(RealLookup).Walk(JsonNode.Parse(File.ReadAllText(file))!);
            var left = new List<string>();
            var filtered = entries.Select(e => new ModStatePrivacy(new[] { Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }).Filter(e, left))
                .OfType<SaveEntry>().ToList();
            var record = ModStateRecord.Build(1, 1, filtered, left);
            int size = record == null ? 0 : CborEncoder.Encode(record).Length;
            // Locations and sizes only: a save's values stay out of the test output.
            Console.WriteLine($"{Path.GetFileName(file)}: {entries.Count} entries ({string.Join(", ", entries.Select(e => e.Pointer))}), " +
                              $"record {size} bytes, left out: {string.Join("; ", left)}");
            Assert.All(entries, e => Assert.DoesNotContain("/deck/", e.Pointer));
            if (record != null) new CborReader(CborEncoder.Encode(record), 0).Read();
        }
    }

    [Fact]
    public void TapeWithModStateAndDigestParses()
    {
        var entries = Walk();
        uint digest = ModStateDigest.Compute(entries)!.Value;
        var records = new List<byte[]>
        {
            CborEncoder.Encode(TapeRecords.Preamble(new PreambleInfo { Seed = "S" })),
            CborEncoder.Encode(ModStateRecord.Build(1, ModStateRecord.OccasionRunStart, entries, new List<string>())!),
            CborEncoder.Encode(TapeRecords.Boundary(2, BoundaryType.RoomEnter, new Dictionary<int, long>(),
                new Dictionary<ulong, IReadOnlyDictionary<int, long>>(), 1, 0, "MonsterRoom", modStateDigest: digest)),
        };
        var read = TapeRecords.ReadPreamble(new CborMap((Dictionary<object, object?>)new CborReader(records[0], 0).Read()!));
        var tape = SpgnTape.Parse(TapeBuilder.Build(TapeBuilder.Header(read, new FinalizeInfo()), records));
        Assert.True(tape.CrcValid);
        var modState = tape.Records.Single(r => r.KindValue == ModStateRecord.Kind);
        Assert.Null(modState.Kind); // the reader does not know kind 14, and skips it
        Assert.Equal(entries.Count, modState.Raw.List(3)!.Count);
        var boundary = tape.Records.OfType<BoundaryRecord>().Single();
        Assert.Equal(digest, (uint)boundary.Raw.Long(30)!.Value);
    }
}
