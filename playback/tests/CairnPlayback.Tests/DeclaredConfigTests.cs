using CairnPlayback;
using Spgn;
using Xunit;

/// <summary>Cairn E13 part C in Playback: reading declared config (ModState key 4) and excluded mods (key 6).</summary>
public class DeclaredConfigTests
{
    [Fact]
    public void Key4IsReadInTheTapesOrder()
    {
        // As the recorder encodes it, decoded by Playback's own reader.
        var key4 = new Dictionary<object, object?>
        {
            ["Downfall"] = new Dictionary<object, object?> { ["PrismaticOption"] = "DownfallOnly", ["HideChamp"] = "False" },
            ["M"] = new Dictionary<object, object?> { ["mod:settings.json#/rules"] = new Dictionary<object, object?> { ["deck_size"] = 12L } },
            [5L] = "skipped",
        };
        var decoded = (Dictionary<object, object?>)new CborReader(Cbor.Encode(key4), 0).Read()!;
        var config = TapeModState.ConfigIn(decoded);
        Assert.Equal(new[] { ("Downfall", "PrismaticOption"), ("Downfall", "HideChamp"), ("M", "mod:settings.json#/rules") },
            config.Select(c => (c.Mod, c.Entry)));
        Assert.Equal("DownfallOnly", config[0].Value);
        Assert.False(config[0].IsFile);
        Assert.True(config[2].IsFile);
        Assert.Empty(TapeModState.ConfigIn(null));
    }

    [Fact]
    public void AppliedLineNamesThePlayersOwnValueNotAnEarlierRecords()
    {
        // 4B4ZBNTFM1FB: the player has All; run start applied DownfallOnly; a later resume record applies All.
        Assert.Equal("DownfallOnly applied for the replay (the player has All; put back when the replay stops)",
            DeclaredConfigReplay.AppliedLine("DownfallOnly", "DownfallOnly", "All", "All"));
        Assert.Equal("All applied for the replay (the player's own value as well)",
            DeclaredConfigReplay.AppliedLine("All", "All", "All", "All"));
    }

    [Fact]
    public void RecordedConfigIsNotAppliedFromATeammatesSeat()
    {
        // E0TVEN98PAA9: the host (player 1) recorded DownfallOnly; replayed as player 2, who played with VanillaOnly.
        Assert.Equal("Mod config declared by the mods (2 value(s)): the recorded config belongs to player 1, who recorded the tape, "
                     + "not to player 2, whose seat this replay is seen from; not applied (the local game keeps its own config).",
            DeclaredConfigReplay.OtherSeatLine(viewsAnotherPlayer: true, recordingSlot: 0, localSlot: 1, values: 2));
        // From the recording player's own seat the values are applied as before.
        Assert.Null(DeclaredConfigReplay.OtherSeatLine(viewsAnotherPlayer: false, recordingSlot: 0, localSlot: 0, values: 2));
    }

    [Fact]
    public void ExcludedModsAreToldFromOtherLeftOutEntries()
    {
        var left = new[]
        {
            "HextechRunes: excluded",
            "/players/0/relics/2/props/strings/0: private name",
            "/x: excluded",
            "Downfall config SteamUserName: private name",
            "M config mod:a.json#/b: excluded",
            "Other: too large (5000 bytes)",
        };
        Assert.Equal(new[] { "HextechRunes" }, TapeModState.ExcludedIn(left));
    }

    [Fact]
    public void SummaryCountsWhatIsInEffectAndWarnsAboutWhatIsNot()
    {
        var lines = new List<string>
        {
            "ActToggler2 config EnabledAct1: Exordium:100 applied for the replay (the player has ; put back when the replay stops)",
            "ActToggler2 config EnabledAct2: , as recorded",
            "ActsFromThePast config RebalancedMode: the mod's config has no such property; not applied",
            "Watcher config user:w.json#/x: differs from the recording; not applied (Playback does not write the player's files, so the mod uses this game's value)",
        };
        string summary = DeclaredConfigReplay.Summary(lines, new[] { "ActToggler2", "ActsFromThePast" })!;
        Assert.StartsWith("Mod config: 2 of 4 value(s) in effect for the replay (all BaseLib settings of ActToggler2, ActsFromThePast are on the tape); 1 differ", summary);
        Assert.Contains("(ActToggler2)", summary);
        Assert.Contains("Warning: 2 could not be applied (ActsFromThePast, Watcher)", summary);
        Assert.Null(DeclaredConfigReplay.Summary(new List<string>(), Array.Empty<string>()));
        Assert.Equal("Mod config: 1 of 1 value(s) in effect for the replay.",
            DeclaredConfigReplay.Summary(new List<string> { "Downfall config PrismaticOption: All, as recorded" }, Array.Empty<string>()));
    }
}
