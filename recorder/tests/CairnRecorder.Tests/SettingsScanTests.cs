using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>E13 part C, scanned config: settings listed from BaseLib's config registry (ModState keys 4 and 8).</summary>
public class SettingsScanTests
{
    // A stand-in for BaseLib's shape: a ModConfig base with a ConfigProperties list, and a static registry.
    [AttributeUsage(AttributeTargets.Property)]
    private sealed class ConfigIgnoreAttribute : Attribute { }

    private abstract class FakeModConfig
    {
        protected readonly List<System.Reflection.PropertyInfo> ConfigProperties = new();

        protected FakeModConfig(bool ownList)
        {
            if (!ownList) return;
            foreach (var p in GetType().GetProperties())
                if (p.GetCustomAttributes(typeof(ConfigIgnoreAttribute), true).Length == 0 && p.CanRead && p.CanWrite
                    && p.GetMethod!.IsStatic)
                    ConfigProperties.Add(p);
        }
    }

    private sealed class ActsConfig : FakeModConfig
    {
        public ActsConfig(bool ownList) : base(ownList) { }
        public static string EnabledAct1 { get; set; } = "Overgrowth:100";
        public static bool Rebalanced { get; set; }
        [ConfigIgnore] public static int Ignored { get; set; }
        public static int ReadOnly => 3;
        public int Instance { get; set; }
    }

    // No ConfigProperties list: the scan applies the same rule itself.
    private sealed class PlainConfig
    {
        public static string EnabledAct1 { get; set; } = "";
        public static bool Rebalanced { get; set; }
        [ConfigIgnore] public static int Ignored { get; set; }
        public static int ReadOnly => 3;
        public int Instance { get; set; }
    }

    private static class FakeRegistry
    {
        public static readonly Dictionary<string, object> Configs = new();
        public static object? Get(string? modId) => modId != null && Configs.TryGetValue(modId, out var c) ? c : null;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScanListsTheSavedStaticSettings(bool ownList)
    {
        FakeRegistry.Configs["ActToggler2"] = ownList ? new ActsConfig(true) : new PlainConfig();
        var scan = new BaseLibSettingsScan(n => n == BaseLibSettingsScan.RegistryType ? typeof(FakeRegistry) : null);
        Assert.Equal(new[] { "EnabledAct1", "Rebalanced" }, scan.Settings("ActToggler2"));
        Assert.Null(scan.Settings("NoConfig"));
    }

    [Fact]
    public void NoBaseLibOrAnotherShapeListsNothing()
    {
        Assert.Null(new BaseLibSettingsScan(_ => null).Settings("ActToggler2"));
        var log = new List<string>();
        Assert.Null(new BaseLibSettingsScan(_ => typeof(string), log.Add).Settings("ActToggler2"));
        Assert.Single(log);
    }

    [Fact]
    public void DeclaredEntriesComeFirstAndAreNotRepeated()
    {
        Assert.Equal(new[] { "PrismaticOption", "mod:a.json#/x", "HideSnecko" },
            DeclaredConfig.Merge(new[] { "PrismaticOption", "mod:a.json#/x" }, new[] { "PrismaticOption", "HideSnecko" }));
        Assert.Equal(new[] { "A" }, DeclaredConfig.Merge(null, new[] { "A" }));
        Assert.Null(DeclaredConfig.Merge(null, null));
        Assert.Null(DeclaredConfig.Merge(Array.Empty<string>(), Array.Empty<string>()));
    }

    [Fact]
    public void ScannedSettingsAreReadAndKey8NamesTheScannedMods()
    {
        FakeRegistry.Configs["ActToggler2"] = new ActsConfig(true);
        ActsConfig.EnabledAct1 = "ExordiumAct:100";
        var scan = new BaseLibSettingsScan(n => n == BaseLibSettingsScan.RegistryType ? typeof(FakeRegistry) : null);
        var source = new ScanSource();
        var declared = new List<(string, IReadOnlyList<string>)> { ("ActToggler2", DeclaredConfig.Merge(null, scan.Settings("ActToggler2"))!) };
        var left = new List<string>();
        var config = DeclaredConfig.Read(declared, source, new ModStatePrivacy(Array.Empty<string>()), left, new List<string>());
        var record = ModStateRecord.Build(5, ModStateRecord.OccasionRunStart, Array.Empty<SaveEntry>(), left, config,
            scanned: new[] { "ActToggler2" })!;
        var map = new CborMap((Dictionary<object, object?>)new CborReader(CborEncoder.Encode(record), 0).Read()!);
        var values = (Dictionary<object, object?>)((Dictionary<object, object?>)map.Get(4)!)["ActToggler2"]!;
        Assert.Equal("ExordiumAct:100", values["EnabledAct1"]);
        Assert.Equal("False", values["Rebalanced"]);
        Assert.Equal(new[] { "ActToggler2" }, map.Strings(8));
    }

    // Reads values as the recorder's live source does: the static property's invariant string.
    private sealed class ScanSource : IDeclaredConfigSource
    {
        public string? BaseLibValue(string mod, string name)
        {
            var config = FakeRegistry.Get(mod);
            var p = config?.GetType().GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            return p == null ? null : System.ComponentModel.TypeDescriptor.GetConverter(p.PropertyType).ConvertToInvariantString(p.GetValue(null));
        }

        public string? FileText(string mod, bool user, string relativePath) => null;
    }
}
