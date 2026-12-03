using System.Text.Json;
using System.Text.Json.Nodes;

namespace Spgn;

/// <summary>
/// Where a replay starts when it does not start at the beginning of the run: a game save of the run (the game's own
/// <c>SerializableRun</c> JSON, as <c>current_run.save</c> holds it) and the tape record the save belongs before.
/// <para>
/// The game saves a run at one kind of point: inside the map move into a room (<c>RunManager.EnterMapPointInternal</c>),
/// after the old room's exit and before the new room is built. Loading the save builds that room, so the replay starts
/// at the new room's first record (the one after the old room's RoomExit boundary) and checks the room's entry
/// boundaries as the loaded game raises them. Everything before <see cref="Record"/> is not replayed.
/// </para>
/// <para>
/// Who makes the save does not matter to the replay: a simulator that ran the tape up to that point (Spire Mentor's
/// engine through mentor-accuracy's <c>seek.py</c>), or a save the game wrote itself. Co-op: a save with every player
/// (the game's <c>current_run_mp.save</c>), loaded with the replay as host as a co-op replay starts (docs/PLAN.md,
/// "Starting from a save").
/// </para>
/// </summary>
/// <param name="Record">Index of the tape record the replay starts at (the new room's first record).</param>
/// <param name="SaveJson">The run save, <c>SerializableRun</c> JSON.</param>
/// <param name="Source">Who made the save, for the log.</param>
public sealed record StartPoint(int Record, string SaveJson, string? Source)
{
    /// <summary>File name suffix of a start file: <c>NAME.cairnstart.json</c>.</summary>
    public const string Suffix = ".cairnstart.json";

    public const string Format = "cairn-start/1";

    /// <summary>
    /// Reads a start file: <c>{"format": "cairn-start/1", "tape": "TAPE.spgn", "record": N, "source": "...",
    /// "save": {SerializableRun}}</c>. <c>tape</c> is relative to the start file's folder. Returns the tape's full path
    /// and the start point.
    /// </summary>
    public static (string TapePath, StartPoint Start) Load(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))?.AsObject()
            ?? throw new InvalidDataException($"{Path.GetFileName(path)}: not a JSON object");
        string format = root["format"]?.GetValue<string>() ?? "";
        if (format != Format) throw new InvalidDataException($"{Path.GetFileName(path)}: format '{format}', expected '{Format}'");
        string tape = root["tape"]?.GetValue<string>() ?? throw new InvalidDataException($"{Path.GetFileName(path)}: no tape");
        int record = root["record"]?.GetValue<int>() ?? throw new InvalidDataException($"{Path.GetFileName(path)}: no record");
        var save = root["save"] as JsonObject ?? throw new InvalidDataException($"{Path.GetFileName(path)}: no save");
        string dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        return (Path.GetFullPath(Path.Combine(dir, tape)),
            new StartPoint(record, save.ToJsonString(), root["source"]?.GetValue<string>()));
    }

    /// <summary>Writes a start file (the inverse of <see cref="Load"/>).</summary>
    public static void Save(string path, string tapeRelativePath, StartPoint start)
    {
        var root = new JsonObject
        {
            ["format"] = Format,
            ["tape"] = tapeRelativePath,
            ["record"] = start.Record,
            ["source"] = start.Source,
            ["save"] = JsonNode.Parse(start.SaveJson),
        };
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
