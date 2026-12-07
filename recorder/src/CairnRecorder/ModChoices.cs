using System.Collections;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using Spgn;
using SpgnWriter;

namespace CairnRecorder;

// spgn-spec cairn.md E13 part E: record kind 16, ModChoice. A screen a mod pushes onto the overlay stack is watched
// through its TaskCompletionSource<> fields; when one completes, its result is written, unless a Choice record (kind 2)
// from the same player is written while the screen is open (the mod synced the pick itself).

/// <summary>Who opened a pushed screen, from the stack at <c>NOverlayStack.Push</c>.</summary>
internal static class ModScreenWatch
{
    private const BindingFlags InstanceFields =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private static readonly Assembly GameAssembly = typeof(NOverlayStack).Assembly;

    /// <summary>Called from the <c>NOverlayStack.Push</c> postfix.</summary>
    internal static void OnPush(IOverlayScreen? screen)
    {
        var session = RecordingSession.Current;
        if (session == null || screen == null) return;
        try
        {
            var opener = FindOpener();
            if (opener is not { ViaChoice: false } o) return;
            var fields = TcsFields(screen.GetType()).ToList();
            session.OnModScreenPushed(screen, fields, RecorderConfig.Current.ModChoiceCallSite ? o.CallSite : null);
        }
        catch (Exception ex)
        {
            ModEntry.LogError($"Watching a pushed screen failed (its pick is not recorded): {ex.Message}");
        }
    }

    internal readonly record struct Opener(string CallSite, bool ViaChoice);

    /// <summary>
    /// The first stack frame whose type a loaded mod owns (not the game, Harmony, a Cairn mod or the runtime), or null
    /// when the game opened the screen by itself. <see cref="Opener.ViaChoice"/> is true when the push runs inside
    /// <c>CardSelectCmd</c> or <c>PlayerChoiceSynchronizer</c>: a Choice record (kind 2) covers it.
    /// </summary>
    internal static Opener? FindOpener()
    {
        string? callSite = null;
        bool viaChoice = false;
        foreach (var frame in new StackTrace(2, false).GetFrames())
        {
            MethodBase? method;
            try { method = Harmony.GetMethodFromStackframe(frame) ?? frame.GetMethod(); }
            catch { method = frame.GetMethod(); }
            var type = method?.DeclaringType;
            if (type == null) continue;
            var outer = type;
            while (outer.DeclaringType != null && outer.Name.StartsWith('<')) outer = outer.DeclaringType;
            if (type.Assembly == GameAssembly)
            {
                if (outer == typeof(CardSelectCmd) || outer == typeof(PlayerChoiceSynchronizer)) viaChoice = true;
                continue;
            }
            if (callSite != null || IsInfrastructure(type.Assembly)) continue;
            if (ModNetMessages.OwnerOf(type) == "") continue;
            string name = method!.Name;
            if (type != outer && type.Name.StartsWith('<') && type.Name.IndexOf('>') is var end and > 1) name = type.Name[1..end];
            callSite = $"{outer.FullName}.{name}";
        }
        return callSite == null ? null : new Opener(callSite, viaChoice);
    }

    private static bool IsInfrastructure(Assembly assembly)
    {
        string name = assembly.GetName().Name ?? "";
        return name.StartsWith("Cairn", StringComparison.Ordinal) || name.StartsWith("0Harmony", StringComparison.Ordinal)
            || name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal)
            || name is "mscorlib" or "netstandard" or "GodotSharp" or "MonoMod.Common" or "MonoMod.Utils"
            || name.StartsWith("MonoMod", StringComparison.Ordinal);
    }

    /// <summary>The screen's <c>TaskCompletionSource&lt;T&gt;</c> instance fields, on its type and its base types.</summary>
    internal static IEnumerable<FieldInfo> TcsFields(Type type)
    {
        for (var t = type; t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(InstanceFields))
                if (f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(TaskCompletionSource<>))
                    yield return f;
    }
}

internal sealed partial class RecordingSession
{
    /// <summary>A mod's screen whose tasks are watched, from its push until it is removed.</summary>
    private sealed class WatchedScreen
    {
        public required object Screen;
        public required string TypeName;
        public required ulong Owner;
        public required bool SeveralTasks;
        public required string? CallSite;
        public required Dictionary<int, long> RunRngBefore;
        public required Dictionary<ulong, IReadOnlyDictionary<int, long>> PlayerRngBefore;
        public bool Covered;
        public bool Completed;
    }

    private sealed record PendingModChoice(WatchedScreen Screen, CMap Record, TapeClock.Input? Input);

    private readonly List<WatchedScreen> _modScreens = new();
    private readonly List<PendingModChoice> _pendingModChoices = new();
    private bool _flushingModChoices;
    private bool _modChoiceTimer;

