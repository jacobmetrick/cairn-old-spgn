using Spgn;

namespace SpgnWriter;

/// <summary>
/// Where a branched tape came from (preamble key 21, header key 121; a Cairn Recorder extension). A branched tape
/// starts with records copied from another tape: a replay performed them, then handed the run to the player, whose
/// own play follows on the same tape.
/// </summary>
public sealed class BranchInfo
{
    /// <summary>File name of the replayed tape (the replayer's copy, which keeps the original's name).</summary>
    public string SourceName { get; init; } = "";
    /// <summary>The replayed tape's trailing CRC-32C as stored in the file; 0 when the source was not an .spgn tape.</summary>
    public uint SourceCrc { get; init; }
    /// <summary>Index of the last source record copied, or -1 when none was.</summary>
    public int LastCopiedIndex { get; init; } = -1;
    /// <summary>Index of the last source record the replay reported as performed.</summary>
    public int LastPerformedIndex { get; init; } = -1;
    /// <summary>The replayer's reason for the hand-off, such as "the player took over".</summary>
    public string Reason { get; init; } = "";
    /// <summary>When the branch started (Unix seconds, UTC).</summary>
    public long BranchedUnix { get; init; }
    /// <summary>
    /// The live game's mod inventory (key 7, spgn-spec E13), only when it differs from the copied preamble's key 30.
    /// </summary>
    public List<ModBuildInfo>? LiveInventory { get; init; }

    public CMap ToCbor()
    {
        var map = new CMap
        {
            { 1, SourceName },
            { 2, SourceCrc },
            { 3, LastCopiedIndex },
            { 4, LastPerformedIndex },
            { 5, Reason },
            { 6, BranchedUnix },
        };
        if (LiveInventory is { Count: > 0 }) map.Add(7, ModBuildInfo.ListToCbor(LiveInventory));
        return map;
    }

    public static BranchInfo? FromCbor(CborMap? raw) => raw == null ? null : new BranchInfo
    {
        SourceName = raw.String(1) ?? "",
        SourceCrc = (uint)(raw.Long(2) ?? 0),
        LastCopiedIndex = raw.Int(3) ?? -1,
        LastPerformedIndex = raw.Int(4) ?? -1,
        Reason = raw.String(5) ?? "",
        BranchedUnix = raw.Long(6) ?? 0,
        LiveInventory = ModBuildInfo.ListFromCbor(raw.List(7)),
    };
}

/// <summary>
/// The start of a branched journal: the records to write before recording goes on, and what the recording session
/// needs to carry on from them.
/// </summary>
/// <param name="Records">Encoded records, the preamble first (with key 21 set), in journal order.</param>
/// <param name="LastAnchor">The anchor the next record follows (anchors restart at each session record).</param>
/// <param name="SourceIncomplete">The source was marked incomplete, failed its CRC, or was not an .spgn tape.</param>
/// <param name="HasSourcePreamble">The preamble is the source's own (false: the caller's fallback was used).</param>
/// <param name="DroppedTail">Records up to the reported index left out because the game never performed them.</param>
public sealed record TapePrefix(List<byte[]> Records, long LastAnchor, bool SourceIncomplete, bool HasSourcePreamble,
    int DroppedTail, BranchInfo Branch);

