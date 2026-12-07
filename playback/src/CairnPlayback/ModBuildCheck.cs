using Spgn;

namespace CairnPlayback;

/// <summary>What a mod-build difference means for the replay.</summary>
internal enum ModBuildSeverity
{
    /// <summary>Said in the replay log; nothing differs that should change the run.</summary>
    Note,
    /// <summary>Replays, and says in the log that the replay may diverge.</summary>
    Warn,
    /// <summary>Does not replay unless the player chooses to replay anyway.</summary>
    Refuse,
}

internal sealed record ModBuildFinding(ModBuildSeverity Severity, string Text)
{
    public override string ToString() => Text;
}

/// <summary>Thrown when a tape needs a mod this game has not loaded (spgn-spec E13 design 7.1). The player can replay anyway.</summary>
internal sealed class ModBuildRefusedException : NotSupportedException
{
    public ModBuildRefusedException(IReadOnlyList<ModBuildFinding> refusals)
        : base(string.Join(" ", refusals.Select(r => r.Text)) + " Load the same mods to replay it, or choose Replay anyway: that mod's entries are then skipped and the replay is likely to diverge.")
    {
        Refusals = refusals;
    }

    public IReadOnlyList<ModBuildFinding> Refusals { get; }
}

/// <summary>
/// Compares the mods a tape was recorded with against this game's (spgn-spec E13 part A, design 7.1): IDs and versions
/// (preamble key 4) on any tape; on Cairn tapes also each mod's file hashes and Harmony patch summary (preamble key 30),
/// the patches no mod owned (key 31), and the inventory of a resumed session that differs (session key 30).
/// <list type="table">
/// <item>Same ID, same hashes: replays.</item>
/// <item>Same ID, different hash or version: warns and replays.</item>
/// <item>Missing, and the tape uses it (it keeps run state on the tape, or it patched game code outside UI): refuses;
/// the player can replay anyway.</item>
/// <item>Missing, and nothing on the tape needs it: warns.</item>
/// <item>Loaded now but not when recorded, and it affects gameplay: warns.</item>
/// <item>A mod whose manifest says <c>affects_gameplay: false</c> only ever warns.</item>
/// </list>
/// The patch summaries are compared once the replay's run has started, since mods can patch as a run starts; a
/// difference only warns.
/// </summary>
internal static class ModBuildCheck
{
    /// <summary>Mods that record or replay and do not change the run: never compared.</summary>
    internal static readonly HashSet<string> ToolMods = new(StringComparer.OrdinalIgnoreCase)
    {
        "spirebird_stats", "STS2ModManager", "SpgnRecorder", "CairnRecorder", "SpgnReplay", "CairnPlayback", "SpireCodex",
    };

    /// <summary>Libraries: their builds are compared, but a missing one never refuses (the mods that need it would be missing too).</summary>
    internal static readonly HashSet<string> LibraryMods = new(StringComparer.OrdinalIgnoreCase)
    {
        "BaseLib", "BaseLibCompatibilityHelper",
    };

