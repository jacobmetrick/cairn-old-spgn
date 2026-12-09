using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// Tracks <c>RunManager.EnterAct</c> until it has finished. The map of the new act opens, and
/// <c>RunManager.ActEntered</c> fires, before the act's fade-in; only after the fade does the game run
/// <c>Hook.AfterActEntered</c>, whose effects (a card added to the deck, for one) land in the new act. A player cannot
/// pick a map node before then, but a replay can: an input sent while the act is still being entered is performed
/// before those effects, and a deck checksum taken on the way (the room exit of the map vote) differs from the
/// recorded one (TP82NXS6L4Y2, v0.114.0 Dread: Ascender's Bane is added from <c>AfterActEntered</c>; the floor 17
/// room exit was checked without it). Inputs wait for <see cref="InProgress"/> to clear.
/// </summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.EnterAct))]
internal static class ActEntry
{
    private static int _entering;

    /// <summary>True while an <c>EnterAct</c> call has not finished.</summary>
    public static bool InProgress => Volatile.Read(ref _entering) > 0;

    private static void Postfix(ref Task __result)
    {
        if (__result.IsCompleted) return;
        Interlocked.Increment(ref _entering);
        __result = Track(__result);
    }

    private static async Task Track(Task enterAct)
    {
        try
        {
            await enterAct;
        }
        finally
        {
            Interlocked.Decrement(ref _entering);
        }
    }
}
