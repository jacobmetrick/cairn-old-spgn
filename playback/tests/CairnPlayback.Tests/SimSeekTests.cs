using System.Text.Json.Nodes;
using CairnPlayback;
using Xunit;

namespace CairnPlayback.Tests;

[Collection("ModelIdCache")] // TapeRows swaps the game's net-ID cache (TapeIdScope)
public class SimSeekTests
{
    [Fact]
    public void MissingLibraryIsARefusalNotACrash()
    {
        // The test host has no cairn_sim library next to it: the call must come back as an error answer, so the seek
        // falls back to fast-forwarding instead of throwing.
        var (code, json) = SimSeek.Call("version", "{}");
        if (code == 0) return; // a developer machine with the library on the search path
        Assert.Equal(1, code);
        Assert.False(string.IsNullOrEmpty(JsonNode.Parse(json)?["error"]?.GetValue<string>()));
        Assert.Null(SimSeek.Version());
    }

    [Fact]
    public void LibraryFileIsNamedPerPlatform()
    {
        string? path = SimSeek.LibraryPath();
        Assert.NotNull(path);
        Assert.EndsWith(OperatingSystem.IsWindows() ? "cairn_sim.dll" : OperatingSystem.IsMacOS() ? "libcairn_sim.dylib" : "libcairn_sim.so", path);
    }
}
