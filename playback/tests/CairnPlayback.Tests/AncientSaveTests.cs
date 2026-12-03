using System.Linq;
using Spgn;
using Xunit;

/// <summary>
/// An Ancient event saves the run when it finishes, so an option taken before a save and exit stands after the resume
/// (WY8S4RELNUH2 floor 34, Tanx's WAR_HAMMER, Spirebird v0.111.0). See <c>ReplayScript.KeptEventOptions</c>.
/// </summary>
public class AncientSaveTests
{
    [TapeFact("WY8S4RELNUH2")]
    public void AnAncientOptionBeforeSaveAndExitIsReplayed()
    {
        var script = ReplayScript.Build(SpgnTape.Load(TestTapes.Find("WY8S4RELNUH2")!));
        var option = script.Steps.Single(s => s.Record is AuxRecord { AuxType: AuxRecord.EventOption } a && a.DataText == "EVENT.TANX");
        Assert.Equal(StepRole.Input, option.Role);
    }
}
