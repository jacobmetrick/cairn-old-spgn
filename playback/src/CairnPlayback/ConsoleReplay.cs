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
        try { result = method.Invoke(console, new object?[] { player, record.Line }); }
        catch (Exception ex) { thrown = ex.InnerException ?? ex; }
        var r = result == null ? null : Traverse.Create(result);
        Task? task = r?.Field("task").GetValue() as Task;
        if (task != null && !await c.WaitUntilAsync(() => task.IsCompleted, 30))
        {
            c.Diverge(step, "console", $"`{record.Line}` did not finish within 30 s");
            return false;
        }
        bool success = r?.Field("success").GetValue() as bool? ?? true;
        string message = (r?.Field("msg").GetValue() as string ?? "").Trim();
        if (Refusal(record, thrown, success, message, task) is not { } refusal) return true;
        // E14 keeps no outcome, and the game refuses commands while recording too (a card ID that does not exist, a
        // pile there is none of out of combat), after which the recorded run went on. The game refuses before it acts,
        // so the replay takes a refusal as one the recording had too and goes on. The state checksums check that: if
        // the command worked when it was recorded, the next checksum differs, and that divergence names this command.
        c.Log.Line($"Note: #{step.Record.Index} step {step.Number}: {refusal}; taken as refused in the recording too (E14 keeps no outcome), the replay goes on");
        c.RefusedConsole = $"console `{record.Line}` (#{step.Record.Index}) was refused in the replay and may have worked in the recording";
        return true;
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
