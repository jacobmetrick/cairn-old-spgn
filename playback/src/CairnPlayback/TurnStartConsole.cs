using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Hooks;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// A console command the player typed while a fight's first player turn was still starting. The game's turn start
/// (<c>CombatManager.StartTurn</c>, v0.114.0) waits for the turn banner and the draw before it takes the
/// "After player turn start" state checksum and raises <c>TurnStarted</c> (the recorders' TurnStart boundary). A command
/// typed during that time runs at once, outside the action queue, and the turn start goes on afterwards: on
/// 188_REGENT_Standard_0 (Hoarder + Midas) `kill all` at #162 came 1.6 s into the floor 14 fight, the fight ended
/// (CombatEnd #164) and only then did the turn start take its checksum (#165, the ended fight: no enemies, no piles,
/// the rewards not yet offered) and no TurnStart boundary was written. A replay runs the turn start in a few frames
/// (fast mode Instant), so the command ran after the checksum and #165 differed.
/// <para>
/// The tape shows such a command by its place: after the fight's CombatStart boundary, with no TurnStart boundary,
/// "After player turn start" checksum or other decision between. For it, the replay holds the player turn start after
/// <c>Hook.AfterSideTurnStart</c> (the last await before the checksum), runs the command there, and lets the turn
/// start go on where the tape does: at its "After player turn start" checksum, its TurnStart boundary or the next
/// decision, whichever comes first. When the tape ends the fight before that checksum (a CombatEnd boundary between),
/// the turn start goes on as soon as the fight is won (<c>CombatWon</c>), inline: the combat screen offers the rewards
/// from its own CombatWon handler after a wait the replay skips, and the reward set's ID is in the checksum, while
/// nothing else in it changes between CombatWon and CombatEnded.
/// </para>
/// </summary>
[HarmonyPatch]
internal static class TurnStartConsole
{
    private const string TurnStartChecksum = "After player turn start";

    private static MethodBase? Target() => AccessTools.Method(typeof(Hook), "AfterSideTurnStart");

    private static bool Prepare() => Target() != null;

    private static MethodBase TargetMethod() => Target()!;

    /// <summary>The tape record of the command the next player turn start is held for, or null.</summary>
    private static int? _wanted;
    /// <summary>The tape ends the fight between the command and the turn start's checksum.</summary>
    private static bool _releaseAtCombatWon;
    private static int? _heldFor;
    private static TaskCompletionSource? _release;

    /// <summary>True while a player turn start waits for a command typed during it.</summary>
    internal static bool Holding { get; private set; }

    private static void Postfix(object[] __args, ref Task __result)
    {
        if (_wanted is not { } record || _heldFor == record) return;
        if (__args.Length < 2 || __args[1] is not CombatSide side || side != CombatSide.Player) return;
        _heldFor = record;
        // Continuations run inline when released, so the turn start goes on before anything else the game does next.
        var release = new TaskCompletionSource();
        _release = release;
        __result = HoldAfter(__result, release.Task);
    }

    private static async Task HoldAfter(Task hook, Task release)
    {
        await hook;
        Holding = true;
        try { await release; }
        finally { Holding = false; }
    }

    /// <summary>Lets a held turn start go on and forgets the command.</summary>
    internal static void Release()
    {
        _wanted = null;
        _releaseAtCombatWon = false;
        var release = _release;
        _release = null;
        release?.TrySetResult();
    }

    /// <summary>The fight was won (the replay's CombatWon handler, which runs before the combat screen's).</summary>
    internal static void OnCombatWon()
    {
        if (_releaseAtCombatWon && Holding) Release();
    }

    /// <summary>
    /// True when the console step at <paramref name="at"/> was typed during a fight's first player turn start: walking
    /// back, the fight's CombatStart boundary comes before any TurnStart boundary, "After player turn start" checksum
    /// or other decision.
    /// </summary>
    internal static bool TypedDuringTurnStart(IReadOnlyList<ReplayStep> steps, int at)
    {
        if (at < 0 || at >= steps.Count || steps[at] is not { Role: StepRole.Input, Record: ConsoleCommandRecord }) return false;
        for (int i = at - 1; i >= 0; i--)
        {
            var s = steps[i];
            if (Ignored(s)) continue;
            if (s.Record is BoundaryRecord { Type: BoundaryType.CombatStart }) return true;
            if (EndsHold(s)) return false;
        }
        return false;
    }

