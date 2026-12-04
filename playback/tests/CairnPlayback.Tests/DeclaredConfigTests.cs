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
}
