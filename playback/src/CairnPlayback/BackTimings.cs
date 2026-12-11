using System.Diagnostics;
using System.Reflection;
using HarmonyLib;

namespace CairnPlayback;

/// <summary>
/// Where a Back's room load spends its time (docs/UNDO-VIA-SIMULATOR.md §8.37): the plan (picking and making the save),
/// the teardown (<c>RunManager.CleanUp</c>), the replay's preparation (the tape read again, the mod check), the save's
/// load (<c>NGame.LoadRun</c>, with its asset preloads timed apart), the setup after it, and the fast-forward to the
/// target (with the engine state written at a fight's first action). One log line at the arrival.
/// </summary>
internal static class BackTimings
{
    private static long _t0, _mark;
    private static bool _on;
    private static readonly List<(string Phase, double Ms)> Phases = new();
    private static readonly Dictionary<string, (int Count, double Ms)> Preloads = new();
    private static int _gcBefore;
    private static TimeSpan _gcPauseBefore;

    /// <summary>True between a Back's teardown and its arrival (a room load is running).</summary>
    public static bool InLoad { get; private set; }

    /// <summary>A Back decided to load the room; <paramref name="t0"/> is when it was asked for.</summary>
    public static void Begin(long t0)
    {
        _on = true;
        _t0 = t0;
        Phases.Clear();
        Preloads.Clear();
        _gcBefore = GC.CollectionCount(2);
        _gcPauseBefore = GC.GetTotalPauseDuration();
        _mark = t0;
        Mark("before");
    }

    /// <summary>The old run is torn down and the save loads from here.</summary>
    public static void LoadStarts() { if (_on) InLoad = true; }

    /// <summary>The Back's load failed or went another way: nothing more is timed or skipped.</summary>
    public static void Cancel() { _on = false; InLoad = false; }

    /// <summary>Ends the phase running since the last mark.</summary>
    public static void Mark(string phase)
    {
        if (!_on) return;
        long now = Stopwatch.GetTimestamp();
        Phases.Add((phase, Ms(_mark, now)));
        _mark = now;
    }

    /// <summary>The save's load has ended (the fast-forward starts).</summary>
    public static void LoadEnded() => InLoad = false;

    /// <summary>A preload (or other timed step inside the load) took <paramref name="ms"/>.</summary>
    public static void Add(string what, double ms)
    {
        if (!_on) return;
        Preloads.TryGetValue(what, out var v);
        Preloads[what] = (v.Count + 1, v.Ms + ms);
    }

    /// <summary>At the arrival: the line for the log, or null when the Back was not a room load.</summary>
    public static string? End()
    {
        if (!_on) return null;
        Mark("fast-forward");
        _on = false;
        InLoad = false;
        double total = Ms(_t0, Stopwatch.GetTimestamp());
        string phases = string.Join(", ", Phases.Select(p => $"{p.Phase} {p.Ms:F0}"));
        string preloads = Preloads.Count == 0 ? "none" : string.Join(", ", Preloads.Select(p => $"{p.Key} {p.Value.Ms:F0}" + (p.Value.Count > 1 ? $" (x{p.Value.Count})" : "")));
        int gen2 = GC.CollectionCount(2) - _gcBefore;
        double gcMs = (GC.GetTotalPauseDuration() - _gcPauseBefore).TotalMilliseconds;
        string seek = FastSeek.Current?.Options.Describe() ?? "no fast-forward";
        return $"Step back: room load timings (ms): total {total:F0}; {phases}; inside the load: {preloads}"
            + (BackLoad.SkipPreloads ? " (preloads skipped)" : "") + $"; GC gen-2 {gen2}, pause {gcMs:F0}; fast-forward with {seek}.";
    }

    private static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;
}

