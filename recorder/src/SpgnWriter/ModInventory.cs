using System.Security.Cryptography;
using System.Text;
using Spgn;

namespace SpgnWriter;

/// <summary>
/// One loaded mod's build (spgn-spec E13, an entry of preamble key 30 / header key 130 / session key 30): where it came
/// from and hashes of the files the game loaded. Entries are in the order of preamble key 4. No folder paths.
/// </summary>
public sealed class ModBuildInfo
{
    /// <summary>1 = the game's <c>mods</c> folder, 2 = Steam Workshop (the game's <c>ModSource</c>).</summary>
    public int Source { get; init; } = 1;
    public ulong? WorkshopId { get; init; }
    /// <summary>The manifest's <c>affects_gameplay</c>; written only when false.</summary>
    public bool AffectsGameplay { get; init; } = true;
    /// <summary>First 16 bytes of SHA-256 of <c>&lt;id&gt;.dll</c>.</summary>
    public byte[]? DllHash { get; init; }
    /// <summary>First 16 bytes of SHA-256 of <c>&lt;id&gt;.pck</c>.</summary>
    public byte[]? PckHash { get; init; }
    /// <summary>Assemblies the mod registered besides the ones with a file to hash (written when above 0).</summary>
    public int OtherAssemblies { get; init; }
    public PatchSummary? Patches { get; init; }
    /// <summary>Hashes of other DLLs loaded from inside the mod's folder, sorted.</summary>
    public List<byte[]> OtherDlls { get; init; } = new();

    public CMap ToCbor()
    {
        var map = new CMap { { 1, Source } };
        map.AddIf(2, WorkshopId);
        if (!AffectsGameplay) map.Add(3, false);
        map.AddIf(4, DllHash);
        map.AddIf(5, PckHash);
        if (OtherAssemblies > 0) map.Add(6, OtherAssemblies);
        if (Patches != null) map.Add(7, Patches.ToCbor());
        if (OtherDlls.Count > 0) map.Add(8, OtherDlls.OrderBy(h => h, ByteOrder.Instance).ToList());
        return map;
    }

    public static ModBuildInfo FromCbor(CborMap raw) => new()
    {
        Source = raw.Int(1) ?? 0,
        WorkshopId = raw.Long(2) is { } w ? (ulong)w : null,
        AffectsGameplay = raw.Bool(3) ?? true,
        DllHash = raw.Bytes(4),
        PckHash = raw.Bytes(5),
        OtherAssemblies = raw.Int(6) ?? 0,
        Patches = PatchSummary.FromCbor(raw.List(7)),
        OtherDlls = raw.List(8)?.OfType<byte[]>().ToList() ?? new List<byte[]>(),
    };

    public static List<object?> ListToCbor(IEnumerable<ModBuildInfo> mods) => mods.Select(m => (object?)m.ToCbor()).ToList();

    public static List<ModBuildInfo>? ListFromCbor(List<object?>? raw) => raw?
        .Select(e => e is Dictionary<object, object?> d ? FromCbor(new CborMap(d)) : new ModBuildInfo { Source = 0 })
        .ToList();

    /// <summary>True when two inventories encode to the same bytes (null and empty are both "none").</summary>
    public static bool SameInventory(IReadOnlyList<ModBuildInfo>? a, IReadOnlyList<ModBuildInfo>? b)
    {
        if ((a?.Count ?? 0) == 0 || (b?.Count ?? 0) == 0) return (a?.Count ?? 0) == (b?.Count ?? 0);
        return CborEncoder.Encode(ListToCbor(a!)).AsSpan().SequenceEqual(CborEncoder.Encode(ListToCbor(b!)));
    }

    /// <summary>First 16 bytes of SHA-256 of a file's contents.</summary>
    public static byte[] HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return SHA256.HashData(stream)[..16];
    }
}

/// <summary>
/// The Harmony patches one owner applied (spgn-spec E13 inventory key 7, and each entry of preamble key 31): how many
/// methods it patches, how many of them are outside UI code, and an 8-byte digest of the sorted lines
/// <c>&lt;declaring type&gt;.&lt;method&gt;(&lt;parameter types&gt;)\t&lt;kind&gt;</c>.
/// </summary>
public sealed class PatchSummary
{
    public int Methods { get; init; }
    public int NonUiMethods { get; init; }
    public byte[] Digest { get; init; } = new byte[8];

    public List<object?> ToCbor() => new() { Methods, NonUiMethods, Digest };

    public static PatchSummary? FromCbor(List<object?>? raw) => raw is { Count: >= 3 }
        ? new PatchSummary { Methods = (int)Convert.ToInt64(raw[0]), NonUiMethods = (int)Convert.ToInt64(raw[1]), Digest = raw[2] as byte[] ?? new byte[8] }
        : null;

    /// <summary>One patch: the patched method (its line text without the kind), whether it is UI code, and its kind.</summary>
    public readonly record struct Patch(string Method, bool IsUi, string Kind)
    {
        public string Line => Method + "\t" + Kind;
    }

