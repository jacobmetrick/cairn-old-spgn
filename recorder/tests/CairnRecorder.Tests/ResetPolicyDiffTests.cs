using SpgnDiff;
using Xunit;

/// <summary>
/// Spirebird Stats 1.3.0 puts its floor-reset rules in the header's mods list (key 3) as run metadata. spgn-diff
/// expects its run id to differ between two recordings and the entry to be missing from Cairn Recorder's tapes, but
/// not the rules or the outcome to differ.
/// </summary>
public class ResetPolicyDiffTests
{
    private static List<object?> Entry(string id, string version) => new() { id, version };

    private static List<object?> Mods(params List<object?>[] entries) => entries.Cast<object?>().ToList();

    private static readonly List<object?> Stats = Entry("spirebird_stats", "1.3.0");

    [Fact]
    public void RunIdDifferenceIsExpected()
    {
        var left = Mods(Stats, Entry(ExpectedRules.ResetPolicyId, "v1:aaa:no_resets:clean"));
        var right = Mods(Stats, Entry(ExpectedRules.ResetPolicyId, "v1:bbb:no_resets:clean"));
        Assert.NotNull(ExpectedRules.ForMods("header.3[1][1]", left, right));
    }

    [Fact]
    public void OutcomeDifferenceIsNotExpected()
    {
        var left = Mods(Stats, Entry(ExpectedRules.ResetPolicyId, "v1:aaa:no_resets:clean"));
        var right = Mods(Stats, Entry(ExpectedRules.ResetPolicyId, "v1:bbb:no_resets:loss"));
        Assert.Null(ExpectedRules.ForMods("header.3[1][1]", left, right));
    }

    [Fact]
    public void EntryMissingOnOneSideIsExpected()
    {
        var spirebird = Mods(Stats, Entry(ExpectedRules.ResetPolicyId, "v1:aaa:no_resets:clean"));
        var cairn = Mods(Stats);
        Assert.NotNull(ExpectedRules.ForMods("header.3", spirebird, cairn));
    }

    [Fact]
    public void OtherModDifferencesAreNotExpected()
    {
        var left = Mods(Stats, Entry("SomeMod", "1.0"));
        var right = Mods(Stats);
        Assert.Null(ExpectedRules.ForMods("header.3", left, right));
        Assert.Null(ExpectedRules.ForMods("header.3[0][1]", Mods(Entry("spirebird_stats", "1.1.0")), Mods(Stats)));
    }
}
