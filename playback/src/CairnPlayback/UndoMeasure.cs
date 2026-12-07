using System.Collections;
using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Measurement prototype for rewind (docs/UNDO-VIA-SIMULATOR.md §8), off unless the game is started with
/// <c>--cairn-measure-undo</c> (or that line is in <c>cairn-playback/undo-measure.txt</c>). It changes nothing in a replay except what the flags below ask for, and writes one TSV per
/// launch to <c>cairn-playback/checks/undo-measure-TIME.tsv</c>:
/// <list type="bullet">
/// <item><c>load</c>: time to load a start save (<see cref="RunSetup.StartFromSave"/>, no profile writes).</item>
/// <item><c>step</c>: every step with microseconds since the replay began (or since its save started loading).</item>
/// <item><c>room</c>: at each room entry, <c>RunManager.ToSave(null)</c>: time, JSON bytes, gzip and Brotli bytes, and the
/// managed heap.</item>
/// <item>With <c>--cairn-measure-undo-memento</c>: before each decision in combat, an in-memory copy of the model graph
/// (<see cref="Memento"/>); then the copy taken before the previous decision, and the one before the fight's first
/// decision, are written back, the state checksum compared with the one taken with that copy, and the live state
/// written back again (<c>snap</c> and <c>trial</c> lines). Copies are kept until the replay ends, to see the memory a
/// copy per decision costs.</item>
/// <item>With <c>--cairn-measure-undo-room</c>: a replay from a start file ends at the next room entry, so each room
/// save is checked over its own room only.</item>
/// </list>
/// The copy is written for this measurement after reading UndoAndRedo's description of its in-place memento
/// (luojiesi/SLS2Mods, no license: idea only, no code taken).
/// </summary>
internal static class UndoMeasure
{
    // The switches, from the command line or, one per line, from cairn-playback/undo-measure.txt in the user folder.
    private static readonly string[] Args = OS.GetCmdlineArgs().Concat(OS.GetCmdlineUserArgs()).Concat(FileArgs()).ToArray();
    private static IEnumerable<string> FileArgs()
    {
        try
        {
            string f = Path.Combine(TapeBrowser.WorkDir, "undo-measure.txt");
            return File.Exists(f) ? File.ReadAllLines(f).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray() : Array.Empty<string>();
        }
        catch (Exception) { return Array.Empty<string>(); }
    }
    public static readonly bool Enabled = Args.Contains("--cairn-measure-undo");
    internal static bool HasArg(string arg) => Args.Contains(arg);
    /// <summary>The value of <c>--name=value</c> (pass "--name="), or null.</summary>
    internal static string? ArgValue(string prefix) => Args.FirstOrDefault(a => a.StartsWith(prefix))?[prefix.Length..];
    public static readonly bool MementoOn = Enabled && Args.Contains("--cairn-measure-undo-memento");
    public static readonly bool StopAtNextRoom = Enabled && Args.Contains("--cairn-measure-undo-room");
    public static readonly bool CombatDumpOn = Enabled && Args.Contains("--cairn-measure-undo-combat");
    /// <summary>Stage 2 of the combat loader (<see cref="CombatLoadTrial"/>).</summary>
    public static readonly bool LoadOn = Enabled && Args.Contains("--cairn-measure-undo-load");
    /// <summary>Which decision a fight jumps to after the trials: mid (default), last, second, none.</summary>
    public static readonly string LoadJump = Args.FirstOrDefault(a => a.StartsWith("--cairn-measure-undo-load-jump="))?.Split('=', 2)[1] ?? "mid";
    internal static string Label => _label;
    /// <summary>Screenshots before the trials and after the jump (checks/shots), for a windowed run.</summary>
    public static readonly bool LoadShot = LoadOn && Args.Contains("--cairn-measure-undo-load-shot");
    /// <summary>Use the choice IDs the reference logged at the target (a rewind to a passed decision) instead of the tape's count.</summary>
    public static readonly bool LoadLoggedIds = LoadOn && Args.Contains("--cairn-measure-undo-load-logged-ids");
    /// <summary>Only the jump, without the trials before it (§8.11 step 4: playing on from a load).</summary>
    public static readonly bool LoadNoTrials = LoadOn && Args.Contains("--cairn-measure-undo-load-notrials");
    /// <summary>After the jump, write the engine's state again where the state parts from the tape (LoadGuard).</summary>
    public static readonly bool LoadGuardOn = LoadOn && Args.Contains("--cairn-measure-undo-load-guard");
    /// <summary>Leave power internal data unwritten (<see cref="CombatLoadPowerData"/>), to measure without it.</summary>
    public static readonly bool LoadNoPowerData = LoadOn && Args.Contains("--cairn-measure-undo-load-no-power-data");
    /// <summary>Leave the combat history unwritten on a forward load (<see cref="CombatLoadHistory"/>), to measure without it.</summary>
    public static readonly bool LoadNoHistory = LoadOn && Args.Contains("--cairn-measure-undo-load-no-history");
    /// <summary>Leave relic turn and combat fields unwritten (<see cref="CombatLoadRelicData"/>), to measure without them.</summary>
    public static readonly bool LoadNoRelicData = LoadOn && Args.Contains("--cairn-measure-undo-load-no-relic-data");
    /// <summary>Move choice IDs by the tape's count instead of setting the engine's (<c>load.next_choice_id</c>).</summary>
    public static readonly bool LoadNoEngineChoiceIds = LoadOn && Args.Contains("--cairn-measure-undo-load-no-engine-choice-ids");
    /// <summary>Leave the room's reward state unwritten (<see cref="CombatLoadRoomState"/>), to measure without it.</summary>
    public static readonly bool LoadNoRoomState = LoadOn && Args.Contains("--cairn-measure-undo-load-no-room-state");