    /// <summary>
    /// Summarizes patches. The digest is the first 8 bytes of SHA-256 of the lines sorted by ordinal comparison and
    /// joined with <c>\n</c> (UTF-8). A method patched twice by the same owner with the same kind gives two equal lines.
    /// Null when there are none.
    /// </summary>
    public static PatchSummary? Of(IEnumerable<Patch> patches)
    {
        var list = patches.ToList();
        if (list.Count == 0) return null;
        var lines = list.Select(p => p.Line).ToList();
        lines.Sort(StringComparer.Ordinal);
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))[..8];
        var methods = list.GroupBy(p => p.Method, StringComparer.Ordinal).ToList();
        return new PatchSummary
        {
            Methods = methods.Count,
            NonUiMethods = methods.Count(g => !g.First().IsUi),
            Digest = digest,
        };
    }

    public bool SameAs(PatchSummary? other) =>
        other != null && Methods == other.Methods && NonUiMethods == other.NonUiMethods && Digest.AsSpan().SequenceEqual(other.Digest);

    /// <summary>
    /// UI code for the non-UI count: methods declared in the game's node, audio, animation, Spine binding and
    /// localization namespaces, in a namespace that names VFX, or in Godot itself. A heuristic, not a guarantee.
    /// </summary>
    public static bool IsUiNamespace(string? ns)
    {
        if (string.IsNullOrEmpty(ns)) return false;
        foreach (string prefix in UiPrefixes)
            if (ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal)) return true;
        return ns.Contains("vfx", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] UiPrefixes =
    {
        "MegaCrit.Sts2.Core.Nodes", "MegaCrit.Sts2.Core.Audio", "MegaCrit.Sts2.Core.Animation",
        "MegaCrit.Sts2.Core.Bindings.MegaSpine", "MegaCrit.Sts2.Core.Localization", "MegaCrit.Nodes", "Godot",
    };
}

/// <summary>
/// Patches whose patch method belongs to no loaded mod, grouped by Harmony owner ID (spgn-spec E13, preamble key 31 /
/// header key 131): <c>[owner, methods, outside UI, digest]</c>.
/// </summary>
public sealed record UnattributedPatches(string Owner, PatchSummary Summary)
{
    public List<object?> ToCbor() => new() { Owner, Summary.Methods, Summary.NonUiMethods, Summary.Digest };

    public static List<UnattributedPatches> ListFromCbor(List<object?>? raw)
    {
        var result = new List<UnattributedPatches>();
        foreach (var e in raw ?? new List<object?>())
        {
            if (e is not List<object?> { Count: >= 4 } l || l[0] is not string owner) continue;
            var summary = PatchSummary.FromCbor(l.Skip(1).ToList());
            if (summary != null) result.Add(new UnattributedPatches(owner, summary));
        }
        return result;
    }
}

/// <summary>
/// Run-end check of E13's patch summaries: the mods (and unattributed Harmony owners) whose patches differ from those
/// at the start of the session.
/// </summary>
public static class PatchDrift
{
    public static List<string> Changed(IReadOnlyList<string> modIds, IReadOnlyList<ModBuildInfo> before, IReadOnlyList<ModBuildInfo> after,
        IReadOnlyList<UnattributedPatches> unattributedBefore, IReadOnlyList<UnattributedPatches> unattributedAfter)
    {
        var changed = new List<string>();
        int n = Math.Min(modIds.Count, Math.Min(before.Count, after.Count));
        for (int i = 0; i < n; i++)
        {
            var (a, b) = (before[i].Patches, after[i].Patches);
            if (a == null && b == null) continue;
            if (a == null || !a.SameAs(b)) changed.Add(modIds[i]);
        }
        var ub = unattributedBefore.ToDictionary(u => u.Owner, u => u.Summary, StringComparer.Ordinal);
        var ua = unattributedAfter.ToDictionary(u => u.Owner, u => u.Summary, StringComparer.Ordinal);
        foreach (string owner in ub.Keys.Union(ua.Keys).OrderBy(o => o, StringComparer.Ordinal))
            if (!ub.TryGetValue(owner, out var s) || !s.SameAs(ua.GetValueOrDefault(owner))) changed.Add("harmony:" + owner);
        return changed;
    }

    /// <summary>The Fault record text for <see cref="Changed"/>'s result.</summary>
    public static string FaultMessage(IReadOnlyList<string> changed) =>
        "mod patches changed during the run (E13 patch digests differ from the session start): " + string.Join(", ", changed);
}

internal sealed class ByteOrder : IComparer<byte[]>
{
    public static readonly ByteOrder Instance = new();
    public int Compare(byte[]? x, byte[]? y) => x == null || y == null ? Comparer<object?>.Default.Compare(x, y) : x.AsSpan().SequenceCompareTo(y);
}
