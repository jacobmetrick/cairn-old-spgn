using System.Diagnostics;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Rewind prototype, stage 2 of the combat loader (docs/UNDO-VIA-SIMULATOR.md §8.9), off unless
/// <c>--cairn-measure-undo-load</c> is given with <c>--cairn-measure-undo</c>. At each fight's first decision, with the
/// game idle:
/// <list type="number">
/// <item>the engine's combat state before every decision of the tape is fetched once per tape
/// (<c>cairn_sim_call("combat_states")</c>, in process);</item>
/// <item>the live model is copied in place (<see cref="Memento"/>, exact per §8.2);</item>
/// <item>for every later decision N of the fight: the copy is written back, the engine's state for N is loaded
/// (<see cref="CombatLoader"/>), and the state checksum compared with the one the game had at N in a normal replay
/// (<c>cairn-playback/undo-load-ref.tsv</c>: tape, record, checksum, from stage 1's dumps). The loaded state is dumped
/// to <c>checks/undo-load-*.jsonl</c> for an offline field diff;</item>
/// <item>the copy is written back once more, then one decision J is loaded for real (<see cref="UndoMeasure.LoadJump"/>),
/// the screen refreshed, and the replay jumps to J and goes on with every check on.</item>
/// </list>
/// TSV lines in <c>checks/undo-measure-*.tsv</c>: <c>engine</c>, <c>fight</c>, <c>trial</c>, <c>restore</c>, <c>jump</c>.
/// </summary>
internal static class CombatLoadTrial
{
    private static readonly Dictionary<string, Dictionary<int, JsonObject>> StatesByTape = new();
    private static Dictionary<(string, int), uint>? _ref;
    /// <summary>The game's next choice IDs at each decision of a normal replay (4th column of the reference), standing
    /// in for what a rewind logs as the run passes each decision.</summary>
    private static readonly Dictionary<(string, int), List<uint>> RefChoiceIds = new();
    private static CombatLoader.MoveTable? _moves;
    private static bool _fightSeen;

    /// <summary>What the run logged at each decision of the current fight (a rewind's log).</summary>
    private static readonly Dictionary<int, CombatLoader.Logged> Visited = new();
    /// <summary>Jump mode "back": at decision L, load the earlier decision J and go on from there.</summary>
    private static (int J, int L, int F, Dictionary<int, JsonObject> States)? _back;

    public static void OutOfCombat() { _fightSeen = false; Visited.Clear(); _back = null; }

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ');

    private static Dictionary<(string, int), uint> Ref()
    {
        if (_ref != null) return _ref;
        _ref = new();
        string f = Path.Combine(TapeBrowser.WorkDir, "undo-load-ref.tsv");
        if (File.Exists(f))
            foreach (var line in File.ReadAllLines(f))
            {
                var c = line.Split('\t');
                if (c.Length >= 3 && int.TryParse(c[1], out int s) && uint.TryParse(c[2], out uint sum))
                {
                    _ref[(c[0], s)] = sum;
                    if (UndoMeasure.LoadLoggedIds && c.Length >= 4 && c[3].Length > 0)
                        RefChoiceIds[(c[0], s)] = c[3].Split(',').Select(uint.Parse).ToList();
                }
            }
        return _ref;
    }

    /// <summary>The game's checksum at decision <paramref name="s"/> in a normal replay (the reference), or null.</summary>
    public static uint? RefChecksum(string tapeFileName, int s)
    {
        string key = tapeFileName.Length >= 12 ? tapeFileName[..12] : tapeFileName;
        return Ref().TryGetValue((key, s), out uint sum) ? sum : null;
    }

    private static async Task<Dictionary<int, JsonObject>?> StatesAsync(ReplayController rc)
    {
        if (StatesByTape.TryGetValue(rc.TapePath, out var have)) return have;
        if (rc.Tape is not { } tape) return null;
        long t0 = Stopwatch.GetTimestamp();
        var (code, json) = await Task.Run(() =>
        {
            string rows = TapeRows.ToJsonl(tape, rc.TapePath);
            return SimSeek.Call("combat_states", new JsonObject { ["rows"] = rows }.ToJsonString());
        });
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        var resp = JsonNode.Parse(json) as JsonObject;
        var map = new Dictionary<int, JsonObject>();
        if (code == 0 && resp?["states"] is JsonArray states)
            foreach (var n in states)
                if (n is JsonObject o && o["s"] is JsonNode s) map[s.GetValue<int>()] = o;
        UndoMeasure.Write("engine", code, map.Count, $"{ms:F0}", resp?["seconds"]?.ToString() ?? "", resp?["status"]?.ToString() ?? "",
            Clean(resp?["error"]?.ToString() ?? string.Join(" | ", (resp?["divergences"] as JsonArray)?.Select(d => d?.ToString()) ?? Array.Empty<string>())));
        StatesByTape[rc.TapePath] = map;
        return map;
    }

