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
    private static readonly Regex ObjectHash = new(@"\(\d+\)", RegexOptions.Compiled);

    private readonly ReplayController _replay;
    private readonly List<(ReplayStep Step, ChecksumRecord Record)> _expected;
    private int _next;
    private ChecksumTracker? _tracker;

    public int Compared { get; private set; }
    public int Differing { get; private set; }
    public int SkippedRecorded { get; private set; }
    public int Unmatched { get; private set; }

    public ChecksumCheck(ReplayController replay, ReplayScript script)
    {
        _replay = replay;
        _journal = script.Tape?.Journal != null;
        _loadedStart = script.StartRecord != null;
        // Up to the first resume only. A resumed game reloads its save and rebuilds the room, while the replay never
        // reloads: after that, checksums of a combat differ although every boundary still matches (in the game, first
        // seen on 0HMKWXD21573 and GF3JAA623YPV, both at the first turn of the fight after a resume). Inferred: the
        // full combat state includes bookkeeping that a reload restarts.
        _expected = new List<(ReplayStep, ChecksumRecord)>();
        foreach (var s in script.Steps)
        {
            if (s.Record is SessionRecord && s.Role is not StepRole.Discarded) { _afterResume = true; continue; }
            if (s.Record is not ChecksumRecord c || s.Role is StepRole.Discarded or StepRole.ResumeEcho) continue;
            if (_afterResume) NotComparedAfterResume++;
            else _expected.Add((s, c));
        }
    }

    private bool _afterResume;

    /// <summary>
    /// The replay started from a loaded save (<see cref="ReplayScript.StartRecord"/>). Unlike after a resume, its
    /// checksums are compared as usual: on 5GA605Z88E8V, started from Spire Mentor's floor-2 save, all 34 matched the
    /// recording (2026-12-03), so the bookkeeping a resume restarts is not in the way here.
    /// </summary>
    private readonly bool _loadedStart;
    private readonly bool _journal;

    /// <summary>Recorded checksums after the tape's first resume, which are not compared.</summary>
    public int NotComparedAfterResume { get; private set; }

    public bool HasRecords => _expected.Count > 0 || NotComparedAfterResume > 0;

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

    private void OnChecksum(NetChecksumData data, string context, NetFullCombatState _)
    {
        if (_next >= _expected.Count) { Unmatched++; return; }
        string live = Normalize(context);
        int match = -1;
        for (int i = _next; i < _expected.Count && i < _next + LookAhead; i++)
            if (Normalize(_expected[i].Record.Context) == live) { match = i; break; }
        if (match < 0) { Unmatched++; return; }
        SkippedRecorded += match - _next;
        var (step, record) = _expected[match];
        _next = match + 1;
        Compared++;
        if (data.checksum == record.Value) return;
        Differing++;
        if (Differing == 1)
            _replay.Diverge(step, "state checksum", $"after {Normalize(context)} the game's state differs from the recording (checksum {data.checksum}, recorded {record.Value}, record #{record.Index}); later differences are counted in the log"
                + (_journal && Compared == 1 ? ". A Spire Codex journal does not record the players' net IDs, which every checksum includes: its checksums match only on a run whose players had IDs 1 and 1000 on (a --fastmp test lobby)" : ""), pause: false);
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

    /// <summary>One line for the replay log.</summary>
    public string Summary() =>
        $"State checksums: {Compared} of {_expected.Count} recorded compared, {Differing} differ"
        + (SkippedRecorded > 0 ? $", {SkippedRecorded} recorded ones not produced by the replay" : "")
        + (Unmatched > 0 ? $", {Unmatched} live ones without a recorded match" : "")
        + (NotComparedAfterResume > 0 ? $"; {NotComparedAfterResume} after the tape's first resume not compared" : "")
        + (JumpedOver > 0 ? $"; {JumpedOver} jumped over by a combat load" : "")
        + (_loadedStart ? " (started from a loaded save)" : "") + ".";
}
