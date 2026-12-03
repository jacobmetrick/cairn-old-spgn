using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>One difference between the recording and the replayed game.</summary>
internal sealed record Divergence(int RecordIndex, int Step, string Where, string What)
{
    /// <summary>Set when the recording reports its own damage (<see cref="Spgn.RecordingDamage.DivergenceNote"/>).</summary>
    public string? Flag { get; init; }

    /// <summary>The divergence without <see cref="Flag"/>.</summary>
    public string Message => $"record #{RecordIndex} (step {Step}) {Where}: {What}";

    public override string ToString() => Flag == null ? Message : $"{Message} [{Flag}]";
}

/// <summary>One player's state inside a <see cref="StateSnapshot"/>.</summary>
internal sealed class PlayerSnapshot
{
    public Dictionary<int, long> Rng { get; } = new();
    public ulong NetId { get; init; }
    public int Hp { get; init; }
    public int MaxHp { get; init; }
    public int Gold { get; init; }
    public uint DeckCrc { get; init; }
    public int DeckCount { get; init; }
    public List<string> Potions { get; init; } = new();
    public int RelicCount { get; init; }

    public static PlayerSnapshot Capture(Player player)
    {
        var snapshot = new PlayerSnapshot
        {
            NetId = player.NetId,
            Hp = player.Creature.CurrentHp,
            MaxHp = player.Creature.MaxHp,
            Gold = player.Gold,
            DeckCrc = StateCheck.DeckChecksum(player),
            DeckCount = player.Deck.Cards.Count,
            Potions = player.Potions.Select(p => p.Id.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToList(),
            RelicCount = player.Relics.Count,
        };
        foreach (var (type, rng) in player.PlayerRng.ToSerializable().Rngs) snapshot.Rng[(int)type] = rng.counter;
        return snapshot;
    }
}

/// <summary>
/// The game's state captured synchronously inside a boundary event (room entered, combat set up, turn started…),
/// the same events Spirebird records boundaries from, so it can be compared with the recording later. Holds the local
/// player's state and, in a co-op run, every player's.
/// </summary>
internal sealed class StateSnapshot
{
    public Dictionary<int, long> RunRng { get; } = new();
    public required PlayerSnapshot Local { get; init; }
    /// <summary>Every player of the run by net ID, the local one included.</summary>
    public Dictionary<ulong, PlayerSnapshot> Players { get; } = new();
    public int? Floor { get; init; }

    /// <summary>
    /// The same boundary's state at another moment the recording may have been written at, where the replay's timing
    /// differs from the recording player's: a boss's combat end at CombatEnded, after the replay rolled the rewards, and
    /// a combat room's entry when the combat began, before the replay's first turn (see ReplayController). The boundary
    /// passes if it matches either.
    /// </summary>
    public StateSnapshot? Alternative { get; set; }

    /// <summary>What <see cref="Alternative"/> is, for the log.</summary>
    public string? AlternativeNote { get; set; }

    public ulong PlayerNetId => Local.NetId;

