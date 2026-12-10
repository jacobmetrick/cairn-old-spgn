using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Replays dev console commands (Cairn extension E14, record kind 15) through the game's own console: the same
/// <c>DevConsole.ProcessNetCommand(Player, string)</c> that <c>ConsoleCmdGameAction</c> uses for a co-op command,
/// which splits the line, runs the command for the given player and returns its result and task (game v0.114.0).
/// Only run-changing commands (<c>IsNetworked</c>) without a co-op action are replayed (see
/// <see cref="ReplayScript.Classify"/>); the others are shown in the log and skipped, because they act on the
/// replaying machine's profile, settings or Steam account (unlock, achievement, cloud, leaderboard, …).
/// The game's types are found by name, so a build without them reports a divergence instead of failing to load.
/// </summary>
internal static class ConsoleReplay
{
    private static readonly Type? NDevConsoleType = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Debug.NDevConsole");
    private static readonly Type? DevConsoleType = AccessTools.TypeByName("MegaCrit.Sts2.Core.DevConsole.DevConsole");

    private static object? GameConsole()
    {
        if (NDevConsoleType == null) return null;
        var node = Traverse.Create(NDevConsoleType).Property("InstanceOrNull").GetValue()
                   ?? Traverse.Create(NDevConsoleType).Property("Instance").GetValue();
        return node == null ? null : Traverse.Create(node).Field("_devConsole").GetValue();
    }

    private static MethodInfo? ProcessNetCommand => DevConsoleType == null ? null
        : AccessTools.Method(DevConsoleType, "ProcessNetCommand", new[] { typeof(Player), typeof(string) });

    public static async Task<bool> IssueAsync(ReplayController c, ReplayStep step, ConsoleCommandRecord record)
    {
        var state = RunManager.Instance.DebugOnlyGetState();
        var player = record.Issuer is { } id ? state?.Players.FirstOrDefault(p => p.NetId == id) : null;
        player ??= ReplayController.Me;
        var console = GameConsole();
        var method = ProcessNetCommand;
        if (console == null || method == null)
        {
            c.Diverge(step, "console", $"the game's dev console is not available; cannot run `{record.Line}`");
            return false;
        }
        // The console runs a command at once, outside the action queue, while replayed inputs go through the queue.
        // The player typed the command after the earlier records had happened, so wait until the game has finished
        // them: an idle executor on two frames in a row (it is idle for a moment between queued actions). Without
        // this, `draw 1` right after a card play drew before the play's state checksum (SAVFMT3ADC5Z, record #26).
        // Typed while the fight's first player turn was starting: run inside the turn start, as recorded.
        await TurnStartConsole.WaitForHoldAsync(c, step);
        c.SetWaiting($"Waiting until the game is idle to run console `{record.Line}`");
        for (int idleFrames = 0; idleFrames < 2;)
        {
            if (!await c.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 30))
            {
                c.Diverge(step, "console", $"the game stayed busy; cannot run `{record.Line}`");
                return false;
            }
            await c.NextFrameAsync();
            idleFrames = RunManager.Instance.ActionExecutor.IsRunning ? 0 : idleFrames + 1;
        }
        c.Log.Line($"#{step.Record.Index} step {step.Number}: console `{record.Line}`");
        Exception? thrown = null;
        object? result = null;
        // E14 part B: a seedless `fight` rolled its encounter's seed from the OS's random source; give it the recorded one.
        if (record.EncounterSeed is { } seed && !EncounterSeedReplay.Available)
            c.Log.Line($"Note: #{step.Record.Index} step {step.Number}: this game build cannot be given the recorded encounter seed {seed}; the fight may differ");
        EncounterSeedReplay.Pinned = record.EncounterSeed;
        try { result = method.Invoke(console, new object?[] { player, record.Line }); }
        catch (Exception ex) { thrown = ex.InnerException ?? ex; }
        finally { EncounterSeedReplay.Pinned = null; }
        var r = result == null ? null : Traverse.Create(result);
        Task? task = r?.Field("task").GetValue() as Task;
        if (task != null && !await c.WaitUntilAsync(() => task.IsCompleted, 30))
        {
            c.Diverge(step, "console", $"`{record.Line}` did not finish within 30 s");
            return false;
        }
        bool success = r?.Field("success").GetValue() as bool? ?? true;
        string message = (r?.Field("msg").GetValue() as string ?? "").Trim();
        var outcome = Judge(record, Refusal(record, thrown, success, message, task));
        if (outcome.Divergence != null)
        {
            c.Diverge(step, "console", outcome.Divergence);
            return false;
        }
        if (outcome.Note != null) c.Log.Line($"Note: #{step.Record.Index} step {step.Number}: {outcome.Note}");
        if (outcome.Inferred)
            c.RefusedConsole = $"console `{record.Line}` (#{step.Record.Index}) was refused in the replay and may have worked in the recording";
        return true;
    }

    /// <summary>
    /// The replay's outcome of a command against the recorded one. With a recorded result (E14 part B) the two must agree:
    /// refused both times goes on, otherwise it is a divergence at the command. Without one (an E14-only tape), the game
    /// refuses commands while recording too (a card ID that does not exist, a pile there is none of out of combat) and
    /// the recorded run went on; the game refuses before it acts, so a refusal is taken as one the recording had too
    /// (<see cref="Inferred"/>), and the state checksums check it: if the command worked when it was recorded, the next
    /// checksum differs, and that divergence names this command.
    /// </summary>
    /// <param name="refusal">Why the replay's game did not run the command (<see cref="Refusal"/>), or null.</param>
    internal static (string? Divergence, string? Note, bool Inferred) Judge(ConsoleCommandRecord record, string? refusal)
    {
        string recorded = record.Threw != null ? $"threw {record.Threw}"
            : record.Message is { Length: > 0 } m ? $"\"{m}\"" : "no message";
        return (refusal, record.Refused) switch
        {
            (null, true) => ($"console `{record.Line}` ran in the replay, but the game did not run it when it was recorded ({recorded})", null, false),
            (null, _) => (null, null, false),
            (_, true) => (null, $"{refusal}; refused when it was recorded too ({recorded}), the replay goes on", false),
            (_, false) => ($"{refusal}; it ran when it was recorded ({recorded})", null, false),
            (_, null) => (null, $"{refusal}; taken as refused in the recording too (the tape keeps no result), the replay goes on", true),
        };
    }

    /// <summary>
    /// Why the game did not run a console command, or null when it did: it threw, its task failed, or it returned an
    /// unsuccessful result (the game's refusal, e.g. "Card 'THE_HUNT+' not found").
    /// </summary>
    internal static string? Refusal(ConsoleCommandRecord record, Exception? thrown, bool success, string message, Task? task)
    {
        if (thrown != null) return $"console `{record.Line}` threw {thrown.GetType().Name}: {thrown.Message}";
        if (task is { IsFaulted: true }) return $"console `{record.Line}` failed: {task.Exception?.GetBaseException().Message}";
        if (!success) return $"console `{record.Line}` was refused: {message}";
        return null;
    }

    /// <summary>A log line for a console record the replay does not run, saying why.</summary>
    public static string Skipped(ConsoleCommandRecord record) =>
        !record.Known ? $"console `{record.Line}` (no such command, did nothing)"
        : record.GameActionId != null ? $"console `{record.Line}` (run by its co-op action)"
        : $"console `{record.Line}` (not replayed: it does not change the run)";
}

