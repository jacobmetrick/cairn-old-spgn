using System.Diagnostics;

namespace SpgnWriter;

/// <summary>
/// Decision timing (spgn-spec E12): stamps every record with the time since the record before it, and decisions of the
/// local player with how long the game had been waiting for them. One clock runs per play session (a segment): it
/// starts with the preamble, a resume's session record or a replay's hand-off, and the first record after its start
/// carries the wall-clock time it started at.
/// </summary>
/// <remarks>
/// Record keys (on every kind; the preamble gets 23 and 24 only):
/// <list type="bullet">
/// <item>22: think time, on the local player's decisions: active ms from the moment the game was last ready for an
/// input (see <see cref="MarkReady"/>) to the input. Absent when no ready moment is known yet in this segment.</item>
/// <item>23: ms since the previous record of the segment, or since the segment started for its first record.</item>
/// <item>24: on the first record of a segment only: when the segment's clock started, Unix ms (UTC).</item>
/// <item>25: ms of the key-23 gap during which the game was paused (the game's own pause flag), when above 0.</item>
/// <item>26: ms of the key-23 gap during which the game window was not focused and the game not paused, when above 0.</item>
/// <item>27: ms between the input and this record, when above 0 (an action queued behind others, a purchase that
/// completes after it started).</item>
/// <item>28: the game speed, on a segment's first record and on the first record after it changes: a map of 1 = the
/// game's fast-mode setting by name (<c>Normal</c>, <c>Fast</c>, <c>Instant</c>), 2 = the engine time scale in
/// thousandths (1000 = normal).</item>
/// </list>
/// "Active" time leaves out paused and unfocused time. All times are whole milliseconds, read from a monotonic clock.
/// </remarks>
public sealed class TapeClock
{
    public const long ThinkKey = 22;
    public const long DeltaKey = 23;
    public const long SegmentStartKey = 24;
    public const long PausedKey = 25;
    public const long UnfocusedKey = 26;
    public const long InputLagKey = 27;
    public const long SpeedKey = 28;

    /// <summary>A local input: when it happened (clock ms) and the think time before it (null when unknown).</summary>
    public readonly record struct Input(long AtMs, long? ThinkMs);

    private enum Away { No, Paused, Unfocused }

    private readonly Func<long> _nowMs;
    private readonly Func<long> _unixMs;

    private long _lastMs;
    // Set by StartSegment; written as key 24 on the next record.
    private long? _pendingSegmentUnixMs;
    private bool _started;

    private bool _paused;
    private bool _unfocused;
    private Away _away = Away.No;
    private long _awaySinceMs;
    private long _pausedTotal;
    private long _unfocusedTotal;
    private long _pausedAtLastRecord;
    private long _unfocusedAtLastRecord;

    private (string FastMode, long TimeScale)? _speed;
    private (string FastMode, long TimeScale)? _speedWritten;

    // Active ms at the last ready moment, or null when none is known in this segment.
    private long? _readyActiveMs;

