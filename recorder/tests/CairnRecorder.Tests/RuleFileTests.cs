using Spgn;
using SpgnDiff;
using Xunit;

/// <summary>spgn-diff's rule file (<c>--rules</c>): the conditions a rule can depend on.</summary>
public class RuleFileTests
{
    [Fact]
    public void ByTeammateRuleHoldsOnlyForATeammatesRecord()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                { "rules": [ { "where": "record", "path": "6", "when": ["by_teammate"], "reason": "teammate" } ] }
                """);
            var rules = RuleFile.Load(path);
            var record = new PlainRecord();
            Assert.Equal("teammate", rules.ForRecord(record, "6", "a", "b", new RuleFile.Context(false, false, ByTeammate: true)));
            Assert.Null(rules.ForRecord(record, "6", "a", "b", new RuleFile.Context(false, false, ByTeammate: false)));
            Assert.Null(rules.ForRecord(record, "7", "a", "b", new RuleFile.Context(false, false, ByTeammate: true)));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void UnknownConditionIsRefused()
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{ "rules": [ { "where": "record", "path": "6", "when": ["by_someone"], "reason": "x" } ] }""");
            Assert.Throws<FormatException>(() => RuleFile.Load(path));
        }
        finally { File.Delete(path); }
    }

    private sealed class PlainRecord : TapeRecord
    {
        public PlainRecord() : base(0, 0, new CborMap(new Dictionary<object, object?>())) { }
    }
}
