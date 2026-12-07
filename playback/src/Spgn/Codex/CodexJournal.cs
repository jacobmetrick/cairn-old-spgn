using System.Text.Json;

namespace Spgn.Codex;

/// <summary>One line of a Spire Codex replay journal: its type (<c>t</c>) and the parsed JSON object.</summary>
public sealed class CodexLine
{
    internal CodexLine(int number, JsonElement json)
    {
        Number = number;
        Json = json;
        Type = Str("t") ?? "";
    }

    /// <summary>1-based line number in the file.</summary>
    public int Number { get; }
    public string Type { get; }
    public JsonElement Json { get; }

    public bool Has(string name) => Json.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null;

    public string? Str(string name) =>
        Json.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        } : null;

    public int? Int(string name) =>
        Json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : null;

    public long? Long(string name) =>
        Json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long l) ? l : null;

    public bool Bool(string name) => Json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    public IEnumerable<JsonElement> Array(string name) =>
        Json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    public List<int> Ints(string name) => Array(name).Where(e => e.ValueKind == JsonValueKind.Number).Select(e => e.GetInt32()).ToList();

    public override string ToString() => $"line {Number} {Type}";
}

/// <summary>
/// A Spire Codex replay journal (JSON lines). <c>replay_version</c> 8 is written by the Spire Codex mod v1.4.0 and 9
/// by v1.4.1, which adds the shop entry to <c>buy</c> rows, <c>buy_start</c> rows and Blitz offers on <c>shop</c>
/// rows. Version 10 records every co-op player (ownership on rows, and the game's action stream); a single-player
/// v10 journal has the same row kinds as v9 (plus <c>cause: "run_abandoned"</c> on an abandon's death row), so it is
/// read the same way. A co-op journal with the action stream replays as the tape <see cref="CodexCoopTape"/>
/// translates it into; one without it is refused. Read from the file format only.
/// </summary>
public sealed class CodexJournal
{
    public static readonly IReadOnlyList<int> SupportedVersions = new[] { 8, 9, 10 };

    private CodexJournal(List<CodexLine> lines)
    {
        Lines = lines;
        Header = lines.FirstOrDefault(l => l.Type == "header") ?? throw new InvalidDataException("The journal has no header line.");
        ReplayVersion = Header.Int("replay_version") ?? 0;
    }

    public IReadOnlyList<CodexLine> Lines { get; }

    /// <summary>The first header line. A save and quit writes another header and a <c>resume</c> line.</summary>
    public CodexLine Header { get; }

    public int ReplayVersion { get; }

    public string Seed => Header.Str("seed") ?? "";

    /// <summary>Game version such as <c>v0.113.1</c>; <c>build_id_full</c> adds the commit after a plus sign.</summary>
    public string GameVersion => Header.Str("build_id") ?? "";

    public string? GitCommit => Header.Str("build_id_full") is { } full && full.IndexOf('+') is int plus and >= 0 ? full[(plus + 1)..] : null;

    /// <summary>Character model ID, with the <c>CHARACTER.</c> prefix the game uses.</summary>
    public string Character => Prefixed("CHARACTER.", Header.Str("character") ?? "");

    public int Ascension => Header.Int("ascension") ?? 0;

    public string GameMode => Header.Str("game_mode") ?? "standard";

    public IReadOnlyList<string> Modifiers => ModifierEntries().Select(e => e.Id).ToList();

    /// <summary>
    /// Each modifier's saved settings, same order as <see cref="Modifiers"/>: the header's <c>modifier_props</c> (a
    /// list beside <c>modifiers</c>, each entry the game's <c>props</c> JSON or null), or a <c>props</c> object on a
    /// <c>modifiers</c> entry written as <c>{"id", "props"}</c>.
    /// </summary>
    public IReadOnlyList<TapeModifierProps?> ModifierProps => ModifierEntries().Select(e => e.Props).ToList();

    private IEnumerable<(string Id, TapeModifierProps? Props)> ModifierEntries()
    {
        var props = Header.Array("modifier_props").ToList();
        int i = -1;
        foreach (var m in Header.Array("modifiers"))
        {
            i++;
            string? id = m.ValueKind == JsonValueKind.String ? m.GetString() : m.ValueKind == JsonValueKind.Object && m.TryGetProperty("id", out var mid) ? mid.GetString() : null;
            if (string.IsNullOrEmpty(id)) continue;
            JsonElement? raw = i < props.Count ? props[i] : m.ValueKind == JsonValueKind.Object && m.TryGetProperty("props", out var own) ? own : null;
            yield return (Prefixed("MODIFIER.", id), raw is { } r ? TapeModifierProps.FromJson(r) : null);
        }
    }

