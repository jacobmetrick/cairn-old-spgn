using System.Text;

namespace Spgn;

/// <summary>CRC-32C (Castagnoli), as used for the tape trailer and Spirebird's deck checksum.</summary>
public static class Crc32C
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0x82F63B78u : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint c = uint.MaxValue;
        foreach (byte b in data) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ uint.MaxValue;
    }
}

/// <summary>
/// Spirebird's deck checksum: CRC-32C over the deck's lines <c>ID:upgrade:enchantment:amount</c>
/// (enchantment <c>-</c> and amount 0 when absent), sorted ordinally and joined by newlines.
/// Confirmed against run-history decks on 9 tapes (research report, section 1).
/// </summary>
public static class DeckCrc
{
    public readonly record struct DeckCard(string Id, int Upgrade, string? Enchantment, int EnchantmentAmount);

    public static uint Compute(IEnumerable<DeckCard> deck)
    {
        var lines = deck
            .Select(c => $"{c.Id}:{c.Upgrade}:{c.Enchantment ?? "-"}:{(c.Enchantment == null ? 0 : c.EnchantmentAmount)}")
            .ToList();
        lines.Sort(string.CompareOrdinal);
        return Crc32C.Compute(Encoding.UTF8.GetBytes(string.Join("\n", lines)));
    }
}

/// <summary>
/// Reads the game's bit-packed <c>PacketWriter</c> format: values are written least-significant bit first,
/// with no byte alignment between fields.
/// </summary>
public sealed class BitReader
{
    private readonly byte[] _data;

    public BitReader(byte[] data) => _data = data;

    public int BitPosition { get; private set; }

    public int BitsRemaining => _data.Length * 8 - BitPosition;

    public ulong Read(int bits)
    {
        if (bits is < 0 or > 64) throw new ArgumentOutOfRangeException(nameof(bits));
        if (bits > BitsRemaining) throw new EndOfStreamException($"Need {bits} bits, {BitsRemaining} left.");
        ulong value = 0;
        for (int i = 0; i < bits; i++, BitPosition++)
            if (((_data[BitPosition >> 3] >> (BitPosition & 7)) & 1) != 0)
                value |= 1UL << i;
        return value;
    }

    public int ReadInt(int bits = 32) => unchecked((int)(uint)Read(bits));

    public bool ReadBool() => Read(1) != 0;
}

/// <summary>
/// Decodes <c>NetPlayerChoiceResult</c> payloads of type <c>Index</c> without the game.
/// The game writes the <c>PlayerChoiceType</c> enum in ceil(log2(max)+1) bits; with max 6 (Index) that is 4 bits.
/// Other choice types reference game models and are decoded in-game with the game's own reader.
/// </summary>
public static class NetChoiceDecoder
{
    public const int ChoiceTypeBits = 4;
    public const int IndexChoiceType = 6;

    public static bool TryDecodeIndexes(byte[] payload, out List<int> indexes)
    {
        indexes = new List<int>();
        try
        {
            var reader = new BitReader(payload);
            if (reader.Read(ChoiceTypeBits) != IndexChoiceType) return false;
            int count = reader.ReadInt();
            if (count < 0 || count * 32 > reader.BitsRemaining) return false;
            for (int i = 0; i < count; i++) indexes.Add(reader.ReadInt());
            // The writer pads to whole bytes, so fewer than 8 bits may remain.
            return reader.BitsRemaining < 8;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }
}
