using System.Text;

namespace Spgn;

/// <summary>
/// Minimal CBOR decoder covering the subset Spirebird tapes use: unsigned and negative integers,
/// byte strings, text strings, arrays, maps, booleans, null and floats.
/// Maps decode to <see cref="Dictionary{TKey,TValue}"/> keyed by <see cref="long"/> or <see cref="string"/>.
/// </summary>
public sealed class CborReader
{
    private readonly byte[] _buffer;

    public CborReader(byte[] buffer, int position)
    {
        _buffer = buffer;
        Position = position;
    }

    public int Position { get; private set; }

    public (int Major, long Value, int Additional) ReadHead()
    {
        byte initial = _buffer[Position++];
        int major = initial >> 5;
        int additional = initial & 31;
        long value;
        if (additional < 24) value = additional;
        else if (additional == 24) value = _buffer[Position++];
        else if (additional == 25) { value = (_buffer[Position] << 8) | _buffer[Position + 1]; Position += 2; }
        else if (additional == 26) { value = ((long)_buffer[Position] << 24) | ((long)_buffer[Position + 1] << 16) | ((long)_buffer[Position + 2] << 8) | _buffer[Position + 3]; Position += 4; }
        else if (additional == 27)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | _buffer[Position + i];
            Position += 8;
            value = unchecked((long)v);
        }
        else if (additional == 31) value = -1;
        else throw new FormatException($"Unsupported CBOR additional info {additional} at offset {Position - 1}.");
        return (major, value, additional);
    }

    public object? Read()
    {
        int start = Position;
        var (major, value, additional) = ReadHead();
        switch (major)
        {
            case 0: return value;
            case 1: return -1 - value;
            case 2:
            {
                var bytes = new byte[value];
                Array.Copy(_buffer, Position, bytes, 0, value);
                Position += (int)value;
                return bytes;
            }
            case 3:
            {
                string text = Encoding.UTF8.GetString(_buffer, Position, (int)value);
                Position += (int)value;
                return text;
            }
            case 4:
            {
                if (additional == 31) throw new FormatException($"Indefinite-length arrays are not supported (offset {start}).");
                var list = new List<object?>((int)Math.Min(value, 4096));
                for (long i = 0; i < value; i++) list.Add(Read());
                return list;
            }
            case 5:
            {
                if (additional == 31) throw new FormatException($"Indefinite-length maps are not supported (offset {start}).");
                var map = new Dictionary<object, object?>();
                for (long i = 0; i < value; i++)
                {
                    object key = Read() ?? throw new FormatException($"Null map key at offset {start}.");
                    map[key] = Read();
                }
                return map;
            }
            case 7:
                return additional switch
                {
                    20 => false,
                    21 => true,
                    22 or 23 => null,
                    25 => (double)BitConverter.UInt16BitsToHalf((ushort)value),
                    26 => (double)BitConverter.Int32BitsToSingle((int)value),
                    27 => BitConverter.Int64BitsToDouble(value),
                    _ => throw new FormatException($"Unsupported CBOR simple value {additional} at offset {start}."),
                };
            default:
                throw new FormatException($"Unsupported CBOR major type {major} at offset {start}.");
        }
    }
}

/// <summary>Typed accessors for a decoded CBOR map with integer keys.</summary>
public sealed class CborMap
{
    public CborMap(Dictionary<object, object?> raw) => Raw = raw;

    public Dictionary<object, object?> Raw { get; }

    public bool Has(long key) => Raw.ContainsKey(key);

    public object? Get(long key) => Raw.TryGetValue(key, out var v) ? v : null;

    public long? Long(long key) => Get(key) switch
    {
        long l => l,
        double d => (long)d,
        _ => null,
    };

    public int? Int(long key) => Long(key) is { } l ? (int)l : null;

    public string? String(long key) => Get(key) as string;

    public bool? Bool(long key) => Get(key) as bool?;

    public byte[]? Bytes(long key) => Get(key) as byte[];

    public CborMap? Map(long key) => Get(key) is Dictionary<object, object?> d ? new CborMap(d) : null;

    public List<object?>? List(long key) => Get(key) as List<object?>;

    public List<string> Strings(long key) => List(key)?.OfType<string>().ToList() ?? new List<string>();

    /// <summary>Reads a map of integer keys to integer values, such as RNG counters.</summary>
    public Dictionary<int, long> LongMap(long key)
    {
        var result = new Dictionary<int, long>();
        if (Get(key) is Dictionary<object, object?> d)
            foreach (var (k, v) in d)
                if (k is long lk && v is long lv) result[(int)lk] = lv;
        return result;
    }
}
