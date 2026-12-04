using System.Collections;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Replays a pick on a mod's own screen (spgn-spec cairn.md E13 part E, record kind 16): waits for a screen of the
/// recorded type on the overlay stack, puts back the RNG counters that moved while the screen was open, and completes
/// the screen's task with the recorded result through <see cref="ScreenAnswer"/>'s rule (the mod's own code then
/// applies the pick and closes the screen). When a Choice record (kind 2) of the same player covers the same screen,
/// the Choice wins and this record is skipped.
/// </summary>
internal static class ModChoiceReplay
{
    private const double TimeoutSeconds = 10;
    private const int CloseFrames = 10;
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static async Task<bool> AnswerAsync(ReplayController c, ReplayStep step, ModChoiceRecord record)
    {
        string where = $"#{step.Record.Index} step {step.Number}";
        if (CoveringChoice(c, record) is { } choice)
        {
            c.Log.Line($"{where}: {record.Describe()} skipped: choice #{choice} answers the same screen (kind 2 wins).");
            return true;
        }
        string shortName = record.Screen[(record.Screen.LastIndexOf('.') + 1)..];
        c.SetWaiting($"Waiting for {shortName}");
        var deadline = Time.GetTicksMsec() + (ulong)(TimeoutSeconds * 1000);
        string? lastError = null;
        bool leftForMap = false;
        while (true)
        {
            // A mod may open its screen only once the player heads for the map: ARAM: Mayhem's first rune screen of a
            // run waits until the map is open with travel enabled after Neow [source]. The pick is recorded before the
            // map vote, so if the screen has not come within a second and the next input is that vote, leave the room
            // for the map as the vote would (it stops as soon as a mod's screen waits).
            var found = await WaitForScreenAsync(c, record, leftForMap ? Left(deadline) : Math.Min(1, Left(deadline)));
            if (found == null && !leftForMap && NextInputIsMapVote(c))
            {
                leftForMap = true;
                c.Log.Line($"{where}: {shortName} is not up yet; leaving the room for the map, where the mod opens it.");
                await UiDriver.AdvanceToMapAsync(c, () => Find(record) != null);
                continue;
            }
            if (found == null && !leftForMap && Left(deadline) > 0) continue;
            if (found is not { } f)
            {
                c.Diverge(step, "mod screen", lastError ?? $"the tape has a pick on {shortName} ({record.Result}) but no such screen waits for one");
                return false;
            }
            var (value, error, offTape) = Resolve(f.Screen, f.ResultType, record);
            if (error != null)
            {
                c.Diverge(step, shortName, error);
                return false;
            }
            if (offTape != null) c.Diverge(step, shortName, offTape, pause: false);
            if (RestoreRng(record) is { } rngNote) c.Diverge(step, shortName, rngNote, pause: false);
            bool set;
            try
            {
                set = (bool)f.Tcs.GetType().GetMethod(nameof(TaskCompletionSource<object>.TrySetResult))!.Invoke(f.Tcs, new[] { value })!;
            }
            catch (Exception ex)
            {
                c.Diverge(step, shortName, $"completing {f.Field.Name} failed: {ex.InnerException?.Message ?? ex.Message}");
                return false;
            }
            if (!set)
            {
                lastError = $"{shortName}.{f.Field.Name} was already finished when Playback answered it";
                continue;
            }
            // A mod's screen may close only from its own buttons; close it if it is still on top after a few frames.
            for (int i = 0; i < CloseFrames && ReferenceEquals(NOverlayStack.Instance?.Peek(), f.Screen); i++)
                await c.NextFrameAsync();
            if (ReferenceEquals(NOverlayStack.Instance?.Peek(), f.Screen) && f.Screen is IOverlayScreen overlay)
                NOverlayStack.Instance!.Remove(overlay);
            c.Log.Line($"{where}: {record.Describe()} answered.");
            return true;
        }
    }