    /// <summary>
    /// Each player's own unlocks by player slot: in co-op the header's <c>players[].unlock_state</c> (v10), in single
    /// player the header's top-level <c>unlock_state</c>, which is the local player's own. Null where it is missing.
    /// </summary>
    public IReadOnlyList<TapePlayerUnlocks?> SlotUnlocks
    {
        get
        {
            var players = Header.Array("players").Where(p => p.ValueKind == JsonValueKind.Object).ToList();
            if (players.Count == 0)
                return new[] { Header.Json.TryGetProperty("unlock_state", out var own) ? ReadUnlocks(own) : null };
            var result = new TapePlayerUnlocks?[Math.Max(PlayerCount, players.Count)];
            foreach (var p in players)
                if (p.TryGetProperty("player_slot", out var s) && s.TryGetInt32(out int slot) && slot >= 0 && slot < result.Length
                    && p.TryGetProperty("unlock_state", out var u))
                    result[slot] = ReadUnlocks(u);
            return result;
        }
    }

    /// <summary>An <c>unlock_state</c> object; null when it lacks the epoch list (the writer omits what it cannot read).</summary>
    private static TapePlayerUnlocks? ReadUnlocks(JsonElement u)
    {
        if (u.ValueKind != JsonValueKind.Object || !u.TryGetProperty("unlocked_epochs", out var epochs) || epochs.ValueKind != JsonValueKind.Array) return null;
        static List<string> Strings(JsonElement list) => list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
        var seen = u.TryGetProperty("encounters_seen", out var e) && e.ValueKind == JsonValueKind.Array ? Strings(e) : new List<string>();
        int runs = u.TryGetProperty("number_of_runs", out var n) && n.TryGetInt32(out int r) ? r : 0;
        return new TapePlayerUnlocks(Strings(epochs), seen, runs);
    }

    public IReadOnlyList<TapeMod> Mods => Header.Array("mods")
        .Select(m => new TapeMod(m.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "", m.TryGetProperty("version", out var v) ? v.GetString() ?? "" : ""))
        .ToList();

    public int PlayerCount => Header.Int("player_count") ?? 1;

    /// <summary>The terminal reason of the last <c>end</c> line, when the journal has one.</summary>
    public string? Result
    {
        get
        {
            var end = Lines.LastOrDefault(l => l.Type == "end");
            if (end == null) return null;
            if (end.Str("terminal_reason") != "left_run") return end.Str("terminal_reason");
            // Leaving after the Architect is how a won run ends; the journal has no victory marker (inferred
            // from 3MJEV8H4U1DM, whose .spgn tape records Victory).
            bool architect = Lines.Any(l => l.Type == "room" && l.Str("id") == "THE_ARCHITECT");
            return architect ? "victory" : "abandoned";
        }
    }

    public static string Prefixed(string prefix, string id) =>
        id.Length == 0 || id.StartsWith(prefix, StringComparison.Ordinal) ? id : prefix + id;

    public static CodexJournal Load(string path)
    {
        var lines = new List<CodexLine>();
        int number = 0;
        foreach (string text in File.ReadLines(path))
        {
            number++;
            if (string.IsNullOrWhiteSpace(text)) continue;
            using var doc = JsonDocument.Parse(text);
            lines.Add(new CodexLine(number, doc.RootElement.Clone()));
        }
        var journal = new CodexJournal(lines);
        if (!SupportedVersions.Contains(journal.ReplayVersion))
            throw new NotSupportedException($"Spire Codex journal version {journal.ReplayVersion} is not supported; this importer reads versions {string.Join(", ", SupportedVersions)}.");
        return journal;
    }

    /// <summary>Throws when the journal is a co-op run: those replay as a tape translated by <see cref="CodexCoopTape"/>.</summary>
    public void RequireSinglePlayer()
    {
        if (PlayerCount > 1)
            throw new NotSupportedException($"This Spire Codex journal is a {PlayerCount}-player run; co-op journals replay through CodexCoopTape.");
    }

    /// <summary>
    /// Every player's character in slot order: the header's <c>players[]</c> in a co-op v10 journal, else the local
    /// player's <see cref="Character"/>.
    /// </summary>
    public IReadOnlyList<string> Characters
    {
        get
        {
            var players = Header.Array("players").Where(p => p.ValueKind == JsonValueKind.Object).ToList();
            if (players.Count == 0) return new[] { Character };
            return players
                .OrderBy(p => p.TryGetProperty("player_slot", out var s) && s.TryGetInt32(out int slot) ? slot : int.MaxValue)
                .Select(p => Prefixed("CHARACTER.", p.TryGetProperty("character", out var c) ? c.GetString() ?? "" : ""))
                .ToList();
        }
    }

    /// <param name="result">Overrides the journal's own <see cref="Result"/> (a translated co-op tape tells an in-progress run apart).</param>
    public ReplaySource ToSource(string? result = null) => new()
    {
        Format = "codex",
        Seed = Seed,
        GameVersion = GameVersion,
        GitCommit = GitCommit,
        Characters = Characters,
        Ascension = Ascension,
        GameModeName = GameMode,
        Modifiers = Modifiers,
        ModifierProps = ModifierProps,
        SlotUnlocks = SlotUnlocks,
        Mods = Mods,
        Result = result ?? Result,
        Damage = RecordingDamage.Of(this),
        Multiplayer = PlayerCount > 1,
        PlayerCount = PlayerCount,
    };
}
