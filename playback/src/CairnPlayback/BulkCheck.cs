using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;

namespace CairnPlayback;

/// <summary>
/// Checking tapes unattended: start the game with <c>--cairn-check PATH</c> (a tape, a Spire Codex journal or a folder of
/// them; several separated by <c>;</c>), optionally with Godot's <c>--headless</c>. From the main menu each tape is
/// replayed to its end at fast-forward speed (<see cref="FastSeek"/>) with every check on; a tape that gets stuck is
/// recorded as stuck instead of waiting for a click. One line per tape goes to
/// <c>cairn-playback/checks/check-TIME.txt</c> in the game's user folder (and the game's log), then the game quits.
/// Tapes are copied into the mod's folder first, as from the tape list; originals are only read.
/// </summary>
internal static class BulkCheck
{
    public const string Argument = "--cairn-check";

    private static Queue<string>? _queue;
    private static string? _output;
    private static ulong _started;
    private static int _total, _clean;

    /// <summary>True while a check run is going on.</summary>
    public static bool Running => _queue != null;

    /// <summary>The paths given after <see cref="Argument"/>, or null when the game was not started to check tapes.</summary>
    private static string? RequestedPaths()
    {
        var args = OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()).ToList();
        int i = args.IndexOf(Argument);
        if (i >= 0 && i + 1 < args.Count) return args[i + 1];
        var joined = args.FirstOrDefault(a => a.StartsWith(Argument + "=", StringComparison.Ordinal));
        return joined?[(Argument.Length + 1)..];
    }

    /// <summary>Called whenever the main menu is ready: starts a check run once, then the next tape of it.</summary>
    public static void OnMainMenu()
    {
        if (_queue == null)
        {
            if (_output != null || RequestedPaths() is not { Length: > 0 } paths) return;
            var tapes = Expand(paths).ToList();
            _queue = new Queue<string>(tapes);
            _total = tapes.Count;
            _started = Time.GetTicksMsec();
            string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
            Directory.CreateDirectory(dir);
            _output = Path.Combine(dir, $"check-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            Write($"Cairn Playback check of {tapes.Count} recording(s) from {paths}; fast-forward, every check on.");
            Write("result\tsteps\tseconds\trecording\tfirst divergence or reason");
        }
        // Start from a fresh frame: the main menu is still being built.
        Callable.From(() => TaskHelper.RunSafely(NextAsync())).CallDeferred();
    }

    private static IEnumerable<string> Expand(string paths)
    {
        foreach (string raw in paths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string path = raw.Trim('"');
            if (Directory.Exists(path))
            {
                foreach (string f in Directory.EnumerateFiles(path, "*.spgn").Concat(Directory.EnumerateFiles(path, "*.jsonl")).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    yield return f;
            }
            else if (File.Exists(path)) yield return path;
            else Write($"missing\t-\t-\t{path}\tno such file or folder");
        }
    }

    private static async Task NextAsync()
    {
        if (_queue == null) return;
        if (_queue.Count == 0)
        {
            Write($"Done: {_clean} of {_total} with no divergence, in {(Time.GetTicksMsec() - _started) / 1000.0:0.0} s.");
            _queue = null;
            ((SceneTree)Engine.GetMainLoop()).Quit();
            return;
        }
        string tape = _queue.Dequeue();
        try
        {
            string copy = TapeBrowser.CopyTape(tape);
            await ReplayController.StartAsync(copy, check: true);
        }
        catch (Exception ex)
        {
            Write($"refused\t-\t-\t{Path.GetFileName(tape)}\t{ex.Message}");
            await NextAsync();
        }
    }

    /// <summary>Records a finished or stopped replay of the run and goes back to the main menu for the next one.</summary>
    public static void ReplayEnded(ReplayController c)
    {
        if (_queue == null) return;
        string result = c.Finished ? (c.Divergences.Count == 0 ? "clean" : $"{c.Divergences.Count}-divergences") : "stuck";
        if (c.Finished && c.Divergences.Count == 0) _clean++;
        string detail = c.Divergences.Count > 0 ? c.Divergences[0].ToString() : c.Finished ? "" : c.Status;
        Write($"{result}\t{c.CurrentDecision}/{c.Script.DecisionCount}\t{c.ElapsedSeconds:0.0}\t{Path.GetFileName(c.TapePath)}\t{detail}");
        Callable.From(() => TaskHelper.RunSafely(NGame.Instance!.ReturnToMainMenu())).CallDeferred();
    }

    private static void Write(string line)
    {
        ModEntry.Log("check: " + line);
        if (_output == null) return;
        try { File.AppendAllText(_output, line + System.Environment.NewLine); }
        catch (IOException) { }
    }
}
