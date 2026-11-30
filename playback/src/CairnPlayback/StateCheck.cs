using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Rngs;
using MegaCrit.Sts2.Core.Runs;
using Spgn;

namespace CairnPlayback;

/// <summary>One difference between the recording and the replayed game.</summary>
internal sealed record Divergence(int RecordIndex, int Step, string Where, string What)
{
    public override string ToString() => $"record #{RecordIndex} (step {Step}) {Where}: {What}";
}

/// <summary>
/// The game's state captured synchronously inside a boundary event (room entered, combat set up, turn started…),
/// the same events Spirebird records boundaries from, so it can be compared with the recording later.
/// </summary>
internal sealed class StateSnapshot
{
    public Dictionary<int, long> RunRng { get; } = new();
    public Dictionary<int, long> PlayerRng { get; } = new();
    public ulong PlayerNetId { get; init; }
    public int Hp { get; init; }
    public int MaxHp { get; init; }
    public int Gold { get; init; }
    public uint DeckCrc { get; init; }
    public int DeckCount { get; init; }
    public List<string> Potions { get; init; } = new();
    public int RelicCount { get; init; }
    public int? Floor { get; init; }

    public static StateSnapshot? Capture(RunState? run, Player? player)
    {
        if (run == null || player == null) return null;
        var snapshot = new StateSnapshot
        {
            PlayerNetId = player.NetId,
            Hp = player.Creature.CurrentHp,
            MaxHp = player.Creature.MaxHp,
            Gold = player.Gold,
            DeckCrc = StateCheck.DeckChecksum(player),
            DeckCount = player.Deck.Cards.Count,
            Potions = player.Potions.Select(p => p.Id.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToList(),
            RelicCount = player.Relics.Count,
            Floor = run.TotalFloor,
        };
        foreach (var (type, rng) in run.Rng.ToSerializable().Rngs) snapshot.RunRng[(int)type] = rng.counter;
        foreach (var (type, rng) in player.PlayerRng.ToSerializable().Rngs) snapshot.PlayerRng[(int)type] = rng.counter;
        return snapshot;
    }
}

/// <summary>Compares a snapshot with a recorded boundary: RNG counters, HP, gold, deck, potions, relics.</summary>
internal static class StateCheck
{
    public static List<string> Compare(BoundaryRecord boundary, StateSnapshot actual)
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
        if (boundary.PlayerRng is { } playerRng && playerRng.TryGetValue(actual.PlayerNetId, out var mine))
        {
            foreach (var (key, expected) in mine.OrderBy(k => k.Key))
            {
                long got = actual.PlayerRng.GetValueOrDefault(key);
                if (got != expected) diffs.Add($"player RNG {RngName<PlayerRngType>(key)} counter {got}, recorded {expected}");
            }
        }
        if (boundary.TotalFloor is { } floor && actual.Floor is { } actualFloor && floor != actualFloor)
            diffs.Add($"floor {actualFloor}, recorded {floor}");
        if (boundary.State is { } s)
        {
            if (s.Hp is { } hp && actual.Hp != hp) diffs.Add($"HP {actual.Hp}, recorded {hp}");
            if (s.MaxHp is { } maxHp && actual.MaxHp != maxHp) diffs.Add($"max HP {actual.MaxHp}, recorded {maxHp}");
            if (s.Gold is { } gold && actual.Gold != gold) diffs.Add($"gold {actual.Gold}, recorded {gold}");
            // A recorded checksum of 0 means the deck was not captured (the run-start boundary).
            if (s.DeckCrc is { } crc && crc != 0 && actual.DeckCrc != crc)
                diffs.Add($"deck checksum {actual.DeckCrc:X8}, recorded {crc:X8} ({actual.DeckCount} cards now)");
            if (s.Potions is { } potions)
            {
                var want = potions.OrderBy(x => x, StringComparer.Ordinal).ToList();
                if (!actual.Potions.SequenceEqual(want))
                    diffs.Add($"potions [{string.Join(", ", actual.Potions)}], recorded [{string.Join(", ", want)}]");
            }
            if (s.RelicCount is { } relics && actual.RelicCount != relics)
                diffs.Add($"{actual.RelicCount} relics, recorded {relics}");
        }
        return diffs;
    }

    private static string RngName<T>(int key) where T : struct, Enum =>
        Enum.IsDefined(typeof(T), key) ? Enum.GetName(typeof(T), key)! : $"#{key}";

    /// <summary>Spirebird's deck checksum over the current deck (see <see cref="DeckCrc"/>).</summary>
    public static uint DeckChecksum(Player player) => DeckCrc.Compute(player.Deck.Cards.Select(c =>
        new DeckCrc.DeckCard(c.Id.ToString(), c.CurrentUpgradeLevel, c.Enchantment?.Id.ToString(), c.Enchantment?.Amount ?? 0)));
}
