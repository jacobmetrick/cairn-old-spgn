using System.Collections;
using System.Text;

namespace SpgnWriter;

/// <summary>
/// An ordered CBOR map with integer keys. Keys are written in insertion order, which keeps records readable
/// and matches the order the format description lists them in.
/// </summary>
public sealed class CMap : IEnumerable<KeyValuePair<long, object?>>
{
    private readonly List<KeyValuePair<long, object?>> _items = new();

    public int Count => _items.Count;

    /// <summary>Adds a pair. Use with collection initializers: <c>new CMap { { 0, 3 }, { 1, anchor } }</c>.</summary>
    public void Add(long key, object? value) => _items.Add(new(key, value));

    /// <summary>Adds a pair only when the value is not null, for optional keys.</summary>
    public CMap AddIf(long key, object? value)
    {
        if (value != null) _items.Add(new(key, value));
        return this;
    }

    public IEnumerator<KeyValuePair<long, object?>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// An ordered CBOR map with text keys, for JSON objects (spgn-spec E13, RFC 8949 section 6.2). Keys are written in
/// insertion order, which is the order of the JSON the game wrote.
/// </summary>
public sealed class TMap : IEnumerable<KeyValuePair<string, object?>>
{
    private readonly List<KeyValuePair<string, object?>> _items = new();

    public int Count => _items.Count;

    public void Add(string key, object? value) => _items.Add(new(key, value));

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>
/// Minimal definite-length CBOR encoder (RFC 8949) for the value types tapes use: integers, text, byte strings,
/// booleans, null, 64-bit floats, arrays, integer-keyed maps and text-keyed maps (<see cref="TMap"/>). Every head uses
/// the shortest encoding.
/// </summary>
public sealed class CborEncoder
{
    private readonly MemoryStream _out = new();

    public static byte[] Encode(object? value)
    {
        var encoder = new CborEncoder();
        encoder.Write(value);
        return encoder.ToArray();
    }

    public byte[] ToArray() => _out.ToArray();

    public void Write(object? value)
    {
        switch (value)
        {
            case null: _out.WriteByte(0xF6); break;
            case bool b: _out.WriteByte(b ? (byte)0xF5 : (byte)0xF4); break;
            case byte v: WriteInt(v); break;
            case short v: WriteInt(v); break;
            case ushort v: WriteInt(v); break;
            case int v: WriteInt(v); break;
            case uint v: WriteInt(v); break;
            case long v: WriteInt(v); break;
            case ulong v: WriteHead(0, v); break;
            case double d:
            {
                // Major type 7, additional 27: an IEEE 754 double, big-endian. Only JSON numbers in mod state (E13).
                _out.WriteByte(0xFB);
                ulong bits = (ulong)BitConverter.DoubleToInt64Bits(d);
                for (int shift = 56; shift >= 0; shift -= 8) _out.WriteByte((byte)(bits >> shift));
                break;
            }
            case string s:
            {
                byte[] bytes = Encoding.UTF8.GetBytes(s);
                WriteHead(3, (ulong)bytes.Length);
                _out.Write(bytes);
                break;
            }
            case byte[] bytes:
                WriteHead(2, (ulong)bytes.Length);
                _out.Write(bytes);
                break;
            case ArraySegment<byte> seg:
                WriteHead(2, (ulong)seg.Count);
                _out.Write(seg.AsSpan());
                break;
            case CMap map:
                WriteHead(5, (ulong)map.Count);
                foreach (var (k, v) in map)
                {
                    WriteInt(k);
                    Write(v);
                }
                break;
            case TMap tmap:
                WriteHead(5, (ulong)tmap.Count);
                foreach (var (k, v) in tmap)
                {
                    Write(k);
                    Write(v);
                }
                break;
            case IDictionary dict:
                WriteHead(5, (ulong)dict.Count);
                foreach (DictionaryEntry e in dict)
                {
                    Write(e.Key);
                    Write(e.Value);
                }
                break;
            case IEnumerable list:
            {
                var items = list.Cast<object?>().ToList();
                WriteHead(4, (ulong)items.Count);
                foreach (object? item in items) Write(item);
                break;
            }
            default:
                throw new ArgumentException($"Cannot encode {value.GetType().Name} as CBOR.");
        }
    }

    public void WriteInt(long value)
    {
        if (value >= 0) WriteHead(0, (ulong)value);
        else WriteHead(1, (ulong)(-1 - value));
    }

    /// <summary>Writes an array head; the caller writes the items.</summary>
    public void WriteArrayHead(int count) => WriteHead(4, (ulong)count);

    /// <summary>Appends bytes that are already CBOR-encoded.</summary>
    public void WriteRaw(ReadOnlySpan<byte> encoded) => _out.Write(encoded);

    private void WriteHead(int major, ulong value)
    {
        byte m = (byte)(major << 5);
        if (value < 24) _out.WriteByte((byte)(m | value));
        else if (value <= byte.MaxValue) { _out.WriteByte((byte)(m | 24)); _out.WriteByte((byte)value); }
        else if (value <= ushort.MaxValue)
        {
            _out.WriteByte((byte)(m | 25));
            _out.WriteByte((byte)(value >> 8));
            _out.WriteByte((byte)value);
        }
        else if (value <= uint.MaxValue)
        {
            _out.WriteByte((byte)(m | 26));
            for (int shift = 24; shift >= 0; shift -= 8) _out.WriteByte((byte)(value >> shift));
        }
        else
        {
            _out.WriteByte((byte)(m | 27));
            for (int shift = 56; shift >= 0; shift -= 8) _out.WriteByte((byte)(value >> shift));
        }
    }
}
