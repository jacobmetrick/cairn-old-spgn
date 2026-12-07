using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
#if !STS2_0113_OR_LATER
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Rooms;
#endif

namespace CairnPlayback;

/// <summary>
/// The game build this copy of the mod was compiled for, and the few game calls that differ between builds. A build for
/// game version N defines <c>STS2_MMMM_OR_LATER</c> for every listed build up to N (GameVersions.props): code that needs
/// something v0.113 introduced is under <c>STS2_0113_OR_LATER</c>, and the v0.111 fallback under its negation. Only the
/// treasure pick's round index is v0.114's (<c>STS2_0114_OR_LATER</c>): the rest compiles unchanged against v0.113.1.
/// <para>
/// Confirmed from the decompiled v0.111.0 and v0.114.0 <c>sts2.dll</c> (v0.113.1 by compiling the v0.114 paths):
/// v0.111 has no <c>MerchantSynchronizer</c>: each player's shop inventory is in <c>MerchantRoom.Inventories</c> (one
/// per player slot) and the shop's own buttons buy through <c>MerchantEntry.OnTryPurchaseWrapper</c> (card removal has
/// its own three-argument version), locally and without a network message.
/// v0.111's map screen queues <c>VoteForMapCoordAction</c> itself (<c>NMapScreen.OnMapPointSelectedLocally</c>);
/// <c>MapSelectionSynchronizer.OnLocalPlayerVotedFor</c> came later.
/// </para>
/// </summary>
internal static class GameBuild
{
    /// <summary>
    /// The game version this build of the mod is for (major.minor; any patch release of it is accepted). Set by the
    /// build from GameTarget (GameVersions.props), as the assembly metadata "Sts2GameTarget".
    /// </summary>
    public static readonly string Target = typeof(GameBuild).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>()
        .First(a => a.Key == "Sts2GameTarget").Value!;

    /// <summary>The running game's version, as its release_info.json says (for example "v0.111.0").</summary>
    public static string? RunningVersion
    {
        get
        {
            try { return MegaCrit.Sts2.Core.Debug.ReleaseInfoManager.Instance?.ReleaseInfo?.Version; }
            catch { return null; }
        }
    }

    /// <summary>The platform the game runs on, Godot's <c>OS.GetName()</c> (for example "Windows", "Linux"), or null.</summary>
    public static string? RunningPlatform
    {
        get
        {
            try { return Godot.OS.GetName(); }
            catch { return null; }
        }
    }

