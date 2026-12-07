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
/// The last column of each line is the recording's own damage report (<see cref="Spgn.RecordingDamage"/>), or "-".
/// <para>A start file (<c>NAME.cairnstart.json</c>, <see cref="Spgn.StartPoint"/>) in a checked folder replays its tape
/// from the save it holds, at the record it names, to the end: how a hand-off from a simulator is tested.</para>
/// </summary>
internal static class BulkCheck
{
    public const string Argument = "--cairn-check";

    private static Queue<(string Path, int? Slot, string Label, Spgn.StartPoint? Start, AttentionPass? Pass)>? _queue;
    private static string _currentLabel = "";
    private static string? _output;
    private static ulong _started;
    private static int _total, _clean, _flagged;
    /// <summary>The current recording's own damage report (<see cref="Spgn.RecordingDamage.Summary"/>), or "-".</summary>
    private static string _currentDamage = "-";

    /// <summary>True while a check run is going on.</summary>
    public static bool Running => _queue != null;

    /// <summary>
    /// Opt-in with <c>--cairn-check-handoff</c>: a single-player in-progress tape whose replay reaches its resume point
    /// raises <see cref="PlaybackStatus.HandedOff"/> as an interactive replay does, and the run stays alive for
    /// <see cref="HandOffSeconds"/> before the next tape, so a recorder can write what it branches off the game thread.
    /// Lets a recorder's hand-off be tested headless. Without the flag a check never hands off.
    /// </summary>
    public const string HandOffArgument = "--cairn-check-handoff";
    public const double HandOffSeconds = 5;
    public static bool HandOff => OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()).Contains(HandOffArgument);

    /// <summary>
    /// Opt-in with <c>--cairn-check-simseek=FLOOR</c>: each single-player tape (not a start file) first asks the engine
    /// for a save at FLOOR (seek by simulation, <see cref="SimSeek"/>) and is checked from there. A refusal is written
    /// to the results and the tape is checked from its start. Lets the in-game seek by simulation be tested headless.
    /// </summary>
    public const string SimSeekArgument = "--cairn-check-simseek";
    public static int? SimSeekFloor => OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs())
        .Where(a => a.StartsWith(SimSeekArgument + "=", StringComparison.Ordinal))
        .Select(a => int.TryParse(a[(SimSeekArgument.Length + 1)..], out int f) ? f : (int?)null)
        .FirstOrDefault(f => f != null);

    /// <summary>
    /// Opt-in with <c>--cairn-check-takeover=RECORD</c>: a single-player replay is taken over (as the overlay's Take over
    /// button and the player's next move do) once it has performed tape record RECORD or a later one. The run then
    /// stays alive as with <see cref="HandOff"/>. Lets Take over, the run timer it sets and a recorder's branch be
    /// tested headless.
    /// </summary>
    public const string TakeOverArgument = "--cairn-check-takeover";
    public static int? TakeOverAfter => OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs())
        .Where(a => a.StartsWith(TakeOverArgument + "=", StringComparison.Ordinal))
        .Select(a => int.TryParse(a[(TakeOverArgument.Length + 1)..], out int r) ? r : (int?)null)
        .FirstOrDefault(r => r != null);

    /// <summary>
    /// Opt-in with <c>--cairn-check-back=RECORD:COUNT[:auto]</c>: once the replay reaches the decision at tape record
    /// RECORD (or the first one after it), it steps back COUNT times in a row (<see cref="StepBack"/>, the Back button's
    /// path), then replays forward to the end with every check on. With <c>:auto</c> the first Back is pressed while the
    /// replay is running, right after it has performed RECORD, as during autoplay. The result line says how many Backs
    /// landed and where; a replay whose Backs did not all land is <c>back-incomplete</c>, not clean. Lets Back be tested
    /// headless.
    /// </summary>
    public const string BackArgument = "--cairn-check-back";
    public sealed record BackPlan(int Record, int Count, bool Autoplay);
    private static readonly Lazy<BackPlan?> BackLazy = new(() => ParseBack(OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs())
        .FirstOrDefault(a => a.StartsWith(BackArgument + "=", StringComparison.Ordinal))?[(BackArgument.Length + 1)..]));
    public static BackPlan? Back => BackLazy.Value;

    /// <summary>Parses <c>RECORD:COUNT[:auto]</c>; null when it isn't one.</summary>
    internal static BackPlan? ParseBack(string? value)
    {
        if (value == null) return null;
        var parts = value.Trim('"').Split(':');
        if (parts.Length is < 2 or > 3 || !int.TryParse(parts[0], out int record) || !int.TryParse(parts[1], out int count)
            || record < 0 || count < 1) return null;
        if (parts.Length == 3 && parts[2] != "auto") return null;
        return new BackPlan(record, count, parts.Length == 3);
    }

    /// <summary>
    /// Opt-in with <c>--cairn-check-attention[=off|on]</c>: every replay runs twice in a row, once with the replay option
    /// "Show attention" (<see cref="AttentionShow"/>, spgn-spec E17) off and once on (off first by default; <c>=on</c>
    /// runs the on pass first). The second pass's result line stands for the pair: it compares the two replays' state checksums, every
    /// one the game made, in order. The option only shows what the tape holds, so they must be equal: a difference is
    /// <c>attention-differs</c>, not clean. A pair with nothing to compare (no state checksums, or the on pass showed no
    /// attention entry) is <c>attention-unchecked</c>. Lets "Show attention on and off replay the same" be tested headless.
    /// </summary>
    public const string AttentionArgument = "--cairn-check-attention";
    /// <param name="OnFirst">The pass with "Show attention" on runs first.</param>
    public sealed record AttentionPlan(bool OnFirst);
    private static readonly Lazy<AttentionPlan?> AttentionLazy = new(() => ParseAttention(OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs())));
    public static AttentionPlan? Attention => AttentionLazy.Value;

    /// <summary>
    /// The first <see cref="AttentionArgument"/> in <paramref name="args"/>: bare or <c>=off</c> runs off first,
    /// <c>=on</c> runs on first; null when it is not there or has any other value.
    /// </summary>
    internal static AttentionPlan? ParseAttention(IEnumerable<string> args)
    {
        foreach (string arg in args)
        {
            if (arg == AttentionArgument) return new AttentionPlan(false);
            if (!arg.StartsWith(AttentionArgument + "=", StringComparison.Ordinal)) continue;
            return arg[(AttentionArgument.Length + 1)..].Trim('"') switch
            {
                "off" => new AttentionPlan(false),
                "on" => new AttentionPlan(true),
                _ => null,
            };
        }
        return null;
    }

    /// <summary>
    /// Compares two replays' state checksums (<see cref="ReplayController.LiveChecksums"/>): null when they are equal,
    /// else where they first differ.
    /// </summary>
    internal static string? CompareChecksums(IReadOnlyList<(string Value, string Context)> first, string firstName,
        IReadOnlyList<(string Value, string Context)> second, string secondName)
    {
        int n = Math.Min(first.Count, second.Count);
        for (int i = 0; i < n; i++)
        {
            if (first[i] == second[i]) continue;
            return $"checksum {i + 1} of {first.Count}/{second.Count} differs: {firstName} {first[i].Value} after {first[i].Context}, "
                + $"{secondName} {second[i].Value} after {second[i].Context}";
        }
        if (first.Count == second.Count) return null;
        var (longer, extra) = first.Count > second.Count ? (firstName, first[n]) : (secondName, second[n]);
        return $"{firstName} made {first.Count} checksums, {secondName} {second.Count}; the first {n} are equal, then {longer} made {extra.Value} after {extra.Context}";
    }

    /// <summary>One pass of an attention pair (<see cref="Attention"/>).</summary>
    private sealed record AttentionPass(bool On, bool Second);
    /// <summary>The first pass of the pair in progress: its state checksums and attention entries shown.</summary>
    private static List<(string Value, string Context)>? _attentionFirst;
    private static int _attentionFirstEntries;
    private static (string Result, string Detail) _attentionFirstResult;
    private static AttentionPass? _currentPass;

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
            // --cairn-check-attention: each replay twice in a row, "Show attention" off and on.
            _queue = new Queue<(string, int?, string, Spgn.StartPoint?, AttentionPass?)>(Attention is { } plan
                ? tapes.SelectMany(t => new[]
                {
                    (t.Path, t.Slot, t.Label, t.Start, (AttentionPass?)new AttentionPass(plan.OnFirst, false)),
                    (t.Path, t.Slot, t.Label, t.Start, (AttentionPass?)new AttentionPass(!plan.OnFirst, true)),
                })
                : tapes.Select(t => (t.Path, t.Slot, t.Label, t.Start, (AttentionPass?)null)));
            _total = _queue.Count;
            _started = Time.GetTicksMsec();
            string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
            Directory.CreateDirectory(dir);
            _output = Path.Combine(dir, $"check-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            Write($"Cairn Playback check of {tapes.Select(t => t.Path).Distinct().Count()} recording(s), {_total} replay(s) (co-op tapes from every player's seat) from {paths}; fast-forward, every check on."
                + (Attention is { } a ? $" Each replay twice, \"Show attention\" {(a.OnFirst ? "on then off" : "off then on")}, state checksums compared." : ""));
            Write("result\tsteps\tseconds\trecording\tfirst divergence or reason\trecording damage");
        }
        // Start from a fresh frame: the main menu is still being built.
        Callable.From(() => { TaskHelper.RunSafely(NextAsync()); }).CallDeferred();
    }

    /// <summary>
    /// Every recording, and a co-op tape once from each player's seat: first the recording player's, then each
    /// other player's ("Watch as"), which runs the replay's other path for the recording player's own decisions.
    /// </summary>
    private static IEnumerable<(string Path, int? Slot, string Label, Spgn.StartPoint? Start)> Expand(string paths)
    {
        foreach (string file in Files(paths))
        {
            // A start file (Spgn.StartPoint): its tape, replayed from the save it holds at the record it names.
            if (file.EndsWith(Spgn.StartPoint.Suffix, StringComparison.OrdinalIgnoreCase))
            {
                (string, int?, string, Spgn.StartPoint?)? started = null;
                try
                {
                    var (tapePath, start) = Spgn.StartPoint.Load(file);
                    started = (tapePath, null, $"{Path.GetFileName(tapePath)} from record #{start.Record} ({Path.GetFileName(file)})", start);
                }
                catch (Exception ex) { Write($"refused	-	-	{Path.GetFileName(file)}	{ex.Message}	-"); }
                if (started is { } s) yield return s;
                continue;
            }
            yield return (file, null, Path.GetFileName(file), null);
            Spgn.SpgnTape? tape = null;
            // A co-op Spire Codex journal with the action stream translates into a tape, so it is checked from every seat too.
            try { tape = Spgn.Recording.Load(file).Tape; } catch (Exception) { }
            // Only a tape that says who recorded it can be watched from another seat (not Spirebird's, which is refused).
            if (tape == null || tape.PlayerIds.Count < 2 || tape.LocalPlayerId is not { } recorder) continue;
            int recording = tape.SlotOf(recorder);
            for (int slot = 0; slot < tape.PlayerIds.Count; slot++)
                if (slot != recording) yield return (file, slot, $"{Path.GetFileName(file)} as player {slot + 1}", null);
        }
    }

    private static IEnumerable<string> Files(string paths)
    {
        foreach (string raw in paths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string path = raw.Trim('"');
            if (Directory.Exists(path))
            {
                foreach (string f in Directory.EnumerateFiles(path, "*.spgn").Concat(Directory.EnumerateFiles(path, "*.jsonl"))
                    .Concat(Directory.EnumerateFiles(path, "*" + Spgn.StartPoint.Suffix)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    yield return f;
            }
            else if (File.Exists(path)) yield return path;
            else Write($"missing\t-\t-\t{path}\tno such file or folder\t-");
        }
    }

    private static async Task NextAsync()
    {
        if (_queue == null) return;
        if (_queue.Count == 0)
        {
            Write($"Done: {_clean} of {_total} with no divergence, in {(Time.GetTicksMsec() - _started) / 1000.0:0.0} s."
                + (_flagged > 0 ? $" {_flagged} replay(s) of recordings that report their own damage." : ""));
            _queue = null;
            ((SceneTree)Engine.GetMainLoop()).Quit();
            return;
        }
        var (tape, slot, label, start, pass) = _queue.Dequeue();
        _currentPass = pass;
        if (pass != null)
        {
            AttentionShow.Enabled = pass.On;
            label += pass.On ? " (attention on)" : " (attention off)";
            if (!pass.Second) _attentionFirst = null;
        }
        _currentLabel = label;
        _currentDamage = "-";
        try
        {
            string copy = TapeBrowser.CopyTape(tape);
            // Read before the replay starts, so a recording that is refused still says it was damaged.
            var (journal, loaded) = Spgn.Recording.Load(copy);
            if (Spgn.RecordingDamage.Of(journal, loaded) is { } damage)
            {
                _currentDamage = damage.Summary;
                _flagged++;
            }
            var controller = await ReplayController.StartAsync(copy, viewSlot: slot, check: true, start: start, simSeekFloor: start == null ? SimSeekFloor : null);
            if (controller.SimNote is { } simNote) Write($"simseek\t-\t-\t{label}\t{simNote}\t-");
        }
        catch (Exception ex)
        {
            Write($"refused\t-\t-\t{label}\t{ex.Message}\t{_currentDamage}");
            // A start that failed after the run was created leaves it set, and every later start would fail with
            // "State is already set": go back to the main menu, which starts the next tape.
            if (MegaCrit.Sts2.Core.Runs.RunManager.Instance.DebugOnlyGetState() != null)
            {
                Callable.From(() => { TaskHelper.RunSafely(NGame.Instance!.ReturnToMainMenu()); }).CallDeferred();
                return;
            }
            await NextAsync();
        }
    }

    /// <summary>Records a finished or stopped replay of the run and goes back to the main menu for the next one.</summary>
    public static void ReplayEnded(ReplayController c)
    {
        if (_queue == null) return;
        string result = c.Divergences.Count > 0 ? $"{c.Divergences.Count}-divergences" : c.Finished ? "clean" : c.HandedOffInCheck ? "taken-over" : "stuck";
        string detail = c.Divergences.Count > 0 ? c.Divergences[0].ToString() : c.Finished ? "" : c.Status;
        if (c.HandedOffInCheck) detail = ("handed off; " + detail).TrimEnd(' ', ';');
        if (Back is { } back)
        {
            var landed = StepBack.CheckArrivals;
            detail = ($"back {landed.Count}/{back.Count}" + (back.Autoplay ? " (the first during autoplay)" : "")
                + (landed.Count > 0 ? " to " + string.Join(", ", landed.Select(r => "#" + r)) : "") + "; " + detail).TrimEnd(' ', ';');
            if (landed.Count < back.Count && result is "clean" or "taken-over") result = "back-incomplete";
        }
        if (_currentPass is { } pass)
        {
            if (!pass.Second)
            {
                _attentionFirst = new List<(string, string)>(c.LiveChecksums);
                _attentionFirstEntries = c.Attention.EntriesShown;
                _attentionFirstResult = (result, detail);
            }
            else
            {
                string attention = AttentionDetail(pass, c, ref result);
                detail = (attention + "; " + detail).TrimEnd(' ', ';');
            }
        }
        if (result is "clean" or "taken-over") _clean++;
        Write($"{result}\t{c.CurrentDecision}/{c.Script.DecisionCount}\t{c.ElapsedSeconds:0.0}\t{_currentLabel}\t{detail}\t{_currentDamage}");
        if (c.HandedOffInCheck)
        {
            // Keep the handed-off run alive while a recorder writes its branch, then go on as usual.
            TaskHelper.RunSafely(ReturnAfterHandOffAsync());
            return;
        }
        Callable.From(() => { TaskHelper.RunSafely(NGame.Instance!.ReturnToMainMenu()); }).CallDeferred();
    }

    /// <summary>
    /// The second pass of an attention pair, whose line stands for the pair: compares its state checksums with the
    /// first pass's and says so; sets <paramref name="result"/> to <c>attention-differs</c> or <c>attention-unchecked</c>
    /// when the pair is not equal or had nothing to compare, and to the first pass's result when only that one was not
    /// clean (only a result that was clean; a divergence or a stuck replay says more).
    /// </summary>
    private static string AttentionDetail(AttentionPass pass, ReplayController c, ref string result)
    {
        var first = _attentionFirst;
        _attentionFirst = null;
        bool clean = result is "clean" or "taken-over";
        if (first == null) { if (clean) result = "attention-unchecked"; return "attention: the first pass did not finish"; }
        var (firstResult, firstDetail) = _attentionFirstResult;
        string firstName = pass.On ? "off" : "on";
        if (clean && firstResult is not ("clean" or "taken-over"))
        {
            result = firstResult;
            return $"attention: the {firstName} pass was {firstResult}: {firstDetail}";
        }
        var (off, on) = pass.On ? (first, c.LiveChecksums) : (c.LiveChecksums, first);
        int shown = pass.On ? c.Attention.EntriesShown : _attentionFirstEntries;
        int views = pass.On ? c.Attention.ViewsOpened : 0;
        string entries = $"{shown} attention entries shown" + (pass.On ? $", {views} views opened" : "");
        if (off.Count == 0 && on.Count == 0)
        {
            if (clean) result = "attention-unchecked";
            return $"attention: no state checksums to compare ({entries})";
        }
        if (CompareChecksums(off, "off", on, "on") is { } difference)
        {
            if (clean) result = "attention-differs";
            return $"attention: {difference} ({entries})";
        }
        if (shown == 0)
        {
            if (clean) result = "attention-unchecked";
            return $"attention: {on.Count} state checksums equal, but the on pass showed no attention entry";
        }
        return $"attention: on and off equal, {on.Count} state checksums ({entries})";
    }

    private static async Task ReturnAfterHandOffAsync()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        await tree.ToSignal(tree.CreateTimer(HandOffSeconds, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);
        await NGame.Instance!.ReturnToMainMenu();
    }

    private static void Write(string line)
    {
        ModEntry.Log("check: " + line);
        if (_output == null) return;
        try { File.AppendAllText(_output, line + System.Environment.NewLine); }
        catch (IOException) { }
    }
}
