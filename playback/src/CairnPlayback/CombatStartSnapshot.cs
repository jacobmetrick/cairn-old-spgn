using HarmonyLib;
using MegaCrit.Sts2.Core.Hooks;

namespace CairnPlayback;

/// <summary>
/// Spire Codex writes its <c>combat_start</c> row (RNG counters, deck checksum) from <c>Hook.BeforeCombatStart</c>,
/// after the monsters have rolled their first intents. The replay's combat-start boundary comes earlier
/// (<c>CombatManager.CombatSetUp</c>), one <c>monster_ai</c> draw before. A journal's combat start is therefore
/// compared with the state captured here.
/// </summary>
[HarmonyPatch(typeof(Hook), nameof(Hook.BeforeCombatStart))]
internal static class CombatStartSnapshot
{
    [HarmonyPrefix]
    public static void Prefix() => ReplayController.Active?.ObserveBeforeCombatStart();
}
