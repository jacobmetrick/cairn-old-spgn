using System.Security.Cryptography;
using System.Text;

namespace Spgn;

/// <summary>
/// One mod's build (Cairn E13 part A, an entry of preamble key 30 / session key 30): where it came
/// from, hashes of the files the game loaded, and a summary of the Harmony patches it applied. Read the same way
/// Cairn Recorder writes it (<c>SpgnWriter.ModBuildInfo</c>), and built from the live game for comparison.
/// </summary>
public sealed class ModBuild
{
    /// <summary>1 = the game's <c>mods</c> folder, 2 = Steam Workshop, 0 = unknown.</summary>
    public int Source { get; init; } = 1;
    public ulong? WorkshopId { get; init; }
    /// <summary>The manifest's <c>affects_gameplay</c> (key 3, written only when false).</summary>
    public bool AffectsGameplay { get; init; } = true;
    /// <summary>First 16 bytes of SHA-256 of <c>&lt;id&gt;.dll</c>.</summary>
    public byte[]? DllHash { get; init; }
    /// <summary>First 16 bytes of SHA-256 of <c>&lt;id&gt;.pck</c>.</summary>
    public byte[]? PckHash { get; init; }
    /// <summary>Registered assemblies with no file to hash (key 6).</summary>
    public int OtherAssemblies { get; init; }
    public PatchSummary? Patches { get; init; }
    /// <summary>Hashes of other DLLs loaded from inside the mod's folder, sorted (key 8).</summary>
    public IReadOnlyList<byte[]> OtherDlls { get; init; } = Array.Empty<byte[]>();

    public static ModBuild FromCbor(CborMap raw) => new()
    {
        Source = raw.Int(1) ?? 0,
        WorkshopId = raw.Get(2) switch { long l when l >= 0 => (ulong)l, ulong u => u, _ => null },
        AffectsGameplay = raw.Bool(3) ?? true,
        DllHash = raw.Bytes(4),
        PckHash = raw.Bytes(5),
        OtherAssemblies = raw.Int(6) ?? 0,
        Patches = PatchSummary.FromCbor(raw.List(7)),
        OtherDlls = raw.List(8)?.OfType<byte[]>().ToList() ?? new List<byte[]>(),
    };

    /// <summary>An inventory list (preamble key 30); an entry that is not a map reads as source 0 with nothing known.</summary>
    public static List<ModBuild>? ListFromCbor(List<object?>? raw) => raw?
        .Select(e => e is Dictionary<object, object?> d ? FromCbor(new CborMap(d)) : new ModBuild { Source = 0 })
        .ToList();

    /// <summary>True when the files are the same: DLL, PCK, other DLLs and the count of assemblies with no file.</summary>
    public bool SameFiles(ModBuild other) =>
        SameBytes(DllHash, other.DllHash) && SameBytes(PckHash, other.PckHash) && OtherAssemblies == other.OtherAssemblies
        && OtherDlls.Count == other.OtherDlls.Count && OtherDlls.Zip(other.OtherDlls).All(p => SameBytes(p.First, p.Second));

    public static bool SameBytes(byte[]? a, byte[]? b) => a == null || b == null ? a == b : a.AsSpan().SequenceEqual(b);

    /// <summary>A short hash for messages: the first 4 bytes in hex, or "none".</summary>
    public static string Short(byte[]? hash) => hash == null ? "none" : Convert.ToHexString(hash, 0, Math.Min(4, hash.Length)).ToLowerInvariant();

    /// <summary>First 16 bytes of SHA-256 of a file's contents, as the recorder hashes mod files.</summary>
    public static byte[] HashFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        return SHA256.HashData(stream)[..16];
    }
}

/// <summary>
/// The Harmony patches one owner applied (E13 inventory key 7, and each entry of preamble key 31): methods patched, how
/// many of them are outside UI code, and an 8-byte digest of the sorted lines
/// <c>&lt;declaring type&gt;.&lt;method&gt;(&lt;parameter types&gt;)\t&lt;kind&gt;</c>.
/// </summary>
public sealed class PatchSummary
{
    public int Methods { get; init; }
    public int NonUiMethods { get; init; }
    public byte[] Digest { get; init; } = new byte[8];

    public static PatchSummary? FromCbor(List<object?>? raw) => raw is { Count: >= 3 } && raw[0] is long or ulong && raw[1] is long or ulong
        ? new PatchSummary { Methods = (int)Convert.ToInt64(raw[0]), NonUiMethods = (int)Convert.ToInt64(raw[1]), Digest = raw[2] as byte[] ?? new byte[8] }
        : null;

    /// <summary>One patch: the patched method (its line text without the kind), whether it is UI code, and its kind.</summary>
    public readonly record struct Patch(string Method, bool IsUi, string Kind)
    {
        public string Line => Method + "\t" + Kind;
    }

    /// <summary>
    /// Summarizes patches as the recorder does: the digest is the first 8 bytes of SHA-256 of the lines sorted by
    /// ordinal comparison and joined with <c>\n</c> (UTF-8). Null when there are none.
    /// </summary>
    public static PatchSummary? Of(IEnumerable<Patch> patches)
    {
        var list = patches.ToList();
        if (list.Count == 0) return null;
        var lines = list.Select(p => p.Line).ToList();
        lines.Sort(StringComparer.Ordinal);
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", lines)))[..8];
        var methods = list.GroupBy(p => p.Method, StringComparer.Ordinal).ToList();
        return new PatchSummary { Methods = methods.Count, NonUiMethods = methods.Count(g => !g.First().IsUi), Digest = digest };
    }

