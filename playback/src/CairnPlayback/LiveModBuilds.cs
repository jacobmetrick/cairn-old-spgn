using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using Spgn;

namespace CairnPlayback;

/// <summary>A mod this game has loaded, with its build as Cairn E13 describes it.</summary>
internal sealed record LiveMod(string Id, string Version, ModBuild Build);

/// <summary>
/// This game's mod inventory, computed the way Cairn Recorder computes E13 part A (its <c>ModBuilds</c>), so a tape's
/// preamble key 30 and 31 can be compared with it: file hashes taken once per launch off the game thread, and each
/// mod's Harmony patches attributed by the assembly that declares the patch method. No folder path leaves this class.
/// </summary>
internal static class LiveModBuilds
{
    private static readonly ConcurrentDictionary<string, byte[]?> Hashes = new(StringComparer.OrdinalIgnoreCase);
    private static Task? _warm;

    /// <summary>Starts hashing the loaded mods' files in the background once the game has loaded every mod.</summary>
    public static void StartHashing()
    {
        _warm = Task.Run(async () =>
        {
            try
            {
                for (int i = 0; i < 600 && ModManager.State != ModManagerState.Initialized; i++) await Task.Delay(200);
                foreach (var mod in ModManager.GetLoadedMods().ToList())
                foreach (string file in FilesOf(mod))
                    Hash(file);
            }
            catch (Exception ex)
            {
                ModEntry.LogError($"Hashing mod files failed (they are hashed when a replay starts instead): {ex.Message}");
            }
        });
    }

    /// <summary>
    /// The loaded mods in load order with their builds and patch summaries, and the patches no loaded mod owns. Waits
    /// for the background hashing; files it has not reached are hashed here. Call off the game thread.
    /// </summary>
    public static (List<LiveMod> Mods, List<UnattributedPatches> Unattributed) Read()
    {
        try { _warm?.Wait(TimeSpan.FromSeconds(30)); } catch { /* hashed below */ }
        var mods = ModManager.GetLoadedMods().ToList();
        var (byMod, unattributed) = Patches(mods);
        var result = new List<LiveMod>(mods.Count);
        foreach (var mod in mods)
        {
            string id = mod.manifest?.id ?? "unknown", version = mod.manifest?.version ?? "unknown";
            try { result.Add(new LiveMod(id, version, Build(mod, byMod.GetValueOrDefault(mod)))); }
            catch (Exception ex)
            {
                ModEntry.LogError($"Could not describe mod {id} for the build check: {ex.Message}");
                result.Add(new LiveMod(id, version, new ModBuild { Source = (int)mod.modSource }));
            }
        }
        return (result, unattributed);
    }

    /// <summary>Only the patch summaries (no hashing), for the check after the replay's run has started.</summary>
    public static (Dictionary<string, PatchSummary> ByMod, List<UnattributedPatches> Unattributed) ReadPatches()
    {
        var mods = ModManager.GetLoadedMods().ToList();
        var (byMod, unattributed) = Patches(mods);
        var ids = new Dictionary<string, PatchSummary>(StringComparer.Ordinal);
        foreach (var (mod, summary) in byMod)
            if (mod.manifest?.id is { } id) ids.TryAdd(id, summary);
        return (ids, unattributed);
    }

    private static ModBuild Build(Mod mod, PatchSummary? patches)
    {
        string id = mod.manifest?.id ?? "";
        string dll = Path.Combine(mod.path, id + ".dll");
        string pck = Path.Combine(mod.path, id + ".pck");
        return new ModBuild
        {
            Source = (int)mod.modSource,
            WorkshopId = mod.modSource == ModSource.SteamWorkshop ? mod.workshopId : null,
            AffectsGameplay = mod.manifest?.affectsGameplay ?? true,
            DllHash = mod.manifest?.hasDll == true ? Hash(dll) : null,
            PckHash = mod.manifest?.hasPck == true ? Hash(pck) : null,
            OtherAssemblies = mod.assemblies.Count(a => !HasFileUnder(a, mod.path)),
            Patches = patches,
            OtherDlls = OtherDlls(mod, dll).Select(Hash).OfType<byte[]>().OrderBy(h => h, ByteOrder.Instance).ToList(),
        };
    }

    private static IEnumerable<string> FilesOf(Mod mod)
    {
        string id = mod.manifest?.id ?? "";
        string dll = Path.Combine(mod.path, id + ".dll");
        if (mod.manifest?.hasDll == true) yield return dll;
        if (mod.manifest?.hasPck == true) yield return Path.Combine(mod.path, id + ".pck");
        foreach (string other in OtherDlls(mod, dll)) yield return other;
    }

