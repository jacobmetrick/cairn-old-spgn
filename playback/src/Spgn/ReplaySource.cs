namespace Spgn;

/// <summary>
/// What a replay needs to know about the recorded run, independent of the file format it came from:
/// a Spirebird .spgn tape or a Spire Codex replay journal.
/// </summary>
public sealed class ReplaySource
{
    /// <summary>"spgn" or "codex".</summary>
    public required string Format { get; init; }
    public required string Seed { get; init; }
    /// <summary>Game version as recorded, such as <c>v0.113.1</c>.</summary>
    public required string GameVersion { get; init; }
    public string? GitCommit { get; init; }
    /// <summary>
    /// The platform the run was recorded on (Cairn E20, header key 122), such as <c>Linux</c>; null when not recorded.
    /// For the log only: the same <see cref="GameVersion"/> on another platform is the same game version.
    /// </summary>
    public string? Platform { get; init; }
    /// <summary>Character model IDs such as <c>CHARACTER.FOOL</c>.</summary>
    public required IReadOnlyList<string> Characters { get; init; }
    public required int Ascension { get; init; }
    /// <summary>The game's <c>GameMode</c> enum value, when the format records it as a number.</summary>
    public int? GameModeValue { get; init; }
    /// <summary>The recorded custom-run flag (Cairn run params key 7), when the format records it.</summary>
    public bool? IsCustom { get; init; }
    /// <summary>The game mode name, when the format records it as text (Spire Codex: <c>standard</c>).</summary>
    public string? GameModeName { get; init; }
    /// <summary>Modifier model IDs such as <c>MODIFIER.SEALED_DECK</c>.</summary>
    public required IReadOnlyList<string> Modifiers { get; init; }
    /// <summary>
    /// Each modifier's saved settings, same order as <see cref="Modifiers"/>; null where the modifier has none or the
    /// recording does not say (Cairn E10, run params key 8; Spire Codex <c>modifier_props</c>). Empty when not recorded.
    /// </summary>
    public IReadOnlyList<TapeModifierProps?> ModifierProps { get; init; } = Array.Empty<TapeModifierProps?>();
    /// <summary>The run's act model IDs in act order (Cairn E19, run params key 10); null when not recorded.</summary>
    public IReadOnlyList<string>? Acts { get; init; }
    /// <summary>
    /// Each player's own unlocks by player slot, from a Spire Codex journal's <c>unlock_state</c> (null where missing).
    /// Empty for tapes, whose unlocks are keyed by net ID in <see cref="TapeHeader.PlayerUnlocks"/>.
    /// </summary>
    public IReadOnlyList<TapePlayerUnlocks?> SlotUnlocks { get; init; } = Array.Empty<TapePlayerUnlocks?>();
    public required IReadOnlyList<TapeMod> Mods { get; init; }
    /// <summary>Recorded outcome as text (victory, defeat, abandoned), when known.</summary>
    public string? Result { get; init; }
    public bool Multiplayer { get; init; }
    /// <summary>What the recording says about its own damage, or null when it reports none.</summary>
    public RecordingDamage? Damage { get; init; }
    public int PlayerCount { get; init; } = 1;

    /// <summary>Short label for logs and the overlay.</summary>
    public string Label => Format == "codex" ? $"Spire Codex journal {Seed}" : $"tape {Seed}";

    public static ReplaySource FromTape(SpgnTape tape)
    {
        var h = tape.Header;
        // A co-op journal translated into a tape keeps the journal's own description (game mode name, modifier settings).
        if (tape.Journal is { } journal) return journal.ToSource(h.Result?.ToString());
        return new ReplaySource
        {
            Format = "spgn",
            Seed = h.Seed,
            GameVersion = h.GameVersion,
            GitCommit = h.GitCommit,
            Platform = h.Platform,
            Characters = h.RunParams.Characters,
            Ascension = h.RunParams.Ascension,
            GameModeValue = h.RunParams.GameMode,
            IsCustom = h.RunParams.IsCustom,
            Modifiers = h.RunParams.Modifiers,
            ModifierProps = h.RunParams.ModifierProps,
            Acts = h.RunParams.Acts,
            Mods = h.Mods,
            Result = h.Result?.ToString(),
            Damage = RecordingDamage.Of(tape),
            Multiplayer = h.Multiplayer,
            PlayerCount = h.RunParams.PlayerCount,
        };
    }
}
