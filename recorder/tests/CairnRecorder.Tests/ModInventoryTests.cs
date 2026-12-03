using Spgn;
using SpgnWriter;
using Xunit;

/// <summary>
/// The mod inventory (spgn-spec E13 part A): preamble key 30 and header key 130 describe each loaded mod's build,
/// key 31 / 131 the Harmony patches no loaded mod owns; session key 30 and E11 key 21 key 7 carry the live inventory
/// when it differs.
/// </summary>
public class ModInventoryTests
{
    private static readonly Dictionary<int, long> Rng = new() { { 0, 1 } };
    private static readonly Dictionary<ulong, IReadOnlyDictionary<int, long>> Players = new() { { 1, Rng } };

    private static byte[] H(byte b, int n = 16) => Enumerable.Repeat(b, n).ToArray();

    private static PatchSummary Summary(params (string Method, bool Ui, string Kind)[] patches) =>
        PatchSummary.Of(patches.Select(p => new PatchSummary.Patch(p.Method, p.Ui, p.Kind)))!;

    private static List<ModEntryInfo> Mods => new() { new("BaseLib", "3.4.9"), new("UltimateCustomRun", "1.99.0"), new("ArtMod", "1.0") };

    private static List<ModBuildInfo> Inventory(byte dll = 1) => new()
    {
        new ModBuildInfo { Source = 2, WorkshopId = 3737335127, AffectsGameplay = false, DllHash = H(dll), PckHash = H(2) },
        new ModBuildInfo
        {
            Source = 1, DllHash = H(3),
            Patches = Summary(("MegaCrit.Sts2.Core.Models.ModifierModel.ToSerializable()", false, "postfix"),
                ("MegaCrit.Sts2.Core.Nodes.NRun._Ready()", true, "prefix")),
            OtherDlls = new() { H(9), H(4) },
            OtherAssemblies = 1,
        },
        new ModBuildInfo { Source = 1, PckHash = H(5) },
    };

    private static List<UnattributedPatches> Unattributed => new()
    {
        new UnattributedPatches("someone.runtime", Summary(("MegaCrit.Sts2.Core.Runs.RunManager.Start()", false, "prefix"))),
    };

    private static PreambleInfo Preamble(List<ModBuildInfo>? inventory = null) => new()
    {
        Seed = "MODDED", Mods = Mods, ModInventory = inventory ?? Inventory(), UnattributedPatches = Unattributed,
    };

    private static CborMap Decode(byte[] bytes) => new((Dictionary<object, object?>)new CborReader(bytes, 0).Read()!);

    [Fact]
    public void PreambleAndHeaderCarryTheInventoryAndRoundTrip()
    {
        byte[] record = CborEncoder.Encode(TapeRecords.Preamble(Preamble()));
        var read = TapeRecords.ReadPreamble(Decode(record));
        Assert.True(ModBuildInfo.SameInventory(Inventory(), read.ModInventory));
        Assert.Equal(3, read.ModInventory.Count);
        Assert.Equal(3737335127UL, read.ModInventory[0].WorkshopId);
        Assert.False(read.ModInventory[0].AffectsGameplay);
        Assert.True(read.ModInventory[1].AffectsGameplay);
        Assert.Equal(2, read.ModInventory[1].Patches!.Methods);
        Assert.Equal(1, read.ModInventory[1].Patches!.NonUiMethods);
        // Key 8 is sorted.
        Assert.Equal(new[] { H(4), H(9) }, read.ModInventory[1].OtherDlls);
        Assert.Equal("someone.runtime", Assert.Single(read.UnattributedPatches).Owner);

        var bytes = TapeBuilder.Build(TapeBuilder.Header(read, new FinalizeInfo()), new[] { record });
        var tape = SpgnTape.Parse(bytes);
        Assert.True(tape.CrcValid);
        var header = Decode(bytes[10..]);
        Assert.True(ModBuildInfo.SameInventory(Inventory(), ModBuildInfo.ListFromCbor(header.List(130))));
        Assert.Single(UnattributedPatches.ListFromCbor(header.List(131)));
        Assert.Equal(3, tape.Records[0].Raw.List(30)!.Count);
    }

    [Fact]
    public void OptionalKeysAreLeftOut()
    {
        var plain = new ModBuildInfo { Source = 1, DllHash = H(1) }.ToCbor();
        Assert.Equal(new long[] { 1, 4 }, plain.Select(kv => kv.Key));
        // An unmodded game writes neither key.
        var preamble = TapeRecords.Preamble(new PreambleInfo { Seed = "S" });
        Assert.DoesNotContain(preamble, kv => kv.Key is 30 or 31);
        var header = TapeBuilder.Header(new PreambleInfo { Seed = "S" }, new FinalizeInfo());
        Assert.DoesNotContain(header, kv => kv.Key is 130 or 131);
    }

