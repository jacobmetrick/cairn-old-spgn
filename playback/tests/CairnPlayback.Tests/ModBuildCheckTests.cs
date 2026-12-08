using System.Text;
using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>
/// Cairn E13 part A in Playback: reading a tape's mod inventory (preamble keys 30 and 31, session key 30) and the
/// refuse/warn matrix of spgn-spec <c>design/mod-declared-data.md</c> 7.1 against the loaded mods.
/// </summary>
public class ModBuildCheckTests
{
    private static byte[] H(byte b, int n = 16) => Enumerable.Repeat(b, n).ToArray();

    private static Dictionary<object, object?> BuildMap(byte dll, byte? pck = null, bool affects = true, (int, int, byte)? patches = null)
    {
        var m = new Dictionary<object, object?> { [1L] = 2L, [2L] = 123456789L, [4L] = H(dll) };
        if (pck is { } p) m[5L] = H(p);
        if (!affects) m[3L] = false;
        if (patches is var (methods, nonUi, digest)) m[7L] = new List<object?> { (long)methods, (long)nonUi, H(digest, 8) };
        return m;
    }

    /// <summary>A whole tape: header, preamble (kind 0) and the given records, as Cairn Recorder lays it out.</summary>
    private static SpgnTape Tape(string recorder, List<object?> mods, List<object?>? inventory, List<object?>? unattributed = null,
        params Dictionary<object, object?>[] records)
    {
        var header = new Dictionary<object, object?>
        {
            [1L] = "SEED", [2L] = "v0.114.0", [3L] = mods, [6L] = new List<object?> { recorder, "0.4.1" },
        };
        var preamble = new Dictionary<object, object?> { [0L] = 0L, [1L] = "SEED", [2L] = "v0.114.0", [4L] = mods };
        // Recorder 0.4.1 and earlier also copied keys 30 and 31 into header keys 130 and 131, which readers ignore.
        if (inventory != null) { if (!_headerCopiesOnly) preamble[30L] = inventory; header[130L] = inventory; }
        if (unattributed != null) { if (!_headerCopiesOnly) preamble[31L] = unattributed; header[131L] = unattributed; }
        var body = new List<object?> { preamble };
        body.AddRange(records);
        byte[] h = Cbor.Encode(header), b = Cbor.Encode(body);
        var o = new List<byte>(Encoding.ASCII.GetBytes("SPGN")) { 0, 2 };
        o.AddRange(BitConverter.GetBytes((uint)h.Length));
        o.AddRange(h);
        o.Add((byte)'V');
        o.AddRange(BitConverter.GetBytes((uint)b.Length));
        o.AddRange(b);
        o.AddRange(BitConverter.GetBytes(Crc32C.Compute(o.ToArray())));
        return SpgnTape.Parse(o.ToArray());
    }

    private static List<object?> Mod(string id, string version) => new() { id, version };

    private static Dictionary<object, object?> Session(Dictionary<object, object?>[]? inventory) =>
        inventory == null
            ? new() { [0L] = 4L, [1L] = 1L, [2L] = 1_800_000_000L }
            : new() { [0L] = 4L, [1L] = 1L, [2L] = 1_800_000_000L, [30L] = inventory.Cast<object?>().ToList() };

    [Fact]
    public void ReadsTheInventoryFromThePreamble()
    {
        var tape = Tape("cairn-recorder",
            new List<object?> { Mod("Aram", "0.10.3"), Mod("CairnRecorder", "0.4.1") },
            new List<object?> { BuildMap(1, 2, patches: (225, 174, 9)), BuildMap(3, affects: false) },
            new List<object?> { new List<object?> { "someone.else", 3L, 1L, H(7, 8) } },
            Session(null), Session(new[] { BuildMap(4, 2, patches: (225, 174, 9)), BuildMap(3, affects: false) }));
        var inventory = TapeModInventory.From(tape)!;
        Assert.Equal(new[] { "Aram", "CairnRecorder" }, inventory.Mods.Select(m => m.Id));
        Assert.True(inventory.HasBuilds);
        var aram = inventory.Builds![0];
        Assert.Equal(2, aram.Source);
        Assert.Equal(123456789UL, aram.WorkshopId);
        Assert.True(aram.AffectsGameplay);
        Assert.Equal(H(1), aram.DllHash);
        Assert.Equal(H(2), aram.PckHash);
        Assert.Equal(174, aram.Patches!.NonUiMethods);
        Assert.False(inventory.Builds[1].AffectsGameplay);
        Assert.Equal("someone.else", Assert.Single(inventory.Unattributed).Owner);
        // Only the second session differs (key 30); a replay that starts after it compares against that inventory.
        var (index, builds) = Assert.Single(inventory.SessionChanges);
        Assert.Equal(2, index);
        Assert.Equal(H(1), inventory.BuildsAt(1)![0].DllHash);
        Assert.Equal(H(4), inventory.BuildsAt(2)![0].DllHash);
        Assert.Same(builds, inventory.BuildsAt(5));
    }

