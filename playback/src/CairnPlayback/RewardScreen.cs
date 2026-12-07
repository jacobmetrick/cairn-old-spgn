using System.Collections;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// The reward screen of a won fight, for in-room undo on it (docs/UNDO-VIA-SIMULATOR.md §8.18): finding it, telling when
/// it is idle, and making it, and the top bar, follow the model after an in-memory copy is written back.
/// <para>
/// A copy holds the model, not the screen. The screen built its buttons once, from its rewards set, and removes a button
/// when its reward is taken; the top bar follows the player's events (gold, potions, relics, the deck), which a
/// write-back doesn't raise. So after a write-back the screen's buttons are made again from the set, on the same screen
/// node (the room's flow and the replay hold that node), and the top bar is set from the player.
/// </para>
/// </summary>
internal static class RewardScreen
{
    private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly FieldInfo? SetField = typeof(NRewardsScreen).GetField("_rewardsSet", Inst);
    private static readonly FieldInfo? TerminalField = typeof(NRewardsScreen).GetField("_isTerminal", Inst);
    private static readonly FieldInfo? ButtonsField = typeof(NRewardsScreen).GetField("_rewardButtons", Inst);
    private static readonly FieldInfo? SkippedField = typeof(NRewardsScreen).GetField("_skippedRewardButtons", Inst);
    private static readonly FieldInfo? LastFocusedField = typeof(NRewardsScreen).GetField("_lastRewardFocused", Inst);
    private static readonly FieldInfo? ContainerField = typeof(NRewardsScreen).GetField("_rewardsContainer", Inst);
    private static readonly FieldInfo? WindowField = typeof(NRewardsScreen).GetField("_rewardsWindow", Inst);
    private static readonly FieldInfo? FadeField = typeof(NRewardsScreen).GetField("_fadeTween", Inst);
    private static readonly FieldInfo? ProceedField = typeof(NRewardsScreen).GetField("_proceedButton", Inst);
    private static readonly PropertyInfo? CompleteProp = typeof(NRewardsScreen).GetProperty("IsComplete", Inst);
    private static readonly MethodInfo? UpdateState = typeof(NRewardsScreen).GetMethod("UpdateScreenState", Inst);
    private static readonly MethodInfo? TryEnableProceed = typeof(NRewardsScreen).GetMethod("TryEnableProceedButton", Inst);

    /// <summary>The reward screen of the current combat room, on top of the overlays, or null.</summary>
    public static NRewardsScreen? Current()
    {
        if (CombatManager.Instance.IsInProgress || RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not MegaCrit.Sts2.Core.Rooms.CombatRoom) return null;
        return NOverlayStack.Instance?.Peek() is NRewardsScreen s && GodotObject.IsInstanceValid(s) && TerminalField?.GetValue(s) is true ? s : null;
    }

    /// <summary>
    /// A rewards screen an option offers (an event's, a rest site's: <c>RewardsCmd.OfferCustom</c>), on top of the
    /// overlays, outside a fight, or null. It isn't terminal: it closes itself when its last reward is taken or it is
    /// skipped, and the option that offered it goes on then.
    /// </summary>
    public static NRewardsScreen? Offered()
    {
        if (CombatManager.Instance.IsInProgress) return null;
        return NOverlayStack.Instance?.Peek() is NRewardsScreen s && GodotObject.IsInstanceValid(s) && TerminalField?.GetValue(s) is false ? s : null;
    }

    private static readonly MethodInfo? ProceedPressed = typeof(NRewardsScreen).GetMethod("OnProceedButtonPressed", Inst);

    /// <summary>
    /// Closes a rewards screen an option offered as its skip button does (the rewards left are skipped), so the option
    /// goes on and ends. A card reward's pick screen open over it is skipped first. False when it could not be closed.
    /// </summary>
    public static async Task<bool> CloseOfferedAsync(ReplayController rc)
    {
        if (UiDriver.FindPendingCardReward() is { } card)
        {
            UiDriver.ResolveCardReward(card, new MegaCrit.Sts2.Core.Entities.Multiplayer.NetPlayerChoiceResult { type = MegaCrit.Sts2.Core.Entities.Models.PlayerChoiceType.Index, indexes = new List<int>() });
            await rc.WaitUntilAsync(() => Offered() != null && !RunManager.Instance.ActionExecutor.IsRunning, 3);
        }
        if (Offered() is not { } screen || ProceedPressed == null) return false;
        ProceedPressed.Invoke(screen, new object?[] { null });
        return await rc.WaitUntilAsync(() => !GodotObject.IsInstanceValid(screen) || NOverlayStack.Instance?.Peek() != screen, 3);
    }