    public bool SameAs(PatchSummary? other) =>
        other != null && Methods == other.Methods && NonUiMethods == other.NonUiMethods && Digest.AsSpan().SequenceEqual(other.Digest);

    public override string ToString() => $"{Methods} method(s), {NonUiMethods} outside UI, digest {Convert.ToHexString(Digest).ToLowerInvariant()}";

    /// <summary>UI code for the non-UI count (spgn-spec E13): the game's node, audio, animation, Spine binding and
    /// localization namespaces, a namespace that names VFX, or Godot. A heuristic.</summary>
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

/// <summary>Patches whose patch method belongs to no loaded mod, by Harmony owner ID (E13 preamble key 31).</summary>
public sealed record UnattributedPatches(string Owner, PatchSummary Summary)
{
    public static List<UnattributedPatches> ListFromCbor(List<object?>? raw)
    {
        var result = new List<UnattributedPatches>();
        foreach (var e in raw ?? new List<object?>())
        {
            if (e is not List<object?> { Count: >= 4 } l || l[0] is not string owner) continue;
            if (PatchSummary.FromCbor(l.Skip(1).ToList()) is { } summary) result.Add(new UnattributedPatches(owner, summary));
        }
        return result;
    }
}

/// <summary>
/// The mod inventory a Cairn tape recorded (E13 part A): the loaded mods of preamble key 4 with their builds (key 30),
/// the patches no loaded mod owned (key 31), and the inventories of resumed sessions that differ (session key 30).
/// Read from the preamble record only; without one, the mods come from header key 3 and there are no builds.
/// Header keys 130 and 131 (copies written by Recorder 0.4.1 and earlier) are ignored.
/// </summary>
public sealed class TapeModInventory
{
    /// <summary>The loaded mods, in load order (preamble key 4; header key 3 without run-metadata entries).</summary>
    public required IReadOnlyList<TapeMod> Mods { get; init; }
    /// <summary>Each mod's build in the order of <see cref="Mods"/>, or null when the tape has no key 30.</summary>
    public IReadOnlyList<ModBuild>? Builds { get; init; }
    public IReadOnlyList<UnattributedPatches> Unattributed { get; init; } = Array.Empty<UnattributedPatches>();
    /// <summary>Session records (resumes) whose game had another inventory, with that inventory, in tape order.</summary>
    public IReadOnlyList<(int RecordIndex, IReadOnlyList<ModBuild> Builds)> SessionChanges { get; init; } = Array.Empty<(int, IReadOnlyList<ModBuild>)>();

    /// <summary>True when the tape has build data (preamble key 30).</summary>
    public bool HasBuilds => Builds is { Count: > 0 };

    /// <summary>Null for tapes not written by Cairn Recorder: key 30 means nothing on them.</summary>
    public static TapeModInventory? From(SpgnTape tape)
    {
        if (tape.Header.Producer != TapeProducer.Ours) return null;
        var preamble = tape.Records.FirstOrDefault(r => r.KindValue == (int)RecordKind.Preamble);
        IReadOnlyList<TapeMod> mods;
        List<ModBuild>? builds;
        List<UnattributedPatches> unattributed;
        if (preamble != null && preamble.Raw.Has(4))
        {
            mods = (preamble.Raw.List(4) ?? new List<object?>()).OfType<List<object?>>()
                .Select(m => new TapeMod(m.ElementAtOrDefault(0) as string ?? "", m.ElementAtOrDefault(1) as string ?? "")).ToList();
            builds = ModBuild.ListFromCbor(preamble.Raw.List(30));
            unattributed = UnattributedPatches.ListFromCbor(preamble.Raw.List(31));
        }
        else
        {
            // No preamble: the mods list only. Builds are never read from the header (keys 130 and 131 were dropped
            // from E13; Recorder 0.4.1 and earlier still wrote them, and they are ignored).
            mods = tape.Header.Mods.Where(m => !m.IsRunMetadata).ToList();
            builds = null;
            unattributed = new List<UnattributedPatches>();
        }
        var sessions = tape.Records.OfType<SessionRecord>()
            .Select(s => (s.Index, Builds: ModBuild.ListFromCbor(s.Raw.List(30))))
            .Where(s => s.Builds is { Count: > 0 })
            .Select(s => (s.Index, (IReadOnlyList<ModBuild>)s.Builds!))
            .ToList();
        return new TapeModInventory { Mods = mods, Builds = builds, Unattributed = unattributed, SessionChanges = sessions };
    }

    /// <summary>
    /// The builds the recording game had at a record: the preamble's, or the last differing session inventory at or
    /// before it (a replay that starts from a save after a resume).
    /// </summary>
    public IReadOnlyList<ModBuild>? BuildsAt(int recordIndex) =>
        SessionChanges.LastOrDefault(s => s.RecordIndex <= recordIndex) is { Builds: { } b } ? b : Builds;
}
