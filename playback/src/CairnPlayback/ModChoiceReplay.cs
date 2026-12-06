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
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static async Task<bool> AnswerAsync(ReplayController c, ReplayStep step, ModChoiceRecord record)
    {
        string where = $"#{step.Record.Index} step {step.Number}";
        if (CoveringChoice(c, record) is { } choice)
        {
            c.Log.Line($"{where}: {record.Describe()} skipped: choice #{choice} answers the same screen (kind 2 wins).");
            return true;
        }
        if (!await SettleAsync(c, step)) return false;
        string shortName = ShortName(record);
        c.SetWaiting($"Waiting for {shortName}");
        var deadline = Time.GetTicksMsec() + (ulong)(TimeoutSeconds * 1000);
        bool leftForMap = false;
        while (true)
        {
            var found = await WaitForScreenAsync(c, record, leftForMap ? Left(deadline) : Math.Min(1, Left(deadline)));
            if (found is { } f) return await AnswerFoundAsync(c, step, record, f);
            if (leftForMap)
            {
                if (Left(deadline) > 0) continue;
                c.Diverge(step, "mod screen", $"the tape has a pick on {shortName} ({record.Result}) but no such screen waits for one");
                return false;
            }
            // The screen is not up. The pick is recorded when the screen's task completes, which can be before the
            // record of the input that opened the screen is written (seen: a shop purchase whose relic opens the
            // screen, recorded after the pick). So the screen may open only with a later input:
            // - a mod may open it once the player heads for the map (seen: after the opening event, once the map is
            //   open with travel enabled [source]). If the next input is the map vote, or the tape has no input left,
            //   leave the room for the map as the vote would.
            // - otherwise, hold the pick and go on: the next input opens the screen, and it is answered as soon as it is
            //   up. The replay stops before the input after that if it never came.
            var next = NextInput(c);
            if (next == null || next.Record is ActionRecord { TypeName: "NetVoteForMapCoordAction" })
            {
                leftForMap = true;
                c.Log.Line($"{where}: {shortName} is not up yet; leaving the room for the map, where the mod opens it.");
                await UiDriver.AdvanceToMapAsync(c, () => Find(record) != null);
                continue;
            }
            var held = new Held(step, record, next.Record.Index);
            c.HeldModChoice = held;
            c.Log.Line($"{where}: {shortName} is not up yet; the pick is held until a later input opens it (next input #{next.Record.Index}).");
            _ = WatchAsync(c, held);
            return true;
        }
    }

    /// <summary>A pick whose screen was not up when its record was reached: answered when the screen opens.</summary>
    internal sealed class Held
    {
        public Held(ReplayStep step, ModChoiceRecord record, int nextInput) { Step = step; Record = record; NextInput = nextInput; }
        public ReplayStep Step { get; }
        public ModChoiceRecord Record { get; }
        /// <summary>The record index of the first input after the pick: the one expected to open the screen.</summary>
        public int NextInput { get; }
        /// <summary>Null while waiting; then true when answered, false when answering failed (already reported).</summary>
        public bool? Result { get; set; }
    }

    /// <summary>Answers a held pick as soon as its screen is up, until the replay settles it or stops.</summary>
    private static async Task WatchAsync(ReplayController c, Held held)
    {
        Found? candidate = null;
        while (held.Result == null && ReferenceEquals(c.HeldModChoice, held))
        {
            if (!await c.WaitUntilAsync(() => true, 0)) return; // stopped
            var now = Find(held.Record);
            if (now is { } n && candidate is { } prev && ReferenceEquals(n.Tcs, prev.Tcs))
            {
                held.Result = await AnswerFoundAsync(c, held.Step, held.Record, n, pause: false);
                return;
            }
            candidate = now;
            await c.NextFrameAsync();
        }
    }

    /// <summary>
    /// Before a step past the input a held pick waits on (or at the end of the tape, <paramref name="step"/> null): waits
    /// for the pick to be answered, and stops the replay with the reason when its screen never came. True to go on.
    /// </summary>
    public static async Task<bool> SettleAsync(ReplayController c, ReplayStep? step)
    {
        if (c.HeldModChoice is not { } held) return true;
        if (step != null && step.Record.Index <= held.NextInput) return true;
        await c.WaitUntilAsync(() => held.Result != null, TimeoutSeconds);
        c.HeldModChoice = null;
        if (held.Result == true) return true;
        if (held.Result == null)
            c.Diverge(held.Step, "mod screen", $"the tape has a pick on {ShortName(held.Record)} ({held.Record.Result}), but no such screen "
                + $"opened before the input after #{held.NextInput}");
        return false;
    }

    private static async Task<bool> AnswerFoundAsync(ReplayController c, ReplayStep step, ModChoiceRecord record, Found f, bool pause = true)
    {
        string shortName = ShortName(record);
        var (value, error, offTape) = Resolve(f.Screen, f.ResultType, record);
        if (error != null)
        {
            c.Diverge(step, shortName, error, pause: pause);
            return false;
        }
        if (offTape != null) c.Diverge(step, shortName, offTape, pause: false);
        if (RestoreRng(record) is { } rngNote) c.Diverge(step, shortName, rngNote, pause: false);
        if (await ScreenAnswer.CompleteTaskAsync(c, f.Screen, f.Tcs, value) is { } failed)
        {
            c.Diverge(step, shortName, failed, pause: pause);
            return false;
        }
        c.Log.Line($"#{step.Record.Index} step {step.Number}: {record.Describe()} answered.");
        return true;
    }

    private static string ShortName(ModChoiceRecord record) => record.Screen[(record.Screen.LastIndexOf('.') + 1)..];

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

    /// <summary>The first input or choice step after this record, or null when the tape has none left.</summary>
    private static ReplayStep? NextInput(ReplayController c)
    {
        var steps = c.Script.Steps;
        for (int i = c.Cursor + 1; i < steps.Count; i++)
            if (steps[i].Role is StepRole.Input or StepRole.Choice) return steps[i];
        return null;
    }

    private static double Left(ulong deadline) => Math.Max(0, (deadline - (double)Time.GetTicksMsec()) / 1000);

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
        if (ScreenAnswer.FindWaiting() is not { } screen || screen.GetType().FullName != record.Screen) return null;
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
                        // The screen offers its own mutable copies (a mod may throw on a canonical model): give a
                        // copy of the same kind.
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
    /// Moves each recorded stream forward to its counter (rolls inside the screen, such as a reroll button
    /// that draws from a seeded stream). A stream ahead of the tape cannot be put back; that is returned as a note.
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
