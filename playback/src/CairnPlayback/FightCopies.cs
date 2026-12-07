using System.Diagnostics;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// In-room undo (docs/UNDO-VIA-SIMULATOR.md §8.2, §8.11): before each fight action the replay issues, with the game
/// idle, the run's model is copied in place (<see cref="Memento"/>: exact, 3,897 of 3,897 write-backs in §8.2). A step
/// back to a decision of the current fight that has a copy writes that copy back, rebuilds the combat screen and moves
/// the replay's cursor there: no main menu, no room load. Copies are kept for the current fight only (§8.2: keeping
/// every copy of a run costs over a gigabyte), at most <see cref="Max"/>.
/// <para>A copy holds the model, not the screen: after a write-back every creature's node is made again from the
/// model, the hand's card nodes are matched to the hand, the pile counts and end-turn button are set
/// (<see cref="CombatLoader.RefreshScreen"/>), and the combat state's change event is raised for the counters that
/// listen to it.</para>
/// </summary>
internal static class FightCopies
{
    public const int Max = 80;
    private static readonly List<Memento> Copies = new();
    private static readonly MethodInfo? Notify =
        typeof(CombatStateTracker).GetMethod("NotifyCombatStateChanged", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Copies are made in replays a person watches, and in checks that measure step backs.</summary>
    public static bool On(ReplayController rc) => !rc.CheckMode || StepBack.MeasureBacks > 0;

    public static void Clear() => Copies.Clear();

    private static readonly FieldInfo? StateDisplay = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NCreature).GetField("_stateDisplay", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? PowerContainer = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NCreatureStateDisplay).GetField("_powerContainer", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? OnPowerApplied = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NPowerContainer).GetMethod("OnPowerApplied", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? OnPowerRemoved = typeof(MegaCrit.Sts2.Core.Nodes.Combat.NPowerContainer).GetMethod("OnPowerRemoved", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly MethodInfo? DisplayAmountChanged = typeof(MegaCrit.Sts2.Core.Models.PowerModel).GetMethod("InvokeDisplayAmountChanged", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>A creature whose node stays: its power icons follow its powers (the container adds and removes them
    /// on the creature's power events, which a write-back doesn't raise), and its power amounts and intent refresh.</summary>
    private static void RefreshCreature(Creature cr, List<MegaCrit.Sts2.Core.Models.PowerModel> before)
    {
        var node = MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom.Instance?.GetCreatureNode(cr);
        if (node == null) return;
        var after = cr.Powers.ToList();
        if (StateDisplay?.GetValue(node) is { } display && PowerContainer?.GetValue(display) is { } container)
        {
            foreach (var p in before.Where(p => !after.Contains(p))) OnPowerRemoved?.Invoke(container, new object[] { p });
            foreach (var p in after.Where(p => !before.Contains(p))) OnPowerApplied?.Invoke(container, new object[] { p });
        }
        foreach (var p in after) DisplayAmountChanged?.Invoke(p, null);
        if (cr.IsMonster) MegaCrit.Sts2.Core.Helpers.TaskHelper.RunSafely(node.RefreshIntents());
    }

    public static bool Has(int record) => Copies.Any(c => c.Record == record);

    /// <summary>A copy taken on the reward screen before <paramref name="record"/>.</summary>
    public static bool HasOnRewards(int record) => Copies.Any(c => c.Record == record && c.OnRewards);

    /// <summary>
    /// Before a decision on a won fight's reward screen (a reward taken, a card reward's pick, a potion discarded, the
    /// room left), with the game idle at the replay's gate: a copy of the run, its rewards set included (once every
    /// reward is taken, the set is held only by the screen). Kept with the fight's copies until the room is left
    /// (docs/UNDO-VIA-SIMULATOR.md §8.18).
    /// </summary>
    public static async Task CaptureOnRewardsAsync(ReplayController rc, int record, bool rewardDecision)
    {
        if (!On(rc) || Has(record) || CombatManager.Instance.IsInProgress
            || RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not MegaCrit.Sts2.Core.Rooms.CombatRoom) return;
        NRewardsScreen? screen = null;
        // The screen comes up after the fight's victory animation, which the replay doesn't wait for. A decision that
        // isn't a reward's (leaving the room) waits only for a screen that is there: a fight without rewards has none.
        bool there = rewardDecision || UiDriver.FindAll<NRewardsScreen>(MegaCrit.Sts2.Core.Nodes.NRun.Instance).Count > 0;
        if (!there || !await rc.WaitUntilAsync(() => (screen = RewardScreen.Current()) != null && RewardScreen.Idle(screen), 5) || screen == null) return;
        try
        {
            var roots = Memento.Roots().Append(RewardScreen.SetOf(screen)).ToArray();
            var copy = Memento.Capture(roots, UndoMeasure.Checksum());
            copy.Record = record;
            copy.OnRewards = true;
            Copies.Add(copy);
            if (Copies.Count > Max) Copies.RemoveAt(0);
        }
        catch (Exception ex) { ModEntry.LogError($"In-room undo: could not copy the run on the reward screen at record #{record}: {ex.Message}"); }
    }

    /// <summary>
    /// Writes back the reward-screen copy taken before <paramref name="record"/> and makes the reward screen and the top
    /// bar follow it. Returns a line for the log, or null when there is no copy or no reward screen.
    /// </summary>
    public static async Task<string?> RestoreOnRewardsAsync(ReplayController rc, int record)
    {
        int at = Copies.FindIndex(c => c.Record == record && c.OnRewards);
        if (at < 0 || RewardScreenOf() is not { } screen) return null;
        var copy = Copies[at];
        long t0 = Stopwatch.GetTimestamp();
        if (!await RewardScreen.CloseOverAsync(rc, screen)) return null;
        int errors = 0, writes = 0;
        bool exact = false;
        while (writes < 4 && !exact)
        {
            errors += copy.Restore();
            writes++;
            for (int i = 0; i < 2; i++) await rc.NextFrameAsync();
            exact = UndoMeasure.Checksum() == copy.Checksum;
        }
        int renewed = RewardScreen.RenewCompletions();
        double restoreMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        Copies.RemoveRange(at + 1, Copies.Count - at - 1);
        long t1 = Stopwatch.GetTimestamp();
        var fails = RewardScreen.Rebuild(screen);
        fails.AddRange(RewardScreen.RefreshTopBar());
        double screenMs = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
        return $"in-memory copy of record #{record} (reward screen) written back in {restoreMs:F1} ms ({writes} write(s), {errors} field errors, checksum {(exact ? "equal to the copy's" : "DIFFERS from the copy's")}"
            + (renewed > 0 ? $", {renewed} rewards set(s) opened again" : "") + $"), screen in {screenMs:F0} ms"
            + (fails.Count > 0 ? $" (screen: {string.Join(", ", fails)})" : "");
    }

    /// <summary>The current combat room's reward screen, also under a card reward's pick screen.</summary>
    private static NRewardsScreen? RewardScreenOf() =>
        RewardScreen.Current() ?? (CombatManager.Instance.IsInProgress ? null
            : UiDriver.FindAll<NRewardsScreen>(MegaCrit.Sts2.Core.Nodes.NRun.Instance).FirstOrDefault(s => GodotObject.IsInstanceValid(s) && s.IsInsideTree()));

    /// <summary>The record of the fight's earliest copy, or null.</summary>
    public static int? Earliest => Copies.Count > 0 ? Copies[0].Record : null;

    /// <summary>Before a fight action is issued, with the game idle.</summary>
    public static void Capture(ReplayController rc, int record)
    {
        if (!On(rc) || !CombatManager.Instance.IsInProgress || Has(record)) return;
        try
        {
            var copy = Memento.Capture(Memento.Roots(), UndoMeasure.Checksum());
            copy.Record = record;
            Copies.Add(copy);
            if (Copies.Count > Max) Copies.RemoveAt(0);
        }
        catch (Exception ex) { ModEntry.LogError($"In-room undo: could not copy the run at record #{record}: {ex.Message}"); }
    }

    /// <summary>
    /// Writes back the copy taken before <paramref name="record"/> and rebuilds the combat screen. Returns a line for the
    /// log, or null when there is no copy. The copies taken after it are dropped (the replay makes them again).
    /// </summary>
    public static async Task<string?> RestoreAsync(ReplayController rc, int record)
    {
        int at = Copies.FindIndex(c => c.Record == record);
        if (at < 0 || RunManager.Instance.DebugOnlyGetState()?.Players[0] is not { PlayerCombatState: { } pcs } player) return null;
        var copy = Copies[at];
        long t0 = Stopwatch.GetTimestamp();
        var handBefore = pcs.Hand.Cards.ToList();
        var creaturesBefore = (player.Creature.CombatState as CombatState)?.Creatures.ToList() ?? new List<Creature>();
        var powersBefore = creaturesBefore.ToDictionary(c => c, c => c.Powers.ToList(), ReferenceEqualityComparer.Instance);
        // Effects still running from the decisions after the copy (an arrow's flight back, a tween) can write the
        // model after it is written back (0VSKKWZQY9D2 floor 12: an arrow slot); write it back again until it holds.
        int errors = 0, writes = 0;
        bool exact = false;
        while (writes < 4 && !exact)
        {
            errors += copy.Restore();
            writes++;
            for (int i = 0; i < 5; i++) await rc.NextFrameAsync();
            exact = UndoMeasure.Checksum() == copy.Checksum;
        }
        double restoreMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        Copies.RemoveRange(at + 1, Copies.Count - at - 1);
        // The screen: creatures that came or went get their nodes added or removed, the hand's nodes are matched to the
        // hand; a creature that stays keeps its node, whose power icons are matched to its powers, and whose intent,
        // health bar and power amounts are refreshed.
        var creaturesAfter = (player.Creature.CombatState as CombatState)?.Creatures.ToList() ?? new List<Creature>();
        var result = new CombatLoader.Result { HandBefore = handBefore };
        result.Removed.AddRange(creaturesBefore.Where(c => !creaturesAfter.Contains(c)));
        result.Spawned.AddRange(creaturesAfter.Where(c => !creaturesBefore.Contains(c)));
        long t1 = Stopwatch.GetTimestamp();
        var fails = CombatLoader.RefreshScreen(result);
        foreach (var cr in creaturesAfter.Where(c => powersBefore.ContainsKey(c)))
        {
            try { RefreshCreature(cr, (List<MegaCrit.Sts2.Core.Models.PowerModel>)powersBefore[cr]); }
            catch (Exception ex) { fails.Add("creature:" + (ex.InnerException ?? ex).GetType().Name); }
        }
        try { Notify?.Invoke(CombatManager.Instance.StateTracker, new object[] { "in-room undo" }); }
        catch (Exception ex) { fails.Add("notify:" + (ex.InnerException ?? ex).GetType().Name); }
        double screenMs = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
        return $"in-memory copy of record #{record} written back in {restoreMs:F1} ms ({writes} write(s), {errors} field errors, checksum {(exact ? "equal to the copy's" : "DIFFERS from the copy's")}), screen in {screenMs:F0} ms"
            + (fails.Count > 0 ? $" (screen: {string.Join(", ", fails)})" : "");
    }
}
