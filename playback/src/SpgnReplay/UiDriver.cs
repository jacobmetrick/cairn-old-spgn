using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using RewardType = Spgn.RewardType;
using MegaCrit.Sts2.Core.Entities.Models;

namespace SpgnReplay;

/// <summary>
/// Performs out-of-combat decisions by clicking the game's own buttons (<c>ForceClick</c>, as the game's AutoSlay
/// bot does) or, for the shop, through the merchant synchronizer. Every method waits for its screen first and
/// returns false with a divergence when the recorded option is not offered.
/// </summary>
internal static class UiDriver
{
    private static Node? RunNode => NRun.Instance;

    public static List<T> FindAll<T>(Node? start) where T : Node
    {
        var found = new List<T>();
        void Walk(Node n)
        {
            if (!GodotObject.IsInstanceValid(n)) return;
            if (n is T t) found.Add(t);
            foreach (var child in n.GetChildren()) Walk(child);
        }
        if (start != null) Walk(start);
        return found;
    }

    private static bool Usable(NClickableControl c) =>
        GodotObject.IsInstanceValid(c) && c.IsEnabled && c.IsVisibleInTree();

    // ---------------------------------------------------------------- map

    /// <summary>
    /// Leaves the current screen for the map the way a player would: proceed on the rewards screen, the event's
    /// proceed option, or the room's proceed button. Proceed clicks are not recorded on tapes.
    /// </summary>
    public static async Task AdvanceToMapAsync(ReplayController c)
    {
        c.SetWaiting("Leaving the room for the map");
        var deadline = Time.GetTicksMsec() + 15000;
        while (Time.GetTicksMsec() < deadline)
        {
            if (NMapScreen.Instance?.IsOpen == true) return;
            var top = NOverlayStack.Instance?.Peek();
            if (top is NRewardsScreen rewards)
            {
                var proceed = FindAll<NProceedButton>(rewards).FirstOrDefault(Usable);
                proceed?.ForceClick();
            }
            else if (top == null)
            {
                var proceedOption = FindAll<NEventOptionButton>(RunNode).FirstOrDefault(b => Usable(b) && b.Option.IsProceed && !b.Option.IsLocked);
                if (proceedOption != null) proceedOption.ForceClick();
                else FindAll<NProceedButton>(RunNode).FirstOrDefault(Usable)?.ForceClick();
            }
            await c.SleepAsync(0.4);
        }
        // The vote is enqueued anyway; the game accepts it without the map screen.
    }

    // ---------------------------------------------------------------- treasure

    public static async Task OpenTreasureChestAsync(ReplayController c)
    {
        var room = FindAll<NTreasureRoom>(RunNode).FirstOrDefault();
        if (room == null) return;
        if (RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics == null)
        {
            room.GetNodeOrNull<NClickableControl>("Chest")?.ForceClick();
            await c.WaitUntilAsync(() => RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics != null
                && FindAll<NTreasureRoomRelicHolder>(room).Any(h => h.IsVisibleInTree()), 5);
        }
    }

    // ---------------------------------------------------------------- events

    public static async Task<bool> ChooseEventOptionAsync(ReplayController c, ReplayStep step, AuxRecord aux)
    {
        string? key = aux.Data2Text?.Split('|')[0];
        c.SetWaiting($"Waiting for event option {key ?? aux.OptionIndex?.ToString()}");
        NEventOptionButton? target = null;
        var deadline = Time.GetTicksMsec() + 20000;
        while (Time.GetTicksMsec() < deadline)
        {
            var buttons = FindAll<NEventOptionButton>(RunNode).Where(b => GodotObject.IsInstanceValid(b) && b.IsVisibleInTree()).ToList();
            var usable = buttons.Where(b => b.IsEnabled && !b.Option.IsLocked).ToList();
            target = usable.FirstOrDefault(b => key != null && b.Option.TextKey == key)
                ?? usable.FirstOrDefault(b => key != null && b.Option.TextKey.EndsWith("." + key, StringComparison.Ordinal));
            if (target == null && usable.Count > 0 && aux.OptionIndex is { } idx && idx < buttons.Count && buttons[idx].IsEnabled)
            {
                target = buttons[idx];
                if (key != null)
                    c.Log.Line($"#{aux.Index}: no option with key {key}; using recorded index {idx} ({target.Option.TextKey}).");
            }
            if (target != null) break;
            // Ancient events (Neow) show dialogue before their options.
            foreach (var layout in FindAll<NAncientEventLayout>(RunNode))
            {
                var hitbox = layout.GetNodeOrNull<NClickableControl>("%DialogueHitbox");
                if (hitbox != null && Usable(hitbox)) hitbox.ForceClick();
            }
            await c.SleepAsync(0.3);
        }
        if (target == null)
        {
            var offered = FindAll<NEventOptionButton>(RunNode).Select(b => b.Option.TextKey);
            c.Diverge(step, $"event {aux.DataText}", $"option {key} is not offered (offered: {string.Join(", ", offered)})");
            return false;
        }
        c.Log.Line($"#{aux.Index} step {step.Number}: event option {target.Option.TextKey}");
        target.ForceClick();
        return true;
    }