    public static Task<int?> AtCombatDecisionAsync(ReplayController rc, ReplayStep step) => CombatLoadTrial.AtDecisionAsync(rc, step);

    private static string? _file;
    private static string _label = "";
    private static long _originTicks;
    private static int _roomEnters;
    private static readonly List<Memento> Held = new();
    private static Memento? _prev, _fightFirst, _prevFightFirst;
    private static bool _wasInCombat;

    internal static void Write(string kind, params object?[] cols)
    {
        if (_file == null)
        {
            string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
            Directory.CreateDirectory(dir);
            _file = Path.Combine(dir, $"undo-measure-{DateTime.Now:yyyyMMdd-HHmmss}.tsv");
        }
        File.AppendAllText(_file, kind + "\t" + _label + "\t" + string.Join("\t", cols) + "\n");
    }

    private static double MsSince(long ticks) => (Stopwatch.GetTimestamp() - ticks) * 1000.0 / Stopwatch.Frequency;

    public static void BeginReplay(string tapePath, int? startRecord)
    {
        if (!Enabled) return;
        _label = Path.GetFileName(tapePath) + (startRecord is int r ? $"@{r}" : "");
        _originTicks = Stopwatch.GetTimestamp();
        _roomEnters = 0;
        CombatLoadTrial.OutOfCombat(); // a replay can start right in a fight, after one that stopped at that fight
        _roomEnterSteps = 0;
        Held.Clear();
        _prev = _fightFirst = _prevFightFirst = null;
        _wasInCombat = false;
    }

    private static long _loadTicks;
    public static void LoadStarted() { if (Enabled) _loadTicks = _originTicks = Stopwatch.GetTimestamp(); }
    public static void LoadDone(int saveChars) { if (Enabled) Write("load", $"{MsSince(_loadTicks):F1}", saveChars); }

    private static int _roomEnterSteps;
    /// <summary>
    /// True when the replay should end before this step: a start-file replay reaching the room entry after its loaded
    /// room's own (records before the start are skipped, not replayed).
    /// </summary>
    public static bool ShouldStop(ReplayStep step, int? startRecord)
    {
        if (!StopAtNextRoom || startRecord is not int start || step.Record.Index < start) return false;
        if (step.Record is not BoundaryRecord { Type: BoundaryType.RoomEnter }) return false;
        return ++_roomEnterSteps >= 2;
    }

    public static void DumpCombat(int record) { if (CombatDumpOn) CombatDump.Write(_label, record); }

