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
        // v0.113+ keeps the custom-run flag apart from the game mode: a standard-mode run with modifiers chosen on the
        // custom-run screen records GameMode 1 and key 7 true. Without it the replay started a non-custom run.
        if (source.IsCustom == true && !isCustom)
        {
            isCustom = true;
            notes.Add("Custom run (run params key 7).");
        }

        var history = FindRunHistory(source.Seed);
        var modifiers = new List<ModifierModel>();
        (IReadOnlyList<TapeModifierProps?> Props, List<string> Notes)? inferred = null;
        for (int i = 0; i < source.Modifiers.Count; i++)
        {
            string id = source.Modifiers[i];
            var model = ModelDb.GetByIdOrNull<ModifierModel>(ModelId.Deserialize(id));
            if (model == null)
                throw new NotSupportedException($"This game has no modifier {id}. Modded modifiers need their mod loaded at the recorded version.");
            // The k-th modifier with this ID: a custom run can hold one modifier more than once with different settings.
            int occurrence = source.Modifiers.Take(i).Count(m => m == id);
            var recorded = i < source.ModifierProps.Count ? source.ModifierProps[i] : null;
            string label = source.Label;
            string? unresolved = null;
            // Character cards without its character, in the recording or the run history: infer it (daily roll, then
            // reading ahead). The run history, when there is one, is the game's own record and wins.
            if (id == CharacterCardsInference.ModifierId && !HasCharacter(recorded)
                && !(history is { } hh && HasCharacter(HistoryProps(hh.Root, id, occurrence))))
            {
                if (inferred == null)
                {
                    inferred = CharacterCardsInference.Complete(source.Seed, source.Modifiers, source.ModifierProps, characters,
                        multiplayer ? script.PlayerIds : Array.Empty<ulong>(), script.Tape);
                    notes.AddRange(inferred.Value.Notes);
                }
                if (HasCharacter(inferred.Value.Props[i]))
                {
                    recorded = inferred.Value.Props[i];
                    label = "inference above";
                }
                else unresolved = inferred.Value.Notes.FirstOrDefault();
            }
            var mutable = ModifierWithProps(model, id, recorded, occurrence, history, label, notes, unresolved);
            modifiers.Add(mutable);
        }
        // The recorded mods and their builds are compared with this game's in ModBuildCheck, before the plan is made.
        if (SpirebirdResetPolicy.From(source.Mods) is { } resetPolicy)
            notes.Add(resetPolicy.Describe());

        var playerIds = multiplayer ? script.PlayerIds : new[] { SingleplayerNetId };
        var playerUnlocks = RunUnlocks.For(script, playerIds, notes);

        // The recorded acts (E19) first: the draw depends on the profile, the unlocks and any mod's own settings.
        var acts = ActsFromTape(source.Acts, script.Tape, notes) ?? ActsFromRunHistory(history, notes);
        if (acts == null)
        {
            // The lobby picks the acts from the union of every player's unlocks (StartRunLobby.GetUnlockState).
            var rng = new Rng(StringHelper.GetDeterministicHashCode(source.Seed), "act_selection");
            acts = ActModel.GetRandomList(rng, new UnlockState(playerUnlocks), isMultiplayer: multiplayer).ToList();
            string tapeActs = source.Acts is { Count: > 0 } ? "the tape's acts cannot be used" : "the tape does not record its acts";
            notes.Add($"Act order: {tapeActs} and no run-history file was found for this seed, so the acts were generated the way the game does at embark ({string.Join(", ", acts.Select(a => a.Id))}). This can differ from the recorded run: the draw depends on this profile, its unlocks and the mods' own settings.");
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
        // A co-op Spire Codex journal replays as the tape it translates to (CodexCoopTape), whose producer is ours.
        if (source.Format == "codex" && script.Tape?.Journal == null)
            throw new NotSupportedException($"This Spire Codex journal is a {source.PlayerCount}-player run without the action stream, so it cannot be replayed; replay the run's Cairn Recorder tape instead.");
        if (script.Tape is not { } tape || tape.Header.Producer != TapeProducer.Ours)
            throw new NotSupportedException("This co-op tape was not written by Cairn Recorder. Other recorders do not record teammates' rewards, purchases and event choices, so their co-op tapes cannot be replayed; replay the run's Cairn Recorder tape instead.");
        if (!script.IsCoop)
            throw new NotSupportedException("This co-op tape does not say which player recorded it (no per-player states), so it cannot be replayed.");
        if (source.Characters.Count != script.PlayerIds.Count)
            throw new NotSupportedException($"The tape lists {source.Characters.Count} characters but {script.PlayerIds.Count} players.");
    }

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

    /// <summary>
    /// The acts the tape recorded (Cairn E19, run params key 10), or null when it has none or names an act this game
    /// does not have (then the run history or a fresh draw is used, and the note names the missing act).
    /// </summary>
    private static List<ActModel>? ActsFromTape(IReadOnlyList<string>? ids, SpgnTape? tape, List<string> notes)
    {
        if (ids is not { Count: > 0 }) return null;
        var missing = TapeActs.Missing(ids, id => ModelDb.GetByIdOrNull<ActModel>(ModelId.Deserialize(id)) != null);
        if (missing.Count > 0)
        {
            notes.Add($"Act order: the tape's acts ({string.Join(", ", ids)}) include {string.Join(", ", missing)}, which this game does not have (a mod missing or at another version); the tape's acts are not used.");
            return null;
        }
        notes.Add($"Act order from the tape: {string.Join(", ", ids)}.");
        if (tape != null && TapeActs.ChangedAtResume(tape) is { } changed)
            notes.Add($"Act order: the run's acts changed during the run; the resume at record #{changed.Record.Index} has {string.Join(", ", changed.Acts)}. The replay starts with the tape's first acts.");
        return ids.Select(id => ModelDb.GetByIdOrNull<ActModel>(ModelId.Deserialize(id))!).ToList();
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
    /// A modifier's saved settings: a custom run's "character cards" modifier names the character whose cards it adds
    /// (confirmed on 25_11_2026_1P: <c>CharacterModel</c> = Regent). Taken from the recording when it has them (Cairn
    /// Recorder 0.2.0 tapes, run params key 8; Spire Codex <c>modifier_props</c>), else from the game's run-history file
    /// (<c>modifiers[].props</c>, the same shape). Applied the way the game
    /// does when it loads a save: through <c>ModifierModel.FromSerializable</c>, so a mod that reads its own values there
    /// (Ultimate Custom Run's slider values on the game's modifiers) gets them back too. A modifier that needs a setting
    /// neither source gives stops the replay with the reason.
    /// </summary>
    private static ModifierModel ModifierWithProps(ModifierModel canonical, string id, TapeModifierProps? recorded, int occurrence,
        (string Name, JsonElement Root)? history, string label, List<string> notes, string? unresolved = null)
    {
        ModifierModel? modifier = null;
        var props = recorded;
        string from = $"from the {label}";
        if (props == null && history is { } h && HistoryProps(h.Root, id, occurrence) is { } fromHistory)
        {
            props = fromHistory;
            from = $"from run history {h.Name}";
        }
        if (props != null)
        {
            modifier = ModifierModel.FromSerializable(new MegaCrit.Sts2.Core.Saves.Runs.SerializableModifier { Id = canonical.Id, Props = ToSavedProperties(props) });
            notes.Add($"Modifier {id}: {props.Describe()}, {from}.");
            if (props.Omitted.Count > 0)
                notes.Add($"Modifier {id}: the recording left out {string.Join(", ", props.Omitted)}; those settings are the game's defaults.");
        }
        modifier ??= (ModifierModel)canonical.ToMutable();
        if (modifier is MegaCrit.Sts2.Core.Models.Modifiers.CharacterCards cards)
        {
            try { _ = cards.CharacterModel; }
            catch (InvalidOperationException)
            {
                throw new NotSupportedException($"This run's {id} modifier adds another character's cards, and the recording does not say whose " +
                    "(Cairn Recorder writes it from 0.2.0). " + (unresolved is { } why ? why + " " : "") +
                    "The game's run-history file for this seed has it; replay on the computer that played the run.");
            }
        }
        return modifier;
    }

    private static bool HasCharacter(TapeModifierProps? p) => p != null && p.ModelIds.ContainsKey("CharacterModel");

    /// <summary>The <paramref name="occurrence"/>-th <c>props</c> of modifier <paramref name="id"/> in a run-history file.</summary>
    private static TapeModifierProps? HistoryProps(JsonElement root, string id, int occurrence)
    {
        if (!root.TryGetProperty("modifiers", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var entries = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var eid) && eid.GetString() == id).ToList();
        if (occurrence >= entries.Count) return null;
        return entries[occurrence].TryGetProperty("props", out var props) ? TapeModifierProps.FromJson(props) : null;
    }

    /// <summary>The game's <c>SavedProperties</c> for <paramref name="p"/>, ready for <c>Fill</c>.</summary>
    internal static MegaCrit.Sts2.Core.Saves.Runs.SavedProperties ToSavedProperties(TapeModifierProps p)
    {
        static List<MegaCrit.Sts2.Core.Saves.Runs.SavedProperties.SavedProperty<T>>? Group<TIn, T>(IReadOnlyDictionary<string, TIn> values, Func<TIn, T> convert) =>
            values.Count == 0 ? null : values.Select(kv => new MegaCrit.Sts2.Core.Saves.Runs.SavedProperties.SavedProperty<T>(kv.Key, convert(kv.Value))).ToList();
        return new MegaCrit.Sts2.Core.Saves.Runs.SavedProperties
        {
            ints = Group(p.Ints, v => v),
            bools = Group(p.Bools, v => v),
            strings = Group(p.Strings, v => v),
            intArrays = Group(p.IntArrays, v => v.ToArray()),
            modelIds = Group(p.ModelIds, ModelId.Deserialize),
        };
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
        ChoiceIdSettle.Disarm();
        if (plan.IsCoop) return StartCoop(plan);
        var player = Player.CreateForNewRun(plan.Character, plan.PlayerUnlocks[0], SingleplayerNetId);
#if !STS2_0113_OR_LATER
        // v0.111's StartNewSingleplayerRun makes the player itself, with the profile's unlocks. Its steps, with the
        // player the plan made (the tape's unlocks).
        return StartSingleplayerV0111(plan, player);
#else
        return NGame.Instance!.StartNewSingleplayerRun(
            player, shouldSave: false, plan.Acts, plan.Modifiers, plan.Seed, plan.GameMode, plan.IsCustom, plan.Ascension);
#endif
    }

#if !STS2_0113_OR_LATER
    private static async Task<RunState> StartSingleplayerV0111(RunPlan plan, Player player)
    {
        var state = GameBuild.CreateRunState(new[] { player }, plan.Acts, plan.Modifiers, plan.GameMode, plan.IsCustom, plan.Ascension, plan.Seed);
        RunManager.Instance.SetUpNewSingleplayer(state, shouldSave: false);
        if (StartRunMethod == null) throw new MissingMethodException(nameof(NGame), "StartRun");
        await (Task)StartRunMethod.Invoke(NGame.Instance, new object[] { state })!;
        return state;
    }
#endif

    /// <summary>
    /// Loads the run from a save instead of starting it (<see cref="StartPoint"/>), without saving. The steps are the
    /// main menu's Continue (<c>NMainMenu.OnContinueButtonPressedAsync</c>): <c>RunState.FromSerializable</c>,
    /// <c>RunManager.SetUpSavedSingleplayer</c>, <c>InitializeNetworking</c>, <c>NGame.LoadRun</c>. In place of
    /// <c>SetUpSavedSingleplayer</c>, which writes the profile's run save (it counts the reload with
    /// <c>SaveManager.IncrementNumReloads</c>) and turns saving on, its own steps run with saving off
    /// (<see cref="SavedRun"/>), so the player's <c>current_run.save</c> is never touched. A co-op plan loads with the
    /// replay as host (<see cref="ReplayHostService"/>), as <see cref="StartCoop"/> does for a new run.
    /// <para>Each player's unlocks are the replay's (<see cref="RunUnlocks"/>), not the save's: they decide what can
    /// be offered, so they must be the recorded run's, whoever wrote the save.</para>
    /// </summary>
    public static async Task<RunState> StartFromSave(RunPlan plan, StartPoint start, Spgn.RunCounters counters)
    {
        UndoMeasure.LoadStarted();
        BackTimings.Mark("prepare");
        // As the game's Continue does (NMainMenu.OnContinueButtonPressedAsync): the main menu's music stops before a
        // saved run loads; without it, a seek from the tape browser kept the menu music playing in the run.
        MegaCrit.Sts2.Core.Nodes.Audio.NAudioManager.Instance?.StopMusic();
        var read = SaveManager.FromJson<MegaCrit.Sts2.Core.Saves.SerializableRun>(start.SaveJson);
        if (!read.Success || read.SaveData is not { } save)
            throw new InvalidDataException($"The start save could not be read: {read.Status} {read.ErrorMessage}");
        var ids = plan.IsCoop ? plan.PlayerIds.ToList() : new List<ulong> { SingleplayerNetId };
        if (save.Players.Count != ids.Count)
            throw new InvalidDataException($"The start save has {save.Players.Count} player(s), the recording {ids.Count}.");
        for (int i = 0; i < save.Players.Count; i++)
        {
            int slot = plan.IsCoop ? ids.IndexOf(save.Players[i].NetId) : 0;
            if (slot < 0) throw new InvalidDataException($"The start save's player {i + 1} is not one of the recording's players.");
            save.Players[i].UnlockState = plan.PlayerUnlocks[slot].ToSerializable();
        }
        // A modifier the save has without settings gets the plan's (from the recording, run history or inference):
        // Spire Mentor's engine (3197032b) writes Character Cards without its CharacterModel, and the game's top bar
        // throws on such a modifier (seen on 25_11_2026_1P with seek by simulation).
        for (int i = 0; i < save.Modifiers.Count && i < plan.Modifiers.Count; i++)
            if (save.Modifiers[i].Props == null && save.Modifiers[i].Id == plan.Modifiers[i].Id)
                save.Modifiers[i] = plan.Modifiers[i].ToSerializable();
        var state = RunState.FromSerializable(save);
        MegaCrit.Sts2.Core.Multiplayer.Game.INetGameService service = plan.IsCoop
            ? new ReplayHostService(plan.LocalPlayerId)
            : new MegaCrit.Sts2.Core.Multiplayer.NetSingleplayerGameService();
        SavedRun.SetUp(state, save, service, disableCombatStateSync: plan.IsCoop);
        FastForwardChoiceIds(state, counters.NextChoiceIds, plan.IsCoop);
        ChoiceIdSettle.Arm(state, counters, plan.IsCoop);
        FastForwardRunCounters(state, counters, plan.IsCoop);
        RestoreCombatLeftovers(state, start.SaveJson);
        NGame.Instance!.ReactionContainer.InitializeNetworking(service);
        BackTimings.Mark("save set up");
        await NGame.Instance.LoadRun(state, save.PreFinishedRoom);
        BackTimings.Mark("LoadRun");
        // A save with the fight finished (a step back to its rewards): entering that room set the player's combat state
        // up again, so the last fight's values go back after it.
        if (save.PreFinishedRoom != null) RestoreCombatLeftovers(state, start.SaveJson);
        UndoMeasure.LoadDone(start.SaveJson.Length);
        return state;
    }

    /// <summary>
    /// A save doesn't hold the player-choice IDs (<c>PlayerChoiceSynchronizer</c>: per player slot, one past the last
    /// ID reserved), so a loaded run starts them at 0 while the recording's run had gone on counting. They are part of
    /// the state checksum (<c>NetFullCombatState.nextChoiceIds</c>): on N5WQALPVD6BR, started from a floor-2 save,
    /// they were the only difference, and every checksum after the load differed. Set them as the recording had them
    /// (<see cref="Spgn.RunCounters"/>: counted since the last resume, with the IDs of choices the game settled itself).
    /// </summary>
    private static void FastForwardChoiceIds(RunState state, IReadOnlyDictionary<ulong, uint> nextByOwner, bool coop)
    {
        var next = new List<uint>();
        foreach (var (owner, id) in nextByOwner)
        {
            int slot = 0;
            if (coop)
            {
                if (state.GetPlayer(owner) is not { } player) continue;
                slot = state.GetPlayerSlotIndex(player);
            }
            while (next.Count <= slot) next.Add(0);
            next[slot] = Math.Max(next[slot], id);
        }
        if (next.Count > 0) RunManager.Instance.PlayerChoiceSynchronizer.FastForwardChoiceIds(next);
    }

    /// <summary>
    /// The other ID counters a save doesn't hold (<see cref="Spgn.RunCounters"/>): the next action ID, the next hook
    /// ID and each player's next reward set ID. All three are in the state checksum; on N5WQALPVD6BR, started from a
    /// floor-2 save with only the choice IDs set, <c>lastExecutedActionId</c> was the first difference. The game's
    /// own combat replays set the same three (<c>NMultiplayerTest</c>).
    /// </summary>
    private static void FastForwardRunCounters(RunState state, Spgn.RunCounters counters, bool coop)
    {
        RunManager.Instance.ActionQueueSet.FastForwardNextActionId(counters.NextActionId);
        RunManager.Instance.ActionQueueSynchronizer.FastForwardHookId(counters.NextHookId);
        var next = new List<int>();
        foreach (var (owner, count) in counters.NextRewardIds)
        {
            int slot = 0;
            if (coop)
            {
                if (state.GetPlayer(owner) is not { } player) continue;
                slot = state.GetPlayerSlotIndex(player);
            }
            while (next.Count <= slot) next.Add(0);
            next[slot] += count;
        }
        if (next.Count > 0) RunManager.Instance.RewardsSetSynchronizer.FastForwardRewardIds(next);
    }

    /// <summary>Rewind prototype (CombatLoader): the ID counters as the recording had them before a combat decision.</summary>
    internal static void FastForwardIdsForLoader(RunState state, Spgn.RunCounters counters)
    {
        FastForwardChoiceIds(state, counters.NextChoiceIds, coop: false);
        FastForwardRunCounters(state, counters, coop: false);
    }

    private static readonly FieldInfo? StarsField =
        typeof(PlayerCombatState).GetField("_stars", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// The player's combat state as the last fight left it. The game keeps <c>Player.PlayerCombatState</c> after a
    /// fight until the next one resets it (<c>CombatManager</c>: <c>Player.ResetCombatState</c>), and the state checksum
    /// reads its turn number, energy and stars (<c>NetFullCombatState</c>), so a checksum before the next fight (an
    /// event's exit) has the last fight's values. A loaded run has no combat state (all 0): ER0ZY92QYFGU from floor 8,
    /// a Trash Heap after a 7-turn fight, differed there in energy 3 and turn number 7. Spire Mentor's engine writes
    /// them into its save as <c>cairn_player_combat</c>, a key the game skips; a save without it is left as it is.
    /// </summary>
    private static void RestoreCombatLeftovers(RunState state, string saveJson)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(saveJson)?["cairn_player_combat"] is not System.Text.Json.Nodes.JsonArray list) return;
        foreach (var node in list)
        {
            if (node is not System.Text.Json.Nodes.JsonObject o) continue;
            ulong netId = o["net_id"]?.GetValue<ulong>() ?? 0;
            var player = state.Players.Count == 1 ? state.Players[0] : state.GetPlayer(netId);
            if (player == null) continue;
            player.ResetCombatState();
            var pcs = player.PlayerCombatState!;
            // Constructed outside a fight: leave it as a finished fight leaves it (unsubscribed from the tracker).
            pcs.AfterCombatEnd();
            for (int turn = o["turn_number"]?.GetValue<int>() ?? 1; turn > 1; turn--) pcs.IncrementTurnNumber();
            pcs.Energy = o["energy"]?.GetValue<int>() ?? 0;
            // The Stars setter records the change in the combat history, which needs a fight.
            StarsField?.SetValue(pcs, o["stars"]?.GetValue<int>() ?? 0);
        }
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
        var state = GameBuild.CreateRunState(players, plan.Acts, plan.Modifiers, plan.GameMode, plan.IsCustom, plan.Ascension, plan.Seed);
        var service = new ReplayHostService(plan.LocalPlayerId);
        RunManager.Instance.SetUpTest(state, service, disableCombatStateSync: true, shouldSave: false);
        RunManager.Instance.GenerateRooms();
        if (StartRunMethod == null) throw new MissingMethodException(nameof(NGame), "StartRun");
        await (Task)StartRunMethod.Invoke(NGame.Instance, new object[] { state })!;
        return state;
    }
}
