using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// The game's run history for a tape that starts mid-run (its RunStart is at a later floor: the recording began on a
/// continued save). The game writes one file per finished run, <c>saves/history/&lt;start_time&gt;.run</c> under the
/// player's profile; the engine fast-forwards the floors before the tape from it, deciding as it says.
/// <para>
/// Read-only: files are only read, never written, moved or migrated (the game's own loader may rewrite an old schema).
/// The match is the one mentor-accuracy's <c>history_start.py</c> makes, by seed, narrowed by what the tape's header
/// also says (build, ascension, characters). A tape that records the run's start time (run params key 9, spgn-spec E16,
/// Cairn Recorder 0.4.6 and later) takes the matching file with that exact <c>start_time</c>. Otherwise, or when no file
/// has it, several runs of one seed are told apart by their start time, the latest one that began before the tape was
/// written.
/// </para>
/// </summary>
internal static class RunHistoryLookup
{
    /// <summary>The refusal when no file matches.</summary>
    public const string NotFound = "the run history for this run isn't on this computer";

    /// <summary>
    /// What the tape says about its run, to match a history file against. <paramref name="StartTime"/> is the run's
    /// <c>start_time</c> when the tape records it (E16), else null.
    /// </summary>
    public sealed record RunKey(string Seed, string? Build, int Ascension, IReadOnlyList<string> Characters, DateTimeOffset? RecordedAt,
        long? StartTime = null);

    /// <summary>A history file that matched: its file name, its start time and its JSON, as is.</summary>
    public sealed record Match(string FileName, long StartTime, JsonObject History);

    /// <summary>Whether the tape opens on a RunStart at a floor after the run's start (a recording of a continued save).</summary>
    public static bool StartsMidRun(SpgnTape tape)
    {
        var rs = tape.Records.OfType<BoundaryRecord>().FirstOrDefault(b => b.Type == BoundaryType.RunStart);
        return rs != null && rs.TotalFloor > 0;
    }

    public static RunKey KeyOf(SpgnTape tape, string tapePath)
    {
        var h = tape.Header;
        return new RunKey(h.Seed, h.GameVersion, h.RunParams.Ascension, h.RunParams.Characters, RecordedAt(Path.GetFileName(tapePath)),
            h.RunParams.StartTime);
    }

    /// <summary>The UTC time in a recorder file name, <c>SEED_20261008T025313Z_victory.spgn</c>, or null.</summary>
    public static DateTimeOffset? RecordedAt(string fileName)
    {
        var m = Regex.Match(fileName, @"_(\d{8}T\d{6})Z");
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
            ? new DateTimeOffset(t, TimeSpan.Zero) : null;
    }

    /// <summary>
    /// The history among <paramref name="files"/> (name, text) for <paramref name="key"/>, or null. Unreadable files and
    /// files of other runs are skipped.
    /// </summary>
    public static Match? Pick(IEnumerable<(string Name, string Text)> files, RunKey key)
    {
        var found = new List<Match>();
        foreach (var (name, text) in files)
        {
            if (!text.Contains($"\"{key.Seed}\"", StringComparison.Ordinal)) continue;
            JsonObject? root;
            try { root = JsonNode.Parse(text) as JsonObject; }
            catch (System.Text.Json.JsonException) { continue; }
            if (root == null || Str(root["seed"]) != key.Seed) continue;
            if (key.Build != null && Str(root["build_id"]) is { } build && !string.Equals(build, key.Build, StringComparison.OrdinalIgnoreCase)) continue;
            if (Int(root["ascension"]) is { } asc && asc != key.Ascension) continue;
            if (root["players"] is JsonArray players && key.Characters.Count > 0)
            {
                var chars = players.Select(p => Str(p?["character"])).ToList();
                if (!chars.SequenceEqual(key.Characters, StringComparer.Ordinal)) continue;
            }
            long start = Int(root["start_time"]) ?? StartFromName(name) ?? 0;
            found.Add(new Match(name, start, root));
        }
        if (key.StartTime is { } exact && found.FirstOrDefault(m => m.StartTime == exact) is { } same) return same;
        if (found.Count <= 1) return found.FirstOrDefault();
        var before = key.RecordedAt is { } at ? found.Where(m => m.StartTime <= at.ToUnixTimeSeconds()).ToList() : found;
        return (before.Count > 0 ? before : found).OrderByDescending(m => m.StartTime).First();
    }

    /// <summary>
    /// The running game's history folders for the current profile: the one for the game's current mod state first
    /// (a recorded run is a modded run), then the other one. Paths only; nothing is created.
    /// </summary>
    public static IEnumerable<string> GameHistoryDirs()
    {
        int profile = MegaCrit.Sts2.Core.Saves.SaveManager.Instance.CurrentProfileId;
        bool modded = MegaCrit.Sts2.Core.Saves.UserDataPathProvider.IsRunningModded;
        foreach (bool mods in new[] { modded, !modded })
        {
            string rel = MegaCrit.Sts2.Core.Saves.Managers.RunHistorySaveManager.GetHistoryPath(profile, mods);
            yield return Godot.ProjectSettings.GlobalizePath(MegaCrit.Sts2.Core.Saves.UserDataPathProvider.GetAccountScopedBasePath(rel));
        }
    }

    /// <summary>The history for the tape's run from the running game's own save folder (read-only), or null.</summary>
    public static Match? FindInGame(RunKey key) => Pick(ReadAll(GameHistoryDirs()), key);

    /// <summary>Every <c>*.run</c> in <paramref name="dirs"/> that can be read, as (file name, text).</summary>
    public static IEnumerable<(string Name, string Text)> ReadAll(IEnumerable<string> dirs)
    {
        foreach (string dir in dirs)
        {
            string[] files;
            try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.run") : Array.Empty<string>(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (string file in files.OrderBy(f => f, StringComparer.Ordinal))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                yield return (Path.GetFileName(file), text);
            }
        }
    }

    private static long? StartFromName(string name) => long.TryParse(Path.GetFileNameWithoutExtension(name), out long t) ? t : null;

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static long? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<long>(out var l) ? l : null;
}
