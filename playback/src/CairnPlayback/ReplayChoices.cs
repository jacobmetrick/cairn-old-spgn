using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace CairnPlayback;

/// <summary>A choice the game is waiting for, raised by <see cref="ReplaySelector"/>.</summary>
internal sealed class ChoiceRequest
{
    public required string Description { get; init; }
    /// <summary>Applies a recorded choice; returns an error message when it cannot be applied.</summary>
    public required Func<NetPlayerChoiceResult, string?> Fulfil { get; init; }
    /// <summary>The cards offered, in the order index choices refer to.</summary>
    public IReadOnlyList<CardModel> Options { get; init; } = Array.Empty<CardModel>();
    public int MinSelect { get; init; }
    public int MaxSelect { get; init; }
}

/// <summary>
/// Hands recorded choices to the game. The game asks through <see cref="ReplaySelector"/> (card selection, which
/// the game routes to automated selectors before showing any screen); the controller answers in tape order.
/// </summary>
internal sealed class ChoiceBroker
{
    private readonly Queue<ChoiceRequest> _pending = new();

    public bool HasPending => _pending.Count > 0;

    public ChoiceRequest? Peek() => _pending.Count > 0 ? _pending.Peek() : null;

    public void Enqueue(ChoiceRequest request) => _pending.Enqueue(request);

    public ChoiceRequest Dequeue() => _pending.Dequeue();

    public void Clear() => _pending.Clear();
}

/// <summary>
/// An automated card selector pushed onto the local player's <c>CardSelectorStack</c> for the replay. The game
/// consults it in place of selection screens (the same hook its AutoSlay bot uses). Each request waits until the
/// replay cursor reaches the matching choice record.
/// </summary>
internal sealed class ReplaySelector : ICardSelector
{
    private readonly ChoiceBroker _broker;
    private readonly Player _player;

    public ReplaySelector(ChoiceBroker broker, Player player)
    {
        _broker = broker;
        _player = player;
    }

    public Task<IEnumerable<CardModel>> GetSelectedCards(IEnumerable<CardModel> options, int minSelect, int maxSelect)
    {
        var list = options.ToList();
        var tcs = new TaskCompletionSource<IEnumerable<CardModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _broker.Enqueue(new ChoiceRequest
        {
            Description = $"select {minSelect}-{maxSelect} of {list.Count} cards",
            Options = list,
            MinSelect = minSelect,
            MaxSelect = maxSelect,
            Fulfil = recorded =>
            {
                var (cards, error) = Resolve(recorded, list);
                if (error != null) return error;
                // An empty selection is how the selection screens report a cancel (a Smith closed without upgrading:
                // the rest option then returns unused). Recorded as an empty choice, so hand the game the same.
                if (cards.Count == 0)
                {
                    tcs.TrySetResult(cards);
                    return null;
                }
                if (cards.Count < minSelect || cards.Count > maxSelect)
                    return $"recorded {cards.Count} card(s), the game allows {minSelect}-{maxSelect}";
                tcs.TrySetResult(cards);
                return null;
            },
        });
        return tcs.Task;
    }

    /// <summary>
    /// Only used when no card reward screen is shown. Index i below the card count picks that card; above it picks
    /// an alternative (the encoding <c>CardReward</c> itself uses); an empty index list skips.
    /// </summary>
    public CardRewardSelection GetSelectedCardReward(IReadOnlyList<CardCreationResult> options, IReadOnlyList<CardRewardAlternative> alternatives)
    {
        // This call is synchronous in the game, so it cannot wait for the cursor. Returning a skip would change the
        // run; the controller avoids this path by letting the reward screen open instead.
        throw new InvalidOperationException("Cairn Playback: synchronous card reward selection is not supported.");
    }

    private (List<CardModel> Cards, string? Error) Resolve(NetPlayerChoiceResult recorded, List<CardModel> options)
    {
        if (recorded.type == PlayerChoiceType.Index)
        {
            var indexes = recorded.indexes ?? new List<int>();
            var bad = indexes.Where(i => i < 0 || i >= options.Count).ToList();
            if (bad.Count > 0) return (new(), $"recorded index {string.Join(",", bad)} but the game offers {options.Count} cards");
            return (indexes.Select(i => options[i]).ToList(), null);
        }
        IEnumerable<CardModel> chosen;
        try
        {
            var state = RunManager.Instance.DebugOnlyGetState()!;
            chosen = PlayerChoiceResult.FromNetData(_player, state, recorded).AsCards(recorded.type);
        }
        catch (Exception ex)
        {
            return (new(), $"could not resolve recorded {recorded.type} choice: {ex.Message}");
        }
        var result = new List<CardModel>();
        var remaining = new List<CardModel>(options);
        foreach (var card in chosen)
        {
            var match = remaining.FirstOrDefault(o => ReferenceEquals(o, card))
                ?? remaining.FirstOrDefault(o => o.Id == card.Id && o.CurrentUpgradeLevel == card.CurrentUpgradeLevel)
                ?? remaining.FirstOrDefault(o => o.Id == card.Id);
            if (match == null) return (new(), $"recorded card {card.Id} is not among the {options.Count} cards offered");
            result.Add(match);
            remaining.Remove(match);
        }
        return (result, null);
    }
}
