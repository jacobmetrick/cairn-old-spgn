using System.Text.Json;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// Optional speed switches of a fast-forward (docs/FAST-HEADLESS.md has the measurements). An unattended check
/// (<see cref="BulkCheck"/>) reads them from <c>cairn-playback/fast-check.json</c> in the game's user folder, so each
/// can be turned off without a new build; a missing file or key means the default. A fast-forward watched in the window
/// uses <see cref="Watched"/>, except a Back's, which runs under the screen cover with the defaults (<see cref="BackLoad"/>).
/// </summary>
internal sealed record FastCheckOptions
{
    public const string FileName = "fast-check.json";

    /// <summary>Game time multiplier.</summary>
    public double TimeScale { get; init; } = FastSeek.CheckTimeScale;

    /// <summary>
    /// The game's own non-interactive mode (the AutoSlayer's, <c>NonInteractiveMode.IsActive</c>): each action is
    /// awaited directly instead of polled once a frame, combat pause is off, sound commands do nothing.
    /// </summary>
    public bool NonInteractive { get; init; } = true;

    /// <summary>No hit stop (<c>NHitStop.DoHitStop</c>), which slows game time to x0.1 and then sets it to x1, ending the
    /// fast-forward's own time scale for the rest of the replay.</summary>
    public bool NoHitStop { get; init; } = true;

    /// <summary>The game writes no combat replay file (<c>CombatReplayWriter</c>) at the end of each combat.</summary>
    public bool NoCombatReplays { get; init; } = true;

    /// <summary>No preloading of a combat room's assets (<c>PreloadManager.LoadRoomCombatAssets</c>).</summary>
    public bool SkipCombatPreload { get; init; } = true;

    /// <summary>A fast-forward watched in the window: the check's switches were measured headless only, so only hit stop is off.</summary>
    public static FastCheckOptions Watched { get; } =
        new() { TimeScale = FastSeek.TimeScale, NonInteractive = false, NoCombatReplays = false, SkipCombatPreload = false };

    /// <summary>The options of an unattended check: the file's, or the defaults.</summary>
    public static FastCheckOptions ForCheck()
    {
        string path = Path.Combine(OS.GetUserDataDir(), "cairn-playback", FileName);
        if (!File.Exists(path)) return new FastCheckOptions();
        try { return Parse(File.ReadAllText(path)); }
        catch (Exception e)
        {
            ModEntry.Log($"{FileName} could not be read ({e.Message}); using the default fast-forward switches.");
            return new FastCheckOptions();
        }
    }

    /// <summary>Reads the switches from JSON (keys in camel case, any case accepted; missing keys keep the default).
    /// Throws on malformed JSON or a time scale outside 0.1..100.</summary>
    public static FastCheckOptions Parse(string json)
    {
        var options = JsonSerializer.Deserialize<FastCheckOptions>(json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            ?? new FastCheckOptions();
        if (!(options.TimeScale is >= 0.1 and <= 100)) throw new FormatException($"timeScale {options.TimeScale} is outside 0.1..100");
        return options;
    }

    public string Describe() =>
        $"game time x{TimeScale}, non-interactive {OnOff(NonInteractive)}, hit stop {OnOff(!NoHitStop)}, "
        + $"combat replay files {OnOff(!NoCombatReplays)}, combat preload {OnOff(!SkipCombatPreload)}";

    private static string OnOff(bool on) => on ? "on" : "off";
}

/// <summary>
/// Turns the game's non-interactive mode on while a fast-forward asks for it, by wrapping
/// <c>NonInteractiveMode.AutoSlayerCheck</c> (the AutoSlayer sets that delegate in its static constructor, so the wrap
/// is renewed at each fast-forward). Written from the v0.114.0 code; UndoAndRedo (luojiesi/SLS2Mods) wraps the same
/// delegate while it replays a room.
/// </summary>
internal static class NonInteractiveSwitch
{
    private static Func<bool>? _wrapper;

    public static bool Wanted => FastSeek.Current?.Options.NonInteractive == true;