/// <summary>
/// The switches of a Back's room load (docs/UNDO-VIA-SIMULATOR.md §8.37), measured on the Back sweeps:
/// <list type="bullet">
/// <item>A Back's fast-forward runs with a check's switches (<see cref="FastCheckOptions"/>'s defaults: game time x25,
/// non-interactive, no combat preload, no combat replay file, no hit stop) even in a replay watched in the window: the
/// screen is covered until the Back arrives. With the fight replayed from the room's start, −12%.</item>
/// <item>The game's asset preloads (run, act, room; each ends in a full garbage collection) are skipped while the save
/// loads: the run is the same and its assets are mostly cached; any other loads when it is first used. −17%; both
/// together −25%.</item>
/// </list>
/// Measurement switches turn each off: <c>--cairn-back-seek=watched</c> (or <c>=check</c>, the file's switches),
/// <c>--cairn-back-keep-preloads</c>, and, for the sweeps, the same words in the environment variable
/// <c>CAIRN_BACK_LOAD</c> (space-separated), with <c>--cairn-back-no-engine-states</c>.
/// </summary>
internal static class BackLoad
{
    private static readonly string[] EnvArgs =
        (System.Environment.GetEnvironmentVariable("CAIRN_BACK_LOAD") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool HasArg(string arg) => UndoMeasure.HasArg(arg) || EnvArgs.Contains(arg);

    private static string? ArgValue(string prefix) =>
        UndoMeasure.ArgValue(prefix) ?? EnvArgs.FirstOrDefault(a => a.StartsWith(prefix))?[prefix.Length..];

    /// <summary>The switches of a fast-forward: a Back's (<paramref name="back"/>), a check's, or one watched.</summary>
    public static FastCheckOptions SeekOptions(bool back, bool check)
    {
        if (back)
            switch (ArgValue("--cairn-back-seek="))
            {
                case "watched": return FastCheckOptions.Watched;
                case "check": return FastCheckOptions.ForCheck();
                default: return check ? FastCheckOptions.ForCheck() : new FastCheckOptions();
            }
        return check ? FastCheckOptions.ForCheck() : FastCheckOptions.Watched;
    }

    /// <summary>Measurement: no engine states even in the undo measurements, so a Back into a fight replays it from the
    /// room's start in the game, as a person's Back does (engine states are off by default).</summary>
    public static bool NoEngineStates { get; } = HasArg("--cairn-back-no-engine-states");

    public static bool SkipPreloads { get; } = !HasArg("--cairn-back-keep-preloads");
}

/// <summary>Skips the game's asset preloads while a Back loads its room (<see cref="BackLoad"/>). The act's asset set is
/// still recorded (<c>AssetSets.Act</c>), so the next room's own preload after the Back keeps the right act's assets.</summary>
[HarmonyPatch]
internal static class BackLoadNoPreloads
{
    private static IEnumerable<MethodBase> TargetMethods() => BackTimingsPreloads.Targets();

    [HarmonyPrefix]
    public static bool Prefix(MethodBase __originalMethod, object[] __args, ref Task __result)
    {
        if (!BackTimings.InLoad || !BackLoad.SkipPreloads) return true;
        if (__originalMethod.Name == "LoadActAssets" && __args.Length > 0 && __args[0] is MegaCrit.Sts2.Core.Models.ActModel act)
            MegaCrit.Sts2.Core.Assets.AssetSets.Act = new HashSet<string>(act.AssetPaths);
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>Times the game's asset preloads while a Back loads its room (<see cref="BackTimings"/>).</summary>
[HarmonyPatch]
internal static class BackTimingsPreloads
{
    private static IEnumerable<MethodBase> TargetMethods() => Targets();

    internal static IEnumerable<MethodBase> Targets()
    {
        var t = typeof(MegaCrit.Sts2.Core.Assets.PreloadManager);
        foreach (string name in new[] { "LoadRunAssets", "LoadActAssets", "LoadRoomAssets" })
            if (AccessTools.Method(t, name) is { } m) yield return m;
    }

    [HarmonyPostfix]
    public static void Postfix(MethodBase __originalMethod, ref Task __result)
    {
        if (!BackTimings.InLoad) return;
        __result = Timed(__result, __originalMethod.Name, Stopwatch.GetTimestamp());
    }

    internal static Task Wrap(Task task, string name, long started) => Timed(task, name, started);

    // The postfix runs when the method returns its task, after any synchronous part: the start is taken a little late.
    private static async Task Timed(Task task, string name, long started)
    {
        try { await task; }
        finally { BackTimings.Add(name, (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency); }
    }
}

/// <summary>Times the rest of <c>NGame.LoadRun</c> while a Back loads its room (<see cref="BackTimings"/>): the
/// run's scene (<c>NRun.Create</c>), the map, and the room's entry (which holds the room's own preload).</summary>
[HarmonyPatch]
internal static class BackTimingsLoadSteps
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        if (AccessTools.Method(typeof(MegaCrit.Sts2.Core.Nodes.NRun), "Create") is { } create) yield return create;
        var rm = typeof(MegaCrit.Sts2.Core.Runs.RunManager);
        foreach (string name in new[] { "GenerateMap", "LoadIntoLatestMapCoord" })
            if (AccessTools.Method(rm, name) is { } m) yield return m;
    }

    [HarmonyPrefix]
    public static void Prefix(out long __state) => __state = Stopwatch.GetTimestamp();

    [HarmonyPostfix]
    public static void Postfix(MethodBase __originalMethod, long __state, object __result)
    {
        if (!BackTimings.InLoad) return;
        string name = __originalMethod.DeclaringType?.Name + "." + __originalMethod.Name;
        if (__result is Task task && __originalMethod is MethodInfo { ReturnType: var rt } && rt == typeof(Task))
            _ = BackTimingsPreloads.Wrap(task, name, __state);
        else BackTimings.Add(name, (Stopwatch.GetTimestamp() - __state) * 1000.0 / Stopwatch.Frequency);
    }
}