    /// <summary>
    /// The comparison before the run starts. <paramref name="recordedMods"/> is preamble key 4 (or header key 3 on a tape without a preamble);
    /// <paramref name="recordedBuilds"/> its key 30 entries in the same order, or null when the tape has none;
    /// <paramref name="modStateOwners"/> the mods that own ModState entries on the tape.
    /// </summary>
    public static List<ModBuildFinding> Compare(IReadOnlyList<TapeMod> recordedMods, IReadOnlyList<ModBuild>? recordedBuilds,
        IReadOnlyList<LiveMod> live, IReadOnlyCollection<string> modStateOwners)
    {
        var findings = new List<ModBuildFinding>();
        var liveById = new Dictionary<string, LiveMod>(StringComparer.Ordinal);
        foreach (var m in live) liveById.TryAdd(m.Id, m);
        bool paired = recordedBuilds is { Count: > 0 } && recordedBuilds.Count == recordedMods.Count;
        if (recordedBuilds is { Count: > 0 } && !paired)
            findings.Add(new(ModBuildSeverity.Warn, $"The tape's mod inventory has {recordedBuilds.Count} entries for {recordedMods.Count} mods, so builds cannot be matched to mods; only IDs and versions are compared."));

        var recordedIds = new HashSet<string>(StringComparer.Ordinal);
        int same = 0;
        for (int i = 0; i < recordedMods.Count; i++)
        {
            var mod = recordedMods[i];
            if (mod.IsRunMetadata || ToolMods.Contains(mod.Id)) continue;
            recordedIds.Add(mod.Id);
            var build = paired ? recordedBuilds![i] : null;
            bool gameplay = build?.AffectsGameplay ?? true;
            string name = gameplay ? $"{mod.Id} {mod.Version}" : $"{mod.Id} {mod.Version} (does not affect gameplay)";
            if (!liveById.TryGetValue(mod.Id, out var now))
            {
                var uses = new List<string>();
                if (modStateOwners.Contains(mod.Id)) uses.Add("keeps run state on the tape");
                if (build?.Patches is { NonUiMethods: > 0 } p) uses.Add($"patched {p.NonUiMethods} game method(s) outside UI code");
                if (gameplay && uses.Count > 0 && !LibraryMods.Contains(mod.Id))
                    findings.Add(new(ModBuildSeverity.Refuse, $"Recorded with {mod.Id} {mod.Version}, which this game has not loaded; the tape needs it (it {string.Join(" and ", uses)})."));
                else
                    findings.Add(new(ModBuildSeverity.Warn, $"Recorded with {name}, which this game has not loaded" +
                        (uses.Count > 0 ? $" (it {string.Join(" and ", uses)})." : "; nothing on the tape is known to need it.")));
                continue;
            }
            var differences = Differences(mod, build, now);
            if (differences.Count == 0) { same++; continue; }
            findings.Add(new(ModBuildSeverity.Warn, $"{name}: recorded with build {Describe(mod.Version, build)}, running build {Describe(now.Version, build == null ? null : now.Build)} ({string.Join("; ", differences)}). The replay may diverge."));
        }

        foreach (var extra in live)
        {
            if (recordedIds.Contains(extra.Id) || ToolMods.Contains(extra.Id) || !extra.Build.AffectsGameplay) continue;
            findings.Add(new(ModBuildSeverity.Warn, $"{extra.Id} {extra.Version} is loaded but was not when the tape was recorded; it affects gameplay, so the replay may diverge."));
        }
        if (same > 0 && findings.Count == 0)
            findings.Add(new(ModBuildSeverity.Note, recordedBuilds is { Count: > 0 }
                ? $"Mods: the {same} recorded mod(s), recorders and replayers aside, are loaded with the same builds (file hashes match)."
                : $"Mods: the {same} recorded mod(s), recorders and replayers aside, are loaded at the same versions (the tape has no build hashes, so builds were not compared)."));
        return findings;
    }

    /// <summary>What differs between a recorded mod and the loaded one; empty when nothing does.</summary>
    private static List<string> Differences(TapeMod recorded, ModBuild? build, LiveMod now)
    {
        var d = new List<string>();
        if (!string.Equals(recorded.Version, now.Version, StringComparison.Ordinal)) d.Add($"version {recorded.Version} → {now.Version}");
        if (build == null) return d;
        if (!ModBuild.SameBytes(build.DllHash, now.Build.DllHash)) d.Add($"{recorded.Id}.dll {ModBuild.Short(build.DllHash)} → {ModBuild.Short(now.Build.DllHash)}");
        if (!ModBuild.SameBytes(build.PckHash, now.Build.PckHash)) d.Add($"{recorded.Id}.pck {ModBuild.Short(build.PckHash)} → {ModBuild.Short(now.Build.PckHash)}");
        if (build.OtherDlls.Count != now.Build.OtherDlls.Count || build.OtherDlls.Zip(now.Build.OtherDlls).Any(p => !ModBuild.SameBytes(p.First, p.Second)))
            d.Add($"other DLLs in its folder differ ({build.OtherDlls.Count} → {now.Build.OtherDlls.Count})");
        if (build.OtherAssemblies != now.Build.OtherAssemblies) d.Add($"assemblies with no file {build.OtherAssemblies} → {now.Build.OtherAssemblies}");
        return d;
    }

    private static string Describe(string version, ModBuild? build)
    {
        if (build == null) return version;
        var parts = new List<string> { version };
        if (build.DllHash != null) parts.Add("dll " + ModBuild.Short(build.DllHash));
        if (build.PckHash != null) parts.Add("pck " + ModBuild.Short(build.PckHash));
        return string.Join(", ", parts);
    }

    /// <summary>
    /// How the recording's own mods changed at each resume whose game had another inventory (session key 30), from the
    /// start record on: notes for the replay log.
    /// </summary>
    public static List<ModBuildFinding> SessionChanges(TapeModInventory inventory, int fromRecord)
    {
        var findings = new List<ModBuildFinding>();
        var before = inventory.BuildsAt(fromRecord);
        foreach (var (index, builds) in inventory.SessionChanges)
        {
            if (index <= fromRecord) continue;
            string what;
            if (before == null || builds.Count != inventory.Mods.Count || before.Count != builds.Count)
                what = $"the resumed game had {builds.Count} mod(s) where the run started with {inventory.Mods.Count}; the tape does not name the added or removed one";
            else
            {
                var changed = Enumerable.Range(0, builds.Count)
                    .Where(i => !before[i].SameFiles(builds[i]) && !ToolMods.Contains(inventory.Mods[i].Id))
                    .Select(i => inventory.Mods[i].Id).ToList();
                if (changed.Count == 0) { before = builds; continue; }
                what = "the recording game's build changed for " + string.Join(", ", changed);
            }
            findings.Add(new(ModBuildSeverity.Warn, $"At the resume at record #{index}, {what}. The replay keeps this game's builds, so it may diverge from there."));
            before = builds;
        }
        return findings;
    }

