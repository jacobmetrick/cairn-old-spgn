// SPDX-License-Identifier: MIT
using System.Text;

namespace SpgnDump;

/// <summary>A CBOR byte string, kept apart from arrays so it can be shown as hex.</summary>
public sealed record CborBytes(byte[] Value);

/// <summary>
/// A generic, schema-free CBOR (RFC 8949) reader. It decodes any well-formed item, so a reader can skip
/// records and keys it does not know. Maps keep their key order. Integer keys come back as long (or ulong
/// above long.MaxValue); text as string; byte strings as <see cref="CborBytes"/>.
/// </summary>
public sealed class CborReader
{
    private readonly byte[] _data;
    public int Position { get; private set; }

    public CborReader(byte[] data, int position) { _data = data; Position = position; }

    public (int Major, ulong Arg, bool Indefinite) ReadHead()
    {
        byte b = _data[Position++];
        int major = b >> 5, info = b & 0x1F;
        ulong arg = info switch
        {
            < 24 => (ulong)info,
            24 => _data[Position++],
            25 => Be(2),
            26 => Be(4),
            27 => Be(8),
            31 => 0,
            _ => throw new FormatException($"Reserved CBOR additional info {info} at {Position - 1}."),
        };
        return (major, arg, info == 31);
    }

    private ulong Be(int n)
    {
        ulong v = 0;
        for (int i = 0; i < n; i++) v = (v << 8) | _data[Position++];
        return v;
    }

    public object? Read()
    {
        int start = Position;
        var (major, arg, indefinite) = ReadHead();
        switch (major)
        {
            case 0: return arg <= long.MaxValue ? (object)(long)arg : arg;
            case 1: return arg <= long.MaxValue ? -1 - (long)arg : throw new FormatException("Negative integer out of range.");
            case 2:
            case 3:
            {
                byte[] bytes;
                if (indefinite)
                {
                    var buf = new List<byte>();
                    while (_data[Position] != 0xFF) { var chunk = Read(); buf.AddRange(chunk is CborBytes cb ? cb.Value : Encoding.UTF8.GetBytes((string)chunk!)); }
                    Position++;
                    bytes = buf.ToArray();
                }
                else
                {
                    bytes = _data.AsSpan(Position, checked((int)arg)).ToArray();
                    Position += (int)arg;
                }
                return major == 2 ? new CborBytes(bytes) : Encoding.UTF8.GetString(bytes);
            }
            case 4:
            {
                var list = new List<object?>();
                if (indefinite) { while (_data[Position] != 0xFF) list.Add(Read()); Position++; }
                else for (ulong i = 0; i < arg; i++) list.Add(Read());
                return list;
            }
            case 5:
            {
                var map = new List<KeyValuePair<object, object?>>();
                if (indefinite) { while (_data[Position] != 0xFF) map.Add(new(Read()!, Read())); Position++; }
                else for (ulong i = 0; i < arg; i++) map.Add(new(Read()!, Read()));
                return map;
            }
            case 6: return new KeyValuePair<string, object?>($"tag:{arg}", Read());
            case 7:
                return (int)(_data[start] & 0x1F) switch
                {
                    20 => false,
                    21 => true,
                    22 => null,
                    23 => "<undefined>",
                    25 => (double)BitConverter.UInt16BitsToHalf((ushort)arg),
                    26 => (double)BitConverter.UInt32BitsToSingle((uint)arg),
                    27 => BitConverter.UInt64BitsToDouble(arg),
                    _ => $"<simple {arg}>",
                };
            default: throw new FormatException($"Bad major type {major}.");
        }
    }

    /// <summary>Skips one item without building it: what a reader does with a record kind it does not know.</summary>
    public void Skip() => Read();
}

/// <summary>Ordered integer-keyed map for writing.</summary>
public sealed class CMap : List<KeyValuePair<long, object?>>
{
    public void Add(long key, object? value) => Add(new KeyValuePair<long, object?>(key, value));
}

/// <summary>Ordered text-keyed map for writing (Cairn E10 property names).</summary>
public sealed class TMap : List<KeyValuePair<string, object?>>
{
    public void Add(string key, object? value) => Add(new KeyValuePair<string, object?>(key, value));
}

/// <summary>Definite-length CBOR writer with shortest-form heads, matching what both known producers write.</summary>
public sealed class CborWriter
{
    private readonly MemoryStream _out = new();
    public byte[] ToArray() => _out.ToArray();

    public static byte[] Encode(object? v) { var w = new CborWriter(); w.Write(v); return w.ToArray(); }

    public void Write(object? v)
    {
        switch (v)
        {
            case null: _out.WriteByte(0xF6); break;
            case bool b: _out.WriteByte(b ? (byte)0xF5 : (byte)0xF4); break;
            case int i: WriteInt(i); break;
            case long l: WriteInt(l); break;
            case uint u: Head(0, u); break;
            case ulong u: Head(0, u); break;
            case string s: { var b = Encoding.UTF8.GetBytes(s); Head(3, (ulong)b.Length); _out.Write(b); break; }
            case byte[] bytes: Head(2, (ulong)bytes.Length); _out.Write(bytes); break;
            case CMap m: Head(5, (ulong)m.Count); foreach (var (k, x) in m) { WriteInt(k); Write(x); } break;
            case TMap t: Head(5, (ulong)t.Count); foreach (var (k, x) in t) { Write(k); Write(x); } break;
            case System.Collections.IEnumerable e:
            {
                var items = e.Cast<object?>().ToList();
                Head(4, (ulong)items.Count);
                foreach (var x in items) Write(x);
                break;
            }
            default: throw new ArgumentException($"Cannot encode {v.GetType().Name}");
        }
    }

    public void WriteInt(long v) { if (v >= 0) Head(0, (ulong)v); else Head(1, (ulong)(-1 - v)); }
    public void WriteArrayHead(int n) => Head(4, (ulong)n);
    public void WriteRaw(byte[] b) => _out.Write(b);

    private void Head(int major, ulong v)
    {
        byte m = (byte)(major << 5);
        if (v < 24) _out.WriteByte((byte)(m | v));
        else if (v <= 0xFF) { _out.WriteByte((byte)(m | 24)); _out.WriteByte((byte)v); }
        else if (v <= 0xFFFF) { _out.WriteByte((byte)(m | 25)); Be(v, 2); }
        else if (v <= 0xFFFFFFFF) { _out.WriteByte((byte)(m | 26)); Be(v, 4); }
        else { _out.WriteByte((byte)(m | 27)); Be(v, 8); }
    }

    private void Be(ulong v, int n) { for (int s = (n - 1) * 8; s >= 0; s -= 8) _out.WriteByte((byte)(v >> s)); }
}

/// <summary>CRC-32C (Castagnoli, reflected polynomial 0x82F63B78, init and final XOR 0xFFFFFFFF).</summary>
public static class Crc32C
{
    private static readonly uint[] Table = Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0x82F63B78u : c >> 1;
        return c;
    }).ToArray();

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}
