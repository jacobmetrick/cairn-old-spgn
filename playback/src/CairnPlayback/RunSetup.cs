using System.Reflection;
using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;
using Spgn;

namespace CairnPlayback;

/// <summary>Everything needed to start a run that matches a tape header, plus where each value came from.</summary>
internal sealed class RunPlan
{
    public required string Seed { get; init; }
    /// <summary>The character of the player whose view the replay shows (the recording player in co-op).</summary>
    public required CharacterModel Character { get; init; }
    /// <summary>Every player's character, in slot order. One entry in single player.</summary>
    public required List<CharacterModel> Characters { get; init; }
    /// <summary>Co-op: every player's net ID in slot order; empty in single player.</summary>
    public IReadOnlyList<ulong> PlayerIds { get; init; } = Array.Empty<ulong>();
    /// <summary>Co-op: the recording player, whom the replay shows and drives through the UI.</summary>
    public ulong LocalPlayerId { get; init; } = RunSetup.SingleplayerNetId;
    public bool IsCoop => PlayerIds.Count > 1;
    /// <summary>Each player's unlocks, in slot order (one entry in single player); see <see cref="RunUnlocks"/>.</summary>
    public required List<MegaCrit.Sts2.Core.Unlocks.UnlockState> PlayerUnlocks { get; init; }
    public required int Ascension { get; init; }
    public required GameMode GameMode { get; init; }
    public required bool IsCustom { get; init; }
    public required List<ActModel> Acts { get; init; }
    public required List<ModifierModel> Modifiers { get; init; }
    /// <summary>Human-readable notes on inferred or missing setup, shown in the replay log.</summary>
    public List<string> Notes { get; } = new();
}

internal static class RunSetup
{
    /// <summary>Net ID of the local player in a singleplayer run (<c>NetSingleplayerGameService.NetId</c>).</summary>
    public const ulong SingleplayerNetId = 1;

    /// <summary>Builds the run plan, or throws with a reason the recording cannot be replayed in this build.</summary>
    public static RunPlan Plan(ReplayScript script)
    {
        var source = script.Source;
        bool multiplayer = source.Multiplayer || source.PlayerCount > 1 || source.Characters.Count > 1;
        if (multiplayer)
            RequireCoopReplayable(script);
        else if (source.Characters.Count != 1)
            throw new NotSupportedException($"Expected one character, the recording lists {source.Characters.Count}.");

        var characters = source.Characters.Select(id => ModelDb.GetByIdOrNull<CharacterModel>(ModelId.Deserialize(id))
            ?? throw new NotSupportedException($"This game build has no character {id}.")).ToList();
        int localSlot = multiplayer ? script.SlotOf(script.LocalPlayerId!.Value) : 0;
        var character = characters[localSlot];

        var notes = new List<string>();
        if (multiplayer)
            notes.Add($"Co-op run of {characters.Count} players, shown from player {localSlot + 1}'s view" + (script.ViewsAnotherPlayer ? $" (player {script.SlotOf(script.RecordingPlayerId!.Value) + 1} recorded the tape; their decisions are sent as their messages)" : " (the recording player)") + ". " +
                "Every player's inputs come from the tape; the replay runs as the host of a lobby with no one else in it.");
        var (mode, isCustom) = source.GameModeName is { } name
            ? MapGameModeName(name, notes)
            : MapGameMode(source.GameVersion, source.GameModeValue ?? 1, notes);

        var history = FindRunHistory(source.Seed);
        var modifiers = new List<ModifierModel>();
        foreach (string id in source.Modifiers)
        {
            var model = ModelDb.GetByIdOrNull<ModifierModel>(ModelId.Deserialize(id));
            if (model == null)
                throw new NotSupportedException($"This game has no modifier {id}. Modded modifiers need their mod loaded at the recorded version.");
            var mutable = (ModifierModel)model.ToMutable();
            ApplyModifierProps(mutable, id, history?.Root, notes);
            modifiers.Add(mutable);
        }
        var recordedMods = source.Mods.Where(m => !m.IsRunMetadata && !RecordingOnlyMods.Contains(m.Id)).ToList();
        if (recordedMods.Count > 0)
            notes.Add("Recorded with gameplay mods loaded: " + string.Join(", ", recordedMods.Select(m => $"{m.Id} {m.Version}")) + ". Their effect, if any, is not reproduced unless the same mod versions are loaded now.");
        if (SpirebirdResetPolicy.From(source.Mods) is { } resetPolicy)
            notes.Add(resetPolicy.Describe());

        var playerIds = multiplayer ? script.PlayerIds : new[] { SingleplayerNetId };
        var playerUnlocks = RunUnlocks.For(script, playerIds, notes);

        var acts = ActsFromRunHistory(history, notes);
        if (acts == null)
        {
            // The lobby picks the acts from the union of every player's unlocks (StartRunLobby.GetUnlockState).
            var rng = new Rng(StringHelper.GetDeterministicHashCode(source.Seed), "act_selection");
            acts = ActModel.GetRandomList(rng, new UnlockState(playerUnlocks), isMultiplayer: multiplayer).ToList();
            notes.Add("Act order: no run-history file found for this seed, so the acts were generated the way the game does at embark. This can differ from the recorded run.");
        }

        var plan = new RunPlan
        {
            Seed = source.Seed,
            Character = character,
            Characters = characters,
            PlayerIds = multiplayer ? script.PlayerIds : Array.Empty<ulong>(),
            LocalPlayerId = multiplayer ? script.LocalPlayerId!.Value : SingleplayerNetId,
            PlayerUnlocks = playerUnlocks,
            Ascension = source.Ascension,
            GameMode = mode,
            IsCustom = isCustom,
            Acts = acts,
            Modifiers = modifiers,
        };
        plan.Notes.AddRange(notes);
        return plan;
    }