    [Fact]
    public void OtherProducersHaveNoInventory()
    {
        var tape = Tape("spirebird-recorder", new List<object?> { Mod("Aram", "1") }, new List<object?> { BuildMap(1) });
        Assert.Null(TapeModInventory.From(tape));
    }

    [ThreadStatic] private static bool _headerCopiesOnly;

    /// <summary>Header keys 130 and 131 were dropped from E13: builds come from preamble key 30 only.</summary>
    [Fact]
    public void TheOldHeaderCopiesAreIgnored()
    {
        _headerCopiesOnly = true;
        try
        {
            var tape = Tape("cairn-recorder", new List<object?> { Mod("Aram", "1") }, new List<object?> { BuildMap(1) },
                new List<object?> { new List<object?> { "someone.else", 3L, 1L, H(7, 8) } });
            Assert.True(tape.Header.Raw.Has(130));
            var inventory = TapeModInventory.From(tape)!;
            Assert.False(inventory.HasBuilds);
            Assert.Empty(inventory.Unattributed);
            Assert.Single(inventory.Mods);
        }
        finally { _headerCopiesOnly = false; }
    }

    /// <summary>
    /// The simulator's header row counts mod state (kind 14) and mod choices (kind 16) apart, and says whether the tape
    /// has a build inventory that can say which mods affect gameplay: cairn-sim lets mod state from mods that declare
    /// <c>affects_gameplay: false</c> through, never a mod's own screen.
    /// </summary>
    [Fact]
    public void TheHeaderRowCountsModStateAndModChoicesApart()
    {
        Dictionary<object, object?> State() => new() { [0L] = 14L, [2L] = 1L };
        var choice = new Dictionary<object, object?> { [0L] = 16L };
        var tape = Tape("cairn-recorder", new List<object?> { Mod("Lib", "1") },
            new List<object?> { BuildMap(1, affects: false) }, null, State(), State(), choice);
        var row = TapeRows.HeaderOf(tape, "t.spgn");
        Assert.Equal(3, row["mod_records"]);
        Assert.Equal(2, row["mod_state_records"]);
        Assert.Equal(1, row["mod_choice_records"]);
        Assert.Equal(true, row["mod_inventory"]);
        Assert.Equal(false, ((List<Dictionary<string, object?>>)row["mods"]!)[0]["affects_gameplay"]);

        // A Cairn tape without preamble key 30 lists mods but no builds, so nothing says what they did.
        var noBuilds = TapeRows.HeaderOf(Tape("cairn-recorder", new List<object?> { Mod("Lib", "1") }, null, null, State()), "t.spgn");
        Assert.Equal(false, noBuilds["mod_inventory"]);
        Assert.Equal(1, noBuilds["mod_state_records"]);
        Assert.Equal(false, TapeRows.HeaderOf(Tape("spirebird-recorder", new List<object?>(), null), "t.spgn")["mod_inventory"]);
    }

    [Fact]
    public void ATapeWithoutKey30HasModsButNoBuilds()
    {
        var inventory = TapeModInventory.From(Tape("cairn-recorder", new List<object?> { Mod("Aram", "1") }, null))!;
        Assert.False(inventory.HasBuilds);
        Assert.Single(inventory.Mods);
    }

    // ---------------------------------------------------------------- the matrix

    private static ModBuild B(byte dll, bool affects = true, int nonUi = 0) => new()
    {
        DllHash = H(dll),
        AffectsGameplay = affects,
        Patches = nonUi > 0 ? new PatchSummary { Methods = nonUi + 1, NonUiMethods = nonUi, Digest = H(9, 8) } : null,
    };