    /// <summary>
    /// The patch summaries, once the replay's run has started: each recorded mod's (key 30 key 7) against the loaded
    /// one's, and the patches no mod owned (key 31) by Harmony owner. Only warns.
    /// </summary>
    public static List<ModBuildFinding> ComparePatches(IReadOnlyList<TapeMod> recordedMods, IReadOnlyList<ModBuild>? recordedBuilds,
        IReadOnlyList<UnattributedPatches> recordedUnattributed, IReadOnlyDictionary<string, PatchSummary> livePatches,
        IReadOnlyList<UnattributedPatches> liveUnattributed, IReadOnlyCollection<string> loadedIds)
    {
        var findings = new List<ModBuildFinding>();
        if (recordedBuilds is not { Count: > 0 } || recordedBuilds.Count != recordedMods.Count) return findings;
        for (int i = 0; i < recordedMods.Count; i++)
        {
            string id = recordedMods[i].Id;
            if (ToolMods.Contains(id) || !loadedIds.Contains(id)) continue;
            var recorded = recordedBuilds[i].Patches;
            var now = livePatches.GetValueOrDefault(id);
            if (recorded == null && now == null) continue;
            if (recorded != null && recorded.SameAs(now)) continue;
            findings.Add(new(ModBuildSeverity.Warn, $"{id} patches the game differently from the recording: recorded {Describe(recorded)}, now {Describe(now)}. " +
                "Its config or the other loaded mods may differ; the replay may diverge."));
        }
        var before = recordedUnattributed.ToDictionary(u => u.Owner, u => u.Summary, StringComparer.Ordinal);
        var after = liveUnattributed.ToDictionary(u => u.Owner, u => u.Summary, StringComparer.Ordinal);
        foreach (string owner in before.Keys.Union(after.Keys).OrderBy(o => o, StringComparer.Ordinal))
        {
            var r = before.GetValueOrDefault(owner);
            var n = after.GetValueOrDefault(owner);
            if (r != null && r.SameAs(n)) continue;
            findings.Add(new(ModBuildSeverity.Warn, $"Harmony patches of \"{owner}\", which belong to no loaded mod, differ from the recording: recorded {Describe(r)}, now {Describe(n)}."));
        }
        return findings;
    }

    private static string Describe(PatchSummary? s) => s == null ? "none" : s.ToString();

    // ---------------------------------------------------------------- in the game

    /// <summary>
    /// Before a replay: compares the tape's mods with this game's, from <paramref name="startRecord"/> (0 for the start
    /// of the run). Reads and hashes the loaded mods, so call it off the game thread. Throws
    /// <see cref="ModBuildRefusedException"/> when the tape needs a mod that is not loaded, unless
    /// <paramref name="replayAnyway"/>.
    /// </summary>
    public static List<ModBuildFinding> Before(ReplayScript script, int startRecord, bool replayAnyway)
    {
        var inventory = script.Tape is { } tape ? TapeModInventory.From(tape) : null;
        var recordedMods = inventory?.Mods ?? script.Source.Mods.Where(m => !m.IsRunMetadata).ToList();
        var builds = inventory?.BuildsAt(startRecord);
        var owners = script.Tape?.Records.Select(TapeModState.From).OfType<TapeModState>()
            .SelectMany(m => m.Mods).ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();
        var (live, _) = LiveModBuilds.Read();
        var findings = Compare(recordedMods, builds, live, owners);
        if (inventory != null) findings.AddRange(SessionChanges(inventory, startRecord));
        var refusals = findings.Where(f => f.Severity == ModBuildSeverity.Refuse).ToList();
        if (refusals.Count > 0 && !replayAnyway) throw new ModBuildRefusedException(refusals);
        return findings;
    }

    /// <summary>Once the replay's run has started: the patch summaries (warnings only; none for a tape without key 30).</summary>
    public static List<ModBuildFinding> AfterStart(ReplayScript script, int startRecord)
    {
        if (script.Tape is not { } tape || TapeModInventory.From(tape) is not { HasBuilds: true } inventory) return new();
        var (patches, unattributed) = LiveModBuilds.ReadPatches();
        var loaded = MegaCrit.Sts2.Core.Modding.ModManager.GetLoadedMods().Select(m => m.manifest?.id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return ComparePatches(inventory.Mods, inventory.BuildsAt(startRecord), inventory.Unattributed, patches, unattributed, loaded);
    }
}
