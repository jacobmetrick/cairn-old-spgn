using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// A combat without rewards (a fight an event starts and resumes after, <c>EnterCombatWithoutExitingEvent</c>) ends in
/// the order the recording's game ended it. <c>NCombatUi.OnCombatWon</c> runs <c>ProceedWithoutRewards</c>:
/// <c>Cmd.Wait(1f)</c>, then the room proceeds (the event resumes and <c>CombatManager.Reset</c> drops the combat).
/// Under Normal or Fast speed that wait lets <c>EndCombatInternal</c> finish first: <c>CombatEnded</c> is raised and the
/// turn loop that ended the fight goes on to <c>SwitchSides</c>, which (a fight won at an enemy turn's end) increments
/// the players' turn numbers. <c>Cmd.Wait</c> returns at once under Instant fast mode or <c>NonInteractiveMode</c>, as in
/// a fast-forward or a headless check, so the room proceeds inside <c>CombatWon</c>: no <c>CombatEnded</c>, no
/// <c>SwitchSides</c>, and the turn number stays one low in every later state checksum until the next fight
/// (9LJM56441HVB #2073: recorded 4, replayed 3; confirmed in the decompiled v0.114.0 code and by the replay's state dump).
/// So in a replay whose game would skip that wait, the room proceeds a frame later, after the combat's end has run,
/// unless the tape says the recording's game was itself at Instant (spgn-spec E12 key 28.1).
/// </summary>
[HarmonyPatch(typeof(NCombatUi), nameof(NCombatUi.ProceedWithoutRewards))]
internal static class ProceedAfterCombatEnds
{
    private static readonly AccessTools.FieldRef<NCombatUi, CancellationTokenSource> Cts =
        AccessTools.FieldRefAccess<NCombatUi, CancellationTokenSource>("_cts");

    [HarmonyPrefix]
    public static bool Prefix(NCombatUi __instance, ref Task __result)
    {
        var replay = ReplayController.Active;
        if (replay == null) return true;
        bool liveSkipsWait = NonInteractiveMode.IsActive || SaveManager.Instance.PrefsSave.FastMode == FastModeType.Instant;
        if (!liveSkipsWait || RecordedFastMode.At(replay) == "Instant") return true;
        __result = ProceedNextFrame(Cts(__instance).Token);
        return false;
    }

    private static async Task ProceedNextFrame(CancellationToken ct)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        ct.ThrowIfCancellationRequested();
#if STS2_0114_OR_LATER
        await RunManager.Instance.ProceedFromTerminalRewardsScreenAsync();
#elif STS2_0113_OR_LATER
        RunManager.Instance.ProceedFromTerminalRewardsScreen(); // void in v0.113
#else
        await RunManager.Instance.ProceedFromTerminalRewardsScreen();
#endif
    }
}

/// <summary>The recording game's fast-mode setting at the replay's position, when the tape carries it (key 28.1).</summary>
internal static class RecordedFastMode
{
    private static readonly ConditionalWeakTable<SpgnTape, IReadOnlyList<RecordTime?>> Times = new();

    public static string? At(ReplayController replay)
    {
        if (replay.Tape is not { } tape) return null;
        var times = Times.GetValue(tape, t => TapeTiming.Times(t));
        int i = Math.Min(Math.Max(replay.LastPerformedRecordIndex, 0), times.Count - 1);
        for (; i >= 0; i--)
            if (times[i] is { } t) return t.FastMode;
        return null;
    }
}
