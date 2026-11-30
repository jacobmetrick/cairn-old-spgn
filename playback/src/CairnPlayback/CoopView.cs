using System.Collections;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using RewardType = Spgn.RewardType;

namespace CairnPlayback;

/// <summary>
/// Viewing a co-op replay as a player other than the one who recorded the tape (docs/COOP-PLAN.md, "Viewing another
/// player"). The replay plays host as the viewed player, so two kinds of record change hands:
/// <list type="bullet">
/// <item>The recording player's out-of-combat decisions are on the tape as their own records (event and rest options,
/// reward claims, purchases), not as messages. They are sent as the messages that player's game would have sent a
/// host, with the live reward-set ID, rest-option index and shop entry ID.</item>
/// <item>The viewed player's event options, shared-event votes and chest openings are on the tape only as that player's
/// messages. They are performed through the game's screens, as for the recording player.</item>
/// </list>
/// Combat is the same for every player. Not supported yet as the recording player's: Crystal Sphere clicks and Blitz
/// merchant purchases.
/// </summary>
internal static class CoopView
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static MegaCrit.Sts2.Core.Runs.RunLocation Location => RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation;


    // ------------------------------------------------------------ the recording player's decisions as messages

    public static async Task<bool> SendRecordingPlayersDecisionAsync(ReplayController c, ReplayStep step, ReplayHostService host)
    {
        switch (step.Record)
        {
            case AuxRecord { AuxType: AuxRecord.EventOption } aux:
                return EventOption(c, step, host, aux);
            case AuxRecord { AuxType: AuxRecord.RestOption } aux:
                return await RestOptionAsync(c, step, host, aux);
            case RewardClaimRecord claim:
                return await RewardClaimAsync(c, step, host, claim);
            case ShopBuyRecord buy:
                return await PurchaseAsync(c, step, host, buy);
            default:
                c.Diverge(step, step.Record.Describe(),
                    "this decision of the recording player cannot be sent as a message yet (Crystal Sphere, Blitz merchant); do it by hand and press Skip");
                return false;
        }
    }

    private static readonly FieldInfo? PageIndex = typeof(MegaCrit.Sts2.Core.Multiplayer.Game.EventSynchronizer).GetField("_pageIndex", Any);

    /// <summary>An event option: <c>OptionIndexChosenMessage</c>, or a vote in a shared event.</summary>
    private static bool EventOption(ReplayController c, ReplayStep step, ReplayHostService host, AuxRecord aux)
    {
        string key = aux.Data2Text?.Split('|')[0] ?? "";
        // An ancient's dialogue lines are clicked on each player's own screen; nothing is sent for them.
        if (key.Contains(".dialogue.", StringComparison.Ordinal))
        {
            c.Log.Line($"#{aux.Index} step {step.Number}: {c.PlayerLabel(aux.Owner)} reads dialogue {key} (nothing to send)");
            return true;
        }
        if (aux.OptionIndex is not { } index)
        {
            c.Diverge(step, "event option", "the record has no option index");
            return false;
        }
        var sync = RunManager.Instance.EventSynchronizer;
        bool shared;
        try { shared = sync.IsShared; }
        catch (InvalidOperationException)
        {
            c.Diverge(step, "event option", "no event is in progress");
            return false;
        }
        if (shared)
        {
            uint page = PageIndex?.GetValue(sync) as uint? ?? 0;
            c.Log.Line($"#{aux.Index} step {step.Number}: {c.PlayerLabel(aux.Owner)} votes for {key} (option {index}, page {page})");
            host.Deliver(new VotedForSharedEventOptionMessage { optionIndex = (uint)index, pageIndex = page, location = Location }, aux.Owner);
        }
        else
        {
            c.Log.Line($"#{aux.Index} step {step.Number}: {c.PlayerLabel(aux.Owner)} chooses {key} (option {index})");
            host.Deliver(new OptionIndexChosenMessage { type = OptionIndexType.Event, optionIndex = (uint)index, location = Location }, aux.Owner);
        }
        return true;
    }

    /// <summary>A rest-site option, by its index among that player's options.</summary>
    private static async Task<bool> RestOptionAsync(ReplayController c, ReplayStep step, ReplayHostService host, AuxRecord aux)
    {
        string option = aux.DataText ?? "";
        var sync = RunManager.Instance.RestSiteSynchronizer;
        int Index()
        {
            var options = sync.GetOptionsForPlayer(aux.Owner);
            for (int i = 0; i < options.Count; i++) if (options[i].OptionId == option) return i;
            return -1;
        }
        c.SetWaiting($"Waiting for {c.PlayerLabel(aux.Owner)}'s rest site option {option}");
        if (!await c.WaitUntilAsync(() => Index() >= 0, 15))
        {
            c.Diverge(step, "rest site", $"{c.PlayerLabel(aux.Owner)} has no rest option {option}");
            return false;
        }
        int index = Index();
        c.Log.Line($"#{aux.Index} step {step.Number}: {c.PlayerLabel(aux.Owner)} chooses rest option {option} (option {index})");
        host.Deliver(new OptionIndexChosenMessage { type = OptionIndexType.RestSite, optionIndex = (uint)index, location = Location }, aux.Owner);
        return true;
    }

    private static readonly MethodInfo? RewardStateFor =
        typeof(MegaCrit.Sts2.Core.Multiplayer.Game.RewardsSetSynchronizer).GetMethod("GetRewardStateForPlayer", Any);

    /// <summary>The rewards set the player is looking at (the top of their stack in the game's synchronizer), or null.</summary>
    private static RewardsSet? CurrentRewardsSet(Player player)
    {
        try
        {
            var state = RewardStateFor?.Invoke(RunManager.Instance.RewardsSetSynchronizer, new object[] { player });
            if (state?.GetType().GetField("rewardsStack", Any)?.GetValue(state) is not IList stack || stack.Count == 0) return null;
            var top = stack[stack.Count - 1];
            return top?.GetType().GetField("set", Any)?.GetValue(top) as RewardsSet;
        }
        catch { return null; }
    }

    private static readonly Dictionary<ulong, HashSet<int>> SkippedSets = new();

    /// <summary>
    /// A reward claim, as <c>RewardSelectedMessage</c> for the first unselected reward of its kind in the player's
    /// current set. A skipped reward is the player leaving the set: <c>RewardSetSkippedMessage</c>, once per set. A card
    /// reward recorded right after that player's choice was opened and then picked or skipped on its own screen, so it
    /// is selected, and the choice (already handed over) answers it.
    /// </summary>
    private static async Task<bool> RewardClaimAsync(ReplayController c, ReplayStep step, ReplayHostService host, RewardClaimRecord claim)
    {
        ulong owner = claim.Owner ?? 0;
        var player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(owner);
        if (player == null)
        {
            c.Diverge(step, "rewards", $"{c.PlayerLabel(owner)} is not in the replayed run");
            return false;
        }
        bool openedCard = claim.Type == RewardType.Card && c.PreviousRecordOf(owner) is ChoiceRecord;
        string who = c.PlayerLabel(owner);
        if (claim.Skipped && !openedCard)
        {
            c.SetWaiting($"Waiting for {who}'s rewards");
            if (!await c.WaitUntilAsync(() => CurrentRewardsSet(player) != null, 10))
            {
                c.Log.Line($"#{claim.Index} step {step.Number}: {who} skips {claim.Type}, but has no rewards open (nothing to send)");
                return true;
            }
            var set = CurrentRewardsSet(player)!;
            var skipped = SkippedSets.TryGetValue(owner, out var s) ? s : SkippedSets[owner] = new HashSet<int>();
            if (!skipped.Add(set.Id)) return true;
            c.Log.Line($"#{claim.Index} step {step.Number}: {who} leaves rewards set {set.Id}");
            host.Deliver(new RewardSetSkippedMessage { setId = set.Id, location = Location }, owner);
            return true;
        }
        int Index()
        {
            var set = CurrentRewardsSet(player);
            if (set == null) return -1;
            for (int i = 0; i < set.Rewards.Count; i++)
                if (!set.Rewards[i].SuccessfullySelected && UiDriver.Matches(set.Rewards[i], claim.Type, claim.Model)) return i;
            return -1;
        }
        c.SetWaiting($"Waiting for {who}'s {claim.Type} reward");
        if (!await c.WaitUntilAsync(() => Index() >= 0, 15))
        {
            var offered = CurrentRewardsSet(player)?.Rewards.Select(r => r.GetType().Name) ?? Array.Empty<string>();
            c.Diverge(step, "rewards", $"{who} has no {claim.Type} reward {claim.Model} to take (offered: {string.Join(", ", offered)})");
            return false;
        }
        var current = CurrentRewardsSet(player)!;
        int index = Index();
        c.Log.Line($"#{claim.Index} step {step.Number}: {who} takes {claim.Type} {claim.Model} (set {current.Id}, reward {index})");
        host.Deliver(new RewardSelectedMessage { setId = current.Id, rewardIndex = index, location = Location }, owner);
        return true;
    }

    /// <summary>A purchase, as <c>MerchantEntryPurchasedMessage</c> with the entry's ID in that player's own shop.</summary>
    private static async Task<bool> PurchaseAsync(ReplayController c, ReplayStep step, ReplayHostService host, ShopBuyRecord buy)
    {
        ulong owner = buy.Owner ?? 0;
        var player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(owner);
        string who = c.PlayerLabel(owner);
        MegaCrit.Sts2.Core.Entities.Merchant.MerchantEntry? entry = null;
        c.SetWaiting($"Waiting for {who}'s shop");
        bool found = player != null && await c.WaitUntilAsync(() =>
        {
            var inventory = RunManager.Instance.MerchantSynchronizer.GetInventoryFor(player);
            return inventory != null && (entry = UiDriver.FindEntry(inventory, buy)) is { Id: not null };
        }, 15);
        if (!found)
        {
            c.Diverge(step, "shop", $"{who} has no {buy.EntryKind} {buy.Model} for sale in slot {buy.Slot}");
            return false;
        }
        c.Log.Line($"#{buy.Index} step {step.Number}: {who} buys {buy.EntryKind} {buy.Model} (entry {entry!.Id})");
        host.Deliver(new MerchantEntryPurchasedMessage { id = entry.Id!.Value, Location = Location }, owner);
        return true;
    }

    private static readonly HashSet<(ulong Player, int Floor)> ChestsOpened = new();

    /// <summary>
    /// Before the recording player's first relic pick in a treasure room: the chest opening their game announced to
    /// the host (the tape has no record of a local player's own chest opening).
    /// </summary>
    public static void OpenRecordingPlayersChest(ReplayController c, ReplayStep step, ReplayHostService host, ulong owner)
    {
        int floor = RunManager.Instance.DebugOnlyGetState()?.TotalFloor ?? -1;
        if (!ChestsOpened.Add((owner, floor))) return;
        c.Log.Line($"#{step.Record.Index} step {step.Number}: {c.PlayerLabel(owner)} opens their chest");
        host.Deliver(new TreasureChestOpenedMessage { Location = Location }, owner);
    }

    /// <summary>Forgets what was sent in an earlier replay.</summary>
    public static void Reset()
    {
        SkippedSets.Clear();
        ChestsOpened.Clear();
    }

    // ------------------------------------------------------------ the viewed player's own messages through the screens

    public static async Task<bool> PerformLocalMessageAsync(ReplayController c, ReplayStep step, NetMessageRecord record, DecodedMessage? decoded)
    {
        if (decoded is not { Ok: true, Message: { } message })
        {
            c.Diverge(step, record.TypeName, $"payload does not decode in this build: {decoded?.Error}");
            return false;
        }
        switch (message)
        {
            case OptionIndexChosenMessage { type: OptionIndexType.RestSite }:
                // The tape's rest_option record for this player drives the rest site.
                return true;
            case OptionIndexChosenMessage chosen:
                return await UiDriver.ChooseEventOptionAsync(c, step, null, (int)chosen.optionIndex, null);
            case VotedForSharedEventOptionMessage vote:
                return await UiDriver.ChooseEventOptionAsync(c, step, null, (int)vote.optionIndex, null);
            case TreasureChestOpenedMessage:
                await UiDriver.OpenTreasureChestAsync(c);
                c.Log.Line($"#{record.Index} step {step.Number}: opened the chest");
                return true;
            default:
                c.Diverge(step, record.TypeName, "the replayer cannot perform this decision of the viewed player yet; do it by hand and press Skip");
                return false;
        }
    }
}
