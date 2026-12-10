using System.Text.Json;
using System.Xml.Linq;
using SpgnWriter;
using Xunit;

/// <summary>
/// The version written in key 6 (<see cref="Recorder.Version"/>) is the package's: <c>CairnRecorder.csproj</c>'s
/// <c>Version</c> and the mod manifest <c>content/CairnRecorder/CairnRecorder.json</c>. Package 0.5.10 once shipped
/// writing "0.5.9", which made its tapes look older than they were.
/// </summary>
public class RecorderVersionTests
{
    private static string RecorderDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var dir = Path.Combine(d.FullName, "src", "CairnRecorder");
            if (File.Exists(Path.Combine(dir, "CairnRecorder.csproj"))) return d.FullName;
            dir = Path.Combine(d.FullName, "recorder", "src", "CairnRecorder");
            if (File.Exists(Path.Combine(dir, "CairnRecorder.csproj"))) return Path.Combine(d.FullName, "recorder");
        }
        throw new InvalidOperationException("recorder folder not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void TapeVersionIsThePackageVersion()
    {
        string root = RecorderDir();
        string csproj = XDocument.Load(Path.Combine(root, "src", "CairnRecorder", "CairnRecorder.csproj"))
            .Descendants("Version").First().Value.Trim();
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "content", "CairnRecorder", "CairnRecorder.json")));
        string json = manifest.RootElement.GetProperty("version").GetString()!;
        Assert.Equal(csproj, Recorder.Version);
        Assert.Equal(json, Recorder.Version);
    }
}