    /// <summary>DLLs loaded from inside the mod's folder other than <c>&lt;id&gt;.dll</c>.</summary>
    private static List<string> OtherDlls(Mod mod, string mainDll)
    {
        var result = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assembly in mod.assemblies.Concat(AppDomain.CurrentDomain.GetAssemblies()))
        {
            string? location = Location(assembly);
            if (location == null || !IsUnder(location, mod.path)) continue;
            if (string.Equals(Path.GetFullPath(location), Path.GetFullPath(mainDll), StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(Path.GetFullPath(location));
        }
        return result.ToList();
    }

    private static byte[]? Hash(string path) => Hashes.GetOrAdd(path, p =>
    {
        try { return File.Exists(p) ? ModBuild.HashFile(p) : null; }
        catch (Exception ex)
        {
            ModEntry.LogError($"Could not hash a mod file ({Path.GetFileName(p)}): {ex.Message}");
            return null;
        }
    });

    private static string? Location(Assembly assembly)
    {
        try { return assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location) ? null : assembly.Location; }
        catch { return null; }
    }

    private static bool HasFileUnder(Assembly assembly, string folder) => Location(assembly) is { } l && IsUnder(l, folder);

    private static bool IsUnder(string file, string folder)
    {
        try
        {
            string f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(file).StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>
    /// Every Harmony patch, attributed to the mod whose assembly declares the patch method (the mods' registered
    /// assemblies, assemblies loaded from inside a mod's folder, else <c>AssemblyInfo.ModForType</c>); the rest grouped
    /// by Harmony owner ID. The same attribution as Cairn Recorder's, so the digests compare.
    /// </summary>
    private static (Dictionary<Mod, PatchSummary> ByMod, List<UnattributedPatches> Unattributed) Patches(IReadOnlyList<Mod> mods)
    {
        var owners = new Dictionary<Assembly, Mod>();
        foreach (var mod in mods)
            foreach (var a in mod.assemblies) owners.TryAdd(a, mod);
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (owners.ContainsKey(assembly) || Location(assembly) is not { } location) continue;
            var mod = mods.FirstOrDefault(m => IsUnder(location, m.path));
            if (mod != null) owners[assembly] = mod;
        }

        var byMod = new Dictionary<Mod, List<PatchSummary.Patch>>();
        var byOwner = new Dictionary<string, List<PatchSummary.Patch>>(StringComparer.Ordinal);
        foreach (var method in Harmony.GetAllPatchedMethods().ToList())
        {
            HarmonyLib.Patches? info;
            try { info = Harmony.GetPatchInfo(method); }
            catch { continue; }
            if (info == null) continue;
            string text = MethodText(method);
            bool ui = PatchSummary.IsUiNamespace(method.DeclaringType?.Namespace);
            void Add(IEnumerable<Patch> patches, string kind)
            {
                foreach (var patch in patches)
                {
                    var entry = new PatchSummary.Patch(text, ui, kind);
                    var declaring = patch.PatchMethod?.DeclaringType?.Assembly;
                    Mod? mod = null;
                    if (declaring != null && !owners.TryGetValue(declaring, out mod))
                    {
                        try { mod = AssemblyInfo.ModForType(patch.PatchMethod!.DeclaringType!, out _); }
                        catch { mod = null; }
                    }
                    if (mod != null && mods.Contains(mod))
                    {
                        if (!byMod.TryGetValue(mod, out var list)) byMod[mod] = list = new();
                        list.Add(entry);
                    }
                    else
                    {
                        string owner = patch.owner ?? "";
                        if (!byOwner.TryGetValue(owner, out var list)) byOwner[owner] = list = new();
                        list.Add(entry);
                    }
                }
            }
            Add(info.Prefixes, "prefix");
            Add(info.Postfixes, "postfix");
            Add(info.Transpilers, "transpiler");
            Add(info.Finalizers, "finalizer");
        }
        var summaries = byMod.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => PatchSummary.Of(kv.Value)!);
        var unattributed = byOwner.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new UnattributedPatches(kv.Key, PatchSummary.Of(kv.Value)!))
            .ToList();
        return (summaries, unattributed);
    }

    private static string MethodText(MethodBase method)
    {
        string type = method.DeclaringType?.FullName ?? "?";
        string parameters;
        try { parameters = string.Join(",", method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name)); }
        catch { parameters = "?"; }
        return $"{type}.{method.Name}({parameters})";
    }

    private sealed class ByteOrder : IComparer<byte[]>
    {
        public static readonly ByteOrder Instance = new();
        public int Compare(byte[]? x, byte[]? y) => x == null || y == null ? Comparer<object?>.Default.Compare(x, y) : x.AsSpan().SequenceCompareTo(y);
    }
}
