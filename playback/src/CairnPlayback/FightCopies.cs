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

    /// <summary>Copies are made in replays a person watches, and in checks that measure or test step backs.</summary>
    public static bool On(ReplayController rc) => !rc.CheckMode || StepBack.MeasureBacks > 0 || BulkCheck.Back != null;

    public static void Clear() => Copies.Clear();

    /// <summary>The current room is an event's fight: a combat room the event entered over its own room, which stays
    /// under it on the room stack (§8.33).</summary>
    public static bool InEventFight() =>
        RunManager.Instance.DebugOnlyGetState() is { CurrentRoomCount: > 1, CurrentRoom: MegaCrit.Sts2.Core.Rooms.CombatRoom { ParentEventId: not null } };

    /// <summary>On a room entry the copies of the room before go, except an event's copies when the room entered is
    /// that event's fight: a step back from the fight to the event's decisions writes them back (§8.33).</summary>
    public static void OnRoomEntered()
    {
        if (InEventFight()) Copies.RemoveAll(c => c.Kind != CopyKind.Event);
        else Copies.Clear();
    }

    /// <summary>Keeps at most <see cref="Max"/> copies: the oldest fight copy goes first, so a long event fight keeps
    /// the event's copies taken before it.</summary>
    private static void Trim()
    {
        while (Copies.Count > Max)
        {
            int k = Copies.FindIndex(c => c.Kind == CopyKind.Fight);
            Copies.RemoveAt(k >= 0 ? k : 0);
        }
    }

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

    /// <summary>A copy taken inside the current fight before <paramref name="record"/> (not an event's copy kept over its fight).</summary>
    public static bool HasFight(int record) => Copies.Any(c => c.Record == record && c.Kind == CopyKind.Fight);

    /// <summary>A copy taken outside the fight (a reward screen, a rest site, a shop, an event) before <paramref name="record"/>.</summary>
    public static bool HasInRoom(int record) => Copies.Any(c => c.Record == record && c.Kind != CopyKind.Fight);

    public static bool HasRewardsCopy(int record) => Copies.Any(c => c.Record == record && c.Kind == CopyKind.Rewards);

    /// <summary>
    /// Before a decision outside a fight, with the game idle at the replay's gate: a copy of the run. On a won fight's
    /// reward screen (a reward taken, a card reward's pick, a potion discarded, the room left) its rewards set is added
    /// as a root (once every reward is taken, the set is held only by the screen; §8.18). In a rest site, a shop or an
    /// event (§8.21) what the room's screen needs noted is kept with it. Kept with the room's other copies until the room
    /// is left.
    /// </summary>
    public static async Task CaptureInRoomAsync(ReplayController rc, int record, bool rewardDecision, bool insideOption = false)
    {
        if (!On(rc) || Has(record) || CombatManager.Instance.IsInProgress) return;
        object? extraRoot = null;
        CopyKind kind;
        object? screenNote = null;
        if (insideOption)
        {
            // A decision on a rewards screen an option offered (an event's, a rest site's): copied as on a fight's
            // reward screen, with the option still waiting for the screen.
            NRewardsScreen? screen = null;
            if (!await rc.WaitUntilAsync(() => (screen = RewardScreen.Offered()) != null && RewardScreen.Idle(screen), 5) || screen == null) return;
            extraRoot = RewardScreen.SetOf(screen);
            kind = CopyKind.Rewards;
        }
        else if (RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is MegaCrit.Sts2.Core.Rooms.CombatRoom)
        {
            NRewardsScreen? screen = null;
            // The screen comes up after the fight's victory animation, which the replay doesn't wait for. A decision that
            // isn't a reward's (leaving the room) waits only for a screen that is there: a fight without rewards has none.
            bool there = rewardDecision || UiDriver.FindAll<NRewardsScreen>(MegaCrit.Sts2.Core.Nodes.NRun.Instance).Count > 0;
            if (!there || !await rc.WaitUntilAsync(() => (screen = RewardScreen.Current()) != null && RewardScreen.Idle(screen), 5) || screen == null) return;
            extraRoot = RewardScreen.SetOf(screen);
            kind = CopyKind.Rewards;
        }
        else
        {
            if (RoomScreens.Kind() is not CopyKind k || MegaCrit.Sts2.Core.Nodes.Screens.Overlays.NOverlayStack.Instance?.Peek() != null) return;
            // The previous decision's effects (a rest's animation, a purchase) may still be running.
            if (!await rc.WaitUntilAsync(() => RoomScreens.Idle(k), 5)) return;
            kind = k;
            screenNote = RoomScreens.Note(k);
        }
        try
        {
            var roots = Memento.Roots(rooms: true).Append(extraRoot).ToArray();
            var copy = Memento.Capture(roots, UndoMeasure.Checksum());
            copy.Record = record;
            copy.Kind = kind;
            copy.Screen = screenNote;
            Copies.Add(copy);
            Trim();
        }
        catch (Exception ex) { ModEntry.LogError($"In-room undo: could not copy the run ({kind}) at record #{record}: {ex.Message}"); }
    }

    /// <summary>The room is where a copy outside a fight can be written back now (idle, and of the copy's kind).</summary>
    public static bool CanRestoreInRoom(int record)
    {
        if (Copies.FirstOrDefault(c => c.Record == record && c.Kind != CopyKind.Fight) is not { } copy
            || CombatManager.Instance.IsInProgress || RunManager.Instance.ActionExecutor.IsRunning) return false;
        if (copy.Kind == CopyKind.Rewards) return RewardScreenOf() != null;
        // Paused on a rewards screen an option offered, for a step back to the option or before it: the screen is
        // skipped first, the option ends, then the copy is written back.
        // A screen the option left open after it ended (a mini-game's) is closed first, too.
        return RoomScreens.Kind() == copy.Kind
               && (RoomScreens.Idle(copy.Kind) || RewardScreen.Offered() != null || RoomScreens.LeftOpen(copy.Kind) != null);
    }

    /// <summary>
    /// Writes back the copy taken outside a fight before <paramref name="record"/> and makes the room's screen and the
    /// top bar follow it. Returns a line for the log, or null when there is no copy or the room can't take it.
    /// </summary>
    public static async Task<string?> RestoreInRoomAsync(ReplayController rc, int record)
    {
        int at = Copies.FindIndex(c => c.Record == record && c.Kind != CopyKind.Fight);
        if (at < 0) return null;
        var copy = Copies[at];
        NRewardsScreen? screen = null;
        if (copy.Kind == CopyKind.Rewards ? (screen = RewardScreenOf()) == null : RoomScreens.Kind() != copy.Kind) return null;
        long t0 = Stopwatch.GetTimestamp();
        if (screen != null && !await RewardScreen.CloseOverAsync(rc, screen)) return null;
        bool skipped = false;
        if (screen == null && RewardScreen.Offered() != null)
        {
            if (!await RewardScreen.CloseOfferedAsync(rc))
            {
                ModEntry.LogError($"In-room undo: the rewards screen an option offered did not close; record #{record} not written back.");
                return null;
            }
            skipped = true;
        }
        bool closed = false;
        if (screen == null && await rc.WaitUntilAsync(() => RoomScreens.LeftOpen(copy.Kind) != null || RoomScreens.Idle(copy.Kind), 3)
            && RoomScreens.LeftOpen(copy.Kind) != null)
        {
            if (!await RoomScreens.CloseLeftOpenAsync(rc, copy.Kind))
            {
                ModEntry.LogError($"In-room undo: a screen the option left open did not close; record #{record} not written back.");
                return null;
            }
            closed = true;
        }
        if (screen == null && !await rc.WaitUntilAsync(() => RoomScreens.Idle(copy.Kind), 3))
        {
            if (skipped) ModEntry.LogError($"In-room undo: the option did not end after its rewards screen was skipped; record #{record} not written back.");
            return null;
        }
        int errors = 0, writes = 0;
        bool exact = false;
        while (writes < 4 && !exact)
        {
            errors += copy.Restore();
            writes++;
            for (int i = 0; i < 2; i++) await rc.NextFrameAsync();
            exact = UndoMeasure.Checksum() == copy.Checksum;
        }
        int renewed = copy.RenewSources();
        double restoreMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        Copies.RemoveRange(at + 1, Copies.Count - at - 1);
        long t1 = Stopwatch.GetTimestamp();
        List<string> fails;
        if (screen != null)
        {
            fails = RewardScreen.Rebuild(screen);
            fails.AddRange(RewardScreen.RefreshTopBar());
        }
        else fails = RoomScreens.Rebuild(copy.Kind, (RoomScreens.Screen)copy.Screen!);
        double screenMs = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
        string where = copy.Kind switch
        {
            CopyKind.Rewards when RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not MegaCrit.Sts2.Core.Rooms.CombatRoom => "rewards an option offered",
            CopyKind.Rewards => "reward screen", CopyKind.RestSite => "rest site", CopyKind.Shop => "shop", _ => "event" };
        return $"in-memory copy of record #{record} ({where}) written back in {restoreMs:F1} ms ({writes} write(s), {errors} field errors, checksum {(exact ? "equal to the copy's" : "DIFFERS from the copy's")}"
            + (renewed > 0 ? $", {renewed} completion source(s) renewed" : "") + $"), screen in {screenMs:F0} ms"
            + (fails.Count > 0 ? $" (screen: {string.Join(", ", fails)})" : "")
            + (skipped ? "; the option's rewards screen skipped first" : "")
            + (closed ? "; a screen the option left open closed first" : "");
    }

    /// <summary>In an event's fight, idle and with no screen over it (not on its rewards screen), with the event's copy
    /// taken before <paramref name="record"/>.</summary>
    public static bool CanRestoreOverEventFight(int record) =>
        Copies.Any(c => c.Record == record && c.Kind == CopyKind.Event) && InEventFight() && !GameBuild.IsChangingRooms
        && MegaCrit.Sts2.Core.Nodes.Screens.Overlays.NOverlayStack.Instance?.Peek() == null
        && !RunManager.Instance.ActionExecutor.IsRunning;

    /// <summary>
    /// A step back from an event's fight to a decision of the event before it (§8.33). The fight ends as the game ends
    /// it when its room is left (<c>CombatRoom.Exit</c>: <see cref="CombatManager.Reset"/>, which cancels the turn
    /// loop and detaches the creatures); then the event's copy is written back, which puts the room stack, the event,
    /// its synchronizers (the event's fight not yet asked for) and the combat manager back as they were before the
    /// option; then the event's room node is made again. Returns a line for the log, or null when there is no copy.
    /// </summary>
    public static async Task<string?> RestoreOverEventFightAsync(ReplayController rc, int record)
    {
        int at = Copies.FindIndex(c => c.Record == record && c.Kind == CopyKind.Event);
        if (at < 0 || !InEventFight()) return null;
        var copy = Copies[at];
        long t0 = Stopwatch.GetTimestamp();
        bool started = CombatManager.Instance.IsInProgress;
        CombatManager.Instance.Reset(graceful: true);
        for (int i = 0; i < 2; i++) await rc.NextFrameAsync();
        int errors = 0, writes = 0;
        bool exact = false;
        while (writes < 4 && !exact)
        {
            errors += copy.Restore();
            writes++;
            for (int i = 0; i < 2; i++) await rc.NextFrameAsync();
            exact = UndoMeasure.Checksum() == copy.Checksum;
        }
        int renewed = copy.RenewSources();
        double restoreMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        Copies.RemoveRange(at + 1, Copies.Count - at - 1);
        long t1 = Stopwatch.GetTimestamp();
        var fails = RoomScreens.RebuildEventRoom();
        // The new page shows its options, as at the copy's decision.
        if (!await rc.WaitUntilAsync(() => RoomScreens.Kind() == CopyKind.Event && RoomScreens.Idle(CopyKind.Event), 3)) fails.Add("page-not-idle");
        double screenMs = (Stopwatch.GetTimestamp() - t1) * 1000.0 / Stopwatch.Frequency;
        return $"in-memory copy of record #{record} (event) written back over the event's fight ({(started ? "under way" : "still starting")}) in {restoreMs:F1} ms ({writes} write(s), {errors} field errors, checksum {(exact ? "equal to the copy's" : "DIFFERS from the copy's")}"
            + (renewed > 0 ? $", {renewed} completion source(s) renewed" : "") + $"), event room in {screenMs:F0} ms"
            + (fails.Count > 0 ? $" (screen: {string.Join(", ", fails)})" : "");
    }

    /// <summary>The current room's reward screen (a won fight's, or one an option offered), also under a card reward's
    /// pick screen.</summary>
    private static NRewardsScreen? RewardScreenOf() =>
        RewardScreen.Current() ?? (CombatManager.Instance.IsInProgress ? null
            : UiDriver.FindAll<NRewardsScreen>(MegaCrit.Sts2.Core.Nodes.NRun.Instance).FirstOrDefault(s => GodotObject.IsInstanceValid(s) && s.IsInsideTree()));

    /// <summary>The record of the fight's earliest copy, or null.</summary>
    public static int? Earliest => Copies.FirstOrDefault(c => c.Kind == CopyKind.Fight)?.Record;

    /// <summary>Before a fight action is issued, with the game idle.</summary>
    public static void Capture(ReplayController rc, int record)
    {
        if (!On(rc) || !CombatManager.Instance.IsInProgress || Has(record)) return;
        try
        {
            var copy = Memento.Capture(Memento.Roots(), UndoMeasure.Checksum());
            copy.Record = record;
            Copies.Add(copy);
            Trim();
        }
        catch (Exception ex) { ModEntry.LogError($"In-room undo: could not copy the run at record #{record}: {ex.Message}"); }
    }

    /// <summary>
    /// Writes back the copy taken before <paramref name="record"/> and rebuilds the combat screen. Returns a line for the
    /// log, or null when there is no copy. The copies taken after it are dropped (the replay makes them again).
    /// </summary>
    public static async Task<string?> RestoreAsync(ReplayController rc, int record)
    {
        int at = Copies.FindIndex(c => c.Record == record && c.Kind == CopyKind.Fight);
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
        // The orb nodes follow the restored orbs (§8.22: an orb without a node ends the action that evokes it).
        try { CombatLoadOrbNodes.Sync(player, fails); }
        catch (Exception ex) { fails.Add("orb-nodes:" + ex.GetType().Name); }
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