    public static void BeforeStep(ReplayStep step)
    {
        if (!Enabled) return;
        bool inCombat = CombatManager.Instance.IsInProgress;
        if (!inCombat) CombatLoadTrial.OutOfCombat();
        Write("step", step.Number, step.Record.Index, step.Role, step.IsDecision ? 1 : 0, inCombat ? 1 : 0, $"{MsSince(_originTicks):F1}");
        if (!MementoOn) return;
        if (!inCombat) { if (_wasInCombat) { _prevFightFirst = _fightFirst ?? _prevFightFirst; _fightFirst = null; _prev = null; } _wasInCombat = false; return; }
        _wasInCombat = true;
        if (!step.IsDecision) return;
        try { MementoTrials(step); }
        catch (Exception ex) { Write("error", step.Record.Index, ex.GetType().Name, ex.Message.Replace('\t', ' ').Replace('\n', ' ')); }
    }

    internal static uint Checksum()
    {
        var rm = RunManager.Instance;
        var state = NetFullCombatState.FromRun(rm.DebugOnlyGetState()!, null);
        return rm.ChecksumTracker.GenerateChecksum(state);
    }

    private static void MementoTrials(ReplayStep step)
    {
        uint live = Checksum();
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        long t0 = Stopwatch.GetTimestamp();
        var now = Memento.Capture(Memento.Roots(), live);
        double captureMs = MsSince(t0);
        long alloc = GC.GetAllocatedBytesForCurrentThread() - a0;
        Write("snap", step.Record.Index, now.Objects, now.Arrays, $"{captureMs:F2}", alloc, now.EstimatedBytes);
        void Trial(string kind, Memento? target)
        {
            if (target == null) return;
            long r0 = Stopwatch.GetTimestamp();
            int errors = target.Restore();
            double restoreMs = MsSince(r0);
            uint got = Checksum();
            int backErrors = now.Restore();
            uint back = Checksum();
            Write("trial", step.Record.Index, kind, target.Record, $"{restoreMs:F2}", errors, got == target.Checksum ? 1 : 0,
                backErrors, back == live ? 1 : 0);
        }
        now.Record = step.Record.Index;
        Trial("prev", _prev);
        if (_fightFirst != null && _fightFirst != _prev) Trial("fight", _fightFirst);
        if (_fightFirst == null) Trial("prevfight", _prevFightFirst);
        _fightFirst ??= now;
        _prev = now;
        Held.Add(now);
    }

    public static void OnRoomEntered()
    {
        if (!Enabled) return;
        _roomEnters++;
        try
        {
            long t0 = Stopwatch.GetTimestamp();
            var save = RunManager.Instance.ToSave(null);
            string json = SaveManager.ToJson(save);
            double ms = MsSince(t0);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            Write("room", RunManager.Instance.DebugOnlyGetState()?.TotalFloor, $"{ms:F1}", bytes.Length, Compressed(bytes, false),
                Compressed(bytes, true), GC.GetTotalMemory(false), Held.Count, Held.Sum(m => m.EstimatedBytes));
        }
        catch (Exception ex) { Write("error", "room", ex.GetType().Name, ex.Message.Replace('\t', ' ').Replace('\n', ' ')); }
    }

    public static void EndReplay(string status)
    {
        if (!Enabled) return;
        Write("end", status.Replace('\t', ' '), $"{MsSince(_originTicks):F1}", GC.GetTotalMemory(false), Held.Count, Held.Sum(m => m.EstimatedBytes));
        Held.Clear();
        _prev = _fightFirst = _prevFightFirst = null;
    }

    private static int Compressed(byte[] data, bool brotli)
    {
        using var ms = new MemoryStream();
        using (Stream z = brotli ? new BrotliStream(ms, CompressionLevel.SmallestSize, leaveOpen: true) : new GZipStream(ms, CompressionLevel.SmallestSize, leaveOpen: true))
            z.Write(data, 0, data.Length);
        return (int)ms.Length;
    }
}