    /// <summary>
    /// True when the tape ends the fight (a CombatEnd boundary) after the command at <paramref name="at"/> and before
    /// the step where its turn start goes on (<see cref="EndsHold"/>).
    /// </summary>
    internal static bool EndsFightFirst(IReadOnlyList<ReplayStep> steps, int at)
    {
        for (int i = at + 1; i < steps.Count; i++)
        {
            var s = steps[i];
            if (Ignored(s)) continue;
            if (s.Record is BoundaryRecord { Type: BoundaryType.CombatEnd }) return true;
            if (EndsHold(s)) return false;
        }
        return false;
    }

    private static bool Ignored(ReplayStep s) => s.Role is StepRole.Discarded or StepRole.ResumeEcho;

    /// <summary>A step the turn start must have gone past: its checksum, its TurnStart boundary, or a decision.</summary>
    private static bool EndsHold(ReplayStep s) =>
        s.IsDecision
        || s.Record is BoundaryRecord { Type: BoundaryType.TurnStart }
        || s.Record is ChecksumRecord { Context: TurnStartChecksum };

    /// <summary>
    /// The command the next player turn start is to be held for, before the replay performs the step at
    /// <paramref name="cursor"/>: the next decision when it is a command typed during a turn start (the game may reach
    /// the fight while an earlier step still runs), or the step itself.
    /// </summary>
    internal static int? CommandAhead(IReadOnlyList<ReplayStep> steps, int cursor)
    {
        if (cursor < 0 || cursor >= steps.Count) return null;
        if (TypedDuringTurnStart(steps, cursor)) return cursor;
        int next = steps[cursor].IsDecision ? cursor + 1 : cursor;
        while (next < steps.Count && (Ignored(steps[next]) || !steps[next].IsDecision)) next++;
        return TypedDuringTurnStart(steps, next) ? next : null;
    }

    /// <summary>
    /// Before the replay performs the step at <paramref name="cursor"/>: releases a held turn start at the step where
    /// the tape's turn start goes on, and arms the hold for a command typed during the coming turn start.
    /// </summary>
    internal static async Task BeforeStepAsync(ReplayController c, IReadOnlyList<ReplayStep> steps, int cursor)
    {
        if (cursor < 0 || cursor >= steps.Count) return;
        if (_wanted is { } wanted && steps[cursor].Record.Index > wanted && EndsHold(steps[cursor]))
        {
            bool held = Holding;
            Release();
            // The turn start takes its checksum on the way out: let it, before the next step changes the state.
            if (held)
            {
                await c.WaitUntilAsync(() => !Holding, 5);
                await c.NextFrameAsync();
            }
        }
        if (_wanted != null) return;
        if (CommandAhead(steps, cursor) is { } at && _heldFor != steps[at].Record.Index)
        {
            _wanted = steps[at].Record.Index;
            _releaseAtCombatWon = EndsFightFirst(steps, at);
        }
    }

    /// <summary>
    /// Before a command typed during a turn start runs: waits until the game's turn start is held for it. False when the
    /// turn start was not held in time (the command then runs where it is, as before 0.9.113).
    /// </summary>
    internal static async Task<bool> WaitForHoldAsync(ReplayController c, ReplayStep step)
    {
        if (_wanted != step.Record.Index) return false;
        c.SetWaiting("Waiting for the player turn start the console command was typed in");
        if (await c.WaitUntilAsync(() => Holding, 10))
        {
            c.Log.Line($"#{step.Record.Index} step {step.Number}: typed while the fight's first player turn was starting; run there, the turn start goes on "
                + (_releaseAtCombatWon ? "once the fight is won (the tape ends it first)." : "where the tape does."));
            return true;
        }
        c.Log.Line($"Note: #{step.Record.Index} step {step.Number}: typed while the fight's first player turn was starting, but the replay's turn start was not held for it; run after it.");
        Release();
        return false;
    }

    /// <summary>A replay starts and ends with nothing held.</summary>
    internal static void Reset()
    {
        Release();
        _heldFor = null;
    }
}