    /// <summary>
    /// True when a tape recorded on game <paramref name="recorded"/> is from the running game's version
    /// <paramref name="running"/>. The version alone decides: the platform and the build's main_assembly_hash
    /// (spgn-spec E20) differ between the Windows and Linux builds of one release, and never make a tape another game's.
    /// </summary>
    public static bool SameGameVersion(string? recorded, string? running) =>
        !string.IsNullOrEmpty(recorded) && string.Equals(recorded, running, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A game build for the log: the version, then the commit and the platform when known, as in
    /// "v0.114.0 (a7b9a9c0, Linux)".
    /// </summary>
    public static string Describe(string? version, string? commit, string? platform)
    {
        var extra = new[] { commit, platform }.Where(s => !string.IsNullOrEmpty(s)).ToList();
        string v = string.IsNullOrEmpty(version) ? "an unknown version" : version;
        return extra.Count == 0 ? v : $"{v} ({string.Join(", ", extra)})";
    }

    /// <summary>
    /// True when the running game is the build this mod was compiled for. An unknown version is refused too: patching
    /// a game whose methods differ fails partway or, worse, patches the wrong thing.
    /// </summary>
    public static bool Matches(string? running)
    {
        if (string.IsNullOrEmpty(running)) return false;
        string v = running.TrimStart('v', 'V');
        return v == Target || v.StartsWith(Target + ".", StringComparison.Ordinal);
    }

    /// <summary>The local player's shop inventory, or null outside a shop.</summary>
    public static MerchantInventory? LocalInventory()
    {
#if !STS2_0113_OR_LATER
        return CurrentMerchantRoom()?.GetLocalInventory() ?? FakeMerchantInventory();
#else
        // The Fake Merchant event registers its inventory here too (MerchantSynchronizer.SetMerchantInventory).
        return RunManager.Instance.MerchantSynchronizer.GetLocalInventory();
#endif
    }

    /// <summary>
    /// The Fake Merchant event's shop (an event room, not a merchant room), or null elsewhere. Both builds keep it on
    /// the event model (<c>FakeMerchant.Inventory</c>).
    /// </summary>
    public static MerchantInventory? FakeMerchantInventory()
    {
        try
        {
            return RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is MegaCrit.Sts2.Core.Rooms.EventRoom room
                && room.LocalMutableEvent is MegaCrit.Sts2.Core.Models.Events.FakeMerchant fake
                ? fake.Inventory : null;
        }
        catch { return null; }
    }

    /// <summary>A player's shop inventory, or null outside a shop.</summary>
    public static MerchantInventory? InventoryFor(Player player)
    {
#if !STS2_0113_OR_LATER
        if (CurrentMerchantRoom() is not { } room) return null;
        int slot = player.RunState.GetPlayerSlotIndex(player);
        return slot >= 0 && slot < room.Inventories.Count ? room.Inventories[slot] : null;
#else
        return RunManager.Instance.MerchantSynchronizer.GetInventoryFor(player);
#endif
    }

    /// <summary>Buys a shop entry for the local player, the way the shop's own buttons do.</summary>
    public static Task<bool> PurchaseLocal(MerchantEntry entry)
    {
#if !STS2_0113_OR_LATER
        var inventory = LocalInventory();
        var purchase = entry is MerchantCardRemovalEntry removal
            ? removal.OnTryPurchaseWrapper(inventory)
            : entry.OnTryPurchaseWrapper(inventory);
        LastPurchase = purchase;
        return purchase;
#else
        return RunManager.Instance.MerchantSynchronizer.PurchaseLocalEntry(entry);
#endif
    }

#if !STS2_0113_OR_LATER
    /// <summary>The replay's last purchase on v0.111, which has no in-flight flag of its own.</summary>
    private static Task? LastPurchase;
#else
    private static readonly System.Reflection.FieldInfo? PurchaseInFlightField = typeof(MerchantInventory).GetField(
        "_purchaseInFlight", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
#endif

    /// <summary>
    /// True while the local player's previous purchase is still running (a deck selection or transform it opened is
    /// not done). v0.114 keeps a flag on the inventory and refuses a second purchase meanwhile; v0.111 has neither
    /// (inferred from the decompiled <c>MerchantEntry.OnTryPurchaseWrapper</c>), so the replay's own last purchase
    /// task stands in for it.
    /// </summary>
    public static bool PurchaseInFlight(MerchantInventory inventory)
    {
#if !STS2_0113_OR_LATER
        return LastPurchase is { IsCompleted: false };
#else
        return PurchaseInFlightField?.GetValue(inventory) is true;
#endif
    }

    /// <summary>The local player's map vote, the way the map screen makes it.</summary>
    public static void VoteForMapCoord(MapCoord coord)
    {
#if !STS2_0113_OR_LATER
        var state = RunManager.Instance.DebugOnlyGetState()!;
        var source = new MapLocation(state.CurrentMapCoord, state.CurrentActIndex);
        var vote = new MapVote { coord = coord, mapGenerationCount = RunManager.Instance.MapSelectionSynchronizer.MapGenerationCount };
        RunManager.Instance.ActionQueueSynchronizer.RequestEnqueue(new VoteForMapCoordAction(LocalContext.GetMe(state)!, source, vote));
#else
        RunManager.Instance.MapSelectionSynchronizer.OnLocalPlayerVotedFor(coord);
#endif
    }

    /// <summary>A shop entry's network ID. v0.111 entries have none (purchases were not sent between players).</summary>
    public static uint? EntryId(MerchantEntry entry)
    {
#if !STS2_0113_OR_LATER
        return null;
#else
        return entry.Id;
#endif
    }

    /// <summary>The Blitz merchant's entries; v0.111 has no Blitz mode.</summary>
    public static IReadOnlyList<MerchantEntry> BlitzEntries(MerchantInventory inventory)
    {
#if !STS2_0113_OR_LATER
        return Array.Empty<MerchantEntry>();
#else
        return inventory.BlitzEntries;
#endif
    }

    public static bool IsBlitzShop(MerchantInventory? inventory)
    {
#if !STS2_0113_OR_LATER
        return false;
#else
        return inventory is { IsBlitzShop: true };
#endif
    }

    /// <summary>True in a Blitz run; v0.111 has no Blitz mode.</summary>
    public static bool IsBlitz(RunState? state)
    {
#if !STS2_0113_OR_LATER
        return false;
#else
        return state?.GameMode == GameMode.Blitz;
#endif
    }

    /// <summary>
    /// True once the current run has ended (<c>RunManager.OnEnded</c> ran for it). v0.114 has
    /// <c>RunManager.HasRunEnded</c>; on v0.111 <see cref="ReplayHistory"/> notes the run that ended.
    /// </summary>
    public static bool HasRunEnded
    {
        get
        {
#if !STS2_0113_OR_LATER
            return EndedRun != null && ReferenceEquals(EndedRun, RunManager.Instance.DebugOnlyGetState());
#else
            return RunManager.Instance.HasRunEnded;
#endif
        }
    }

#if !STS2_0113_OR_LATER
    private static RunState? EndedRun;
#endif

    /// <summary>Called after <c>RunManager.OnEnded</c>.</summary>
    public static void NoteRunEnded()
    {
#if !STS2_0113_OR_LATER
        EndedRun = RunManager.Instance.DebugOnlyGetState();
#endif
    }

    /// <summary>What a room's proceed button does outside Blitz: opens the map with travel enabled.</summary>
    public static void OpenMap()
    {
#if !STS2_0113_OR_LATER
        MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.Instance?.SetTravelEnabled(enabled: true);
        MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.Instance?.Open();
#else
        RunManager.Instance.Proceed();
#endif
    }

    /// <summary>
    /// Installs the replay's card selector as the local selector (the one used for the local player's choices in a
    /// non-deterministic spot). v0.111 keeps the selector stacks in <c>CardSelectCmd</c>, v0.114 in
    /// <c>RunManager.CardSelectorStack</c>; the selection code that reads them is the same.
    /// </summary>
    public static IDisposable UseLocalSelector(MegaCrit.Sts2.Core.TestSupport.ICardSelector selector)
    {
#if !STS2_0113_OR_LATER
        return MegaCrit.Sts2.Core.Commands.CardSelectCmd.UseSelector(selector, localOnly: true);
#else
        return RunManager.Instance.CardSelectorStack.UseLocalSelector(selector);
#endif
    }

    /// <summary>A creature's node, or the node of one still dying. v0.111 has only the live creatures' lookup.</summary>
    public static MegaCrit.Sts2.Core.Nodes.Combat.NCreature? CreatureNodeIncludingDying(
        MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom room, MegaCrit.Sts2.Core.Entities.Creatures.Creature? creature)
    {
#if STS2_0113_OR_LATER
        return room.GetCreatureNodeIncludingDying(creature);
#else
        return room.GetCreatureNode(creature);
#endif
    }

    /// <summary>True during a room transition. v0.111 has no such flag: false there.</summary>
    public static bool IsChangingRooms
    {
        get
        {
#if STS2_0113_OR_LATER
            return RunManager.Instance.IsChangingRooms;
#else
            return false;
#endif
        }
    }

    /// <summary>
    /// Upgrades a card one level without its <c>Upgraded</c> event. v0.111 and v0.113 have no silent flag
    /// (<c>CardModel.UpgradeInternal()</c>), so the event fires there.
    /// </summary>
    public static void UpgradeSilently(MegaCrit.Sts2.Core.Models.CardModel card)
    {
#if STS2_0114_OR_LATER
        card.UpgradeInternal(silent: true);
#else
        card.UpgradeInternal();
#endif
    }

    /// <summary>
    /// A treasure relic pick for the current round. v0.114 picks carry the round (several rounds of a chest); v0.111
    /// and v0.113 have one round and no field for it.
    /// </summary>
    public static MegaCrit.Sts2.Core.GameActions.NetPickRelicAction WithTreasureRound(
        MegaCrit.Sts2.Core.GameActions.NetPickRelicAction pick, Func<int> round)
    {
#if STS2_0114_OR_LATER
        pick.roundIndex = round();
#endif
        return pick;
    }

    /// <summary>
    /// A new run's state. v0.114 has a custom-run flag beside the game mode; v0.111 has <c>GameMode.Custom</c>
    /// (value 3) instead.
    /// </summary>
    public static RunState CreateRunState(IReadOnlyList<Player> players, IReadOnlyList<MegaCrit.Sts2.Core.Models.ActModel> acts,
        IReadOnlyList<MegaCrit.Sts2.Core.Models.ModifierModel> modifiers, GameMode mode, bool isCustom, int ascension, string seed)
    {
        var mutableActs = acts.Select(a => a.ToMutable()).ToList();
#if !STS2_0113_OR_LATER
        return RunState.CreateForNewRun(players, mutableActs, modifiers, isCustom ? GameMode.Custom : mode, ascension, seed);
#else
        return RunState.CreateForNewRun(players, mutableActs, modifiers, mode, isCustom, ascension, seed);
#endif
    }

    /// <summary>Who a Crystal Sphere belongs to (v0.111 has no public <c>Owner</c>).</summary>
    public static Player? SphereOwner(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame sphere)
    {
#if !STS2_0113_OR_LATER
        return SphereOwnerField?.GetValue(sphere) as Player;
#else
        return sphere.Owner;
#endif
    }

#if !STS2_0113_OR_LATER
    private static readonly System.Reflection.FieldInfo? SphereOwnerField =
        typeof(MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent.CrystalSphereMinigame).GetField("_owner",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static MerchantRoom? CurrentMerchantRoom() =>
        RunManager.Instance.DebugOnlyGetState()?.CurrentRoom as MerchantRoom;
#endif
}
