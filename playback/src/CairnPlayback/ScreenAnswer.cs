using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Models;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// Answers a card selection screen that a mod shows itself, from the recorded choice.
/// <para>
/// The game asks Playback's card selector before it shows its own selection screens, but a mod can show a screen
/// directly and wait for it: Downfall's Guardian gem screen (its own screen) or Snecko's pool pick (the game's
/// choose-a-card screen, shown directly). When such a mod reports the pick through <c>PlayerChoiceSynchronizer</c>, the
/// choice is on the tape, but nothing asks Playback for it. This fallback answers the screen on top of the overlays the
/// way its own buttons do: it sets the result of the screen's one pending
/// <c>TaskCompletionSource&lt;IEnumerable&lt;CardModel&gt;&gt;</c> (the pattern of every card screen in the game) and
/// closes the screen if it does not close itself.
/// </para>
/// <para>
/// Recorded cards (deck, combat or mutable cards) are found without the screen. A recorded index needs the offered
/// cards in their order, which Playback reads only from the game's own screens (their <c>_cards</c> field); an index
/// choice on a mod's own screen is reported, not guessed.
/// </para>
/// </summary>
internal static class ScreenAnswer
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>Frames to wait for a screen to close itself after its result is set.</summary>
    private const int CloseFrames = 10;

    /// <summary>
    /// The screen on top of the overlays when it waits for a card selection and is not one Playback answers by its own
    /// code (card reward, relic and bundle screens).
    /// </summary>
    public static object? FindPending()
    {
        if (NOverlayStack.Instance?.Peek() is not { } screen) return null;
        if (screen is NCardRewardSelectionScreen or NChooseARelicSelection or NChooseABundleSelectionScreen) return null;
        return PendingCompletion(screen) != null ? screen : null;
    }

    /// <summary>
    /// The screen's one card-selection completion that has no result yet, in any field of its type or its base types.
    /// Null when there is none, or more than one, since then which one the screen waits on is a guess.
    /// </summary>
    internal static TaskCompletionSource<IEnumerable<CardModel>>? PendingCompletion(object screen)
    {
        var pending = AllFields(screen.GetType())
            .Where(f => f.FieldType == typeof(TaskCompletionSource<IEnumerable<CardModel>>))
            .Select(f => f.GetValue(screen) as TaskCompletionSource<IEnumerable<CardModel>>)
            .Where(t => t is { Task.IsCompleted: false })
            .Distinct()
            .ToList();
        return pending.Count == 1 ? pending[0] : null;
    }

    /// <summary>The offered cards in order, for the game's own card screens; null for any other screen.</summary>
    private static IReadOnlyList<CardModel>? KnownOptions(object screen) =>
        AllFields(screen.GetType())
            .FirstOrDefault(f => f.Name == "_cards"
                                 && (f.DeclaringType == typeof(NChooseACardSelectionScreen) || f.DeclaringType == typeof(NCardGridSelectionScreen)))
            ?.GetValue(screen) as IReadOnlyList<CardModel>;

    /// <summary>
    /// The options a recorded index choice picks, in the recorded order. No index is a skip. Null options means the
    /// screen's order is unknown.
    /// </summary>
    internal static (List<T>? Picked, string? Error) Pick<T>(IReadOnlyList<int> indexes, IReadOnlyList<T>? options, string screen)
    {
        if (indexes.Count == 0) return (new List<T>(), null);
        if (options == null)
            return (null, $"the tape has an index choice, but Playback does not know the order of {screen}'s cards (only the game's own card screens)");
        var bad = indexes.Where(i => i < 0 || i >= options.Count).ToList();
        if (bad.Count > 0) return (null, $"recorded index {string.Join(",", bad)} but {screen} offers {options.Count} cards");
        return (indexes.Select(i => options[i]).ToList(), null);
    }

    /// <summary>Answers the screen with the recorded choice. Null when done, else what went wrong.</summary>
    public static async Task<string?> AnswerAsync(ReplayController controller, object screen, Player player, NetPlayerChoiceResult recorded)
    {
        string name = screen.GetType().Name;
        if (PendingCompletion(screen) is not { } completion) return $"{name} is not waiting for a selection";
        List<CardModel> cards;
        if (recorded.type == PlayerChoiceType.Index)
        {
            var (picked, error) = Pick(recorded.indexes ?? new List<int>(), KnownOptions(screen), name);
            if (error != null) return error;
            cards = picked!;
        }
        else
        {
            try
            {
                var state = RunManager.Instance.DebugOnlyGetState()!;
                cards = PlayerChoiceResult.FromNetData(player, state, recorded).AsCards(recorded.type).ToList();
            }
            catch (Exception ex)
            {
                return $"could not resolve the recorded {recorded.type} choice for {name}: {ex.Message}";
            }
        }
        // The flags the game's choose-a-card screen sets on a pick or skip; other screens have no such fields.
        SetFlag(screen, "_screenComplete", true);
        if (cards.Count > 0) SetFlag(screen, "_cardSelected", true);
        completion.TrySetResult(cards);
        // The game's screens close themselves once their result is taken; a mod's screen may close only from its own
        // buttons (Downfall's gem screen). Close it if it is still on top after a few frames.
        for (int i = 0; i < CloseFrames && ReferenceEquals(NOverlayStack.Instance?.Peek(), screen); i++)
            await controller.NextFrameAsync();
        if (ReferenceEquals(NOverlayStack.Instance?.Peek(), screen) && screen is IOverlayScreen overlay)
            NOverlayStack.Instance!.Remove(overlay);
        return null;
    }

    private static void SetFlag(object screen, string field, bool value)
    {
        var f = AllFields(screen.GetType()).FirstOrDefault(x => x.Name == field && x.FieldType == typeof(bool));
        f?.SetValue(screen, value);
    }

    private static IEnumerable<FieldInfo> AllFields(Type? type)
    {
        for (; type != null && type != typeof(object); type = type.BaseType)
            foreach (var f in type.GetFields(Fields))
                yield return f;
    }
}