/// <summary>
/// Cairn E14 part B, key 4: while a replayed console command runs, <c>EncounterModel.DebugRandomizeRng</c> sets the recorded
/// seed (through <c>DebugSetRng</c>) and returns it, in place of a seed from the operating system's random source. Game
/// v0.113.0 on; v0.111.0's <c>DebugRandomizeRng</c> returns nothing and has no <c>DebugSetRng</c>, so it is left alone.
/// </summary>
[HarmonyPatch]
internal static class EncounterSeedReplay
{
    /// <summary>The seed to give the next randomized encounter, set only while a replayed command runs.</summary>
    [ThreadStatic] internal static ulong? Pinned;

    private static readonly Type? EncounterType = AccessTools.TypeByName("MegaCrit.Sts2.Core.Models.EncounterModel");

    private static readonly MethodInfo? SetRng = EncounterType == null ? null
        : AccessTools.DeclaredMethod(EncounterType, "DebugSetRng", new[] { typeof(ulong) });

    private static MethodInfo? Target() => EncounterType == null || SetRng == null ? null
        : AccessTools.DeclaredMethod(EncounterType, "DebugRandomizeRng", Type.EmptyTypes) is { ReturnType: var r } m
          && r == typeof(ulong) ? m : null;

    /// <summary>True when this game build can be given a recorded encounter seed.</summary>
    internal static bool Available => Target() != null;

    private static bool Prepare() => Target() != null;

    private static MethodBase TargetMethod() => Target()!;

    private static bool Prefix(object __instance, ref ulong __result)
    {
        if (Pinned is not { } seed) return true;
        Pinned = null;
        SetRng!.Invoke(__instance, new object[] { seed });
        __result = seed;
        return false;
    }
}