/// <summary>
/// An in-place copy of the game's model graph: every instance field of every object reachable from the roots, and the
/// elements of every array, written back later into the same instances. Godot objects, delegates, tasks, reflection,
/// threading, logging and localization types and canonical (immutable) models are neither walked nor written.
/// </summary>
internal sealed class Memento
{
    private readonly List<(object Target, FieldInfo[] Fields, object?[] Values)> _objects = new();
    private readonly List<(Array Target, Array Copy)> _arrays = new();
    public int Objects => _objects.Count;
    public int Arrays => _arrays.Count;
    public long EstimatedBytes { get; private set; }
    public uint Checksum { get; private init; }
    public int Record { get; set; }
    /// <summary>Where the copy was taken (<see cref="FightCopies"/>): in a fight, or on a room's screen outside it.</summary>
    public CopyKind Kind { get; set; }
    /// <summary>What of the room's screen was noted with the copy (<see cref="RoomScreens.Screen"/>), or null.</summary>
    public object? Screen { get; set; }

    private static readonly Dictionary<Type, FieldInfo[]> FieldCache = new();
    private static readonly Dictionary<Type, bool> SkipCache = new();
    private static readonly HashSet<object> Seen = new(ReferenceEqualityComparer.Instance);
    private static readonly Stack<object> Pending = new();
    private static readonly PropertyInfo? IsMutable = typeof(AbstractModel).GetProperty("IsMutable");

    /// <summary>The roots of a copy. <paramref name="rooms"/>: also the synchronizers of the rooms outside a fight (an
    /// event's state, a rest site's options, a shop's stock, rewards offered by a room), for copies taken there (§8.21).</summary>
    public static object?[] Roots(bool rooms = false)
    {
        var rm = RunManager.Instance;
        var roots = new List<object?> { rm.DebugOnlyGetState(), CombatManager.Instance,
            MegaCrit.Sts2.Core.GameActions.Multiplayer.NetCombatCardDb.Instance };
        foreach (string name in new[] { "ActionQueueSet", "ActionExecutor", "ActionQueueSynchronizer", "PlayerChoiceSynchronizer",
                     "RewardsSetSynchronizer", "ChecksumTracker", "CombatReplayWriter" })
            roots.Add(typeof(RunManager).GetProperty(name)?.GetValue(rm));
        if (rooms)
            foreach (string name in new[] { "EventSynchronizer", "RestSiteSynchronizer", "MerchantSynchronizer", "RewardSynchronizer",
                         "OneOffSynchronizer", "TreasureRoomRelicSynchronizer" })
                roots.Add(typeof(RunManager).GetProperty(name)?.GetValue(rm));
        return roots.ToArray();
    }

    private static bool IsLeaf(Type t) => t.IsPrimitive || t.IsEnum || t == typeof(string) || t == typeof(decimal)
        || t == typeof(DateTime) || t == typeof(DateTimeOffset) || t == typeof(TimeSpan) || t == typeof(Guid);

    private static bool Skip(Type t)
    {
        if (SkipCache.TryGetValue(t, out bool s)) return s;
        string ns = t.Namespace ?? "";
        s = typeof(GodotObject).IsAssignableFrom(t) || typeof(Delegate).IsAssignableFrom(t) || typeof(Task).IsAssignableFrom(t)
            || typeof(MemberInfo).IsAssignableFrom(t) || typeof(CancellationTokenSource).IsAssignableFrom(t)
            || t == typeof(CancellationToken) || t == typeof(ModelId) || t == typeof(ModelDb)
            || ns.StartsWith("System.Threading") || ns.StartsWith("System.Reflection") || ns.StartsWith("System.Runtime")
            || ns.StartsWith("Godot") || ns.StartsWith("MegaCrit.Sts2.Core.Logging")
            // Localized text is not state, but a model's dynamic variables are (ImpaledPower's HitCounter, card values).
            || (ns.StartsWith("MegaCrit.Sts2.Core.Localization") && !ns.StartsWith("MegaCrit.Sts2.Core.Localization.DynamicVars"))
            || t.Name.Contains("Logger") || t.Name.Contains("TaskCompletionSource") || t.Name is "PacketWriter" or "PacketReader";
        return SkipCache[t] = s;
    }

