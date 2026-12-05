using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game.PeerInput;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using Spgn;
using RewardType = Spgn.RewardType;
using SpgnWriter;

namespace CairnRecorder;

/// <summary>
/// spgn-spec E17: attention (key 34) and offers (key 35), written on the next record. Nothing here changes the run or
/// the records' order; a failure turns this part off for the session and leaves the recording alone.
/// </summary>
internal sealed partial class RecordingSession
{
    private AttentionLog? _attentionLog;
    private OfferLog? _offerLog;
    private bool _sideDataOff;
    private Action<ulong>? _onHoverChanged, _onPeerStateChanged, _onRestHoverChanged, _onEndTurnPing;
#if STS2_0113_OR_LATER
    private Action<Player, MapCoord>? _onMapPing;
#endif
    private readonly Dictionary<ulong, NetScreenType> _peerScreens = new();

    // The recording player's screen is worked out from what is open: a capstone (deck, piles, settings, a
    // teammate's state), an inspect screen over it, or the map.
    private (object Code, object? Detail)? _capstone, _inspect;
    private bool _mapVisible;

    private AttentionLog? Attention => _sideDataOff || !RecorderConfig.Current.RecordAttention ? null
        : _attentionLog ??= new AttentionLog(() => _clock.NowMs) { MinHoverMs = Math.Max(0, RecorderConfig.Current.MinHoverMs) };

    private OfferLog? Offers => _sideDataOff || !RecorderConfig.Current.RecordOffers ? null : _offerLog ??= new OfferLog();

    private void AttachSideData(CMap record)
    {
        if (_sideDataOff) return;
        try
        {
            _attentionLog?.Attach(record);
            _offerLog?.Attach(record);
        }
        catch (Exception ex) { SideDataFailed("attach", ex); }
    }

    private void SideData(string what, Action body)
    {
        if (_sideDataOff || _disarmed || _ended) return;
        try { body(); }
        catch (Exception ex) { SideDataFailed(what, ex); }
    }

    private void SideDataFailed(string what, Exception ex)
    {
        _sideDataOff = true;
        ModEntry.LogError($"E17 side data ({what}) failed and is off for this session; the recording goes on. {ex}");
    }

    /// <summary>Views still open when the recording ends become entries on the last record.</summary>
    private void CloseSideViews() => SideData("close", () => _attentionLog?.CloseAll());

    private int? SlotOf(ulong netId)
    {
        if (netId == GameFacts.LocalOwner(_state)) return null;
        int slot = _state.GetPlayerSlotIndex(netId);
        return slot >= 0 ? slot : null;
    }

    private bool IsLocal(Player? player) => player != null && player.NetId == GameFacts.LocalOwner(_state);

    /// <summary>A model: its entry net ID in the tape's net-ID table, or the entry name when the table lacks it.</summary>
    internal static object? ModelRef(AbstractModel? model)
    {
        if (model == null) return null;
        string entry = model.Id.Entry;
        return EntryRef(entry);
    }

    internal static object EntryRef(string entry) => ModelIdSerializationCache.TryGetNetIdForEntry(entry, out int netId) ? netId : entry;

    private static object? CardRef(CardModel? card) => card == null ? null : OfferLog.Card(ModelRef(card), card.CurrentUpgradeLevel);

    private void SubscribeSideData() => SideData("subscribe", () =>
    {
        var rm = RunManager.Instance;
        if (Attention == null) return;
        if (rm.HoveredModelTracker is { } hover) hover.HoverChanged += _onHoverChanged ??= OnHoverChanged;
        if (rm.InputSynchronizer is { } input) input.StateChanged += _onPeerStateChanged ??= OnPeerStateChanged;
        if (rm.RestSiteSynchronizer is { } rest) rest.PlayerHoverChanged += _onRestHoverChanged ??= OnRestHoverChanged;
        if (rm.FlavorSynchronizer is { } flavor)
        {
#if STS2_0113_OR_LATER
            flavor.EndTurnPingReceived += _onEndTurnPing ??= OnEndTurnPingReceived;
            flavor.MapPingReceived += _onMapPing ??= OnMapPing;
#endif
        }
    });

    private void UnsubscribeSideData()
    {
        try
        {
            var rm = RunManager.Instance;
            if (_onHoverChanged != null && rm.HoveredModelTracker is { } hover) hover.HoverChanged -= _onHoverChanged;
            if (_onPeerStateChanged != null && rm.InputSynchronizer is { } input) input.StateChanged -= _onPeerStateChanged;
            if (_onRestHoverChanged != null && rm.RestSiteSynchronizer is { } rest) rest.PlayerHoverChanged -= _onRestHoverChanged;
            if (rm.FlavorSynchronizer is { } flavor)
            {
#if STS2_0113_OR_LATER
                if (_onEndTurnPing != null) flavor.EndTurnPingReceived -= _onEndTurnPing;
                if (_onMapPing != null) flavor.MapPingReceived -= _onMapPing;
#endif
            }
        }
        catch (Exception ex) { ModEntry.LogError($"Unsubscribing E17 side data failed (harmless): {ex.Message}"); }
    }