    [Fact]
    public void TapesWithAndWithoutModsParseAndRoundTrip()
    {
        foreach (var preamble in new[] { new PreambleInfo { Seed = "PLAIN" }, Preamble() })
        {
            var records = new[]
            {
                TapeRecords.Preamble(preamble),
                TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
                TapeRecords.Session(2, 1_800_000_000, Rng, Players, modInventory: preamble.ModInventory.Count > 0 ? Inventory(dll: 7) : null),
                TapeRecords.Boundary(3, BoundaryType.RunEnd, Rng, Players, 1, 0, ""),
            };
            var journal = JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray());
            var (bytes, tape) = TapeBuilder.FromJournal(journal, _ => new FinalizeInfo { Result = TapeResult.Defeat });
            Assert.True(tape.CrcValid);
            Assert.Equal(4, tape.Records.Count);
            var again = TapeRecords.ReadPreamble(tape.Records[0].Raw);
            Assert.True(ModBuildInfo.SameInventory(preamble.ModInventory, again.ModInventory));
            var session = ModBuildInfo.ListFromCbor(tape.Records[2].Raw.List(30));
            if (preamble.ModInventory.Count > 0) Assert.Equal(H(7), session![0].DllHash);
            else Assert.Null(session);
        }
    }

    [Fact]
    public void SameInventoryComparesEveryKey()
    {
        Assert.True(ModBuildInfo.SameInventory(Inventory(), Inventory()));
        Assert.False(ModBuildInfo.SameInventory(Inventory(), Inventory(dll: 8)));
        Assert.True(ModBuildInfo.SameInventory(null, new List<ModBuildInfo>()));
        Assert.False(ModBuildInfo.SameInventory(null, Inventory()));
    }

    [Fact]
    public void PatchDigestIsOrderIndependentAndCountsMethodsOnce()
    {
        var a = Summary(("T.M()", false, "prefix"), ("T.M()", false, "postfix"), ("U.N(System.Int32)", true, "transpiler"));
        var b = Summary(("U.N(System.Int32)", true, "transpiler"), ("T.M()", false, "postfix"), ("T.M()", false, "prefix"));
        Assert.Equal(2, a.Methods);
        Assert.Equal(1, a.NonUiMethods);
        Assert.Equal(8, a.Digest.Length);
        Assert.True(a.SameAs(b));
        Assert.False(a.SameAs(Summary(("T.M()", false, "prefix"))));
        Assert.Null(PatchSummary.Of(Array.Empty<PatchSummary.Patch>()));
    }

    [Theory]
    [InlineData("MegaCrit.Sts2.Core.Nodes", true)]
    [InlineData("MegaCrit.Sts2.Core.Nodes.Screens.Map", true)]
    [InlineData("MegaCrit.Sts2.Core.Localization.DynamicVars", true)]
    [InlineData("MegaCrit.Sts2.Core.Audio", true)]
    [InlineData("MegaCrit.Sts2.Core.Combat.Vfx", true)]
    [InlineData("Godot", true)]
    [InlineData("MegaCrit.Sts2.Core.Models", false)]
    [InlineData("MegaCrit.Sts2.Core.NodesExtra", false)]
    [InlineData(null, false)]
    public void UiNamespaces(string? ns, bool ui) => Assert.Equal(ui, PatchSummary.IsUiNamespace(ns));

    [Fact]
    public void PatchDriftNamesTheModsWhosePatchesChanged()
    {
        var before = Inventory();
        var after = Inventory();
        Assert.Empty(PatchDrift.Changed(Mods.Select(m => m.Id).ToList(), before, after, Unattributed, Unattributed));

        after[1] = new ModBuildInfo { Source = 1, DllHash = H(3), Patches = Summary(("X.Y()", false, "prefix")) };
        after[2] = new ModBuildInfo { Source = 1, PckHash = H(5), Patches = Summary(("X.Z()", false, "prefix")) };
        var lateOwner = new List<UnattributedPatches>(Unattributed) { new("late.owner", Summary(("A.B()", false, "postfix"))) };
        var changed = PatchDrift.Changed(Mods.Select(m => m.Id).ToList(), before, after, Unattributed, lateOwner);
        Assert.Equal(new[] { "UltimateCustomRun", "ArtMod", "harmony:late.owner" }, changed);
        Assert.Contains("UltimateCustomRun, ArtMod", PatchDrift.FaultMessage(changed));
    }

    [Fact]
    public void ABranchRecordsTheLiveInventoryOnlyWhenItDiffers()
    {
        var records = new[]
        {
            TapeRecords.Preamble(Preamble()),
            TapeRecords.Boundary(1, BoundaryType.RunStart, Rng, Players, 0, 0, ""),
            TapeRecords.Boundary(2, BoundaryType.RoomEnter, Rng, Players, 1, 0, "CombatRoom"),
            TapeRecords.Boundary(3, BoundaryType.RunEnd, Rng, Players, 1, 0, ""),
        };
        var journal = JournalReader.Read(records.SelectMany(r => CborEncoder.Encode(r)).ToArray());
        byte[] source = TapeBuilder.FromJournal(journal, _ => new FinalizeInfo { Result = TapeResult.Defeat }).Bytes;

        var same = TapeBranch.FromTape(source, "s.spgn", 2, "took over", 0, Preamble());
        Assert.Null(same.Branch.LiveInventory);
        Assert.DoesNotContain(same.Branch.ToCbor(), kv => kv.Key == 7);

        var updated = TapeBranch.FromTape(source, "s.spgn", 2, "took over", 0, Preamble(Inventory(dll: 6)));
        Assert.Equal(H(6), updated.Branch.LiveInventory![0].DllHash);
        var preamble = TapeRecords.ReadPreamble(Decode(updated.Records[0]));
        Assert.Equal(H(6), preamble.BranchedFrom!.LiveInventory![0].DllHash);
        // The copied preamble keeps the source's inventory.
        Assert.Equal(H(1), preamble.ModInventory[0].DllHash);
    }
}