    /// <summary>
    /// The index of a Choice record of the same player that follows this record before the next input, map move or
    /// boundary: the mod synced the pick itself, and that record answers the screen.
    /// </summary>
    private static int? CoveringChoice(ReplayController c, ModChoiceRecord record)
    {
        var steps = c.Script.Steps;
        for (int i = c.Cursor + 1; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s.Record is ChoiceRecord choice && choice.Owner == record.Owner) return s.Record.Index;
            if (s.Record is BoundaryRecord || s.Role is StepRole.Input or StepRole.Expected) return null;
        }
        return null;
    }

    private static double Left(ulong deadline) => Math.Max(0, (deadline - (double)Time.GetTicksMsec()) / 1000);

    /// <summary>True when the next input after this record is the local player's map vote.</summary>
    private static bool NextInputIsMapVote(ReplayController c)
    {
        var steps = c.Script.Steps;
        for (int i = c.Cursor + 1; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s.Role is not (StepRole.Input or StepRole.Choice)) continue;
            return s.Record is ActionRecord { TypeName: "NetVoteForMapCoordAction" };
        }
        return false;
    }

    private readonly record struct Found(object Screen, FieldInfo Field, object Tcs, Type ResultType);

    private static async Task<Found?> WaitForScreenAsync(ReplayController c, ModChoiceRecord record, double seconds)
    {
        var deadline = Time.GetTicksMsec() + (ulong)(seconds * 1000);
        Found? candidate = null;
        while (Time.GetTicksMsec() <= deadline)
        {
            var now = Find(record);
            if (now is { } n && candidate is { } prev && ReferenceEquals(n.Tcs, prev.Tcs)) return n;
            candidate = now;
            if (!await c.WaitUntilAsync(() => true, 0)) return null; // stopped
            await c.NextFrameAsync();
        }
        return null;
    }

    /// <summary>The top screen when it is of the recorded type and its task (the recorded field, or its only one) is pending.</summary>
    private static Found? Find(ModChoiceRecord record)
    {
        if (NOverlayStack.Instance?.Peek() is not { } screen || screen.GetType().FullName != record.Screen) return null;
        var pending = new List<Found>();
        for (var t = screen.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(Members))
            {
                if (!f.FieldType.IsGenericType || f.FieldType.GetGenericTypeDefinition() != typeof(TaskCompletionSource<>)) continue;
                if (record.Field != null && f.Name != record.Field) continue;
                if (f.GetValue(screen) is not { } tcs) continue;
                if (tcs.GetType().GetProperty(nameof(TaskCompletionSource<object>.Task))?.GetValue(tcs) is not Task { IsCompleted: false }) continue;
                pending.Add(new Found(screen, f, tcs, f.FieldType.GetGenericArguments()[0]));
            }
        return pending.Count == 1 ? pending[0] : null;
    }

    // ---------------------------------------------------------------- the result as the task's type

    /// <summary>
    /// The recorded result as a value of <paramref name="resultType"/>. <c>OffTape</c> notes a recorded model the screen
    /// does not offer (applied anyway, as a card reward is).
    /// </summary>
    internal static (object? Value, string? Error, string? OffTape) Resolve(object screen, Type resultType, ModChoiceRecord record)
    {
        var result = record.Result!;
        var (element, isList) = ElementType(resultType);
        var items = new List<object?>();
        string? offTape = null;
        var state = RunManager.Instance.DebugOnlyGetState();
        var owner = state?.Players.FirstOrDefault(p => p.NetId == record.Owner) ?? ReplayController.Me;
        switch (result.Type)
        {
            case ModChoiceValueType.None:
                break;
            case ModChoiceValueType.Models:
                var missing = new List<string>();
                foreach (var id in result.ModelIds)
                {
                    var model = Offered(screen, element, id);
                    if (model == null)
                    {
                        missing.Add(id);
                        try { model = ModelDb.GetByIdOrNull<AbstractModel>(ModelId.Deserialize(id)); }
                        catch { /* reported below */ }
                        // The screen offers its own copies (ARAM: Mayhem's runes are mutable, and the mod throws on a
                        // canonical one): give a copy of the same kind.
                        if (model is { IsCanonical: true } && OffersMutable(screen, element)) model = model.MutableClone();
                    }
                    if (model == null) return (null, $"the recorded model {id} does not exist in this build", null);
                    items.Add(model);
                }
                // A pick the first options lack is expected after a reroll inside the screen: a reroll draws from a
                // seeded stream, so the record's RNG keys show it. Without that it is a divergence.
                if (missing.Count > 0 && record.RunRng.Count == 0 && record.PlayerRng.Count == 0)
                    offTape = $"the screen does not offer {string.Join(", ", missing)}; the recorded pick is applied anyway";
                break;
            case ModChoiceValueType.DeckCards:
                var deck = owner?.Deck?.Cards;
                foreach (long i in result.Ints)
                {
                    if (deck == null || i < 0 || i >= deck.Count) return (null, $"deck index {i} is not in the deck ({deck?.Count ?? 0} cards)", null);
                    items.Add(deck[(int)i]);
                }
                break;
            case ModChoiceValueType.CombatCards:
                foreach (var (pile, index) in result.CombatCards)
                {
                    var cards = owner == null ? null : CardPile.Get((PileType)pile, owner)?.Cards;
                    if (cards == null || index < 0 || index >= cards.Count)
                        return (null, $"combat card {(PileType)pile}[{index}] does not exist ({cards?.Count ?? 0} cards there)", null);
                    items.Add(cards[index]);
                }
                break;
            case ModChoiceValueType.Int: items.Add(result.Int); break;
            case ModChoiceValueType.Bool: items.Add(result.Bool); break;
            case ModChoiceValueType.Text: items.Add(result.Text); break;
            case ModChoiceValueType.IntList: items.AddRange(result.Ints.Cast<object?>()); break;
            default:
                return (null, $"the recorded result has a type Playback cannot rebuild ({result})", null);
        }
        try
        {
            return (Build(resultType, element, isList, items), null, offTape);
        }
        catch (Exception ex)
        {
            return (null, $"the recorded result ({result}) does not fit {resultType.Name}: {ex.Message}", null);
        }
    }

    /// <summary>For a list-like type (<c>IEnumerable&lt;X&gt;</c>, <c>List&lt;X&gt;</c>, <c>X[]</c>, …), X and true; else the type itself.</summary>
    internal static (Type Element, bool IsList) ElementType(Type type)
    {
        if (type.IsArray) return (type.GetElementType()!, true);
        if (type == typeof(string) || !type.IsGenericType) return (type, false);
        var def = type.GetGenericTypeDefinition();
        if (def == typeof(IEnumerable<>) || def == typeof(List<>) || def == typeof(IList<>) || def == typeof(IReadOnlyList<>)
            || def == typeof(ICollection<>) || def == typeof(IReadOnlyCollection<>))
            return (type.GetGenericArguments()[0], true);
        return (type, false);
    }

    internal static object? Build(Type type, Type element, bool isList, IReadOnlyList<object?> items)
    {
        if (!isList)
            return items.Count == 0 ? (type.IsValueType ? Activator.CreateInstance(type) : null) : Convert1(items[0], type);
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
        foreach (var item in items) list.Add(Convert1(item, element));
        if (!type.IsArray) return list;
        var array = Array.CreateInstance(element, list.Count);
        list.CopyTo(array, 0);
        return array;
    }

    private static object? Convert1(object? value, Type type)
    {
        if (value == null || type.IsInstanceOfType(value)) return value;
        var target = Nullable.GetUnderlyingType(type) ?? type;
        return Convert.ChangeType(value, target);
    }

    /// <summary>True when the screen holds mutable models of the element type in a list member.</summary>
    private static bool OffersMutable(object screen, Type element) =>
        ListedModels(screen, element).Any(m => m.IsMutable);

    /// <summary>The model with this ID that the screen holds in a list member of matching element type, if any.</summary>
    private static AbstractModel? Offered(object screen, Type element, string id) =>
        ListedModels(screen, element).FirstOrDefault(m => m.Id.ToString() == id);

    private static IEnumerable<AbstractModel> ListedModels(object screen, Type element)
    {
        var found = new List<AbstractModel>();
        for (var t = screen.GetType(); t != null && t != typeof(object); t = t.BaseType)
        {
            var values = t.GetFields(Members).Select(f => (Func<object?>)(() => f.GetValue(screen)))
                .Concat(t.GetProperties(Members).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead)
                    .Select(p => (Func<object?>)(() => p.GetValue(screen))));
            foreach (var get in values)
            {
                object? v;
                try { v = get(); }
                catch { continue; }
                if (v is string || v is not IEnumerable list) continue;
                try
                {
                    foreach (var item in list)
                        if (item is AbstractModel m && element.IsInstanceOfType(m)) found.Add(m);
                }
                catch { /* a list that changed while read */ }
            }
        }
        return found;
    }

    // ---------------------------------------------------------------- RNG

    /// <summary>
    /// Moves each recorded stream forward to its counter (rolls inside the screen, such as ARAM: Mayhem's reroll on
    /// <c>Rng.Niche</c>). A stream ahead of the tape cannot be put back; that is returned as a note.
    /// </summary>
    private static string? RestoreRng(ModChoiceRecord record)
    {
        var state = RunManager.Instance.DebugOnlyGetState();
        if (state == null) return null;
        var notes = new List<string>();
        Advance(Streams(state.Rng), record.RunRng, "run", notes);
        foreach (var (id, counters) in record.PlayerRng)
            if (state.Players.FirstOrDefault(p => p.NetId == id) is { } player)
                Advance(Streams(player.PlayerRng), counters, "player", notes);
        return notes.Count == 0 ? null : "RNG ahead of the tape: " + string.Join(", ", notes);
    }

    private static void Advance(Dictionary<int, Rng> streams, IReadOnlyDictionary<int, long> recorded, string scope, List<string> notes)
    {
        foreach (var (type, counter) in recorded)
        {
            if (!streams.TryGetValue(type, out var rng)) continue;
            long live = rng.ToSerializable().counter;
            // Each Next* call counts once and draws once (game v0.114.0 Rng) [decompile].
            for (; live < counter; live++) rng.NextDouble();
            if (live > counter) notes.Add($"{scope} stream {type} at {live}, tape {counter}");
        }
    }

    /// <summary>A run or player RNG set's streams by type number, from its private dictionary.</summary>
    private static Dictionary<int, Rng> Streams(object? set)
    {
        var result = new Dictionary<int, Rng>();
        if (set == null) return result;
        for (var t = set.GetType(); t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(Members))
                if (f.GetValue(set) is IDictionary dict)
                    foreach (DictionaryEntry e in dict)
                        if (e.Value is Rng rng && e.Key is Enum key) result[Convert.ToInt32(key)] = rng;
        return result;
    }
}
