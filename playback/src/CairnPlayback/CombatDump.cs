using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace CairnPlayback;

/// <summary>
/// Rewind prototype (off by default, <c>--cairn-measure-undo-combat</c> with <c>--cairn-measure-undo</c>): before each
/// combat decision, writes the game's <c>NetFullCombatState</c> (what the state checksum hashes) plus each monster's
/// next move, one JSON line per decision, to <c>checks/undo-combat-TIME.jsonl</c>. Compared offline with the engine's
/// <c>cairn-sim combat-dump</c> of the same tape.
/// </summary>
internal static class CombatDump
{
    private static readonly Dictionary<string, string> Files = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        IncludeFields = true,
        MaxDepth = 24,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new ModelIdText(), new JsonStringEnumConverter() },
    };

    private sealed class ModelIdText : JsonConverter<ModelId>
    {
        public override ModelId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException();
        public override void Write(Utf8JsonWriter writer, ModelId value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    public static void Write(string label, int record, string prefix = "undo-combat", string? tag = null)
    {
        try
        {
            var rm = RunManager.Instance;
            var run = rm.DebugOnlyGetState()!;
            var state = NetFullCombatState.FromRun(run, null);
            var moves = new List<string?>();
            foreach (var c in run.Players[0].Creature.CombatState?.Creatures ?? (IReadOnlyList<MegaCrit.Sts2.Core.Entities.Creatures.Creature>)Array.Empty<MegaCrit.Sts2.Core.Entities.Creatures.Creature>())
                moves.Add(c.Monster?.NextMove?.Id);
            var line = new Dictionary<string, object?>
            {
                ["tape"] = label,
                ["s"] = record,
                ["tag"] = tag,
                ["checksum"] = rm.ChecksumTracker.GenerateChecksum(state),
                ["creatures"] = state.Creatures,
                ["players"] = state.Players,
                ["rng"] = state.Rng,
                ["moves"] = moves,
                ["nextChoiceIds"] = state.nextChoiceIds,
                ["nextRewardIds"] = state.nextRewardIds,
            };
            if (!Files.TryGetValue(prefix, out var file))
            {
                string dir = Path.Combine(TapeBrowser.WorkDir, "checks");
                Directory.CreateDirectory(dir);
                Files[prefix] = file = Path.Combine(dir, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");
            }
            File.AppendAllText(file, JsonSerializer.Serialize(line, Options) + "\n");
        }
        catch (Exception ex)
        {
            Godot.GD.Print($"[Cairn Playback] CombatDump at record #{record}: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