    // ---------------------------------------------------------------- rest site

    public static async Task<bool> ChooseRestOptionAsync(ReplayController c, ReplayStep step, string optionId, bool quiet = false)
    {
        if (quiet && FindAll<NRestSiteRoom>(RunNode).Count == 0) return false;
        c.SetWaiting($"Waiting for rest site option {optionId}");
        NRestSiteButton? target = null;
        bool found = await c.WaitUntilAsync(() =>
            (target = FindAll<NRestSiteButton>(RunNode).FirstOrDefault(b => Usable(b) && b.Option.OptionId == optionId && b.Option.IsEnabled)) != null,
            quiet ? 3 : 15);
        if (!found)
        {
            if (!quiet)
            {
                var offered = FindAll<NRestSiteButton>(RunNode).Select(b => b.Option.OptionId);
                c.Diverge(step, "rest site", $"option {optionId} is not available (offered: {string.Join(", ", offered)})");
            }
            return false;
        }
        c.Log.Line($"#{step.Record.Index} step {step.Number}: rest option {optionId}");
        target!.ForceClick();
        return true;
    }

    // ---------------------------------------------------------------- rewards

    private static NRewardsScreen? RewardsScreen => FindAll<NRewardsScreen>(RunNode).FirstOrDefault(s => s.IsVisibleInTree());

    public static async Task<bool> ClaimRewardAsync(ReplayController c, ReplayStep step, RewardClaimRecord claim)
    {
        c.SetWaiting($"Waiting for the {claim.Type} reward");
        NRewardButton? target = null;
        bool found = await c.WaitUntilAsync(() =>
            (target = RewardsScreen is { } screen
                ? FindAll<NRewardButton>(screen).FirstOrDefault(b => Usable(b) && Matches(b.Reward, claim))
                : null) != null, 20);
        if (!found)
        {
            var offered = RewardsScreen is { } s ? FindAll<NRewardButton>(s).Select(b => DescribeReward(b.Reward)) : Array.Empty<string>();
            c.Diverge(step, "rewards", $"no {claim.Type} reward {claim.Model} on screen (offered: {string.Join(", ", offered)})");
            return false;
        }
        c.Log.Line($"#{claim.Index} step {step.Number}: claim {DescribeReward(target!.Reward)}");
        target!.ForceClick();
        return true;
    }

    private static bool Matches(Reward? reward, RewardClaimRecord claim) => claim.Type switch
    {
        RewardType.Gold => reward is GoldReward,
        RewardType.Potion => reward is PotionReward p && (claim.Model == null || p.Potion?.Id.ToString() == claim.Model),
        RewardType.Relic => reward is RelicReward r && (claim.Model == null || r.Relic?.Id.ToString() == claim.Model),
        RewardType.Card => reward is CardReward,
        RewardType.RemoveCard => reward?.GetType().Name.Contains("Remov") == true,
        RewardType.SpecialCard => reward?.GetType().Name.Contains("Special") == true,
        _ => false,
    };

    private static string DescribeReward(Reward? reward) => reward switch
    {
        PotionReward p => $"potion {p.Potion?.Id}",
        RelicReward r => $"relic {r.Relic?.Id}",
        null => "none",
        _ => reward.GetType().Name,
    };

    /// <summary>Clicks the first card reward on the rewards screen and waits for its screen to ask for a pick.</summary>
    public static async Task<bool> OpenCardRewardAsync(ReplayController c)
    {
        var screen = RewardsScreen;
        if (screen == null || NOverlayStack.Instance?.Peek() != screen) return false;
        var button = FindAll<NRewardButton>(screen).FirstOrDefault(b => Usable(b) && b.Reward is CardReward);
        if (button == null) return false;
        button.ForceClick();
        return await c.WaitUntilAsync(() => FindPendingCardReward() != null, 5);
    }