    /// <summary>Called before each combat action is issued, with the game idle. Returns a record to jump to.</summary>
    public static async Task<int?> AtDecisionAsync(ReplayController rc, ReplayStep step)
    {
        int s = step.Record.Index;
        if (!Visited.ContainsKey(s)) Visited[s] = CombatLoader.Snapshot();
        if (_back is { } b && b.L == s)
        {
            _back = null;
            try { return await BackAsync(rc, b.J, b.L, b.F, b.States); }
            catch (Exception ex)
            {
                UndoMeasure.Write("error", s, ex.GetType().Name, Clean(ex.Message), Clean(ex.StackTrace?.Split('\n').FirstOrDefault() ?? ""));
                return null;
            }
        }
        if (_fightSeen) return null;
        _fightSeen = true;
        try { return await FightAsync(rc, step); }
        catch (Exception ex)
        {
            UndoMeasure.Write("error", step.Record.Index, ex.GetType().Name, Clean(ex.Message), Clean(ex.StackTrace?.Split('\n').FirstOrDefault() ?? ""));
            return null;
        }
    }

    /// <summary>The earliest sample in the same round as <paramref name="mid"/>.</summary>
    private static int TurnStart(List<int> samples, int mid, Dictionary<int, JsonObject> states)
    {
        string round = states[mid]["state"]?["round"]?.ToString() ?? "";
        return samples.First(s => s <= mid && states[s]["state"]?["round"]?.ToString() == round);
    }

    private static async Task<int?> FightAsync(ReplayController rc, ReplayStep step)
    {
        var states = await StatesAsync(rc);
        // The engine call ran off the game thread over several frames: make sure the game is still idle.
        if (RunManager.Instance.ActionExecutor.IsRunning) { UndoMeasure.Write("fight", step.Record.Index, "busy-after-engine"); return null; }
        int f = step.Record.Index;
        string tape = Path.GetFileName(rc.TapePath);
        string key = tape.Length >= 12 ? tape[..12] : tape;
        var refs = Ref();
        _moves ??= CombatLoader.MoveTable.Read(Path.Combine(TapeBrowser.WorkDir, "undo-load-moves.tsv"));
        if (states == null || !states.TryGetValue(f, out var first)) { UndoMeasure.Write("fight", f, "no-engine-state"); return null; }
        string floor = first["floor"]?.ToString() ?? "";
        var samples = states.Keys.Where(s => s > f && states[s]["floor"]?.ToString() == floor && refs.ContainsKey((key, s))).OrderBy(s => s).ToList();
        if (UndoMeasure.LoadShot) await ShotAsync(rc, $"{key}-F{f}-before", 0);
        uint live = UndoMeasure.Checksum();
        bool refF = refs.TryGetValue((key, f), out uint want) && want == live;
        var mF = Memento.Capture(Memento.Roots(), live);
        var countersF = RunCounters.Before(rc.Tape!, f);
        UndoMeasure.Write("fight", f, floor, samples.Count, refF ? 1 : 0, _moves.Count);
        foreach (int n in UndoMeasure.LoadNoTrials ? new List<int>() : samples)
        {
            int errors = mF.Restore();
            string ok, gaps, ms;
            try
            {
                var r = CombatLoader.Load(states[n], countersF, RunCounters.Before(rc.Tape!, n), _moves, RefChoiceIds.GetValueOrDefault((key, n)), first);
                uint got = UndoMeasure.Checksum();
                ok = got == refs[(key, n)] ? "1" : "0";
                gaps = string.Join(";", r.Gaps.Distinct());
                ms = $"{r.Ms:F2}";
                if (ok == "0") CombatDump.Write(tape, n, "undo-load", $"loaded-from-{f}");
            }
            catch (Exception ex) { ok = "err"; gaps = Clean($"{ex.GetType().Name}: {ex.Message}"); ms = ""; }
            UndoMeasure.Write("trial", f, n, StepsBetween(rc, f, n), ok, ms, errors, gaps);
        }
        int back = mF.Restore();
        UndoMeasure.Write("restore", f, back, UndoMeasure.Checksum() == live ? 1 : 0);
        int? j = UndoMeasure.LoadJump switch
        {
            "none" => null,
            "last" => samples.Count > 0 ? samples[^1] : null,
            "second" => samples.Count > 0 ? samples[0] : null,
            // The first decision of the middle decision's turn: the game then plays the turn's earlier actions itself,
            // so the turn's combat history is the game's own.
            "turnstart" => samples.Count > 0 ? TurnStart(samples, samples[samples.Count / 2], states) : null,
            _ => samples.Count > 0 ? samples[samples.Count / 2] : null,
        };
        if (j is not int jump) return null;
        if (UndoMeasure.LoadJump == "back")
        {
            // A rewind: play on to the fight's last decision L, then load the decision J halfway between F and L.
            if (samples.Count >= 2) _back = (samples[samples.Count / 2], samples[^1], f, states);
            return null;
        }
        var loaded = CombatLoader.Load(states[jump], countersF, RunCounters.Before(rc.Tape!, jump), _moves, RefChoiceIds.GetValueOrDefault((key, jump)), first);
        long t0 = Stopwatch.GetTimestamp();
        var screen = CombatLoader.RefreshScreen(loaded);
        double screenMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        await SettleAsync(rc);
        uint sum = UndoMeasure.Checksum();
        if (UndoMeasure.LoadGuardOn) LoadGuard.Arm(rc, jump, _moves);
        UndoMeasure.Write("jump", f, jump, sum == refs[(key, jump)] ? 1 : 0, $"{loaded.Ms:F2}", $"{screenMs:F2}",
            string.Join(";", loaded.Gaps.Distinct()), string.Join(";", screen));
        if (UndoMeasure.LoadShot)
        {
            await ShotAsync(rc, $"{key}-F{f}-J{jump}-after-1frame", 1);
            await ShotAsync(rc, $"{key}-F{f}-J{jump}-after-60frames", 59);
        }
        return jump;
    }