    private static FieldInfo[] FieldsOf(Type t)
    {
        if (FieldCache.TryGetValue(t, out var f)) return f;
        var list = new List<FieldInfo>();
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            foreach (var fi in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (!Skip(fi.FieldType)) list.Add(fi);
        return FieldCache[t] = list.ToArray();
    }

    private static void Push(object? o)
    {
        if (o == null) return;
        var t = o.GetType();
        if (IsLeaf(t) || Skip(t)) return;
        if (t.IsValueType) { foreach (var fi in FieldsOf(t)) Push(fi.GetValue(o)); return; } // a boxed struct
        if (o is AbstractModel m && IsMutable?.GetValue(m) is false) return; // canonical: immutable
        if (Seen.Add(o)) Pending.Push(o);
    }

    public static Memento Capture(object?[] roots, uint checksum)
    {
        var m = new Memento { Checksum = checksum };
        Seen.Clear();
        Pending.Clear();
        foreach (var r in roots) Push(r);
        long bytes = 0;
        while (Pending.Count > 0)
        {
            object o = Pending.Pop();
            if (o is Array arr)
            {
                var copy = (Array)arr.Clone();
                m._arrays.Add((arr, copy));
                var et = arr.GetType().GetElementType()!;
                bytes += 32 + (et.IsPrimitive ? Buffer.ByteLength(arr) : (et.IsValueType ? 16L : 8L) * arr.Length);
                if (!IsLeaf(et)) foreach (var e in arr) Push(e);
                continue;
            }
            var fields = FieldsOf(o.GetType());
            var values = new object?[fields.Length];
            for (int i = 0; i < fields.Length; i++)
            {
                object? v = values[i] = fields[i].GetValue(o);
                if (v != null && v.GetType().IsValueType) bytes += 24;
                Push(v);
            }
            bytes += 32 + 8L * fields.Length;
            m._objects.Add((o, fields, values));
            foreach (var sf in SourcesOf(o.GetType()))
                if (sf.GetValue(o) is { } source) m._sources.Add((o, sf, Completed(source)));
        }
        m.EstimatedBytes = bytes;
        Seen.Clear();
        return m;
    }

    // A completion source (TaskCompletionSource) is not copied: the code awaiting it can't be put back. Each one the copy
    // passes is noted with whether it had completed.
    private readonly List<(object Target, FieldInfo Field, bool Completed)> _sources = new();
    private static readonly Dictionary<Type, FieldInfo[]> SourceCache = new();

    private static FieldInfo[] SourcesOf(Type t)
    {
        if (SourceCache.TryGetValue(t, out var f)) return f;
        var list = new List<FieldInfo>();
        for (var c = t; c != null && c != typeof(object); c = c.BaseType)
            foreach (var fi in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (fi.FieldType.Name.StartsWith("TaskCompletionSource") && fi.FieldType.Namespace == "System.Threading.Tasks") list.Add(fi);
        return SourceCache[t] = list.ToArray();
    }

    private static bool Completed(object source) => source.GetType().GetProperty("Task")?.GetValue(source) is Task { IsCompleted: true };

    /// <summary>
    /// After a write-back: a completion source that was open when the copy was taken and has completed since gets a new
    /// one, so the decision after the copy can complete it again (completing one twice throws: a rewards set's, a rest
    /// site's). Whatever awaited the old one has gone on already. Returns how many were replaced.
    /// </summary>
    public int RenewSources()
    {
        int n = 0;
        foreach (var (target, field, completed) in _sources)
        {
            if (completed || field.GetValue(target) is not { } now || !Completed(now)) continue;
            try { field.SetValue(target, Activator.CreateInstance(now.GetType())); n++; }
            catch (Exception) { }
        }
        return n;
    }

    /// <summary>Writes the copy back into the same instances; returns how many writes failed.</summary>
    public int Restore()
    {
        int errors = 0;
        foreach (var (target, fields, values) in _objects)
            for (int i = 0; i < fields.Length; i++)
            {
                try { fields[i].SetValue(target, values[i]); }
                catch (Exception) { errors++; }
            }
        foreach (var (target, copy) in _arrays)
        {
            try { Array.Copy(copy, target, copy.Length); }
            catch (Exception) { errors++; }
        }
        return errors;
    }
}
