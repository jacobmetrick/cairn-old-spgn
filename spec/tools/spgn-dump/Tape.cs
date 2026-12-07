// SPDX-License-Identifier: MIT
using System.Text;
using System.Text.Json;

namespace SpgnDump;

/// <summary>A tape split into its container fields, header item and raw records, decoded without a schema.</summary>
public sealed class Tape
{
    public byte Major, Minor;
    public uint HeaderLength, BodyLength, StoredCrc, ComputedCrc;
    public char Profile;
    public ulong DeclaredCount;
    public object? Header;
    public List<object?> Records = new();
    public List<string> Problems = new();
    public bool CrcValid => StoredCrc == ComputedCrc;

    public static Tape Parse(byte[] b)
    {
        var t = new Tape();
        if (b.Length < 19 || Encoding.ASCII.GetString(b, 0, 4) != "SPGN") throw new FormatException("missing SPGN magic");
        t.Major = b[4]; t.Minor = b[5];
        t.HeaderLength = BitConverter.ToUInt32(b, 6);
        int pos = 10;
        var hr = new CborReader(b, pos);
        t.Header = hr.Read();
        if (hr.Position != pos + t.HeaderLength) t.Problems.Add($"header item ends at {hr.Position}, header length says {pos + t.HeaderLength}");
        pos += (int)t.HeaderLength;
        t.Profile = (char)b[pos++];
        t.BodyLength = BitConverter.ToUInt32(b, pos);
        pos += 4;
        int bodyEnd = pos + (int)t.BodyLength;
        if (bodyEnd + 4 != b.Length) t.Problems.Add($"body ends at {bodyEnd}, CRC expected there but file is {b.Length} bytes");
        t.StoredCrc = BitConverter.ToUInt32(b, b.Length - 4);
        t.ComputedCrc = Crc32C.Compute(b.AsSpan(0, b.Length - 4));
        var r = new CborReader(b, pos);
        var (major, count, indefinite) = r.ReadHead();
        if (major != 4 || indefinite) throw new FormatException("body is not a definite-length CBOR array");
        t.DeclaredCount = count;
        for (ulong i = 0; i < count && r.Position < bodyEnd; i++) t.Records.Add(r.Read());
        if ((ulong)t.Records.Count != count) t.Problems.Add($"array declares {count} records, {t.Records.Count} present");
        if (r.Position != bodyEnd) t.Problems.Add($"records end at {r.Position}, body length says {bodyEnd}");
        return t;
    }

    public static long? Key(object? map, long key)
    {
        if (map is not List<KeyValuePair<object, object?>> m) return null;
        foreach (var (k, v) in m) if (k is long l && l == key) return v is long x ? x : null;
        return null;
    }

    public static object? Get(object? map, long key)
    {
        if (map is not List<KeyValuePair<object, object?>> m) return null;
        foreach (var (k, v) in m) if (k is long l && l == key) return v;
        return null;
    }

    public string ToJson(int maxBytes)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            WriteJson(w, maxBytes);
        return Encoding.UTF8.GetString(ms.ToArray()).Replace("\r\n", "\n") + "\n";
    }

    public void WriteJson(Utf8JsonWriter w, int maxBytes)
    {
        w.WriteStartObject();
        w.WriteStartObject("container");
        w.WriteString("magic", "SPGN");
        w.WriteNumber("format_major", Major);
        w.WriteNumber("format_minor", Minor);
        w.WriteNumber("header_length", HeaderLength);
        w.WriteString("body_profile", Profile.ToString());
        w.WriteNumber("body_length", BodyLength);
        w.WriteNumber("record_count", DeclaredCount);
        w.WriteString("crc32c", StoredCrc.ToString("x8"));
        w.WriteBoolean("crc_valid", CrcValid);
        w.WriteEndObject();
        w.WritePropertyName("header");
        Value(w, Header, maxBytes);
        w.WriteStartArray("records");
        foreach (var rec in Records) Value(w, rec, maxBytes);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// JSON mapping: maps become objects with the key's decimal text as the name (order kept); byte strings
    /// become <c>{"$bytes": "hex"}</c>; integers stay numbers; text, booleans and null map directly.
    /// </summary>
    public static void Value(Utf8JsonWriter w, object? v, int maxBytes)
    {
        switch (v)
        {
            case null: w.WriteNullValue(); break;
            case bool b: w.WriteBooleanValue(b); break;
            case long l: w.WriteNumberValue(l); break;
            case ulong u: w.WriteNumberValue(u); break;
            case double d: w.WriteNumberValue(d); break;
            case string s:
                w.WriteStringValue(maxBytes > 0 && s.Length > maxBytes * 2 ? s[..(maxBytes * 2)] + $"…(+{s.Length - maxBytes * 2} chars)" : s);
                break;
            case CborBytes cb:
                w.WriteStartObject();
                var bytes = maxBytes > 0 && cb.Value.Length > maxBytes ? cb.Value[..maxBytes] : cb.Value;
                w.WriteString("$bytes", Convert.ToHexString(bytes).ToLowerInvariant() + (bytes.Length < cb.Value.Length ? $"…(+{cb.Value.Length - bytes.Length})" : ""));
                w.WriteEndObject();
                break;
            case List<object?> list:
                w.WriteStartArray();
                foreach (var x in list) Value(w, x, maxBytes);
                w.WriteEndArray();
                break;
            case List<KeyValuePair<object, object?>> map:
                w.WriteStartObject();
                foreach (var (k, x) in map) { w.WritePropertyName(k.ToString()!); Value(w, x, maxBytes); }
                w.WriteEndObject();
                break;
            case KeyValuePair<string, object?> tag:
                w.WriteStartObject();
                w.WritePropertyName("$" + tag.Key);
                Value(w, tag.Value, maxBytes);
                w.WriteEndObject();
                break;
            default: w.WriteStringValue(v.ToString()); break;
        }
    }
}