    public static StateSnapshot? Capture(RunState? run, Player? player)
    {
        if (run == null || player == null) return null;
        var local = PlayerSnapshot.Capture(player);
        var snapshot = new StateSnapshot { Local = local, Floor = run.TotalFloor };
        foreach (var p in run.Players)
            snapshot.Players[p.NetId] = p.NetId == player.NetId ? local : PlayerSnapshot.Capture(p);
        foreach (var (type, rng) in run.Rng.ToSerializable().Rngs) snapshot.RunRng[(int)type] = rng.counter;
        return snapshot;
    }
}

/// <summary>Compares a snapshot with a recorded boundary: RNG counters, HP, gold, deck, potions, relics.</summary>
internal static class StateCheck
{
    /// <summary>
    /// Compares the run-wide state and the local player's state (boundary key 9), as for a single-player tape. When
    /// <paramref name="playerLabel"/> is given and the boundary has per-player states (key 12, Cairn co-op tapes), every
    /// player's state is compared instead, each difference prefixed with the player's label.
    /// </summary>
    public static List<string> Compare(BoundaryRecord boundary, StateSnapshot actual, Func<ulong, string>? playerLabel = null, bool abandonedEnd = false)
    {
        var diffs = new List<string>();
        if (boundary.RunRng is { } runRng)
        {
            // Keys are RunRngType values as of the recording build; v0.111 and v0.113 both have the same 12 values.
            foreach (var (key, expected) in runRng.OrderBy(k => k.Key))
            {
                long got = actual.RunRng.GetValueOrDefault(key);
                if (got != expected) diffs.Add($"run RNG {RngName<RunRngType>(key)} counter {got}, recorded {expected}");
            }
        }
        if (boundary.TotalFloor is { } floor && actual.Floor is { } actualFloor && floor != actualFloor)
            diffs.Add($"floor {actualFloor}, recorded {floor}");

        if (playerLabel != null && boundary.PlayerStates is { Count: > 0 } states)
        {
            foreach (var (id, state) in states)
            {
                string prefix = playerLabel(id) + ": ";
                if (!actual.Players.TryGetValue(id, out var player))
                {
                    diffs.Add(prefix + "not in the replayed run");
                    continue;
                }
                ComparePlayer(boundary, state, player, prefix, diffs, abandonedEnd);
            }
            // Turn-start boundaries have per-player RNG counters but no states.
            return diffs;
        }
        if (playerLabel != null && boundary.PlayerRng is { Count: > 1 } rngs)
        {
            foreach (var id in rngs.Keys)
                if (actual.Players.TryGetValue(id, out var player))
                    ComparePlayer(boundary, null, player, playerLabel(id) + ": ", diffs, abandonedEnd);
            return diffs;
        }
        ComparePlayer(boundary, boundary.State, actual.Local, "", diffs, abandonedEnd);
        return diffs;
    }

    private static void ComparePlayer(BoundaryRecord boundary, StateAnchor? s, PlayerSnapshot actual, string prefix, List<string> diffs, bool abandonedEnd)
    {
        if (boundary.PlayerRng is { } playerRng && playerRng.TryGetValue(actual.NetId, out var rng))
        {
            foreach (var (key, expected) in rng.OrderBy(k => k.Key))
            {
                long got = actual.Rng.GetValueOrDefault(key);
                if (got != expected) diffs.Add($"{prefix}player RNG {RngName<PlayerRngType>(key)} counter {got}, recorded {expected}");
            }
        }
        if (s == null) return;
        if (s.Hp is { } hp && actual.Hp != hp && !(abandonedEnd && hp == 0)) diffs.Add($"{prefix}HP {actual.Hp}, recorded {hp}");
        if (s.MaxHp is { } maxHp && actual.MaxHp != maxHp) diffs.Add($"{prefix}max HP {actual.MaxHp}, recorded {maxHp}");
        if (s.Gold is { } gold && actual.Gold != gold) diffs.Add($"{prefix}gold {actual.Gold}, recorded {gold}");
        // A recorded checksum of 0 means the deck was not captured (the run-start boundary).
        if (s.DeckCrc is { } crc && crc != 0 && actual.DeckCrc != crc)
            diffs.Add($"{prefix}deck checksum {actual.DeckCrc:X8}, recorded {crc:X8} ({actual.DeckCount} cards now)");
        if (s.Potions is { } potions)
        {
            var want = potions.OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!actual.Potions.SequenceEqual(want))
                diffs.Add($"{prefix}potions [{string.Join(", ", actual.Potions)}], recorded [{string.Join(", ", want)}]");
        }
        if (s.RelicCount is { } relics && actual.RelicCount != relics)
            diffs.Add($"{prefix}{actual.RelicCount} relics, recorded {relics}");
    }

    private static string RngName<T>(int key) where T : struct, Enum =>
        Enum.IsDefined(typeof(T), key) ? Enum.GetName(typeof(T), key)! : $"#{key}";

    /// <summary>Spirebird's deck checksum over the current deck (see <see cref="DeckCrc"/>).</summary>
    public static uint DeckChecksum(Player player) => DeckCrc.Compute(player.Deck.Cards.Select(c =>
        new DeckCrc.DeckCard(c.Id.ToString(), c.CurrentUpgradeLevel, c.Enchantment?.Id.ToString(), c.Enchantment?.Amount ?? 0)));
}
