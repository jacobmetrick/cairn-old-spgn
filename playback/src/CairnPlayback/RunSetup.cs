using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Spgn;

namespace CairnPlayback;

/// <summary>Everything needed to start a run that matches a tape header, plus where each value came from.</summary>
internal sealed class RunPlan
{
    public required string Seed { get; init; }
    public required CharacterModel Character { get; init; }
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

    /// <summary>Builds the run plan, or throws with a reason the tape cannot be replayed in this build.</summary>
    public static RunPlan Plan(ReplaySource source)
    {
        if (source.Multiplayer || source.PlayerCount > 1)
            throw new NotSupportedException("Multiplayer recordings are not supported yet.");
        if (source.Characters.Count != 1)
            throw new NotSupportedException($"Expected one character, the recording lists {source.Characters.Count}.");

        var character = ModelDb.GetByIdOrNull<CharacterModel>(ModelId.Deserialize(source.Characters[0]))
            ?? throw new NotSupportedException($"This game build has no character {source.Characters[0]}.");

        var notes = new List<string>();
        var (mode, isCustom) = source.GameModeName is { } name
            ? MapGameModeName(name, notes)
            : MapGameMode(source.GameVersion, source.GameModeValue ?? 1, notes);

        var modifiers = new List<ModifierModel>();
        foreach (string id in source.Modifiers)
        {
            var model = ModelDb.GetByIdOrNull<ModifierModel>(ModelId.Deserialize(id));
            if (model == null)
                throw new NotSupportedException($"This game has no modifier {id}. Modded modifiers need their mod loaded at the recorded version.");
            modifiers.Add((ModifierModel)model.ToMutable());
        }
        var recordedMods = source.Mods.Where(m => !m.IsRunMetadata && !RecordingOnlyMods.Contains(m.Id)).ToList();
        if (recordedMods.Count > 0)
            notes.Add("Recorded with gameplay mods loaded: " + string.Join(", ", recordedMods.Select(m => $"{m.Id} {m.Version}")) + ". Their effect, if any, is not reproduced unless the same mod versions are loaded now.");
        if (SpirebirdResetPolicy.From(source.Mods) is { } resetPolicy)
            notes.Add(resetPolicy.Describe());

        var unlocks = SaveManager.Instance.GenerateUnlockStateFromProgress();
        notes.Add("Unlock state comes from your current profile, not from the time of recording (the recording does not store it). Card, relic and event pools can differ if you unlocked content since.");

        var acts = FindActsInRunHistory(source.Seed, notes);
        if (acts == null)
        {
            var rng = new Rng(StringHelper.GetDeterministicHashCode(source.Seed), "act_selection");
            acts = ActModel.GetRandomList(rng, unlocks, isMultiplayer: false).ToList();
            notes.Add("Act order: no run-history file found for this seed, so the acts were generated the way the game does at embark. This can differ from the recorded run.");
        }

        var plan = new RunPlan
        {
            Seed = source.Seed,
            Character = character,
            Ascension = source.Ascension,
            GameMode = mode,
            IsCustom = isCustom,
            Acts = acts,
            Modifiers = modifiers,
        };
        plan.Notes.AddRange(notes);
        return plan;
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
    private static List<ActModel>? FindActsInRunHistory(string seed, List<string> notes)
    {
        foreach (string path in RunHistoryFiles())
        {
            try
            {
                string text = File.ReadAllText(path);
                if (!text.Contains($"\"{seed}\"", StringComparison.Ordinal)) continue;
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.GetProperty("seed").GetString() != seed) continue;
                var acts = doc.RootElement.GetProperty("acts").EnumerateArray()
                    .Select(a => ModelDb.GetByIdOrNull<ActModel>(ModelId.Deserialize(a.GetString()!)))
                    .ToList();
                if (acts.Any(a => a == null))
                {
                    notes.Add($"Act order: {Path.GetFileName(path)} lists an act this build does not have; ignoring it.");
                    return null;
                }
                notes.Add($"Act order from run history {Path.GetFileName(path)}: {string.Join(", ", acts.Select(a => a!.Id))}.");
                return acts!;
            }
            catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // Unreadable or older-format history files are skipped.
            }
        }
        return null;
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
        var unlocks = SaveManager.Instance.GenerateUnlockStateFromProgress();
        var player = Player.CreateForNewRun(plan.Character, unlocks, SingleplayerNetId);
        return NGame.Instance!.StartNewSingleplayerRun(
            player, shouldSave: false, plan.Acts, plan.Modifiers, plan.Seed, plan.GameMode, plan.IsCustom, plan.Ascension);
    }
}