    private static LiveMod L(string id, string version, byte dll, bool affects = true) => new(id, version, B(dll, affects));

    private static readonly string[] NoModState = Array.Empty<string>();

    [Fact]
    public void SameBuildsReplayWithANote()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1"), new TapeMod("CairnRecorder", "0.4") },
            new[] { B(1, nonUi: 5), B(2) }, new[] { L("Aram", "1", 1), L("CairnPlayback", "0.9", 3) }, NoModState);
        var note = Assert.Single(findings);
        Assert.Equal(ModBuildSeverity.Note, note.Severity);
        Assert.Contains("same builds", note.Text);
    }

    [Fact]
    public void ADifferentBuildOfTheSameVersionWarnsWithBothHashes()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("UltimateCustomRun", "1.99.0") }, new[] { B(0xab) },
            new[] { L("UltimateCustomRun", "1.99.0", 0xcd) }, NoModState);
        var warn = Assert.Single(findings);
        Assert.Equal(ModBuildSeverity.Warn, warn.Severity);
        Assert.Contains("recorded with build 1.99.0, dll abababab", warn.Text);
        Assert.Contains("running build 1.99.0, dll cdcdcdcd", warn.Text);
    }

    [Fact]
    public void ADifferentVersionWarns()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1") }, new[] { B(1) }, new[] { L("Aram", "2", 1) }, NoModState);
        Assert.Contains("version 1 → 2", Assert.Single(findings).Text);
    }

    [Fact]
    public void AMissingModThatPatchedGameplayCodeRefuses()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1") }, new[] { B(1, nonUi: 174) }, Array.Empty<LiveMod>(), NoModState);
        var refuse = Assert.Single(findings);
        Assert.Equal(ModBuildSeverity.Refuse, refuse.Severity);
        Assert.Contains("174 game method(s) outside UI", refuse.Text);
        Assert.Contains("Replay anyway", new ModBuildRefusedException(findings).Message);
    }

    [Fact]
    public void AMissingModThatKeepsRunStateRefuses()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1") }, null, Array.Empty<LiveMod>(), new[] { "Aram" });
        Assert.Equal(ModBuildSeverity.Refuse, Assert.Single(findings).Severity);
    }

    [Fact]
    public void AMissingModNothingNeedsWarns()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Skin", "1") }, new[] { B(1) }, Array.Empty<LiveMod>(), NoModState);
        var warn = Assert.Single(findings);
        Assert.Equal(ModBuildSeverity.Warn, warn.Severity);
        Assert.Contains("nothing on the tape is known to need it", warn.Text);
    }

    [Fact]
    public void AModThatDoesNotAffectGameplayNeverRefuses()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Skin", "1") }, new[] { B(1, affects: false, nonUi: 3) }, Array.Empty<LiveMod>(), new[] { "Skin" });
        var warn = Assert.Single(findings);
        Assert.Equal(ModBuildSeverity.Warn, warn.Severity);
        Assert.Contains("does not affect gameplay", warn.Text);
    }

    [Fact]
    public void AMissingLibraryOnlyWarns()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("BaseLib", "1") }, new[] { B(1, nonUi: 40) }, Array.Empty<LiveMod>(), NoModState);
        Assert.Equal(ModBuildSeverity.Warn, Assert.Single(findings).Severity);
    }

    [Fact]
    public void AnExtraGameplayModWarnsAndAnExtraCosmeticOneDoesNot()
    {
        var findings = ModBuildCheck.Compare(Array.Empty<TapeMod>(), null,
            new[] { L("Aram", "1", 1), L("Skin", "1", 2, affects: false), L("CairnPlayback", "0.9", 3) }, NoModState);
        var warn = Assert.Single(findings);
        Assert.Contains("Aram 1 is loaded but was not", warn.Text);
    }

    [Fact]
    public void AnOldTapeComparesVersionsOnly()
    {
        var same = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1") }, null, new[] { L("Aram", "1", 1) }, NoModState);
        Assert.Contains("no build hashes", Assert.Single(same).Text);
        var other = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1") }, null, new[] { L("Aram", "2", 1) }, NoModState);
        Assert.Equal(ModBuildSeverity.Warn, Assert.Single(other).Severity);
    }

    [Fact]
    public void AnInventoryOfAnotherLengthIsNotPairedWithTheMods()
    {
        var findings = ModBuildCheck.Compare(new[] { new TapeMod("Aram", "1") }, new[] { B(1), B(2) }, new[] { L("Aram", "1", 7) }, NoModState);
        Assert.Contains(findings, f => f.Text.Contains("cannot be matched"));
        Assert.DoesNotContain(findings, f => f.Text.Contains("dll"));
    }

    [Fact]
    public void PatchSummariesAreComparedByDigestAndOwner()
    {
        var mods = new[] { new TapeMod("Aram", "1"), new TapeMod("Same", "1") };
        var recorded = new[] { B(1, nonUi: 5), B(2, nonUi: 2) };
        var live = new Dictionary<string, PatchSummary>
        {
            ["Aram"] = new() { Methods = 6, NonUiMethods = 5, Digest = H(8, 8) },
            ["Same"] = recorded[1].Patches!,
        };
        var findings = ModBuildCheck.ComparePatches(mods, recorded,
            new[] { new UnattributedPatches("gone", new PatchSummary { Methods = 1, NonUiMethods = 1, Digest = H(1, 8) }) },
            live, Array.Empty<UnattributedPatches>(), new[] { "Aram", "Same" });
        Assert.Equal(2, findings.Count);
        Assert.Contains("Aram patches the game differently", findings[0].Text);
        Assert.Contains("\"gone\"", findings[1].Text);
    }

    [Fact]
    public void ResumesWithAnotherBuildAreReported()
    {
        var tape = Tape("cairn-recorder", new List<object?> { Mod("Aram", "1"), Mod("CairnRecorder", "0.4") },
            new List<object?> { BuildMap(1), BuildMap(3) },
            null, Session(new[] { BuildMap(5), BuildMap(3) }), Session(new[] { BuildMap(5), BuildMap(3), BuildMap(6) }));
        var inventory = TapeModInventory.From(tape)!;
        var findings = ModBuildCheck.SessionChanges(inventory, 0);
        Assert.Equal(2, findings.Count);
        Assert.Contains("build changed for Aram", findings[0].Text);
        Assert.Contains("the tape does not name", findings[1].Text);
        Assert.Empty(ModBuildCheck.SessionChanges(inventory, 2));
    }

    [Fact]
    public void ThePatchDigestIsTheSortedLines()
    {
        var a = new PatchSummary.Patch("MegaCrit.Sts2.Core.Combat.X.Y()", false, "prefix");
        var b = new PatchSummary.Patch("MegaCrit.Sts2.Core.Nodes.N.Z(System.Int32)", true, "postfix");
        var c = new PatchSummary.Patch("MegaCrit.Sts2.Core.Combat.X.Y()", false, "postfix");
        var s = PatchSummary.Of(new[] { a, b, c })!;
        Assert.Equal(2, s.Methods);
        Assert.Equal(1, s.NonUiMethods);
        var lines = new[] { a.Line, b.Line, c.Line }.OrderBy(l => l, StringComparer.Ordinal);
        var expected = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))[..8];
        Assert.Equal(expected, s.Digest);
        Assert.True(s.SameAs(PatchSummary.Of(new[] { c, b, a })));
        Assert.True(PatchSummary.IsUiNamespace("MegaCrit.Sts2.Core.Nodes.Screens"));
        Assert.True(PatchSummary.IsUiNamespace("SomeMod.VfxStuff"));
        Assert.False(PatchSummary.IsUiNamespace("MegaCrit.Sts2.Core.NodesExtra"));
    }

    /// <summary>The live E13 tapes (Cairn Recorder 0.4): the inventory pairs with the mods list.</summary>
    [LiveFact("BC4CTTQ7JP0D_*.spgn")]
    public void LiveTapeInventoryPairsWithItsMods()
    {
        var tape = SpgnTape.Load(ModStateTests.Live("BC4CTTQ7JP0D_*.spgn")!);
        var inventory = TapeModInventory.From(tape)!;
        Assert.True(inventory.HasBuilds, "the tape has no preamble key 30");
        Assert.Equal(inventory.Mods.Count, inventory.Builds!.Count);
        Assert.Contains(inventory.Builds, b => b.DllHash is { Length: 16 });
    }
}