    public static void Install()
    {
        if (_wrapper != null && NonInteractiveMode.AutoSlayerCheck == _wrapper) return;
        var previous = NonInteractiveMode.AutoSlayerCheck;
        _wrapper = () => Wanted || previous();
        NonInteractiveMode.AutoSlayerCheck = _wrapper;
    }

    private static readonly Action<ActionExecutor, GameAction>? JustBeforeFinished =
        AccessTools.Method(typeof(ActionExecutor), "JustBeforeActionFinished") is { } m
            ? (Action<ActionExecutor, GameAction>)Delegate.CreateDelegate(typeof(Action<ActionExecutor, GameAction>), m)
            : null;

    /// <summary>
    /// In non-interactive mode <c>ActionExecutor.ExecuteActions</c> does not subscribe to the action's
    /// <c>JustBeforeFinished</c>, so <c>JustBeforeActionFinishedExecuting</c> never fires and the game makes no
    /// post-action checksum (<c>RunManager.SendPostActionChecksum</c>), which <see cref="ChecksumCheck"/> compares.
    /// Called just before an action runs: subscribes as the interactive path would. An action paused for a player
    /// choice runs through the executor again when it resumes; it keeps the one subscription it already has (a second
    /// one made the game send that action's checksum twice).
    /// </summary>
    public static void BeforeAction(ActionExecutor executor, GameAction action)
    {
        if (JustBeforeFinished == null || !Wanted || !NonInteractiveMode.IsActive) return;
        if (Subscribed.TryGetValue(action, out _)) return;
        void Handler(GameAction a)
        {
            a.JustBeforeFinished -= Handler;
            Subscribed.Remove(a);
            JustBeforeFinished(executor, a);
        }
        Subscribed.Add(action, Handler);
        action.JustBeforeFinished += Handler;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameAction, Action<GameAction>> Subscribed = new();
}

[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Vfx.Utilities.NHitStop), nameof(MegaCrit.Sts2.Core.Nodes.Vfx.Utilities.NHitStop.DoHitStop))]
internal static class NoHitStopWhileSeeking
{
    [HarmonyPrefix]
    public static bool Prefix() => FastSeek.Current?.Options.NoHitStop != true;
}

[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Assets.PreloadManager), nameof(MegaCrit.Sts2.Core.Assets.PreloadManager.LoadRoomCombatAssets))]
internal static class NoCombatPreloadWhileSeeking
{
    [HarmonyPrefix]
    public static bool Prefix(ref Task __result)
    {
        if (FastSeek.Current?.Options.SkipCombatPreload != true) return true;
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>Turns the run's combat replay writer off while a fast-forward asks for it; on again when it ends.</summary>
internal static class CombatReplaySwitch
{
    private static MegaCrit.Sts2.Core.Multiplayer.Replay.CombatReplayWriter? _off;

    /// <summary>Called at each replay step (the writer is created with the run).</summary>
    public static void Apply()
    {
        if (FastSeek.Current?.Options.NoCombatReplays != true) { Restore(); return; }
        var writer = RunManager.Instance?.CombatReplayWriter;
        if (writer == null || writer == _off) return;
        Restore();
        if (!writer.IsEnabled) return;
        writer.IsEnabled = false;
        _off = writer;
    }

    /// <summary>
    /// On again, once no fight is in progress. A writer turned off before a fight started never recorded the fight's
    /// initial state, and turned on inside that fight it throws at the next action's checksum
    /// (<c>RecordInitialState must be called first</c>): a fast-forward paused by a Back during autoplay lost the
    /// End Turn it was issuing that way (back-cases <c>autoplay</c>, 2026-12-10). Inside a fight it stays off, and the
    /// next replay step after the fight turns it on (<see cref="Apply"/>).
    /// </summary>
    public static void Restore()
    {
        if (_off == null) return;
        if (MegaCrit.Sts2.Core.Combat.CombatManager.Instance?.IsInProgress == true && RunManager.Instance?.CombatReplayWriter == _off) return;
        _off.IsEnabled = true;
        _off = null;
    }
}
