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
/// Combat is the same for every player.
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
            case AuxRecord { AuxType: AuxRecord.CrystalSphereClick } click:
                return await CrystalSphereClickAsync(c, step, host, click);
            case AuxRecord blitz when ReplayScript.BlitzEntryType(blitz) is { } entryType:
                return await BlitzPurchaseAsync(c, step, host, blitz, entryType);
            default:
                c.Diverge(step, step.Record.Describe(),
                    "this decision of the recording player cannot be sent as a message; do it by hand and press Skip");
                return false;
        }
    }

    // A Crystal Sphere is played on its owner's screen only. Every game builds each player's sphere from the event's
    // RNG, so the host has the recording player's sphere too, but keeps no reference to it: CrystalSphere creates it as
    // a local and, for a player who is not local, does not wait for it. The constructor patch below keeps the last one
    // built for each player.
    private static readonly Dictionary<ulong, MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame> Spheres = new();
    private static readonly FieldInfo? SphereRevealed =
        typeof(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame).GetField("_revealed", Any);
    private static readonly FieldInfo? SphereCompletion =
        typeof(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame).GetField("_completionSource", Any);

    internal static void SphereBuilt(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame sphere) =>
        Spheres[GameBuild.SphereOwner(sphere)!.NetId] = sphere;

    /// <summary>
    /// One of the recording player's Crystal Sphere divinations, applied to their sphere on the host. After the last one,
    /// the items it uncovered go out as their <c>CrystalSphereRewardsMessage</c>, as their game sent when they finished.
    /// </summary>
    private static async Task<bool> CrystalSphereClickAsync(ReplayController c, ReplayStep step, ReplayHostService host, AuxRecord click)
    {
        var parts = click.DataText?.Split(',');
        if (parts is not { Length: 2 } || !int.TryParse(parts[0], out int x) || !int.TryParse(parts[1], out int y))
        {
            c.Diverge(step, "Crystal Sphere", $"cannot read the recorded cell \"{click.DataText}\"");
            return false;
        }
        string who = c.PlayerLabel(click.Owner);
        c.SetWaiting($"Waiting for {who}'s Crystal Sphere");
        if (!await c.WaitUntilAsync(() => Spheres.TryGetValue(click.Owner, out var s) && s.DivinationCount > 0, 15))
        {
            c.Diverge(step, "Crystal Sphere", $"{who} has no Crystal Sphere divination available");
            return false;
        }
        var sphere = Spheres[click.Owner];
        if (Enum.TryParse<MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame.CrystalSphereToolType>(click.Data2Text, out var tool))
            sphere.SetTool(tool);
        if (x < 0 || y < 0 || x >= sphere.GridSize.X || y >= sphere.GridSize.Y)
        {
            c.Diverge(step, "Crystal Sphere", $"cell {x},{y} is not on the board");
            return false;
        }
        c.Log.Line($"#{click.Index} step {step.Number}: {who}'s Crystal Sphere {sphere.CrystalSphereTool} divination at {x},{y}");
        await sphere.CellClicked(sphere.cells[x, y]);
        if (!sphere.IsFinished) return true;
        var revealed = SphereRevealed?.GetValue(sphere) as List<MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereItem>
            ?? new List<MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereItem>();
        c.Log.Line($"#{click.Index} step {step.Number}: {who} finishes the Crystal Sphere with {revealed.Count} item(s)");
        host.Deliver(new CrystalSphereRewardsMessage { Location = Location, rewards = revealed.Select(r => r.ToSerializable()).ToList() }, click.Owner);
        return true;
    }

    /// <summary>A Blitz merchant purchase, as <c>MerchantEntryPurchasedMessage</c> for that player's entry of this type.</summary>
    private static async Task<bool> BlitzPurchaseAsync(ReplayController c, ReplayStep step, ReplayHostService host, AuxRecord aux, string entryType)
    {
#if !STS2_0113_OR_LATER
        // v0.111 has no MerchantEntryPurchasedMessage: a teammate's purchase cannot be delivered to the host.
        await Task.CompletedTask;
        c.Diverge(step, "shop", $"{c.PlayerLabel(aux.Owner)}'s purchase cannot be replayed on game v0.111 (no purchase message)");
        return false;
#else
        string who = c.PlayerLabel(aux.Owner);
        var player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(aux.Owner);
        MegaCrit.Sts2.Core.Entities.Merchant.MerchantEntry? entry = null;
        c.SetWaiting($"Waiting for {who}'s Blitz merchant ({entryType})");
        bool found = player != null && await c.WaitUntilAsync(() =>
        {
            var inventory = GameBuild.InventoryFor(player);
            entry = inventory?.BlitzEntries.FirstOrDefault(e => e.IsStocked && e.GetType().Name == entryType);
            return entry is { Id: not null };
        }, 15);
        if (!found)
        {
            c.Diverge(step, "shop", $"{who} has no available {entryType}");
            return false;
        }
        c.Log.Line($"#{aux.Index} step {step.Number}: {who} buys Blitz {entryType} (entry {entry!.Id})");
        host.Deliver(new MerchantEntryPurchasedMessage { id = entry.Id!.Value, Location = Location }, aux.Owner);
        return true;
#endif
    }

    /// <summary>
    /// The viewed player's Crystal Sphere: their clicks never left their machine, so the tape has only the items they
    /// uncovered (their <c>CrystalSphereRewardsMessage</c>). Those become the local sphere's result, and the game offers
    /// them as it does when the sphere is finished; the board on screen does not show the clicks.
    /// </summary>
    private static async Task<bool> FinishLocalSphereAsync(ReplayController c, ReplayStep step, CrystalSphereRewardsMessage message)
    {
        ulong me = ReplayController.Me?.NetId ?? 0;
        c.SetWaiting("Waiting for the Crystal Sphere");
        if (!await c.WaitUntilAsync(() => Spheres.TryGetValue(me, out var s) && !s.IsFinished, 15))
        {
            c.Diverge(step, "Crystal Sphere", "the game has no Crystal Sphere open");
            return false;
        }
        var sphere = Spheres[me];
        if (SphereRevealed?.GetValue(sphere) is not List<MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereItem> revealed
            || SphereCompletion?.GetValue(sphere) is not TaskCompletionSource completion)
        {
            c.Diverge(step, "Crystal Sphere", "this game build's Crystal Sphere cannot be finished from the tape");
            return false;
        }
        revealed.Clear();
        revealed.AddRange(message.rewards.Select(r => MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereItem.FromSerializable(r, GameBuild.SphereOwner(sphere)!)));
        c.Log.Line($"#{step.Record.Index} step {step.Number}: Crystal Sphere finished with the {revealed.Count} recorded item(s)");
        completion.TrySetResult();
        return true;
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
    /// Opens the recording player's card reward for an index choice that no card claim follows: a card reward they
    /// opened and skipped on its own screen. Its skipped claim is recorded only after the map vote, so nothing else
    /// opens it, and the choice ID it reserves would otherwise go to that player's next choice (743C77T9VBXN watched as
    /// the host: a rest site Smith got the skip's index result and the game threw). True when one was opened.
    /// </summary>
    internal static bool OpenCardRewardForChoice(ReplayController c, ReplayStep step, ReplayHostService host, ulong owner, string? model)
    {
        var player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(owner);
        if (player == null || CurrentRewardsSet(player) is not { } set) return false;
        int i = CardRewardIndex(set, model);
        if (i < 0) return false;
        c.Log.Line($"#{step.Record.Index} step {step.Number}: {c.PlayerLabel(owner)} opens their card reward (set {set.Id}, reward {i}) for this choice");
        host.Deliver(new RewardSelectedMessage { setId = set.Id, rewardIndex = i, location = Location }, owner);
        return true;
    }

    /// <summary>
    /// The first unselected card reward in the set, preferring one that offers <paramref name="model"/> (a Blitz
    /// card-rewards purchase offers two, and the player may take them in either order), or -1.
    /// </summary>
    private static int CardRewardIndex(RewardsSet set, string? model)
    {
        int first = -1;
        for (int i = 0; i < set.Rewards.Count; i++)
        {
            if (set.Rewards[i] is not CardReward card || card.SuccessfullySelected) continue;
            if (model != null && card.Cards.Any(x => x.Id.ToString() == model)) return i;
            if (first < 0) first = i;
        }
        return first;
    }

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
            if (claim.Type == RewardType.Card) return CardRewardIndex(set, claim.Model);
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
        var reward = current.Rewards[index];
        host.Deliver(new RewardSelectedMessage { setId = current.Id, rewardIndex = index, location = Location }, owner);
        // The reward is taken asynchronously (a card reward by the choice already sent); let it land before the
        // player's next input, or a map vote right after can leave the room before the card is in the deck
        // (UKZK8EKNGQ67's joiner tape watched as the host: floor 8 RoomExit deck checksum).
        if (claim.Type != RewardType.Card || openedCard)
        {
            c.SetWaiting($"Waiting for {who}'s {claim.Type} reward to be taken");
            if (!await c.WaitUntilAsync(() => reward.SuccessfullySelected, 5))
                c.Log.Line($"#{claim.Index}: {who}'s {claim.Type} reward was not taken within 5 s; going on.");
        }
        return true;
    }

    /// <summary>A purchase, as <c>MerchantEntryPurchasedMessage</c> with the entry's ID in that player's own shop.</summary>
    private static async Task<bool> PurchaseAsync(ReplayController c, ReplayStep step, ReplayHostService host, ShopBuyRecord buy)
    {
#if !STS2_0113_OR_LATER
        // v0.111 has no MerchantEntryPurchasedMessage: a teammate's purchase cannot be delivered to the host.
        await Task.CompletedTask;
        c.Diverge(step, "shop", $"{c.PlayerLabel(buy.Owner ?? 0)}'s purchase cannot be replayed on game v0.111 (no purchase message)");
        return false;
#else
        ulong owner = buy.Owner ?? 0;
        var player = RunManager.Instance.DebugOnlyGetState()?.GetPlayer(owner);
        string who = c.PlayerLabel(owner);
        MegaCrit.Sts2.Core.Entities.Merchant.MerchantEntry? entry = null;
        c.SetWaiting($"Waiting for {who}'s shop");
        bool found = player != null && await c.WaitUntilAsync(() =>
        {
            var inventory = GameBuild.InventoryFor(player);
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
#endif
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
        Spheres.Clear();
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
            case CrystalSphereRewardsMessage sphere:
                return await FinishLocalSphereAsync(c, step, sphere);
            default:
                c.Diverge(step, record.TypeName, "the replayer cannot perform this decision of the viewed player yet; do it by hand and press Skip");
                return false;
        }
    }
}

/// <summary>Keeps each player's Crystal Sphere as it is built (see <see cref="CoopView"/>), during a replay only.</summary>
[HarmonyLib.HarmonyPatch(typeof(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame), HarmonyLib.MethodType.Constructor,
    typeof(MegaCrit.Sts2.Core.Entities.Players.Player), typeof(MegaCrit.Sts2.Core.Random.Rng), typeof(int))]
internal static class CrystalSphereCapture
{
    [HarmonyLib.HarmonyPostfix]
    public static void Postfix(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame __instance)
    {
        if (ReplayController.Active != null) CoopView.SphereBuilt(__instance);
    }
}
