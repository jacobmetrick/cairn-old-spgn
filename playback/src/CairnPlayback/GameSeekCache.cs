using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Godot;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Seek by the game's own saves (prototype, docs/GAME-SEEK.md), the C#-only alternative to <see cref="SimSeek"/>.
/// <para>
/// While a replay runs clean, every room-entry save the game makes (taken by <see cref="StepBack.OnRoomEntered"/>, the
/// game's own <c>RunManager.ToSave</c> at the map move, which the replay keeps instead of writing) is kept on disk in
/// Playback's own folder: <c>cairn-playback/seek-cache/KEY/fFFF-rRECORD.cairnstart.json</c>. KEY is the tape's bytes'
/// hash and the running game version, so a save is only ever used for the same tape on the same game build. A later seek
/// to floor N starts from the newest kept save at or before floor N and fast-forwards the rest
/// (<see cref="FastSeek"/>), so a seek into a part of the tape any earlier replay has reached is one room load.
/// </para>
/// <para>
/// Off unless the game is started with <see cref="Argument"/>. The saves are the game's, made by the game's code from
/// the game's state, so nothing about the run is modelled. Nothing is written outside Playback's folder.
/// </para>
/// </summary>
internal static class GameSeekCache
{
    /// <summary>Turns the cache on: kept saves are written, and a seek starts from one when it can.</summary>
    public const string Argument = "--cairn-game-seek";

    /// <summary>A check (<see cref="BulkCheck"/>) starts each single-player tape from its kept save at FLOOR.</summary>
    public const string CheckArgument = "--cairn-check-gameseek";

    private static readonly Regex FileName = new(@"^f(\d+)-r(\d+)" + Regex.Escape(StartPoint.Suffix) + "$");

    public static bool Enabled => Args().Contains(Argument) || CheckFloor != null;

    public static int? CheckFloor => Args()
        .Where(a => a.StartsWith(CheckArgument + "=", StringComparison.Ordinal))
        .Select(a => int.TryParse(a[(CheckArgument.Length + 1)..], out int f) ? f : (int?)null)
        .FirstOrDefault(f => f != null);

    private static IEnumerable<string> Args() => OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs());

    private static readonly Dictionary<string, string> Keys = new();

    /// <summary>The cache folder of this tape on this game build.</summary>
    public static string Folder(string tapePath)
    {
        string full = Path.GetFullPath(tapePath);
        if (!Keys.TryGetValue(full, out string? key))
        {
            using var stream = File.OpenRead(full);
            string hash = Convert.ToHexString(SHA256.HashData(stream))[..20].ToLowerInvariant();
            string version = (GameBuild.RunningVersion ?? "unknown").Replace('.', '_');
            Keys[full] = key = $"{version}-{hash}";
        }
        return Path.Combine(TapeBrowser.WorkDir, "seek-cache", key);
    }

    /// <summary>Key of the live ID counters added to a kept save (the game's save doesn't hold them).</summary>
    public const string CountersKey = "cairn_counters";

    private static (uint Action, uint Hook)? _countersAtSave;

    /// <summary>
    /// At the game's save point (the map move, saving off): the action and hook ID counters, which the game's save doesn't
    /// hold. A replay from the save would otherwise derive them from the tape (<see cref="Spgn.RunCounters"/>), which
    /// can't place an ID the game used for a choice it settled by itself (N5WQALPVD6BR floor 46: one action ID ahead).
    /// </summary>
    public static void OnSavePoint()
    {
        _countersAtSave = null;
        if (!Enabled) return;
        var rm = MegaCrit.Sts2.Core.Runs.RunManager.Instance;
        if (CombatLoader.NextActionIdField?.GetValue(rm.ActionQueueSet) is uint a
            && CombatLoader.NextHookIdField?.GetValue(rm.ActionQueueSynchronizer) is uint h)
            _countersAtSave = (a, h);
    }

    /// <summary>The live counters a kept save carries, or null (a save from anything else).</summary>
    public static (uint Action, uint Hook)? CountersOf(StartPoint start)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(start.SaveJson)?[CountersKey] is System.Text.Json.Nodes.JsonObject c
                && c["next_action_id"]?.GetValue<uint>() is uint a && c["next_hook_id"]?.GetValue<uint>() is uint h)
                return (a, h);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        return null;
    }

    /// <summary>Keeps a room-entry save of a replay that has been clean so far.</summary>
    public static void Keep(ReplayController rc, int floor, StartPoint start)
    {
        var counters = _countersAtSave;
        _countersAtSave = null;
        if (!Enabled) return;
        if (rc.Divergences.Count > 0 || rc.ChecksumsDiffering > 0) return;
        try
        {
            string dir = Folder(rc.TapePath);
            string path = Path.Combine(dir, $"f{floor:D3}-r{start.Record}{StartPoint.Suffix}");
            if (File.Exists(path)) return;
            Directory.CreateDirectory(dir);
            string tmp = path + ".tmp";
            string json = start.SaveJson;
            if (counters is var (action, hook) && System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject o)
            {
                o[CountersKey] = new System.Text.Json.Nodes.JsonObject { ["next_action_id"] = action, ["next_hook_id"] = hook };
                json = o.ToJsonString();
            }
            StartPoint.Save(tmp, Path.GetFileName(rc.TapePath), start with { SaveJson = json, Source = "the game's own room-entry save, kept by an earlier clean replay" });
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { ModEntry.LogError($"Game seek: could not keep the save at floor {floor}: {ex.Message}"); }
    }

    /// <summary>
    /// The newest kept save at or before <paramref name="floor"/> (its floor and start point), or null with the reason.
    /// </summary>
    public static (int Floor, StartPoint? Start, string Note) Find(string tapePath, int floor)
    {
        string dir;
        try { dir = Folder(tapePath); }
        catch (Exception ex) { return (0, null, $"the tape could not be hashed: {ex.Message}"); }
        if (!Directory.Exists(dir)) return (0, null, "no replay of this tape on this game build has kept saves yet");
        var best = Directory.EnumerateFiles(dir, "*" + StartPoint.Suffix)
            .Select(p => (Path: p, M: FileName.Match(Path.GetFileName(p))))
            .Where(x => x.M.Success)
            .Select(x => (x.Path, Floor: int.Parse(x.M.Groups[1].Value), Record: int.Parse(x.M.Groups[2].Value)))
            .Where(x => x.Floor <= floor && x.Floor > 1)
            .OrderByDescending(x => x.Floor).ThenByDescending(x => x.Record)
            .FirstOrDefault();
        if (best.Path == null) return (0, null, $"no kept save at or before floor {floor}");
        try
        {
            var (_, start) = StartPoint.Load(best.Path);
            return (best.Floor, start, "");
        }
        catch (Exception ex) { return (0, null, $"the kept save {Path.GetFileName(best.Path)} could not be read: {ex.Message}"); }
    }
}