    /// <summary>
    /// A co-op recording replays only from a Cairn Recorder tape: it is the only format that records what teammates
    /// did out of combat (their messages, kind 13) and who owns each claim, purchase and rest option. Throws with the
    /// reason otherwise.
    /// </summary>
    internal static void RequireCoopReplayable(ReplayScript script)
    {
        var source = script.Source;
        if (source.Format == "codex")
            throw new NotSupportedException($"This Spire Codex journal is a {source.PlayerCount}-player run. Co-op journals cannot be replayed yet; replay the run's Cairn Recorder tape instead.");
        if (script.Tape is not { } tape || tape.Header.Producer != TapeProducer.Ours)
            throw new NotSupportedException("This co-op tape was not written by Cairn Recorder. Other recorders do not record teammates' rewards, purchases and event choices, so their co-op tapes cannot be replayed; replay the run's Cairn Recorder tape instead.");
        if (!script.IsCoop)
            throw new NotSupportedException("This co-op tape does not say which player recorded it (no per-player states), so it cannot be replayed.");
        if (source.Characters.Count != script.PlayerIds.Count)
            throw new NotSupportedException($"The tape lists {source.Characters.Count} characters but {script.PlayerIds.Count} players.");
    }

    /// <summary>Mods that only record or replay and do not change the run.</summary>
    private static readonly HashSet<string> RecordingOnlyMods = new(StringComparer.OrdinalIgnoreCase)
    {
        "spirebird_stats", "STS2ModManager", "SpgnRecorder", "CairnRecorder", "SpgnReplay", "CairnPlayback", "SpireCodex", "BaseLib", "BaseLibCompatibilityHelper",
    };

    /// <summary>
    /// Spire Codex writes the game mode as text (<c>standard</c> in the test journal). Other names are matched to the
    /// game's <c>GameMode</c> enum by name; <c>custom</c> is read as a standard-mode custom run (inferred, untested).
    /// </summary>
    private static (GameMode, bool) MapGameModeName(string name, List<string> notes)
    {
        if (name.Equals("custom", StringComparison.OrdinalIgnoreCase))
        {
            notes.Add("Game mode: \"custom\" is replayed as a standard-mode custom run (inferred).");
            return (GameMode.Standard, true);
        }
        if (Enum.TryParse<GameMode>(name, ignoreCase: true, out var mode) && mode != 0) return (mode, false);
        notes.Add($"Game mode: unknown recorded name \"{name}\"; replaying as standard.");
        return (GameMode.Standard, false);
    }

    /// <summary>
    /// v0.111 recorded custom runs as GameMode 3; v0.113 has GameMode 3 = Dread and a separate custom flag.
    /// The mapping for v0.111 is inferred from the tapes: standard runs record 1 and Sealed Deck custom runs record 3.
    /// </summary>
    private static (GameMode, bool) MapGameMode(string version, int recorded, List<string> notes)
    {
        bool legacy = version.StartsWith("v0.111", StringComparison.Ordinal) || version.StartsWith("v0.110", StringComparison.Ordinal);
        if (legacy)
        {
            switch (recorded)
            {
                case 1: return (GameMode.Standard, false);
                case 2: return (GameMode.Daily, false);
                case 3:
                    notes.Add("Game mode: recorded value 3 is read as a v0.111 custom run (inferred) and replayed as a standard-mode custom run.");
                    return (GameMode.Standard, true);
            }
        }
        if (Enum.IsDefined(typeof(GameMode), recorded) && recorded != 0)
            return ((GameMode)recorded, false);
        notes.Add($"Game mode: unknown recorded value {recorded}; replaying as standard.");
        return (GameMode.Standard, false);
    }