/// <summary>Builds the start of a new journal from a replayed tape, up to the point where the replay handed off.</summary>
public static class TapeBranch
{
    /// <summary>
    /// Copies records 0..<paramref name="lastPerformedIndex"/> of <paramref name="source"/> byte for byte, except the
    /// preamble, which gains key 21 (<see cref="BranchInfo"/>). Records at the end of that range that the replay
    /// script marks <see cref="StepRole.Discarded"/> are left out: the game never performed them (an in-progress tape's
    /// tail after its resume point, or a room undone by a save and quit whose session record was not reached). So is a
    /// last <c>shop_purchase</c> summary whose ShopBuy was not performed. When
    /// the source has no preamble record, <paramref name="fallbackPreamble"/> is put first. The source is only read.
    /// </summary>
    public static TapePrefix FromTape(byte[] source, string sourceName, int lastPerformedIndex, string reason, long unix,
        PreambleInfo fallbackPreamble)
    {
        var tape = SpgnTape.Parse(source);
        uint crc = BitConverter.ToUInt32(source, source.Length - 4);
        int last = Math.Min(lastPerformedIndex, tape.Records.Count - 1);
        int performedEnd = last;
        if (last >= 0)
        {
            var roles = ReplayScript.Build(tape).Steps.Select(s => s.Role).ToArray();
            while (last >= 0 && roles[last] == StepRole.Discarded && tape.Records[last].Kind != RecordKind.Preamble) last--;
            // A purchase is written as an aux shop_purchase summary (an Info step) and then its ShopBuy (the Input a
            // replay performs). A replay steps past the summary before it buys, so a hand-off between the two leaves a
            // summary of a purchase the game never made (seen in the game: Take over in a shop, 2026-12-02).
            while (last >= 1 && tape.Records[last] is AuxRecord { AuxType: AuxRecord.ShopPurchase }
                   && last + 1 < tape.Records.Count && tape.Records[last + 1] is ShopBuyRecord) last--;
        }

        bool hasPreamble = tape.Records.Count > 0 && tape.Records[0].Kind == RecordKind.Preamble;
        // E13: the live game's mods, when they are not the ones the copied preamble names.
        var sourceInventory = hasPreamble ? ModBuildInfo.ListFromCbor(tape.Records[0].Raw.List(30)) : fallbackPreamble.ModInventory;
        var branch = new BranchInfo
        {
            SourceName = sourceName,
            SourceCrc = crc,
            LastCopiedIndex = last,
            LastPerformedIndex = lastPerformedIndex,
            Reason = reason,
            BranchedUnix = unix,
            LiveInventory = ModBuildInfo.SameInventory(sourceInventory, fallbackPreamble.ModInventory) ? null : fallbackPreamble.ModInventory,
        };

        var records = new List<byte[]>(last + 2);
        records.Add(WithBranch(hasPreamble ? tape.Records[0].Raw.Raw : Decode(TapeRecords.Preamble(fallbackPreamble)), branch));
        long anchor = 0;
        for (int i = hasPreamble ? 1 : 0; i <= last; i++)
        {
            var record = tape.Records[i];
            records.Add(RawBytes(source, record.Offset));
            if (record.Kind == RecordKind.Preamble) continue;
            long a = record.Anchor;
            // Anchors restart at a session record (see docs/FORMAT.md).
            anchor = record.Kind == RecordKind.Session ? a : Math.Max(anchor, a);
        }
        bool incomplete = tape.Header.Incomplete || !tape.CrcValid;
        return new TapePrefix(records, anchor, incomplete, hasPreamble, performedEnd - last, branch);
    }

    /// <summary>
    /// A branch from a replayed file that is not an .spgn tape (a Spire Codex journal): only the preamble, with key
    /// 21 set. Nothing of the run before the hand-off is on the tape, so the caller marks it incomplete.
    /// </summary>
    public static TapePrefix Empty(string sourceName, int lastPerformedIndex, string reason, long unix, PreambleInfo fallbackPreamble)
    {
        var branch = new BranchInfo
        {
            SourceName = sourceName,
            LastPerformedIndex = lastPerformedIndex,
            Reason = reason,
            BranchedUnix = unix,
        };
        return new TapePrefix(new List<byte[]> { WithBranch(Decode(TapeRecords.Preamble(fallbackPreamble)), branch) },
            0, SourceIncomplete: true, HasSourcePreamble: false, DroppedTail: 0, branch);
    }

    private static byte[] RawBytes(byte[] source, int offset)
    {
        var reader = new CborReader(source, offset);
        reader.Read();
        return source[offset..reader.Position];
    }

    private static Dictionary<object, object?> Decode(CMap map)
    {
        byte[] bytes = CborEncoder.Encode(map);
        return (Dictionary<object, object?>)new CborReader(bytes, 0).Read()!;
    }

    private static byte[] WithBranch(Dictionary<object, object?> preamble, BranchInfo branch)
    {
        // Keep the source's key order; a branch of a branch replaces the earlier key 21.
        var copy = new Dictionary<object, object?>();
        foreach (var (k, v) in preamble)
            if (!(k is long key && key == 21)) copy[k] = v;
        copy[21L] = branch.ToCbor();
        return CborEncoder.Encode(copy);
    }
}
