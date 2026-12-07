using Godot;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Where a replay's time goes: wall-clock time and rendered frames per step, grouped by what the step is (an action's
/// type, a boundary's type, an aux record's type), plus the setup before the first step. Written to the replay log at
/// the end; a fast-forward check uses it to see whether time goes to frames (the replay waits frame by frame) or to
/// the cost of each frame (room loading, scene building).
/// </summary>
internal sealed class StepTimings
{
    private sealed class Bucket { public int Count; public ulong Usec; public ulong Frames; }

    private readonly Dictionary<string, Bucket> _buckets = new();
    private readonly List<(ulong Usec, ulong Frames, int Number, string Kind)> _slowest = new();
    private ulong _stepStartUsec, _stepStartFrames;
    private ulong _firstStepUsec, _firstStepFrames;
    private ulong _totalUsec, _totalFrames;
    private readonly ulong _createdUsec = Time.GetTicksUsec();
    private readonly ulong _createdFrames = Engine.GetProcessFrames();
    private readonly TimeSpan _createdGcPause = GC.GetTotalPauseDuration();
    private readonly int _createdGen2 = GC.CollectionCount(2);

    // Per 100 steps: time, frames, GC pause, gen-2 collections, then managed heap and scene nodes at the end.
    private const int SegmentSize = 100;
    private readonly List<string> _segments = new();
    private int _segmentSteps;
    private ulong _segmentUsec, _segmentFrames;
    private TimeSpan _segmentGcPause = GC.GetTotalPauseDuration();
    private int _segmentGen2 = GC.CollectionCount(2);
    private int _segmentFirst = 1;

    public void BeginStep()
    {
        _stepStartUsec = Time.GetTicksUsec();
        _stepStartFrames = Engine.GetProcessFrames();
        if (_firstStepUsec == 0) { _firstStepUsec = _stepStartUsec; _firstStepFrames = _stepStartFrames; }
    }

    public void EndStep(ReplayStep step)
    {
        ulong usec = Time.GetTicksUsec() - _stepStartUsec;
        ulong frames = Engine.GetProcessFrames() - _stepStartFrames;
        string kind = Kind(step);
        if (!_buckets.TryGetValue(kind, out var b)) _buckets[kind] = b = new Bucket();
        b.Count++;
        b.Usec += usec;
        b.Frames += frames;
        _totalUsec += usec;
        _totalFrames += frames;
        _slowest.Add((usec, frames, step.Number, kind));
        _segmentSteps++; _segmentUsec += usec; _segmentFrames += frames;
        if (_segmentSteps >= SegmentSize) CloseSegment(step.Number);
        if (_slowest.Count > 64) { _slowest.Sort((x, y) => y.Usec.CompareTo(x.Usec)); _slowest.RemoveRange(16, _slowest.Count - 16); }
    }

    private void CloseSegment(int lastStep)
    {
        var pause = GC.GetTotalPauseDuration();
        int gen2 = GC.CollectionCount(2);
        double nodes = Performance.GetMonitor(Performance.Monitor.ObjectNodeCount);
        double perFrame = _segmentFrames == 0 ? 0 : _segmentUsec / 1000.0 / _segmentFrames;
        _segments.Add($"  steps {_segmentFirst,4}-{lastStep,-4} {Ms(_segmentUsec),6} ms {_segmentFrames,5} frames {perFrame,6:0.0} ms/frame  GC pause {(pause - _segmentGcPause).TotalMilliseconds,5:0} ms, {gen2 - _segmentGen2} gen-2  heap {GC.GetTotalMemory(false) / 1048576.0,5:0} MB  nodes {nodes:0}");
        _segmentFirst = lastStep + 1; _segmentSteps = 0; _segmentUsec = _segmentFrames = 0;
        _segmentGcPause = pause; _segmentGen2 = gen2;
    }

    private static string Kind(ReplayStep step)
    {
        string what = step.Record switch
        {
            ActionRecord a => a.TypeName,
            BoundaryRecord b => "boundary " + (b.Type?.ToString() ?? b.TypeValue.ToString()),
            AuxRecord x => "aux " + x.AuxType,
            NetMessageRecord m => "message " + m.TypeName,
            _ => step.Record.GetType().Name.Replace("Record", ""),
        };
        return $"{step.Role} {what}";
    }

    private static string Ms(ulong usec) => $"{usec / 1000.0:0}";

    /// <summary>Lines for the replay log.</summary>
    public IEnumerable<string> Report()
    {
        ulong setup = (_firstStepUsec == 0 ? Time.GetTicksUsec() : _firstStepUsec) - _createdUsec;
        ulong setupFrames = (_firstStepFrames == 0 ? Engine.GetProcessFrames() : _firstStepFrames) - _createdFrames;
        double msPerFrame = _totalFrames == 0 ? 0 : _totalUsec / 1000.0 / _totalFrames;
        yield return $"Timing: setup {Ms(setup)} ms ({setupFrames} frames); steps {Ms(_totalUsec)} ms over {_totalFrames} frames, {msPerFrame:0.00} ms a frame.";
        yield return $"GC during the replay: {(GC.GetTotalPauseDuration() - _createdGcPause).TotalMilliseconds:0} ms paused, {GC.CollectionCount(2) - _createdGen2} gen-2 collections.";
        if (_segmentSteps > 0) CloseSegment(_segmentFirst + _segmentSteps - 1);
        yield return "Timing by 100 steps:";
        foreach (string s in _segments) yield return s;
        yield return "Timing by kind (ms, share, count, frames, ms per step, frames per step):";
        foreach (var (kind, b) in _buckets.OrderByDescending(p => p.Value.Usec).Take(25))
            yield return $"  {Ms(b.Usec),7} {100.0 * b.Usec / Math.Max(1, _totalUsec),5:0.0}% {b.Count,5} {b.Frames,7} {b.Usec / 1000.0 / b.Count,8:0.0} {(double)b.Frames / b.Count,7:0.0}  {kind}";
        yield return "Slowest steps (ms, frames):";
        foreach (var s in _slowest.OrderByDescending(x => x.Usec).Take(12))
            yield return $"  {Ms(s.Usec),7} {s.Frames,6}  step {s.Number}: {s.Kind}";
    }
}
