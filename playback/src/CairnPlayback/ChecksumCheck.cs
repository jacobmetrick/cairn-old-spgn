using System.Text.RegularExpressions;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Compares the game's state checksum after every action with the tape's checksum records (kind 7, written by both
/// recorders when checksums are on). The game raises <c>ChecksumTracker.ChecksumGenerated</c> with an ID, the checksum
/// of its full combat state (<c>NetFullCombatState</c>) and a description of what just ran; a tape records the same
/// three. Records are matched by order, not ID (IDs restart when a saved run is resumed; the replay never reloads), and
/// the descriptions keep the two in step: a recorded checksum the replay does not produce (for example one the game
/// made while reloading) is skipped when the next few records hold the live description. The first differing checksum
/// is reported as a divergence at that exact action; boundaries only show a difference at the next room, turn or combat.
/// Discarded records (a room undone by save and quit, an in-progress tape's tail) are not expected.
/// </summary>
internal sealed class ChecksumCheck
{
    private const int LookAhead = 8;
    // Object hashes ("(9540996)") and creature combat IDs ("#C279"), which are not in the state checksum and
    // can differ: 9LJM56441HVB #2202, after a resume, recorded a potion on "Test Subject #C273", the replay on "#C279".
    private static readonly Regex ObjectHash = new(@"\(\d+\)|#C\d+", RegexOptions.Compiled);

    private readonly ReplayController _replay;
    private readonly List<(ReplayStep Step, ChecksumRecord Record)> _expected;
    private int _next;
    private ChecksumTracker? _tracker;

    public int Compared { get; private set; }
    /// <summary>Differences after a combat load, held for a write of the engine's state (<see cref="LoadGuard"/>).</summary>
    public int Held { get; private set; }
    public int Differing { get; private set; }
    public int SkippedRecorded { get; private set; }
    public int Unmatched { get; private set; }

    public ChecksumCheck(ReplayController replay, ReplayScript script)
    {
        _replay = replay;
        _journal = script.Tape?.Journal != null;
        _loadedStart = script.StartRecord != null;
        // Every recorded checksum, after resumes too: a resume restarts ID counters and drops combat state the replay
        // keeps, and ResumeReload puts them back as a reload leaves them (up to 0.9.54 nothing after the first resume was
        // compared). The checksums the game made while loading back in have no live match and are skipped as usual.
        _expected = new List<(ReplayStep, ChecksumRecord)>();
        foreach (var s in script.Steps)
            if (s.Record is ChecksumRecord c && s.Role is not (StepRole.Discarded or StepRole.ResumeEcho))
                _expected.Add((s, c));
    }

    /// <summary>
    /// The replay started from a loaded save (<see cref="ReplayScript.StartRecord"/>). Its checksums are compared: on
    /// 5GA605Z88E8V, started from Spire Mentor's floor-2 save, all 34 matched the recording (2026-12-03).
    /// </summary>
    private readonly bool _loadedStart;
    private readonly bool _journal;

    public bool HasRecords => _expected.Count > 0;

    public void Attach()
    {
        if (_expected.Count == 0) return;
        _tracker = RunManager.Instance.ChecksumTracker;
        _tracker.ChecksumGenerated += OnChecksum;
    }

    public void Detach()
    {
        if (_tracker != null) _tracker.ChecksumGenerated -= OnChecksum;
        _tracker = null;
    }

    private static string Normalize(string? context) => ObjectHash.Replace(context ?? "", "").Trim();

    private void OnChecksum(NetChecksumData data, string context, NetFullCombatState full)
    {
        DumpState(full);
        string live = Normalize(context);
        _replay.LiveChecksums.Add((data.checksum.ToString(), live));
        if (_next >= _expected.Count) { Unmatched++; return; }
        int match = -1;
        for (int i = _next; i < _expected.Count && i < _next + LookAhead; i++)
            if (Normalize(_expected[i].Record.Context) == live) { match = i; break; }
        if (match < 0) { Unmatched++; return; }
        SkippedRecorded += match - _next;
        var (step, record) = _expected[match];
        _next = match + 1;
        Compared++;
        if (data.checksum == record.Value) { ChoiceIdSettle.Equal(); return; }
        // Started from a save with a choice-ID count the tape leaves open: the recorded checksum settles it.
        if (ChoiceIdSettle.TrySettle(record.Value) is { } settled)
        {
            _replay.Log.Line($"#{record.Index}: the recorded checksum settled the choice IDs after the start from a save: {settled}.");
            return;
        }
        // After a combat load: held for a write of the engine's state at the next decision (LoadGuard).
        if (LoadGuard.Absorb(_replay, step, $"after {Normalize(context)} the game's state differs from the recording (checksum {data.checksum}, recorded {record.Value}, record #{record.Index})"))
        {
            Held++;
            return;
        }
        Differing++;
        if (Differing == 1 && UndoMeasure.Enabled)
            UndoMeasure.Write("counters", record.Index, StepBack.DiagnoseCounters(record.Value));
        if (Differing == 1)
            _replay.Diverge(step, "state checksum", $"after {Normalize(context)} the game's state differs from the recording (checksum {data.checksum}, recorded {record.Value}, record #{record.Index}); later differences are counted in the log"
                + (_journal && Compared == 1 ? ". A Spire Codex journal does not record the players' net IDs, which every checksum includes: its checksums match only on a run whose players had IDs 1 and 1000 on (a --fastmp test lobby)" : ""), pause: false);
    }

    /// <summary>Measurements: --cairn-measure-dump-checksum=N writes the state behind the next live checksum matched to
    /// record #N (checks/state-N-TIME.json), for a field diff of two replays.</summary>
    private void DumpState(NetFullCombatState full)
    {
        if (!UndoMeasure.Enabled || !int.TryParse(UndoMeasure.ArgValue("--cairn-measure-dump-checksum="), out int want)) return;
        if (_next >= _expected.Count || _expected[Math.Min(_next, _expected.Count - 1)].Record.Index > want) return;
        bool near = false;
        for (int i = _next; i < _expected.Count && i < _next + LookAhead; i++) if (_expected[i].Record.Index == want) near = true;
        if (!near) return;
        try
        {
            var opts = new System.Text.Json.JsonSerializerOptions { IncludeFields = true, WriteIndented = true, MaxDepth = 128,
                ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles };
            string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, $"state-{want}-{DateTime.Now:HHmmssfff}.json"), System.Text.Json.JsonSerializer.Serialize(full, opts));
        }
        catch (Exception ex) { UndoMeasure.Write("state-dump", want, ex.GetType().Name, ex.Message.Replace('\t', ' ')); }
    }

    /// <summary>Rewind prototype: the replay jumped to a later record; recorded checksums before it are not expected.</summary>
    public int SkipBefore(int recordIndex)
    {
        int skipped = 0;
        while (_next < _expected.Count && _expected[_next].Record.Index < recordIndex) { _next++; skipped++; }
        JumpedOver += skipped;
        return skipped;
    }
    public int JumpedOver { get; private set; }

    /// <summary>A rewind went back to before record <paramref name="recordIndex"/>: its checksums are expected again.</summary>
    public int RewindTo(int recordIndex)
    {
        int again = 0;
        while (_next > 0 && _expected[_next - 1].Record.Index >= recordIndex) { _next--; again++; }
        RewoundOver += again;
        return again;
    }
    public int RewoundOver { get; private set; }

    /// <summary>One line for the replay log.</summary>
    public string Summary() =>
        $"State checksums: {Compared} of {_expected.Count} recorded compared, {Differing} differ"
        + (SkippedRecorded > 0 ? $", {SkippedRecorded} recorded ones not produced by the replay" : "")
        + (Unmatched > 0 ? $", {Unmatched} live ones without a recorded match" : "")
        + (JumpedOver > 0 ? $"; {JumpedOver} jumped over by a combat load" : "")
        + (Held > 0 ? $"; {Held} differing after a combat load, until the engine's state was written again" : "")
        + (_loadedStart ? " (started from a loaded save)" : "") + ".";
}