    // ---- Attention: hovers (every player, through the game's own hover tracker) ----

    private void OnHoverChanged(ulong playerId) => SideData("hover", () =>
    {
        var log = Attention;
        if (log == null) return;
        int? slot = SlotOf(playerId);
        var model = RunManager.Instance.HoveredModelTracker.GetHoveredModel(playerId);
        int? kind = model switch
        {
            CardModel => SideCodes.HoverCard,
            RelicModel => SideCodes.HoverRelic,
            PotionModel => SideCodes.HoverPotion,
            _ => null,
        };
        if (kind is { } k) log.Open(AttentionType.Hover, slot, k, ModelRef(model));
        else log.Close(AttentionType.Hover, slot);
    });

    private void OnRestHoverChanged(ulong playerId) => SideData("rest hover", () =>
    {
        var log = Attention;
        if (log == null) return;
        int? slot = SlotOf(playerId);
        int? option = RunManager.Instance.RestSiteSynchronizer.GetHoveredOptionIndex(playerId);
        if (option is { } o) log.Open(AttentionType.Hover, slot, SideCodes.HoverRestOption, o);
        else log.Close(AttentionType.Hover, slot);
    });

    // ---- Attention: screens ----

    /// <summary>A teammate's screen, from their cursor messages. The recording player's own comes from the hooks below.</summary>
    private void OnPeerStateChanged(ulong playerId) => SideData("peer screen", () =>
    {
        var log = Attention;
        if (log == null || playerId == GameFacts.LocalOwner(_state)) return;
        var screen = RunManager.Instance.InputSynchronizer.GetScreenType(playerId);
        if (_peerScreens.TryGetValue(playerId, out var before) && before == screen) return;
        _peerScreens[playerId] = screen;
        int? slot = SlotOf(playerId);
        if (slot == null) return;
        if (screen is NetScreenType.None or NetScreenType.Room) log.Close(AttentionType.Screen, slot);
        else log.Open(AttentionType.Screen, slot, SideCodes.Code(SideCodes.Screens, screen.ToString()));
    });

    internal void OnCapstoneOpened(object? screen, object? detail) => SideData("capstone", () =>
    {
        if (screen is not MegaCrit.Sts2.Core.Nodes.Screens.Capstones.ICapstoneScreen capstone) return;
        _capstone = (SideCodes.Code(SideCodes.Screens, capstone.ScreenType.ToString()), detail);
        LocalScreenChanged();
    });

    internal void OnCapstoneClosed() => SideData("capstone", () => { _capstone = null; LocalScreenChanged(); });

    internal void OnInspect(int code, AbstractModel? model) => SideData("inspect", () =>
    {
        _inspect = model == null ? null : (code, ModelRef(model));
        LocalScreenChanged();
    });

    internal void OnMapVisible(bool visible) => SideData("map", () => { _mapVisible = visible; LocalScreenChanged(); });

    private void LocalScreenChanged()
    {
        var log = Attention;
        if (log == null) return;
        var now = _inspect ?? _capstone ?? (_mapVisible ? (SideCodes.Code(SideCodes.Screens, "Map"), null) : null);
        if (now is { } s)
        {
            if (s.Detail != null) log.Open(AttentionType.Screen, null, s.Code, s.Detail);
            else log.Open(AttentionType.Screen, null, s.Code);
        }
        else log.Close(AttentionType.Screen, null);
    }

    /// <summary>The slot of a teammate whose state screen is being opened (detail of screen 14).</summary>
    internal object? PlayerDetail(Player? player) => player == null ? null : _state.GetPlayerSlotIndex(player.NetId);

    // ---- Attention: emotes and pings ----

    internal void OnReaction(ulong? playerId, ReactionType type, Vector2 normalized) => SideData("reaction", () =>
    {
        Attention?.Moment(AttentionType.Reaction, playerId is { } id ? SlotOf(id) : null,
            SideCodes.Code(SideCodes.Reactions, type.ToString()),
            (int)Math.Round(normalized.X * 1000), (int)Math.Round(normalized.Y * 1000));
    });

    internal void OnLocalEndTurnPing() => SideData("ping", () => Attention?.Moment(AttentionType.EndTurnPing, null));

