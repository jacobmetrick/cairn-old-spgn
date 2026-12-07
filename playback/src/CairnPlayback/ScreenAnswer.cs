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
/// Answers a selection screen that a mod shows itself, the way the screen's own buttons do.
/// <para>
/// The game asks Playback's card selector before it shows its own selection screens, but a mod can show a screen
/// directly and wait for it: Downfall's Guardian gem screen (its own screen) or Snecko's pool pick (the game's
/// choose-a-card screen, shown directly). Every selection screen in the game waits on one
/// <c>TaskCompletionSource</c> for its result, and mods copy that pattern.
/// </para>
/// <para>
/// Completing a screen (<see cref="CompleteAsync{TResult}"/>) is kept apart from where the answer comes from, so any
/// source can use it. Today the source is a choice record the mod reported through <c>PlayerChoiceSynchronizer</c>
/// (<see cref="AnswerAsync"/>). The second is the ModChoice record, kind 16 (spgn-spec E13 part E), which
/// <see cref="ModChoiceReplay"/> answers.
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

    // ---------------------------------------------------------------- finding the screen

    /// <summary>Screens Playback answers by their own code: card reward, relic and bundle screens.</summary>
    private static bool AnsweredElsewhere(object screen) =>
        screen is NCardRewardSelectionScreen or NChooseARelicSelection or NChooseABundleSelectionScreen;

    /// <summary>
    /// The screen on top of the overlays when it waits for a card selection and is not one Playback answers by its own
    /// code.
    /// </summary>
    public static object? FindPending()
    {
        if (NOverlayStack.Instance?.Peek() is not { } screen || AnsweredElsewhere(screen)) return null;
        return Pending<IEnumerable<CardModel>>(screen) != null ? screen : null;
    }

    /// <summary>
    /// The screen on top of the overlays when it waits on a task of any result type, and is not one Playback answers
    /// by its own code. A replay must not move on to the next input past it: closing the overlay makes the mod cancel
    /// its own task (ARAM: Mayhem's rune screen, whose task returns one relic).
    /// </summary>
    public static object? FindWaiting()
    {
        if (NOverlayStack.Instance?.Peek() is not { } screen || AnsweredElsewhere(screen)) return null;
        return PendingTasks(screen).Any() ? screen : null;
    }

    /// <summary>
    /// The screen's one <c>TaskCompletionSource&lt;TResult&gt;</c> with no result yet, in any field of its type or its
    /// base types. Null when there is none, or more than one, since then which one the screen waits on is a guess.
    /// </summary>
    internal static TaskCompletionSource<TResult>? Pending<TResult>(object screen)
    {
        var pending = AllFields(screen.GetType())
            .Where(f => f.FieldType == typeof(TaskCompletionSource<TResult>))
            .Select(f => f.GetValue(screen) as TaskCompletionSource<TResult>)
            .Where(t => t is { Task.IsCompleted: false })
            .Distinct()
            .ToList();
        return pending.Count == 1 ? pending[0] : null;
    }

    /// <summary>Names of the screen's fields that hold a <c>TaskCompletionSource</c> of any type with no result yet.</summary>
    internal static IEnumerable<string> PendingTasks(object screen) =>
        AllFields(screen.GetType())
            .Where(f => f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(TaskCompletionSource<>))
            .Where(f => f.GetValue(screen) is { } tcs
                        && tcs.GetType().GetProperty(nameof(TaskCompletionSource<object>.Task))?.GetValue(tcs) is Task { IsCompleted: false })
            .Select(f => f.Name);

    // ---------------------------------------------------------------- completing it (any answer source)

    /// <summary>
    /// Completes the screen's one pending <c>TaskCompletionSource&lt;TResult&gt;</c> with <paramref name="result"/>, as
    /// its own buttons do, and closes the screen if it is still on top a few frames later. Returns only once the screen
    /// has left the top of the overlays, so the replay does not move on past it. Null when done, else what went wrong.
    /// </summary>
    public static async Task<string?> CompleteAsync<TResult>(ReplayController controller, object screen, TResult result, bool picked)
    {
        string name = screen.GetType().Name;
        if (Pending<TResult>(screen) is not { } completion)
            return $"{name} is not waiting for a {typeof(TResult).Name} result";
        // The flags the game's choose-a-card and relic screens set on a pick or skip; other screens have no such fields.
        SetFlag(screen, "_screenComplete", true);
        if (picked)
        {
            SetFlag(screen, "_cardSelected", true);
            SetFlag(screen, "_relicSelected", true);
        }
        completion.TrySetResult(result);
        await CloseIfStillUpAsync(controller, screen);
        return null;
    }

    /// <summary>
    /// Completes one <c>TaskCompletionSource&lt;T&gt;</c> of the screen, of any <c>T</c>, with <paramref name="value"/>, as its
    /// own buttons do, and closes the screen if it is still on top a few frames later (the ModChoice record, kind 16,
    /// whose result type is known only at run time). Null when done, else what went wrong.
    /// </summary>
    public static async Task<string?> CompleteTaskAsync(ReplayController controller, object screen, object completion, object? value)
    {
        string name = screen.GetType().Name;
        bool set;
        try
        {
            set = (bool)completion.GetType().GetMethod(nameof(TaskCompletionSource<object>.TrySetResult))!.Invoke(completion, new[] { value })!;
        }
        catch (Exception ex)
        {
            return $"completing {name}'s task failed: {(ex.InnerException ?? ex).Message}";
        }
        if (!set) return $"{name}'s task was already finished when Playback answered it";
        await CloseIfStillUpAsync(controller, screen);
        return null;
    }

    /// <summary>
    /// The game's screens close themselves once their result is taken; a mod's screen may close only from its own
    /// buttons. Closes it if it is still on top after a few frames.
    /// </summary>
    private static async Task CloseIfStillUpAsync(ReplayController controller, object screen)
    {
        for (int i = 0; i < CloseFrames && ReferenceEquals(NOverlayStack.Instance?.Peek(), screen); i++)
            await controller.NextFrameAsync();
        if (ReferenceEquals(NOverlayStack.Instance?.Peek(), screen) && screen is IOverlayScreen overlay)
            NOverlayStack.Instance!.Remove(overlay);
    }

    // ---------------------------------------------------------------- the answer from a choice record

    /// <summary>
    /// Answers a card screen with a recorded <c>PlayerChoiceSynchronizer</c> choice. Null when done, else what went
    /// wrong.
    /// </summary>
    public static async Task<string?> AnswerAsync(ReplayController controller, object screen, Player player, NetPlayerChoiceResult recorded)
    {
        string name = screen.GetType().Name;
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
        return await CompleteAsync<IEnumerable<CardModel>>(controller, screen, cards, picked: cards.Count > 0);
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