    /// <summary>A screen a mod opened was pushed: watch each of its tasks.</summary>
    public void OnModScreenPushed(object screen, IReadOnlyList<FieldInfo> fields, string? callSite) => Guarded("mod screen", () =>
    {
        var watched = new WatchedScreen
        {
            Screen = screen,
            TypeName = screen.GetType().FullName ?? screen.GetType().Name,
            Owner = GameFacts.LocalOwner(_state),
            SeveralTasks = fields.Count > 1,
            CallSite = callSite,
            RunRngBefore = GameFacts.RunRng(_state),
            PlayerRngBefore = GameFacts.PlayerRng(_state),
        };
        _modScreens.RemoveAll(w => ReferenceEquals(w.Screen, screen));
        _modScreens.Add(watched);
        if (fields.Count == 0)
        {
            Hold(watched, null, null, ModChoiceOutcome.NoTask, null);
            return;
        }
        foreach (var field in fields)
        {
            if (field.GetValue(screen) is not { } tcs
                || tcs.GetType().GetProperty(nameof(TaskCompletionSource<object>.Task))?.GetValue(tcs) is not Task task
                || task.IsCompleted)
                continue;
            string name = field.Name;
            // Synchronously, on the thread that completes the task (the game's, from the screen's button), before the
            // mod's own continuation applies the pick: the deck and RNG counters are still as they were at the pick.
            task.ContinueWith(done => OnModScreenTaskDone(watched, name, done), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    });

    /// <summary>A screen left the overlay stack: a Choice written after this no longer covers it.</summary>
    public void OnModScreenRemoved(object screen) => Guarded("mod screen", () =>
        _modScreens.RemoveAll(w => ReferenceEquals(w.Screen, screen)));

    private void OnModScreenTaskDone(WatchedScreen watched, string field, Task done) => Guarded("mod choice", () =>
    {
        if (watched.Covered) return;
        ModChoiceOutcome outcome = done.Status switch
        {
            TaskStatus.RanToCompletion => ModChoiceOutcome.Completed,
            TaskStatus.Canceled => ModChoiceOutcome.Cancelled,
            _ => ModChoiceOutcome.Faulted,
        };
        // A second task of a screen that already gave its pick is noise.
        if (outcome != ModChoiceOutcome.Completed && watched.Completed) return;
        CMap? result = null;
        TapeClock.Input? input = null;
        if (outcome == ModChoiceOutcome.Completed)
        {
            watched.Completed = true;
            object? value = done.GetType().GetProperty("Result")?.GetValue(done);
            result = ModChoiceValues.EncodeLive(value, _state.Players.FirstOrDefault(p => p.NetId == watched.Owner));
            input = _clock.TakeInput();
        }
        Hold(watched, watched.SeveralTasks ? field : null, result, outcome, input);
    });

    /// <summary>
    /// Keeps the record back until the next other record or a short timer, so a Choice the mod syncs right after its
    /// screen completes can still cover it.
    /// </summary>
    private void Hold(WatchedScreen watched, string? field, CMap? result, ModChoiceOutcome outcome, TapeClock.Input? input)
    {
        var runAfter = Moved(watched.RunRngBefore, GameFacts.RunRng(_state));
        var playerAfter = new Dictionary<ulong, IReadOnlyDictionary<int, long>>();
        foreach (var (id, after) in GameFacts.PlayerRng(_state))
        {
            var moved = Moved(watched.PlayerRngBefore.GetValueOrDefault(id), after);
            if (moved.Count > 0) playerAfter[id] = moved;
        }
        var record = TapeRecords.ModChoice(0, watched.Owner, watched.TypeName, field, result,
            outcome == ModChoiceOutcome.Completed ? null : (int)outcome, runAfter, playerAfter, watched.CallSite);
        _pendingModChoices.Add(new PendingModChoice(watched, record, input));
        StartModChoiceTimer();
    }

    private static Dictionary<int, long> Moved(IReadOnlyDictionary<int, long>? before, IReadOnlyDictionary<int, long> after) =>
        after.Where(kv => before == null || !before.TryGetValue(kv.Key, out var b) || b != kv.Value)
            .ToDictionary(kv => kv.Key, kv => kv.Value);

    private void StartModChoiceTimer()
    {
        if (_modChoiceTimer) return;
        try
        {
            if (Godot.Engine.GetMainLoop() is not Godot.SceneTree tree) return;
            _modChoiceTimer = true;
            tree.CreateTimer(0.5).Timeout += () =>
            {
                _modChoiceTimer = false;
                Guarded("mod choice", FlushModChoices);
            };
        }
        catch { _modChoiceTimer = false; /* the next record flushes it */ }
    }

    /// <summary>A Choice from <paramref name="owner"/>: it covers that player's open and held mod screens.</summary>
    private void CoverModScreens(ulong owner)
    {
        foreach (var w in _modScreens.Where(w => w.Owner == owner)) w.Covered = true;
        _pendingModChoices.RemoveAll(p =>
        {
            if (p.Screen.Owner != owner) return false;
            p.Screen.Covered = true;
            return true;
        });
    }

    /// <summary>Writes the held ModChoice records, in the order their screens finished.</summary>
    private void FlushModChoices()
    {
        if (_flushingModChoices || _pendingModChoices.Count == 0) return;
        _flushingModChoices = true;
        try
        {
            var held = _pendingModChoices.ToList();
            _pendingModChoices.Clear();
            foreach (var p in held)
            {
                if (p.Screen.Covered) continue;
                var record = p.Record;
                // The anchor is taken now, so anchors stay in the order records are written.
                var anchored = new CMap();
                foreach (var (key, value) in record) anchored.Add(key, key == 1 ? NextAnchor() : value);
                Emit(anchored, p.Input);
            }
        }
        finally
        {
            _flushingModChoices = false;
        }
    }
}