    public static RewardsSet? SetOf(NRewardsScreen screen) => SetField?.GetValue(screen) as RewardsSet;

    /// <summary>Nothing under way on the screen: no game action, no reward being taken (its button is disabled while
    /// it is), no screen on top of it.</summary>
    public static bool Idle(NRewardsScreen screen) =>
        !RunManager.Instance.ActionExecutor.IsRunning && NOverlayStack.Instance?.Peek() == screen && screen.IsVisibleInTree()
        && UiDriver.FindAll<NRewardButton>(screen).All(b => !GodotObject.IsInstanceValid(b) || b.IsQueuedForDeletion() || b.IsEnabled);

    /// <summary>
    /// A screen open over the reward screen (a card reward's pick screen) is answered with a skip and closed, so the
    /// game's own task for it ends before a write-back. False when one stays open.
    /// </summary>
    public static async Task<bool> CloseOverAsync(ReplayController rc, NRewardsScreen screen)
    {
        if (NOverlayStack.Instance?.Peek() == screen) return true;
        if (UiDriver.FindPendingCardReward() is { } card)
            UiDriver.ResolveCardReward(card, new MegaCrit.Sts2.Core.Entities.Multiplayer.NetPlayerChoiceResult { type = MegaCrit.Sts2.Core.Entities.Models.PlayerChoiceType.Index, indexes = new List<int>() });
        return await rc.WaitUntilAsync(() => NOverlayStack.Instance?.Peek() == screen && !RunManager.Instance.ActionExecutor.IsRunning, 3);
    }

