using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>E13 part C: config values a mod declares in its manifest (ModState key 4), and excluded mods (key 6).</summary>
public class DeclaredConfigTests
{
    private sealed class FakeSource : IDeclaredConfigSource
    {
        public Dictionary<(string, string), string> BaseLib { get; } = new();
        public Dictionary<(string, bool, string), string> Files { get; } = new();
        public string? BaseLibValue(string mod, string name) => BaseLib.GetValueOrDefault((mod, name));
        public string? FileText(string mod, bool user, string relativePath) => Files.GetValueOrDefault((mod, user, relativePath));
    }

    private static readonly ModStatePrivacy Privacy = new(new[] { @"C:\Users\someone" });

    [Fact]
    public void ManifestDeclarationsAreRead()
    {
        const string manifest = """
        { "id": "Downfall", "version": "0.1.28", "has_dll": true,
          "spgn": { "config": ["PrismaticOption", "mod:settings.json#/rules/deck_size", 3, "PrismaticOption"] } }
        """;
        Assert.Equal(new[] { "PrismaticOption", "mod:settings.json#/rules/deck_size" }, DeclaredConfig.FromManifest(manifest, "Downfall"));
        Assert.Null(DeclaredConfig.FromManifest(manifest, "Other"));
        Assert.Null(DeclaredConfig.FromManifest("""{ "id": "Downfall", "version": "1" }""", "Downfall"));
        Assert.Null(DeclaredConfig.FromManifest("not json", "Downfall"));
    }

    [Theory]
    [InlineData("mod:settings.json#/a/b", true, false, "settings.json", "/a/b")]
    [InlineData("user:mod_configs/X.cfg#/EnemyScaling", true, true, "mod_configs/X.cfg", "/EnemyScaling")]
    [InlineData("mod:settings.json", true, false, "settings.json", "")]
    [InlineData("mod:../secrets.json#/a", false, false, "../secrets.json", "/a")]
    [InlineData("user:C:/x.json#/a", false, true, "C:/x.json", "/a")]
    [InlineData("mod:/abs.json#/a", false, false, "/abs.json", "/a")]
    [InlineData("mod:a.json#b", false, false, "a.json", "b")]
    public void FileEntriesAreParsedAndUnsafePathsRefused(string entry, bool valid, bool user, string path, string pointer)
    {
        Assert.True(DeclaredConfig.TryParseFile(entry, out bool u, out string p, out string ptr, out bool ok));
        Assert.Equal((valid, user, path, pointer), (ok, u, p, ptr));
        Assert.False(DeclaredConfig.TryParseFile("PrismaticOption", out _, out _, out _, out _));
    }

    [Fact]
    public void ValuesAreReadPrivacyAppliedAndUnreadEntriesLoggedOnly()
    {
        var source = new FakeSource();
        source.BaseLib[("Downfall", "PrismaticOption")] = "DownfallOnly";
        source.BaseLib[("Downfall", "SteamUserName")] = "someone";
        source.Files[("M", false, "settings.json")] = """{ "rules": { "deck_size": 12, "list": [1, 2.5] }, "path": "C:/Users/someone/x" }""";
        var left = new List<string>();
        var unread = new List<string>();
        var config = DeclaredConfig.Read(new (string, IReadOnlyList<string>)[]
        {
            ("Downfall", new[] { "PrismaticOption", "SteamUserName", "Missing" }),
            ("M", new[] { "mod:settings.json#/rules", "mod:settings.json#/path", "mod:settings.json#/nope", "mod:../x.json#/a" }),
            ("Empty", new[] { "Missing" }),
        }, source, Privacy, left, unread);

        Assert.True(config != null && config.Count == 2, string.Join(" | ", unread));
        var decoded = Assert.IsType<Dictionary<object, object?>>(new CborReader(CborEncoder.Encode(config), 0).Read());
        Assert.Equal(new object[] { "Downfall", "M" }, decoded.Keys);
        var downfall = Assert.IsType<Dictionary<object, object?>>(decoded["Downfall"]);
        Assert.Equal("DownfallOnly", Assert.Single(downfall).Value);
        var m = Assert.IsType<Dictionary<object, object?>>(decoded["M"]);
        var rules = Assert.IsType<Dictionary<object, object?>>(Assert.Single(m).Value);
        Assert.Equal(12L, rules["deck_size"]);
        Assert.Equal(new[] { "Downfall config SteamUserName: private name", "M config mod:settings.json#/path: local path" }, left);
        Assert.Equal(4, unread.Count);
    }

    [Fact]
    public void RecordCarriesConfigAndExcludedMods()
    {
        var config = new TMap { { "Downfall", new TMap { { "PrismaticOption", "All" } } } };
        var left = new List<string> { DeclaredConfig.Excluded("HextechRunes") };
        var record = ModStateRecord.Build(5, ModStateRecord.OccasionRunStart, Array.Empty<SaveEntry>(), left, config)!;
        var map = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(record), 0).Read()!);
        Assert.Null(map.Get(3));
        Assert.Equal("All", ((Dictionary<object, object?>)((Dictionary<object, object?>)map.Get(4)!)["Downfall"]!)["PrismaticOption"]);
        Assert.Equal(new[] { "HextechRunes: excluded" }, map.Strings(6));
        // Config alone is enough for a record; nothing at all still gives none.
        Assert.NotNull(ModStateRecord.Build(5, 1, Array.Empty<SaveEntry>(), new List<string>(), config));
        Assert.Null(ModStateRecord.Build(5, 1, Array.Empty<SaveEntry>(), new List<string>(), new TMap()));
    }
}