    /// <summary>Looks for a run-history file with the tape's seed in every profile, read-only.</summary>
    /// <summary>The game's run-history file for this seed (its name and root object), or null.</summary>
    private static (string Name, JsonElement Root)? FindRunHistory(string seed)
    {
        foreach (string path in RunHistoryFiles())
        {
            try
            {
                string text = File.ReadAllText(path);
                if (!text.Contains($"\"{seed}\"", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.GetProperty("seed").GetString() != seed) continue;
                return (Path.GetFileName(path), doc.RootElement.Clone());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // Unreadable or older-format history files are skipped.
            }
        }
        return null;
    }

    private static List<ActModel>? ActsFromRunHistory((string Name, JsonElement Root)? history, List<string> notes)
    {
        if (history is not { } h) return null;
        try
        {
            var acts = h.Root.GetProperty("acts").EnumerateArray()
                .Select(a => ModelDb.GetByIdOrNull<ActModel>(ModelId.Deserialize(a.GetString()!)))
                .ToList();
            if (acts.Any(a => a == null))
            {
                notes.Add($"Act order: {h.Name} lists an act this build does not have; ignoring it.");
                return null;
            }
            notes.Add($"Act order from run history {h.Name}: {string.Join(", ", acts.Select(a => a!.Id))}.");
            return acts!;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// A modifier's saved settings, which the tape does not record: a custom run's "character cards" modifier names the
    /// character whose cards it adds (confirmed on 25_11_2026_1P: <c>CharacterModel</c> = Regent, in the run-history
    /// file's <c>modifiers[].props.model_ids</c> only). Those model-ID properties are copied from the run history. A
    /// modifier that needs one the history cannot give stops the replay with the reason.
    /// </summary>
    private static void ApplyModifierProps(ModifierModel modifier, string id, JsonElement? history, List<string> notes)
    {
        if (history is { } root && root.TryGetProperty("modifiers", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in list.EnumerateArray())
            {
                if (!entry.TryGetProperty("id", out var eid) || eid.GetString() != id) continue;
                if (!entry.TryGetProperty("props", out var props) || !props.TryGetProperty("model_ids", out var ids)) break;
                foreach (var prop in ids.EnumerateArray())
                {
                    string? name = prop.TryGetProperty("name", out var n) ? n.GetString() : null;
                    string? value = prop.TryGetProperty("value", out var v) ? v.GetString() : null;
                    var property = name == null ? null : modifier.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (property?.CanWrite != true || property.PropertyType != typeof(ModelId) || value == null) continue;
                    property.SetValue(modifier, ModelId.Deserialize(value));
                    notes.Add($"Modifier {id}: {name} = {value}, from the run history.");
                }
                break;
            }
        }
        if (modifier is MegaCrit.Sts2.Core.Models.Modifiers.CharacterCards cards)
        {
            try { _ = cards.CharacterModel; }
            catch (InvalidOperationException)
            {
                throw new NotSupportedException($"This custom run's {id} modifier adds another character's cards, and the tape does not say whose. " +
                    "The game's run-history file for this seed has it; replay on the computer that played the run.");
            }
        }
    }

    private static IEnumerable<string> RunHistoryFiles()
    {
        string root = OS.GetUserDataDir();
        if (!Directory.Exists(root)) yield break;
        foreach (string dir in Directory.EnumerateDirectories(root, "history", SearchOption.AllDirectories))
            foreach (string file in Directory.EnumerateFiles(dir, "*.run"))
                yield return file;
    }

    /// <summary>Starts the run without saving: no current-run save, run history, progress or achievements.</summary>
    public static Task<RunState> Start(RunPlan plan)
    {
        if (plan.IsCoop) return StartCoop(plan);
        var player = Player.CreateForNewRun(plan.Character, plan.PlayerUnlocks[0], SingleplayerNetId);
        return NGame.Instance!.StartNewSingleplayerRun(
            player, shouldSave: false, plan.Acts, plan.Modifiers, plan.Seed, plan.GameMode, plan.IsCustom, plan.Ascension);
    }

    private static readonly System.Reflection.MethodInfo? StartRunMethod =
        typeof(NGame).GetMethod("StartRun", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>
    /// Starts a new co-op run with every recorded player, under <see cref="ReplayHostService"/>, without saving. The
    /// steps are <c>NGame.StartNewMultiplayerRun</c>'s, with <c>RunManager.SetUpTest</c> in place of
    /// <c>SetUpNewMultiplayer</c> (which needs a Steam lobby): the same set-up plus <c>GenerateRooms</c>, with combat
    /// state sync off (there are no peers to sync with).
    /// </summary>
    private static async Task<RunState> StartCoop(RunPlan plan)
    {
        var players = plan.PlayerIds.Select((id, slot) => Player.CreateForNewRun(plan.Characters[slot], plan.PlayerUnlocks[slot], id)).ToList();
        var state = RunState.CreateForNewRun(players, plan.Acts.Select(a => a.ToMutable()).ToList(), plan.Modifiers,
            plan.GameMode, plan.IsCustom, plan.Ascension, plan.Seed);
        var service = new ReplayHostService(plan.LocalPlayerId);
        RunManager.Instance.SetUpTest(state, service, disableCombatStateSync: true, shouldSave: false);
        RunManager.Instance.GenerateRooms();
        if (StartRunMethod == null) throw new MissingMethodException(nameof(NGame), "StartRun");
        await (Task)StartRunMethod.Invoke(NGame.Instance, new object[] { state })!;
        return state;
    }
}