    /// <param name="nowMs">A monotonic clock in ms (tests pass their own).</param>
    /// <param name="unixMs">Wall-clock Unix ms (UTC).</param>
    public TapeClock(Func<long>? nowMs = null, Func<long>? unixMs = null)
    {
        if (nowMs == null)
        {
            var watch = Stopwatch.StartNew();
            nowMs = () => watch.ElapsedMilliseconds;
        }
        _nowMs = nowMs;
        _unixMs = unixMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    /// <summary>The clock's current time in ms (for <see cref="Stamp"/>'s <c>inputAtMs</c>).</summary>
    public long NowMs => _nowMs();

    /// <summary>True once a segment has started (records are stamped only then).</summary>
    public bool Started => _started;

    /// <summary>
    /// Starts a segment: the next record gets key 24 and its key 23 counts from now. No ready moment is known until the
    /// game next becomes ready for an input.
    /// </summary>
    public void StartSegment()
    {
        long now = _nowMs();
        _started = true;
        _lastMs = now;
        _pendingSegmentUnixMs = _unixMs();
        _pausedAtLastRecord = PausedTotal(now);
        _unfocusedAtLastRecord = UnfocusedTotal(now);
        _speedWritten = null;
        _readyActiveMs = null;
    }

    /// <summary>
    /// The game speed now: the fast-mode setting by name and the engine time scale in thousandths. Written as key 28 on
    /// the next record when it differs from the last one written in this segment.
    /// </summary>
    public void SetSpeed(string fastMode, long timeScaleMilli) => _speed = (fastMode, timeScaleMilli);

    /// <summary>The game's pause flag changed (pause menu opened or closed).</summary>
    public void SetPaused(bool paused)
    {
        _paused = paused;
        UpdateAway();
    }

    /// <summary>The game window gained or lost focus.</summary>
    public void SetUnfocused(bool unfocused)
    {
        _unfocused = unfocused;
        UpdateAway();
    }

    public bool Paused => _paused;
    public bool Unfocused => _unfocused;

    private void UpdateAway()
    {
        var next = _paused ? Away.Paused : _unfocused ? Away.Unfocused : Away.No;
        if (next == _away) return;
        long now = _nowMs();
        CloseAway(now);
        _away = next;
        _awaySinceMs = now;
    }

    private void CloseAway(long now)
    {
        if (_away == Away.Paused) _pausedTotal += now - _awaySinceMs;
        else if (_away == Away.Unfocused) _unfocusedTotal += now - _awaySinceMs;
        _awaySinceMs = now;
    }

    private long PausedTotal(long now) => _pausedTotal + (_away == Away.Paused ? now - _awaySinceMs : 0);
    private long UnfocusedTotal(long now) => _unfocusedTotal + (_away == Away.Unfocused ? now - _awaySinceMs : 0);
    private long Active(long now) => now - PausedTotal(now) - UnfocusedTotal(now);

    /// <summary>
    /// The game became ready for the local player's next input: a boundary, an action of theirs (or of no player)
    /// finished, an action paused for their choice, a screen opened or closed.
    /// </summary>
    public void MarkReady()
    {
        if (_started) _readyActiveMs = Active(_nowMs());
    }

    /// <summary>
    /// The local player made an input now. Returns its time and the think time before it; the input is also the next
    /// ready moment (the player can act again).
    /// </summary>
    public Input TakeInput()
    {
        long now = _nowMs();
        long active = Active(now);
        long? think = _readyActiveMs is { } ready ? Math.Max(0, active - ready) : null;
        if (_started) _readyActiveMs = active;
        return new Input(now, think);
    }

    /// <summary>
    /// Adds the timing keys to a record about to be written. <paramref name="input"/> is the local input the record
    /// stands for, if any (think time in key 22, lag in key 27); <paramref name="inputAtMs"/> gives only an input
    /// time, for records that are not the local player's decisions (a teammate's action, as it arrived).
    /// Does nothing before the first segment starts.
    /// </summary>
    public void Stamp(CMap record, Input? input = null, long? inputAtMs = null)
    {
        if (!_started) return;
        long now = _nowMs();
        if (input?.ThinkMs is { } think) record.Add(ThinkKey, think);
        record.Add(DeltaKey, Math.Max(0, now - _lastMs));
        if (_pendingSegmentUnixMs is { } unix)
        {
            record.Add(SegmentStartKey, unix);
            _pendingSegmentUnixMs = null;
        }
        long paused = PausedTotal(now), unfocused = UnfocusedTotal(now);
        if (paused - _pausedAtLastRecord > 0) record.Add(PausedKey, paused - _pausedAtLastRecord);
        if (unfocused - _unfocusedAtLastRecord > 0) record.Add(UnfocusedKey, unfocused - _unfocusedAtLastRecord);
        long? at = input?.AtMs ?? inputAtMs;
        if (at is { } a && now - a > 0) record.Add(InputLagKey, now - a);
        if (_speed is { } speed && speed != _speedWritten)
        {
            record.Add(SpeedKey, new CMap { { 1, speed.FastMode }, { 2, speed.TimeScale } });
            _speedWritten = speed;
        }
        _lastMs = now;
        _pausedAtLastRecord = paused;
        _unfocusedAtLastRecord = unfocused;
    }
}
