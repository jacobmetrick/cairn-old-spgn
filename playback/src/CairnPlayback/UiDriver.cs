using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Rewards;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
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
using MegaCrit.Sts2.Core.Models;

namespace CairnPlayback;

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
            // Not GetChildren(): it allocates a Godot array per node, which nobody disposes, so every walk (several a
            // frame while the replay polls) left thousands of finalizable Godot objects for the finalizer thread. Two
            // long check runs crashed there (access violation in GodotObject.Dispose called from Finalize).
            int count = n.GetChildCount();
            for (int i = 0; i < count; i++) Walk(n.GetChild(i));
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
    /// <param name="done">Stops early when it holds, for example once the proceed click has cast this player's vote
    /// to move to the next act (in co-op the map opens only after every player has voted).</param>
    public static async Task AdvanceToMapAsync(ReplayController c, Func<bool>? done = null)
    {
        c.SetWaiting("Leaving the room for the map");
        // A Blitz run has no map screen: proceeding casts the vote for the next node itself
        // (RunManager.TryAdvanceToNextBlitzNode), so the recorded vote is all a replay sends (BHZSEBQ0SHYG waited 15 s
        // for a map after every room before 0.9.14).
        // It still waits for what the room is doing to finish: the last Blitz shop purchase can still be applying its
        // deck choice when the vote comes next (BHZSEBQ0SHYG and UKZK8EKNGQ67 floor 4: the vote moved on first and the
        // enchant was lost; BHZSEBQ0SHYG and J342LPTVTCR2 floor 7, a rest site's Smith upgrade; UKZK8EKNGQ67 floor 6, a
        // co-op chest relic's max HP). The old 15 s wait for the map had covered that. The room shows a usable proceed
        // once it is done; the replay waits for it without clicking it (that would cast a second vote).
        if (GameBuild.IsBlitz(RunManager.Instance.DebugOnlyGetState()))
        {
            bool Done() => RoomSettled() && (FindAll<NProceedButton>(RunNode).Any(Usable)
                || FindAll<NEventOptionButton>(RunNode).Any(b => Usable(b) && b.Option.IsProceed && !b.Option.IsLocked));
            if (!await c.WaitUntilAsync(Done, c.Seeking ? 3 : 15))
                c.Log.Line($"Leaving the room: not done after the wait (settled {RoomSettled()}; usable proceed buttons {FindAll<NProceedButton>(RunNode).Count(Usable)}); voting anyway.");
            return;
        }
        // The vote is accepted without the map, so a fast-forward waits 3 s for it at most.
        ulong wait = c.Seeking ? 3000UL : 15000UL;
        ulong start = Time.GetTicksMsec();
        var deadline = start + wait;
        bool proceeded = false;
        while (Time.GetTicksMsec() < deadline)
        {
            if (NMapScreen.Instance?.IsOpen == true) return;
            if (done?.Invoke() == true) return;
            // A mod's selection screen waits for a pick: the map will not come, and the caller must not move on past it.
            if (ScreenAnswer.FindWaiting() != null) return;
            var top = NOverlayStack.Instance?.Peek();
            if (top is NRewardsScreen rewards)
            {
                var proceed = FindAll<NProceedButton>(rewards).FirstOrDefault(Usable);
                proceed?.ForceClick();
            }
            else if (top is NCrystalSphereScreen sphere)
            {
                // The sphere's proceed button is enabled once every divination is used.
                var proceed = sphere.GetNodeOrNull<NProceedButton>("%ProceedButton");
                if (proceed != null && Usable(proceed)) proceed.ForceClick();
            }
            else if (top == null)
            {
                var proceedOption = FindAll<NEventOptionButton>(RunNode).FirstOrDefault(b => Usable(b) && b.Option.IsProceed && !b.Option.IsLocked);
                var button = FindAll<NProceedButton>(RunNode).FirstOrDefault(Usable);
                if (proceedOption != null) proceedOption.ForceClick();
                else if (button != null) button.ForceClick();
                else if (!proceeded && Time.GetTicksMsec() - start > 1000 && FindAll<NMerchantRoom>(RunNode).Count > 0 && RoomSettled())
                {
                    // A merchant room whose proceed button stays disabled after the purchases (9LJM56441HVB): do what
                    // its proceed button does, open the map. Only there: elsewhere the button comes once the room is
                    // done (a co-op treasure room's after the relic is picked, 743C77T9VBXN floor 9).
                    proceeded = true;
                    c.Log.Line($"Leaving the room: no usable proceed (screen {MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext.ActiveScreenContext.Instance.GetCurrentScreen()?.GetType().Name ?? "none"}), opening the map.");
                    GameBuild.OpenMap();
                }
            }
            await c.SleepAsync(0.4);
        }
        // The vote is enqueued anyway; the game accepts it without the map screen.
        var map = NMapScreen.Instance;
        c.Log.Line($"Leaving the room: no map screen after {wait / 1000} s (map {(map == null ? "none" : $"open {map.IsOpen}, visible {map.IsVisibleInTree()}, traveling {map.IsTraveling}")}; " +
            $"top overlay {NOverlayStack.Instance?.Peek()?.GetType().Name ?? "none"}; usable proceed buttons {FindAll<NProceedButton>(RunNode).Count(Usable)}; " +
            $"room {RunManager.Instance.DebugOnlyGetState()?.CurrentRoom?.GetType().Name}).");
    }

    // ---------------------------------------------------------------- treasure

    public static async Task OpenTreasureChestAsync(ReplayController c)
    {
        var room = FindAll<NTreasureRoom>(RunNode).FirstOrDefault();
        if (room == null) return;
        // Open the chest unless this player's relic collection is already showing. The relics on offer are no sign:
        // in co-op the game picks them at room entry, before anyone opens the chest, and each player opens their own
        // chest (that gives them the chest's gold and shows the relics the awards animate; GF3JAA623YPV floor 9).
        // The chest disables itself once opened (NTreasureRoom.OnChestButtonReleased), so it is never opened twice.
        bool collectionShown = FindAll<NTreasureRoomRelicHolder>(room).Any(h => h.IsVisibleInTree());
        var chest = room.GetNodeOrNull<NClickableControl>("%Chest") ?? room.GetNodeOrNull<NClickableControl>("Chest");
        if (!collectionShown && chest is { IsEnabled: true })
        {
            chest.ForceClick();
            await c.WaitUntilAsync(() => RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics != null
                && FindAll<NTreasureRoomRelicHolder>(room).Any(h => h.IsVisibleInTree()), 5);
        }
    }

    // ---------------------------------------------------------------- events

    public static Task<bool> ChooseEventOptionAsync(ReplayController c, ReplayStep step, AuxRecord aux) =>
        ChooseEventOptionAsync(c, step, aux.Data2Text?.Split('|')[0], aux.OptionIndex, aux.DataText);

    /// <summary>Clicks the event option with this text key, or the one at the recorded index when no key matches.</summary>
    public static async Task<bool> ChooseEventOptionAsync(ReplayController c, ReplayStep step, string? key, int? optionIndex, string? eventName)
    {
        c.SetWaiting($"Waiting for event option {key ?? optionIndex?.ToString()}");
        NEventOptionButton? target = null;
        var deadline = Time.GetTicksMsec() + 20000;
        while (Time.GetTicksMsec() < deadline)
        {
            var buttons = FindAll<NEventOptionButton>(RunNode).Where(b => GodotObject.IsInstanceValid(b) && b.IsVisibleInTree()).ToList();
            var usable = buttons.Where(b => b.IsEnabled && !b.Option.IsLocked).ToList();
            bool HasKey(NEventOptionButton b) => key != null && (b.Option.TextKey == key || b.Option.TextKey.EndsWith("." + key, StringComparison.Ordinal));
            // Several options can share a key: The Future of Potions offers one "POTION" option per potion held
            // (29DK4U7SKR7L traded the wrong potion by taking the first). The recorded index tells them apart.
            if (optionIndex is { } at && at < buttons.Count && usable.Contains(buttons[at]) && HasKey(buttons[at])
                && usable.Count(HasKey) > 1)
                target = buttons[at];
            target ??= usable.FirstOrDefault(b => key != null && b.Option.TextKey == key)
                ?? usable.FirstOrDefault(b => key != null && b.Option.TextKey.EndsWith("." + key, StringComparison.Ordinal));
            if (target == null && usable.Count > 0 && optionIndex is { } idx && idx < buttons.Count && buttons[idx].IsEnabled)
            {
                target = buttons[idx];
                if (key != null)
                    c.Log.Line($"#{step.Record.Index}: no option with key {key}; using recorded index {idx} ({target.Option.TextKey}).");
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
            c.Diverge(step, $"event {eventName}", $"option {key} is not offered (offered: {string.Join(", ", offered)})");
            return false;
        }
        c.Log.Line($"#{step.Record.Index} step {step.Number}: event option {target.Option.TextKey}");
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

    public static bool IsRewardsScreenUp => RewardsScreen != null;

    public static bool IsInRestSite => FindAll<NRestSiteRoom>(RunNode).Count > 0;

    /// <summary>True in a shop, the Fake Merchant event's included.</summary>
    public static bool IsInShop => TryInventory() != null;

    public static Task<bool> ClaimRewardAsync(ReplayController c, ReplayStep step, RewardClaimRecord claim) =>
        ClaimRewardAsync(c, step, claim.Type, claim.Model);

    /// <summary>Clicks the reward of this type (and model, when given) on the rewards screen.</summary>
    public static async Task<bool> ClaimRewardAsync(ReplayController c, ReplayStep step, RewardType type, string? model)
    {
        c.SetWaiting($"Waiting for the {type} reward");
        NRewardButton? target = null;
        bool found = await c.WaitUntilAsync(() =>
            (target = RewardsScreen is { } screen
                ? FindAll<NRewardButton>(screen).Where(b => Usable(b) && Matches(b.Reward, type, model))
                    // Of several card rewards, the one offering the card the tape says was taken (see OpenCardRewardAsync).
                    .OrderBy(b => b.Reward is CardReward cr && model != null && cr.Cards.Any(card => card.Id.ToString() == model) ? 0 : 1)
                    .FirstOrDefault()
                : null) != null, 20);
        if (!found)
        {
            var offered = RewardsScreen is { } s ? FindAll<NRewardButton>(s).Select(b => DescribeReward(b.Reward)) : Array.Empty<string>();
            c.Diverge(step, "rewards", $"no {type} reward {model} on screen (offered: {string.Join(", ", offered)})");
            return false;
        }
        c.Log.Line($"#{step.Record.Index} step {step.Number}: claim {DescribeReward(target!.Reward)}");
        target!.ForceClick();
        return true;
    }

    internal static bool Matches(Reward? reward, RewardType type, string? model) => type switch
    {
        RewardType.Gold => reward is GoldReward,
        RewardType.Potion => reward is PotionReward p && (model == null || p.Potion?.Id.ToString() == model),
        RewardType.Relic => reward is RelicReward r && (model == null || r.Relic?.Id.ToString() == model),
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

    /// <summary>
    /// Clicks a card reward on the rewards screen and waits for its screen to ask for a pick: the one that offers
    /// <paramref name="model"/> (the card the tape says was taken from it) when given and offered, otherwise the first.
    /// A screen can hold several card rewards (a Blitz card-rewards entry offers two), and the order they are taken in
    /// is the order their cards enter the deck; taking them in screen order changed the next fight's draw
    /// (UKZK8EKNGQ67, floor 4).
    /// </summary>
    public static async Task<bool> OpenCardRewardAsync(ReplayController c, string? model = null)
    {
        var screen = RewardsScreen;
        if (screen == null || NOverlayStack.Instance?.Peek() != screen) return false;
        var buttons = FindAll<NRewardButton>(screen).Where(b => Usable(b) && b.Reward is CardReward).ToList();
        var button = (model == null ? null : buttons.FirstOrDefault(b => ((CardReward)b.Reward!).Cards.Any(card => card.Id.ToString() == model)))
            ?? buttons.FirstOrDefault();
        if (button == null) return false;
        button.ForceClick();
        return await c.WaitUntilAsync(() => FindPendingCardReward() != null, 5);
    }

    /// <summary>
    /// The card rewards on the rewards screen, when it is on top: what each offers (for <see cref="CardRewardPlan"/>)
    /// and the button that opens it. Empty otherwise.
    /// </summary>
    public static List<(NRewardButton Button, CardRewardOffer Offer)> CardRewardOffers()
    {
        var result = new List<(NRewardButton, CardRewardOffer)>();
        var screen = RewardsScreen;
        if (screen == null || NOverlayStack.Instance?.Peek() != screen) return result;
        foreach (var b in FindAll<NRewardButton>(screen))
        {
            if (!Usable(b) || b.Reward is not CardReward cr) continue;
            var alternatives = CardRewardAlternative.Generate(cr).Select(a => a.AfterSelected switch
            {
                PostAlternateCardRewardAction.EndSelectionAndDoNotCompleteReward => CardRewardAltKind.Close,
                PostAlternateCardRewardAction.EndSelectionAndCompleteReward => CardRewardAltKind.Complete,
                _ => CardRewardAltKind.Stay,
            }).ToList();
            result.Add((b, new CardRewardOffer(cr.Cards.Select(card => card.Id.ToString()).ToList(), alternatives)));
        }
        return result;
    }

    /// <summary>Clicks this card reward's button and waits for its screen to ask for a pick.</summary>
    public static async Task<bool> OpenCardRewardAsync(ReplayController c, NRewardButton button)
    {
        if (!Usable(button)) return false;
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

    // ---------------------------------------------------------------- relic choice

    private static readonly FieldInfo? RelicCompletion =
        typeof(NChooseARelicSelection).GetField("_completionSource", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? RelicOptions =
        typeof(NChooseARelicSelection).GetField("_relics", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? RelicScreenComplete =
        typeof(NChooseARelicSelection).GetField("_screenComplete", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? RelicSelected =
        typeof(NChooseARelicSelection).GetField("_relicSelected", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The relic choice screen on top of the overlays, while it has no result. The game's
    /// <c>RelicSelectCmd.FromChooseARelicScreen</c> and mods such as Ultimate Custom Run's Headstart both use it,
    /// and both record the pick as an index choice into the offered relics.
    /// </summary>
    public static NChooseARelicSelection? FindPendingRelicSelection()
    {
        if (NOverlayStack.Instance?.Peek() is not NChooseARelicSelection screen || RelicCompletion == null) return null;
        return RelicCompletion.GetValue(screen) is TaskCompletionSource<IEnumerable<RelicModel>> { Task.IsCompleted: false } ? screen : null;
    }

    /// <summary>
    /// Answers the relic screen with the recorded indexes, setting the same flags its own pick and skip handlers set.
    /// No index, or a negative one (<c>IndexOf</c> of no relic), is a skip.
    /// </summary>
    public static string? ResolveRelicSelection(NChooseARelicSelection screen, NetPlayerChoiceResult recorded)
    {
        if (recorded.type != PlayerChoiceType.Index) return $"expected an index choice for the relic screen, the tape has {recorded.type}";
        if (RelicCompletion?.GetValue(screen) is not TaskCompletionSource<IEnumerable<RelicModel>> tcs) return "relic screen is not waiting";
        var relics = RelicOptions?.GetValue(screen) as IReadOnlyList<RelicModel> ?? Array.Empty<RelicModel>();
        var indexes = (recorded.indexes ?? new List<int>()).Where(i => i >= 0).ToList();
        var bad = indexes.Where(i => i >= relics.Count).ToList();
        if (bad.Count > 0)
            return $"recorded relic index {string.Join(",", bad)} but the screen offers {relics.Count} relics ({string.Join(", ", relics.Select(r => r.Id))})";
        RelicScreenComplete?.SetValue(screen, true);
        if (indexes.Count > 0) RelicSelected?.SetValue(screen, true);
        tcs.TrySetResult(indexes.Select(i => relics[i]).ToArray());
        return null;
    }

    // ---------------------------------------------------------------- bundle choice (Scroll Boxes)

    private static readonly FieldInfo? BundleCompletion =
        typeof(NChooseABundleSelectionScreen).GetField("_completionSource", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? BundleOptions =
        typeof(NChooseABundleSelectionScreen).GetField("_bundles", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The choose-a-bundle screen (<c>CardSelectCmd.FromChooseABundleScreen</c>, Neow's Scroll Boxes) when it waits for
    /// the local player. The game shows it directly, without asking the card selector stack.
    /// </summary>
    public static NChooseABundleSelectionScreen? FindPendingBundleSelection()
    {
        if (NOverlayStack.Instance?.Peek() is not NChooseABundleSelectionScreen screen || BundleCompletion == null) return null;
        return BundleCompletion.GetValue(screen) is TaskCompletionSource<IEnumerable<IReadOnlyList<CardModel>>> { Task.IsCompleted: false } ? screen : null;
    }

    /// <summary>
    /// Answers the bundle screen with the recorded index, as its confirm button does (without the cards' fly-to-deck
    /// effect). The game records the choice as the bundle's index; no index or a negative one is a skip.
    /// </summary>
    public static string? ResolveBundleSelection(NChooseABundleSelectionScreen screen, NetPlayerChoiceResult recorded)
    {
        if (recorded.type != PlayerChoiceType.Index) return $"expected an index choice for the bundle screen, the tape has {recorded.type}";
        if (BundleCompletion?.GetValue(screen) is not TaskCompletionSource<IEnumerable<IReadOnlyList<CardModel>>> tcs) return "bundle screen is not waiting";
        var bundles = BundleOptions?.GetValue(screen) as IReadOnlyList<IReadOnlyList<CardModel>> ?? Array.Empty<IReadOnlyList<CardModel>>();
        int index = recorded.indexes is { Count: > 0 } list ? list[0] : -1;
        if (index >= bundles.Count) return $"recorded bundle {index} but the screen offers {bundles.Count}";
        tcs.TrySetResult(index < 0 ? Array.Empty<IReadOnlyList<CardModel>>() : new[] { bundles[index] });
        return null;
    }

    // ---------------------------------------------------------------- crystal sphere

    private static readonly FieldInfo? SphereEntity =
        typeof(NCrystalSphereScreen).GetField("_entity", BindingFlags.Instance | BindingFlags.NonPublic);

    private static NCrystalSphereScreen? SphereScreen =>
        FindAll<NCrystalSphereScreen>(RunNode).FirstOrDefault(s => s.IsVisibleInTree());

    private static CrystalSphereMinigame? Minigame(NCrystalSphereScreen? screen) =>
        screen == null ? null : SphereEntity?.GetValue(screen) as CrystalSphereMinigame;

    /// <summary>
    /// The board in the recording's notation: <c>Type[detail]@x,y+WxH</c> per item, joined by <c>;</c>; detail is
    /// the card or potion rarity, or <c>big</c>/<c>small</c> for gold. Same notation as Spirebird and Cairn Recorder.
    /// </summary>
    public static string FormatBoard(CrystalSphereMinigame game) => string.Join(";", game.Items.Select(item =>
    {
        var s = item.ToSerializable();
        string detail = s.type switch
        {
            CrystalSphereItemType.CardReward => $"[{s.cardRarity}]",
            CrystalSphereItemType.Potion => $"[{s.potionRarity}]",
            CrystalSphereItemType.Gold => s.isBigGold ? "[big]" : "[small]",
            _ => "",
        };
        return $"{s.type}{detail}@{item.Position.X},{item.Position.Y}+{item.Size.X}x{item.Size.Y}";
    }));

    /// <summary>Waits for the Crystal Sphere screen and compares its generated board with the recorded one.</summary>
    public static async Task<bool> CheckCrystalSphereBoardAsync(ReplayController c, ReplayStep step, AuxRecord board)
    {
        c.SetWaiting("Waiting for the Crystal Sphere board");
        CrystalSphereMinigame? game = null;
        if (!await c.WaitUntilAsync(() => (game = Minigame(SphereScreen)) != null, 20))
        {
            c.Diverge(step, "Crystal Sphere", "the Crystal Sphere screen did not open");
            return false;
        }
        string actual = FormatBoard(game!);
        string recorded = board.DataText ?? "";
        var want = recorded.Split(';', StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var got = actual.Split(';', StringSplitOptions.RemoveEmptyEntries).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (!want.SequenceEqual(got))
        {
            var missing = want.Except(got).ToList();
            var extra = got.Except(want).ToList();
            c.Diverge(step, "Crystal Sphere board",
                $"board differs: missing [{string.Join("; ", missing)}], new [{string.Join("; ", extra)}]", pause: false);
        }
        if (board.OptionIndex is { } divinations && game!.DivinationCount != divinations)
            c.Diverge(step, "Crystal Sphere", $"{game.DivinationCount} divinations, recorded {divinations}", pause: false);
        return true;
    }

    /// <summary>Selects the recorded tool (Big or Small) and clicks the recorded cell.</summary>
    public static async Task<bool> CrystalSphereClickAsync(ReplayController c, ReplayStep step, AuxRecord click)
    {
        string? where = click.DataText;
        var parts = where?.Split(',');
        if (parts is not { Length: 2 } || !int.TryParse(parts[0], out int x) || !int.TryParse(parts[1], out int y))
        {
            c.Diverge(step, "Crystal Sphere", $"cannot read the recorded cell \"{where}\"");
            return false;
        }
        c.SetWaiting($"Waiting to divine cell {x},{y}");
        NCrystalSphereScreen? screen = null;
        CrystalSphereMinigame? game = null;
        if (!await c.WaitUntilAsync(() => (game = Minigame(screen = SphereScreen)) != null && game.DivinationCount > 0, 20))
        {
            c.Diverge(step, "Crystal Sphere", "no Crystal Sphere divination is available");
            return false;
        }
        if (Enum.TryParse<CrystalSphereMinigame.CrystalSphereToolType>(click.Data2Text, out var tool) && game!.CrystalSphereTool != tool)
        {
            // The screen's own buttons set the tool and their highlight together.
            string button = tool == CrystalSphereMinigame.CrystalSphereToolType.Big ? "%BigDivinationButton" : "%SmallDivinationButton";
            screen!.GetNodeOrNull<NClickableControl>(button)?.ForceClick();
            if (!await c.WaitUntilAsync(() => game.CrystalSphereTool == tool, 2))
            {
                c.Diverge(step, "Crystal Sphere", $"could not switch to the {tool} divination");
                return false;
            }
        }
        var cell = FindAll<NCrystalSphereCell>(screen).FirstOrDefault(n => n.Entity.X == x && n.Entity.Y == y);
        if (cell == null)
        {
            c.Diverge(step, "Crystal Sphere", $"cell {x},{y} is not on the board ({game!.GridSize.X}x{game.GridSize.Y})");
            return false;
        }
        int before = game!.DivinationCount;
        c.Log.Line($"#{click.Index} step {step.Number}: Crystal Sphere {game.CrystalSphereTool} divination at {x},{y}");
        cell.ForceClick();
        if (!await c.WaitUntilAsync(() => game.DivinationCount < before, 5))
        {
            c.Diverge(step, "Crystal Sphere", $"clicking cell {x},{y} used no divination");
            return false;
        }
        if (click.OptionIndex is { } left && game.DivinationCount != left)
            c.Diverge(step, "Crystal Sphere", $"{game.DivinationCount} divinations left, recorded {left}", pause: false);
        return true;
    }

    // ---------------------------------------------------------------- shop

    /// <summary>
    /// Opens the shop's card removal service, as its button does, for a removal the recording opened and cancelled
    /// (the empty deck choice that follows cancels it). False when not in a shop or the service is used up.
    /// </summary>
    public static async Task<bool> OpenCardRemovalAsync(ReplayController c, ReplayStep step)
    {
        if (TryInventory()?.CardRemovalEntry is not { IsStocked: true } removal) return false;
        if (!await WaitForPurchaseSlotAsync(c, step)) return false;
        _ = TaskHelper.RunSafely(GameBuild.PurchaseLocal(removal));
        return true;
    }

    public static async Task<bool> BuyAsync(ReplayController c, ReplayStep step, ShopBuyRecord buy, bool quiet = false)
    {
        // A card removal asks for a choice, and so does a relic whose pickup picks cards (Gnarled Hammer, Punch Dagger:
        // 29NTCMDF6R1Q and 2Q8ER2S6B9XM write the deck choice before the purchase), so only those are started early.
        if (quiet && buy.EntryKind is not (ShopEntryKind.CardRemoval or ShopEntryKind.Relic)) return false;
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
        if (!await WaitForPurchaseSlotAsync(c, step)) return false;
        c.Log.Line($"#{buy.Index} step {step.Number}: buy {buy.EntryKind} {buy.Model}");
        _ = TaskHelper.RunSafely(GameBuild.PurchaseLocal(entry));
        return true;
    }

    /// <summary>
    /// A purchase the game makes by itself (Lord's Parasol buys the whole shop on entering it): waits until the
    /// recorded entry is out of stock. If it stays stocked, the game did not buy it; the replay pauses for a hand
    /// purchase.
    /// </summary>
    public static async Task<bool> WaitForAutomaticPurchaseAsync(ReplayController c, ReplayStep step, ShopBuyRecord buy)
    {
        c.SetWaiting($"Waiting for Lord's Parasol to buy {buy.EntryKind} {buy.Model}");
        MerchantInventory? inventory = null;
        if (!await c.WaitUntilAsync(() => (inventory = TryInventory()) != null, 15))
        {
            c.Diverge(step, "shop", "the game is not in a shop");
            return false;
        }
        var entry = RecordedSlot(inventory!, buy);
        if (entry == null)
        {
            c.Diverge(step, "shop", $"no {buy.EntryKind} in slot {buy.Slot}", pause: false);
            return true;
        }
        if (!await c.WaitUntilAsync(() => !entry.IsStocked, 20))
        {
            c.Diverge(step, "shop", $"{buy.EntryKind} {ModelOf(entry) ?? buy.Model} was not bought by itself (recorded for 0 gold, as Lord's Parasol buys); buy it by hand and press Skip");
            return false;
        }
        if (buy.Model is { Length: > 0 } model && ModelOf(entry) is { } actual && actual != model)
            c.Diverge(step, "shop", $"slot {buy.Slot} held {actual}, recorded {model}", pause: false);
        c.Log.Line($"#{buy.Index} step {step.Number}: bought by itself: {buy.EntryKind} {ModelOf(entry) ?? buy.Model}");
        return true;
    }

    private static MerchantEntry? RecordedSlot(MerchantInventory inv, ShopBuyRecord buy)
    {
#if STS2_0113_OR_LATER // MerchantEntry.Id is new in v0.114; v0.111 matches by slot below
        if (buy.EntryId is { } id && inv.AllEntries.FirstOrDefault(e => e.Id == id) is { } byId) return byId;
#endif
        IReadOnlyList<MerchantEntry> list = buy.EntryKind switch
        {
            ShopEntryKind.CharacterCard => inv.CharacterCardEntries,
            ShopEntryKind.ColorlessCard => inv.ColorlessCardEntries,
            ShopEntryKind.Relic => inv.RelicEntries,
            ShopEntryKind.Potion => inv.PotionEntries,
            _ => inv.CardRemovalEntry is { } r ? new MerchantEntry[] { r } : Array.Empty<MerchantEntry>(),
        };
        int slot = buy.EntryKind == ShopEntryKind.CardRemoval ? 0 : buy.Slot;
        return slot >= 0 && slot < list.Count ? list[slot] : null;
    }

    /// <summary>
    /// Buys the first available Blitz merchant entry of the recorded type (for example
    /// <c>BlitzMerchantColorlessCardRewardEntry</c>). The card reward, relic claims or deck selection it opens are
    /// the records that follow.
    /// </summary>
    public static async Task<bool> BuyBlitzAsync(ReplayController c, ReplayStep step, string entryType)
    {
        c.SetWaiting($"Waiting for the Blitz merchant ({entryType})");
        MerchantInventory? inventory = null;
        if (!await c.WaitUntilAsync(() => GameBuild.IsBlitzShop(inventory = TryInventory()), 15))
        {
            c.Diverge(step, "shop", inventory == null ? "the game is not in a shop" : "the shop is not a Blitz merchant");
            return false;
        }
        if (!await c.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10)) { c.Diverge(step, "shop", "the game stayed busy"); return false; }
        var entry = GameBuild.BlitzEntries(inventory!).FirstOrDefault(e => e.IsStocked && e.GetType().Name == entryType);
        if (entry == null)
        {
            c.Diverge(step, "shop", $"no available {entryType} (offered: {string.Join(", ", GameBuild.BlitzEntries(inventory!).Select(e => e.GetType().Name + (e.IsStocked ? "" : " (used)")))})");
            return false;
        }
        if (!await WaitForPurchaseSlotAsync(c, step)) return false;
        c.Log.Line($"#{step.Record.Index} step {step.Number}: Blitz merchant {entryType}");
        _ = TaskHelper.RunSafely(GameBuild.PurchaseLocal(entry));
        return true;
    }

    /// <summary>
    /// Buys the one stocked shop entry with this price (and model, when the journal names one). Spire Codex v8
    /// records only the price paid, so a price shared by several stocked entries (every Blitz entry costs 0) pauses
    /// the replay for a hand purchase.
    /// </summary>
    public static async Task<bool> BuyByPriceAsync(ReplayController c, ReplayStep step, int? price, string? model)
    {
        c.SetWaiting($"Waiting for the shop (purchase for {price} gold)");
        MerchantInventory? inventory = null;
        if (!await c.WaitUntilAsync(() => (inventory = TryInventory()) != null, 15))
        {
            c.Diverge(step, "shop", "the game is not in a shop");
            return false;
        }
        if (!await c.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10)) { c.Diverge(step, "shop", "the game stayed busy"); return false; }
        var stocked = inventory!.AllEntries.Where(e => e.IsStocked).ToList();
        var matches = stocked.Where(e => price != null && e.Cost == price && (model == null || ModelOf(e) == model)).ToList();
        if (matches.Count != 1)
        {
            string offered = string.Join(", ", stocked.Select(e => $"{ModelOf(e) ?? e.GetType().Name} {e.Cost}"));
            c.Diverge(step, "shop", matches.Count == 0
                ? $"nothing stocked costs {price} (stocked: {offered}); buy it by hand and press Skip"
                : $"{matches.Count} stocked entries cost {price}, and the journal does not say which was bought; buy it by hand and press Skip");
            return false;
        }
        var entry = matches[0];
        if (!await WaitForPurchaseSlotAsync(c, step)) return false;
        c.Log.Line($"#{step.Record.Index} step {step.Number}: buy {ModelOf(entry) ?? entry.GetType().Name} for {entry.Cost} (matched by price)");
        _ = TaskHelper.RunSafely(GameBuild.PurchaseLocal(entry));
        return true;
    }

    /// <summary>
    /// Buys the shop entry a Spire Codex v9 buy row names. The game numbers entries in <c>AllEntries</c> order
    /// (<see cref="MerchantInventory.Setup"/>), so <paramref name="entryId"/> is tried first, then the slot within
    /// the entry's kind, then the first stocked entry of the same class and model. Each candidate must have the
    /// recorded class and model and be in stock.
    /// </summary>
    public static async Task<bool> BuyEntryAsync(ReplayController c, ReplayStep step, string? kind, uint? entryId,
        string? entryClass, int? slot, string? model, int? price)
    {
        string what = $"{kind} {model ?? entryClass}".Trim() + (slot is { } s ? $" slot {s}" : "");
        c.SetWaiting($"Waiting for the shop ({what})");
        MerchantInventory? inventory = null;
        if (!await c.WaitUntilAsync(() => (inventory = TryInventory()) != null, 15))
        {
            c.Diverge(step, "shop", "the game is not in a shop");
            return false;
        }
        if (!await c.WaitUntilAsync(() => !RunManager.Instance.ActionExecutor.IsRunning, 10)) { c.Diverge(step, "shop", "the game stayed busy"); return false; }
        var inv = inventory!;
        bool Fits(MerchantEntry e) => e.IsStocked
            && (entryClass == null || e.GetType().Name == entryClass)
            && (model == null || ModelOf(e) == model);
        IReadOnlyList<MerchantEntry> ofKind = kind switch
        {
            "card" => inv.CardEntries.ToList(),
            "relic" => inv.RelicEntries,
            "potion" => inv.PotionEntries,
            "blitz" => GameBuild.BlitzEntries(inv),
            "removal_service" => inv.CardRemovalEntry is { } r ? new MerchantEntry[] { r } : Array.Empty<MerchantEntry>(),
            _ => inv.AllEntries.ToList(),
        };
        string how = "by entry id";
        var entry = entryId is { } id ? inv.AllEntries.FirstOrDefault(e => GameBuild.EntryId(e) == id && Fits(e)) : null;
        if (entry == null && slot is { } sl && sl >= 0 && sl < ofKind.Count && Fits(ofKind[sl])) { entry = ofKind[sl]; how = "by slot"; }
        if (entry == null && (model != null || entryClass != null)) { entry = ofKind.FirstOrDefault(Fits); how = "by model"; }
        if (entry == null)
        {
            string offered = string.Join(", ", inv.AllEntries.Where(e => e.IsStocked).Select(e => $"{GameBuild.EntryId(e)}:{ModelOf(e) ?? e.GetType().Name} {e.Cost}"));
            c.Diverge(step, "shop", $"{what} (entry {entryId}) is not for sale (stocked: {offered}); buy it by hand and press Skip");
            return false;
        }
        if (how != "by entry id")
            c.Diverge(step, "shop", $"entry {entryId} is not {what}; buying entry {GameBuild.EntryId(entry)} {how}", pause: false);
        if (price is { } p && entry.Cost != p)
            c.Diverge(step, "shop", $"{ModelOf(entry) ?? entry.GetType().Name} costs {entry.Cost}, recorded {p}", pause: false);
        if (!await WaitForPurchaseSlotAsync(c, step)) return false;
        c.Log.Line($"#{step.Record.Index} step {step.Number}: buy entry {GameBuild.EntryId(entry)} {ModelOf(entry) ?? entry.GetType().Name} for {entry.Cost} ({how})");
        _ = TaskHelper.RunSafely(GameBuild.PurchaseLocal(entry));
        return true;
    }


    /// <summary>
    /// Waits until the shop has finished the previous purchase. The game refuses a purchase while another is in flight
    /// (<c>MerchantInventory.TryBeginPurchase</c>), and a purchase stays in flight until what it opened is done: a deck
    /// selection, a card transform, the rewards a Blitz card-rewards entry offers. A fast-forward otherwise bought the
    /// next entry while the last was still running and the game dropped it (UKZK8EKNGQ67, floor 4).
    /// </summary>
    private static async Task<bool> WaitForPurchaseSlotAsync(ReplayController c, ReplayStep step)
    {
        bool Busy() => TryInventory() is { } inv && GameBuild.PurchaseInFlight(inv);
        if (!Busy()) return true;
        if (await c.WaitUntilAsync(() => !Busy(), 3)) return true;
        // The previous purchase's rewards screen is still open: every claim and choice of that purchase comes before
        // this one in the script, so what is left on it was skipped, and the player left it with its own button (the
        // purchase ends when the screen closes). 1A8YABBLN28H #444: a skipped card reward, then the next purchase.
        if (NOverlayStack.Instance?.Peek() is NRewardsScreen rewards && FindPendingCardReward() == null
            && FindAll<NProceedButton>(rewards).FirstOrDefault(Usable) is { } proceed)
        {
            c.Log.Line($"#{step.Record.Index} step {step.Number}: left the previous purchase's rewards screen (the rest was skipped)");
            proceed.ForceClick();
        }
        if (await c.WaitUntilAsync(() => !Busy(), 27)) return true;
        c.Diverge(step, "shop", "the previous purchase never finished");
        return false;
    }

    /// <summary>No shop purchase of the local player in flight and no game action running.</summary>
    private static bool RoomSettled() =>
        !(TryInventory() is { } inv && GameBuild.PurchaseInFlight(inv)) && !RunManager.Instance.ActionExecutor.IsRunning;

    private static MerchantInventory? TryInventory()
    {
        // A merchant room, or the Fake Merchant event (18E0P229R2SD floor 42), whose shop is in an event room.
        try { return FindAll<NMerchantRoom>(RunNode).Count > 0 ? GameBuild.LocalInventory() : GameBuild.FakeMerchantInventory(); }
        catch { return null; }
    }

    internal static MerchantEntry? FindEntry(MerchantInventory inv, ShopBuyRecord buy)
    {
        // A tape translated from a Spire Codex journal names the entry, which also tells a colorless card from a character card.
#if STS2_0113_OR_LATER // MerchantEntry.Id is new in v0.114; v0.111 matches by slot below
        if (buy.EntryId is { } id && inv.AllEntries.FirstOrDefault(e => e.Id == id && e.IsStocked && (buy.Model == null || ModelOf(e) == buy.Model)) is { } byId)
            return byId;
#endif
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