    private void OnEndTurnPingReceived(ulong senderId) => SideData("ping", () =>
    {
        if (senderId != GameFacts.LocalOwner(_state)) Attention?.Moment(AttentionType.EndTurnPing, SlotOf(senderId));
    });

#if STS2_0113_OR_LATER
    private void OnMapPing(Player player, MapCoord coord) => SideData("map ping", () =>
        Attention?.Moment(AttentionType.MapPing, SlotOf(player.NetId), coord.col, coord.row));
#endif

    // ---- Offers (the recording player's screens only) ----

    internal void OfferCards(OfferType type, IEnumerable<CardModel?> cards, bool? canSkip = null) => SideData("offer", () =>
    {
        var offers = Offers;
        if (offers == null) return;
        var items = new List<object?>();
        if (canSkip is { } skip) items.Add(skip);
        items.AddRange(cards.Select(CardRef));
        offers.Add(type, items.ToArray());
    });

    internal void OfferRelics(OfferType type, IEnumerable<RelicModel?>? relics) => SideData("offer", () =>
    {
        if (relics == null) return;
        Offers?.Add(type, relics.Select(r => ModelRef(r)).ToArray());
    });

    internal void OfferRewards(RewardsSet set) => SideData("offer", () =>
    {
        var offers = Offers;
        if (offers == null || (set.Player != null && !IsLocal(set.Player))) return;
        var items = new List<object?>();
        foreach (var reward in set.Rewards)
        {
            object? what = reward switch
            {
                GoldReward gold => gold.Amount,
                RelicReward relic => ModelRef(relic.Relic),
                PotionReward potion => ModelRef(potion.Potion),
                SpecialCardReward special => special.ToSerializable().SpecialCard?.Id is { } id ? EntryRef(id.Entry) : null,
                _ => null,
            };
            object type = RewardCode(reward);
            items.Add(what == null ? new CArray { type } : new CArray { type, what });
        }
        offers.Add(OfferType.Rewards, items.ToArray());
    });

    private static object RewardCode(Reward reward) => reward switch
    {
        CardReward => (int)RewardType.Card,
        GoldReward => (int)RewardType.Gold,
        PotionReward => (int)RewardType.Potion,
        RelicReward => (int)RewardType.Relic,
        CardRemovalReward => (int)RewardType.RemoveCard,
        SpecialCardReward => (int)RewardType.SpecialCard,
#if STS2_0113_OR_LATER
        CardUpgradeReward => (int)TapeRecords.CardUpgradeRewardType,
#endif
        _ => reward.GetType().Name,
    };

    internal void OfferShop(MerchantInventory inventory) => SideData("offer", () =>
    {
        var offers = Offers;
        if (offers == null || !IsLocal(inventory.Player)) return;
        var items = new List<object?>();
        void Cards(IReadOnlyList<MerchantCardEntry>? list, ShopEntryKind kind)
        {
            if (list == null) return;
            foreach (var e in list) items.Add(Entry(kind, CardRef(e.CreationResult?.Card), e, e.IsOnSale));
        }
        Cards(inventory.CharacterCardEntries, ShopEntryKind.CharacterCard);
        Cards(inventory.ColorlessCardEntries, ShopEntryKind.ColorlessCard);
        foreach (var e in inventory.RelicEntries ?? Array.Empty<MerchantRelicEntry>()) items.Add(Entry(ShopEntryKind.Relic, ModelRef(e.Model), e, false));
        foreach (var e in inventory.PotionEntries ?? Array.Empty<MerchantPotionEntry>()) items.Add(Entry(ShopEntryKind.Potion, ModelRef(e.Model), e, false));
        if (inventory.CardRemovalEntry is { } removal) items.Add(Entry(ShopEntryKind.CardRemoval, null, removal, false));
        offers.Add(OfferType.Shop, items.ToArray());

        static CArray Entry(ShopEntryKind kind, object? model, MerchantEntry entry, bool onSale)
        {
            var a = new CArray { (int)kind, model, entry.Cost };
            if (!entry.IsStocked) a.Add(2);
            else if (onSale) a.Add(1);
            return a;
        }
    });

    internal void OfferEventOptions(EventModel ev, IEnumerable<EventOption>? options) => SideData("offer", () =>
    {
        var offers = Offers;
        if (offers == null || options == null || (ev.Owner != null && !IsLocal(ev.Owner))) return;
        var items = new List<object?>();
        foreach (var o in options)
        {
            string key = OfferLog.ShortEventKey(ev.Id.Entry, o.TextKey ?? "");
            if (o.Relic == null && !o.IsLocked) items.Add(key);
            else
            {
                var a = new CArray { key, ModelRef(o.Relic) };
                if (o.IsLocked) a.Add(true);
                items.Add(a);
            }
        }
        offers.Add(OfferType.EventOptions, items.ToArray());
    });
}