    private static async Task<int?> BackAsync(ReplayController rc, int j, int l, int f, Dictionary<int, JsonObject> states)
    {
        string tape = Path.GetFileName(rc.TapePath);
        string key = tape.Length >= 12 ? tape[..12] : tape;
        var refs = Ref();
        // Only decisions where the replay issued an action are logged; take the nearest one.
        if (!Visited.ContainsKey(j))
            j = Visited.Keys.Where(k => k > f && k < l && states.ContainsKey(k)).OrderBy(k => Math.Abs(k - j)).DefaultIfEmpty(-1).First();
        if (!Visited.TryGetValue(j, out var logged)) { UndoMeasure.Write("jump", f, j, "not-visited"); return null; }
        var loaded = CombatLoader.Load(states[j], RunCounters.Before(rc.Tape!, l), RunCounters.Before(rc.Tape!, j), _moves!,
            null, states[l], logged);
        long t0 = Stopwatch.GetTimestamp();
        var screen = CombatLoader.RefreshScreen(loaded);
        double screenMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        await SettleAsync(rc);
        uint sum = UndoMeasure.Checksum();
        if (!(refs.TryGetValue((key, j), out uint w0) && sum == w0)) CombatDump.Write(tape, j, "undo-load", $"back-from-{l}");
        UndoMeasure.Write("jump", f, j, refs.TryGetValue((key, j), out uint want) && sum == want ? 1 : 0, $"{loaded.Ms:F2}",
            $"{screenMs:F2}", string.Join(";", loaded.Gaps.Distinct()), string.Join(";", screen), $"back-from-{l}");
        if (UndoMeasure.LoadShot)
        {
            await ShotAsync(rc, $"{key}-L{l}-J{j}-after-1frame", 1);
            await ShotAsync(rc, $"{key}-L{l}-J{j}-after-60frames", 59);
        }
        return j;
    }

    /// <summary>
    /// After a load the game has deferred work (state-changed callbacks, card value updates) queued for the next frames:
    /// let it run, and the action executor go idle, before the replay issues the next action.
    /// </summary>
    private static async Task SettleAsync(ReplayController rc)
    {
        for (int i = 0; i < 3; i++) await rc.NextFrameAsync();
        await rc.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 5);
    }

    /// <summary>A screenshot of the game window after <paramref name="frames"/> frames (windowed runs only).</summary>
    internal static async Task ShotAsync(ReplayController rc, string name, int frames)
    {
        for (int i = 0; i < frames; i++) await rc.NextFrameAsync();
        try
        {
            var img = ((Godot.SceneTree)Godot.Engine.GetMainLoop()).Root.GetTexture()?.GetImage();
            if (img == null) { UndoMeasure.Write("shot", name, "no image"); return; }
            string dir = Path.Combine(TapeBrowser.WorkDir, "checks", "shots");
            Directory.CreateDirectory(dir);
            img.SavePng(Path.Combine(dir, name + ".png"));
            UndoMeasure.Write("shot", name, img.GetWidth(), img.GetHeight());
        }
        catch (Exception ex) { UndoMeasure.Write("shot", name, ex.GetType().Name, Clean(ex.Message)); }
    }

    private static int StepsBetween(ReplayController rc, int from, int to) =>
        rc.Script.Steps.Count(s => s.IsDecision && s.Record.Index > from && s.Record.Index <= to);
}