    private static readonly FieldInfo? CardRewardCompletion =
        typeof(NCardRewardSelectionScreen).GetField("_completionSource", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>The card reward screen on top of the overlays, when it is waiting for a pick.</summary>
    public static NCardRewardSelectionScreen? FindPendingCardReward()
    {
        if (NOverlayStack.Instance?.Peek() is not NCardRewardSelectionScreen screen || CardRewardCompletion == null) return null;
        return CardRewardCompletion.GetValue(screen) is TaskCompletionSource<int?> { Task.IsCompleted: false } ? screen : null;
    }

    /// <summary>
    /// Answers the card reward screen with the recorded index. <c>CardReward</c> records the screen's own result:
    /// a card index, an alternative at <c>cardCount + i</c>, or no index for skip.
    /// </summary>
    public static string? ResolveCardReward(NCardRewardSelectionScreen screen, NetPlayerChoiceResult recorded)
    {
        if (recorded.type != PlayerChoiceType.Index) return $"expected an index choice for the card reward, the tape has {recorded.type}";
        if (CardRewardCompletion?.GetValue(screen) is not TaskCompletionSource<int?> tcs) return "card reward screen is not waiting";
        var indexes = recorded.indexes ?? new List<int>();
        tcs.TrySetResult(indexes.Count == 0 ? null : indexes[0]);
        return null;
    }

    // ---------------------------------------------------------------- shop

    public static async Task<bool> BuyAsync(ReplayController c, ReplayStep step, ShopBuyRecord buy, bool quiet = false)
    {
        // Only a card removal asks for a choice, so only it is started early.
        if (quiet && buy.EntryKind != ShopEntryKind.CardRemoval) return false;
        c.SetWaiting($"Waiting for the shop ({buy.EntryKind} {buy.Model})");
        MerchantInventory? inventory = null;
        if (!await c.WaitUntilAsync(() => (inventory = TryInventory()) != null, quiet ? 2 : 15))
        {
            if (!quiet) c.Diverge(step, "shop", "the game is not in a shop");
            return false;
        }
        var entry = FindEntry(inventory!, buy);
        if (entry == null)
        {
            if (!quiet) c.Diverge(step, "shop", $"{buy.EntryKind} {buy.Model} is not for sale in slot {buy.Slot}");
            return false;
        }
        if (buy.Price is { } price && entry.Cost != price)
            c.Diverge(step, "shop", $"{buy.Model} costs {entry.Cost}, recorded {price}", pause: false);
        c.Log.Line($"#{buy.Index} step {step.Number}: buy {buy.EntryKind} {buy.Model}");
        _ = TaskHelper.RunSafely(RunManager.Instance.MerchantSynchronizer.PurchaseLocalEntry(entry));
        return true;
    }

    private static MerchantInventory? TryInventory()
    {
        try { return FindAll<NMerchantRoom>(RunNode).Count > 0 ? RunManager.Instance.MerchantSynchronizer.GetLocalInventory() : null; }
        catch { return null; }
    }

    private static MerchantEntry? FindEntry(MerchantInventory inv, ShopBuyRecord buy)
    {
        IReadOnlyList<MerchantEntry> list = buy.EntryKind switch
        {
            ShopEntryKind.CharacterCard => inv.CharacterCardEntries,
            ShopEntryKind.ColorlessCard => inv.ColorlessCardEntries,
            ShopEntryKind.Relic => inv.RelicEntries,
            ShopEntryKind.Potion => inv.PotionEntries,
            _ => inv.CardRemovalEntry is { } r ? new MerchantEntry[] { r } : Array.Empty<MerchantEntry>(),
        };
        if (buy.EntryKind == ShopEntryKind.CardRemoval) return list.FirstOrDefault(e => e.IsStocked);
        bool IsModel(MerchantEntry e) => buy.Model == null || ModelOf(e) == buy.Model;
        if (buy.Slot >= 0 && buy.Slot < list.Count && list[buy.Slot].IsStocked && IsModel(list[buy.Slot])) return list[buy.Slot];
        return list.FirstOrDefault(e => e.IsStocked && IsModel(e));
    }

    private static string? ModelOf(MerchantEntry e) => e switch
    {
        MerchantCardEntry card => card.CreationResult?.Card.Id.ToString(),
        MerchantRelicEntry relic => relic.Model?.Id.ToString(),
        MerchantPotionEntry potion => potion.Model?.Id.ToString(),
        _ => null,
    };
}