    /// <summary>
    /// Makes the screen's buttons again from its rewards set, as its <c>_Ready</c> does: one button (or linked set) per
    /// reward not taken yet, in the set's order, connected to the screen's own handlers. A screen that had completed
    /// (every reward taken: its window faded and the proceed button set to Proceed) is opened again.
    /// </summary>
    public static List<string> Rebuild(NRewardsScreen screen)
    {
        var fails = new List<string>();
        if (SetOf(screen) is not { } set || ButtonsField?.GetValue(screen) is not List<Control> buttons
            || ContainerField?.GetValue(screen) is not Control container) { fails.Add("screen:fields"); return fails; }
        // A reward can keep the node its button shows (a potion reward makes its icon once and hands back the same
        // one): taken out of the old button first, or it would be freed with it and the new button would get a freed
        // node (no icon, and the label left at the scene's text).
        foreach (var reward in set.Rewards.SelectMany(r => r is LinkedRewardSet l ? l.Rewards.Prepend(r) : (IEnumerable<Reward>)new[] { r }))
            for (var t = reward.GetType(); t != null && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
                {
                    if (!typeof(Node).IsAssignableFrom(f.FieldType)) continue;
                    try
                    {
                        if (f.GetValue(reward) is not Node node) continue;
                        if (!GodotObject.IsInstanceValid(node)) f.SetValue(reward, null);
                        else node.GetParent()?.RemoveChild(node);
                    }
                    catch (Exception ex) { fails.Add("icon:" + ex.GetType().Name); }
                }
        foreach (var b in buttons.ToList())
        {
            try
            {
                if (!GodotObject.IsInstanceValid(b)) continue;
                b.GetParent()?.RemoveChild(b);
                b.QueueFree();
            }
            catch (Exception ex) { fails.Add("remove:" + ex.GetType().Name); }
        }
        buttons.Clear();
        (SkippedField?.GetValue(screen) as List<Control>)?.Clear();
        LastFocusedField?.SetValue(screen, null);
        foreach (var reward in set.Rewards.Where(r => !r.SuccessfullySelected))
        {
            try
            {
                Control option;
                if (reward is LinkedRewardSet linked)
                {
                    var node = NLinkedRewardSet.Create(linked, screen);
                    node.Connect(NLinkedRewardSet.SignalName.RewardClaimed, Callable.From<NLinkedRewardSet>(n => screen.RewardCollectedFrom(n)));
                    option = node;
                }
                else
                {
                    var node = NRewardButton.Create(reward, screen);
                    node.Connect(NRewardButton.SignalName.RewardClaimed, Callable.From<NRewardButton>(n => screen.RewardCollectedFrom(n)));
                    node.Connect(NRewardButton.SignalName.RewardSkipped, Callable.From<NRewardButton>(n => screen.RewardSkippedFrom(n)));
                    node.Connect(Control.SignalName.FocusEntered, Callable.From(() => LastFocusedField?.SetValue(screen, node)));
                    option = node;
                }
                buttons.Add(option);
                container.AddChild(option);
            }
            catch (Exception ex) { fails.Add("button:" + (ex.InnerException ?? ex).GetType().Name); }
        }
        try
        {
            if (CompleteProp?.GetValue(screen) is true && buttons.Count > 0)
            {
                CompleteProp.SetValue(screen, false);
                (FadeField?.GetValue(screen) as Tween)?.Kill();
                if (WindowField?.GetValue(screen) is Control window) window.Modulate = Colors.White;
                container.FocusMode = Control.FocusModeEnum.All;
                NOverlayStack.Instance?.ShowBackstop();
                if (ProceedField?.GetValue(screen) is NProceedButton proceed)
                {
                    proceed.UpdateText(NProceedButton.SkipLoc);
                    proceed.SetPulseState(isPulsing: false);
                }
            }
            UpdateState?.Invoke(screen, null);
            TryEnableProceed?.Invoke(screen, null);
        }
        catch (Exception ex) { fails.Add("state:" + (ex.InnerException ?? ex).GetType().Name); }
        return fails;
    }

    private static readonly FieldInfo? PotionHolders = typeof(NPotionContainer).GetField("_holders", Inst);
    private static readonly MethodInfo? RelicAdd = typeof(MegaCrit.Sts2.Core.Nodes.Relics.NRelicInventory).GetMethod("Add", Inst);
    private static readonly MethodInfo? RelicRemove = typeof(MegaCrit.Sts2.Core.Nodes.Relics.NRelicInventory).GetMethod("Remove", Inst);

    /// <summary>
    /// The top bar after a write-back: gold, health, the deck's count, the potion belt and the relic bar set from the
    /// local player (each follows the player's events, which a write-back doesn't raise).
    /// </summary>
    public static List<string> RefreshTopBar()
    {
        var fails = new List<string>();
        if (NRun.Instance?.GlobalUi is not { } ui || ReplayController.Me is not { } me) { fails.Add("topbar:none"); return fails; }
        var bar = ui.TopBar;
        void Try(string what, Action a)
        {
            try { a(); }
            catch (Exception ex) { fails.Add(what + ":" + (ex.InnerException ?? ex).GetType().Name); }
        }
        Try("gold", () =>
        {
            // The game's top bar types are in a namespace spelled "MegaCrit.sts2": reached through the nodes.
            var t = bar.Gold.GetType();
            t.GetField("_currentGold", Inst)?.SetValue(bar.Gold, me.Gold);
            // A count-up still running from a reward taken before the write-back sets the label from what it has
            // left to count: nothing left.
            t.GetField("_additionalGold", Inst)?.SetValue(bar.Gold, 0);
            (t.GetField("_goldLabel", Inst)?.GetValue(bar.Gold) as MegaCrit.Sts2.addons.mega_text.MegaLabel)?.SetTextAutoSize($"{me.Gold}");
        });
        Try("hp", () => bar.Hp.GetType().GetMethod("UpdateHealth", Inst)?.Invoke(bar.Hp, new object[] { 0, 0 }));
        Try("deck", () => bar.Deck.GetType().GetMethod("OnPileContentsChanged", Inst)?.Invoke(bar.Deck, null));
        Try("potions", () => RefreshPotions(bar.PotionContainer, me));
        Try("relics", () => RefreshRelics(ui.RelicInventory, me));
        return fails;
    }

    private static void RefreshPotions(NPotionContainer container, Player me)
    {
        if (PotionHolders?.GetValue(container) is not List<NPotionHolder> holders) return;
        var slots = me.PotionSlots.ToList();
        for (int i = 0; i < holders.Count; i++)
        {
            var want = i < slots.Count ? slots[i] : null;
            var holder = holders[i];
            if (holder.Potion?.Model == want) continue;
            if (holder.Potion != null) holder.RemoveUsedPotion();
            if (want != null) holder.AddPotion(NPotion.Create(want));
        }
    }

    private static void RefreshRelics(MegaCrit.Sts2.Core.Nodes.Relics.NRelicInventory inventory, Player me)
    {
        var shown = inventory.RelicNodes.Select(n => n.Relic.Model).ToList();
        var have = me.Relics.ToList();
        foreach (var r in shown.Where(r => !have.Contains(r))) RelicRemove?.Invoke(inventory, new object[] { r });
        for (int i = 0; i < have.Count; i++)
            if (!shown.Contains(have[i])) RelicAdd?.Invoke(inventory, new object[] { have[i], true, i });
    }
}
