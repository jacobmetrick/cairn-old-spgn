using System.Text.Json;
using System.Text.Json.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using SpgnWriter;

namespace CairnRecorder;

/// <summary>
/// The mod state of the run save as the game wrote it (spgn-spec E13 part B): the mod-owned entries after the privacy
/// rules and <c>mod_state_exclude</c>, what the rules left out, and their boundary digest.
/// </summary>
internal sealed record ModStateSnapshot(List<SaveEntry> Entries, List<string> Omitted, uint? Digest)
{
    public bool IsEmpty => Entries.Count == 0 && Omitted.Count == 0;
}

/// <summary>Reads the run save file and picks out its mod state. One per recording session.</summary>
internal sealed class ModStateCapture
{
    private static readonly System.Reflection.FieldInfo? SaveStoreField = AccessTools.Field(typeof(SaveManager), "_saveStore");
    private static readonly Dictionary<string, SavedModel?> Models = new(StringComparer.Ordinal);

    private readonly ModSaveWalker _walker = new(LookupModel);
    private readonly ModStatePrivacy _privacy;
    private readonly HashSet<string> _excluded;

    private ModStateCapture(IEnumerable<string> excluded)
    {
        _excluded = new HashSet<string>(excluded, StringComparer.OrdinalIgnoreCase);
        string? userData = null;
        try { userData = Godot.OS.GetUserDataDir(); }
        catch { /* only for the path rule; the home folder still applies */ }
        _privacy = new ModStatePrivacy(new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), userData,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        });
    }

    /// <summary>Null when the recorder config turns mod state off (<c>mod_state: false</c>).</summary>
    public static ModStateCapture? Create()
    {
        var config = RecorderConfig.Current;
        return config.ModState ? new ModStateCapture(config.ModStateExclude ?? new List<string>()) : null;
    }

    /// <summary>
    /// The mod state of the run save on disk: <c>current_run.save</c>, or <c>current_run_mp.save</c> when this
    /// machine hosts a co-op run. Null when there is no save to read (a co-op client writes none).
    /// </summary>
    public ModStateSnapshot? ReadSave()
    {
        var netType = RunManager.Instance.NetService?.Type ?? NetGameType.Singleplayer;
        if (netType is not (NetGameType.Singleplayer or NetGameType.Host)) return null;
        var manager = SaveManager.Instance;
        if (SaveStoreField?.GetValue(manager) is not ISaveStore store) throw new InvalidOperationException("SaveManager._saveStore not found.");
        string path = RunSaveManager.GetRunSavePath(manager.CurrentProfileId,
            netType == NetGameType.Host ? RunSaveManager.multiplayerRunSaveFileName : RunSaveManager.runSaveFileName);
        string? json = store.ReadFile(path);
        return json == null ? null : FromJson(json);
    }

    public ModStateSnapshot FromJson(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 256 })
                   ?? throw new JsonException("The run save is empty.");
        var omitted = new List<string>();
        var entries = new List<SaveEntry>();
        foreach (var entry in _walker.Walk(root))
        {
            if (entry.Mod != null && _excluded.Contains(entry.Mod)) continue;
            if (_privacy.Filter(entry, omitted) is { } kept) entries.Add(kept);
        }
        return new ModStateSnapshot(entries, omitted, ModStateDigest.Compute(entries));
    }

    // BaseLib's config registry as a settings source (the standing exception in CLAUDE.md; reflection only).
    private static readonly Lazy<ISettingsScan> BaseLibScan = new(() => new BaseLibSettingsScan(AccessTools.TypeByName, ModEntry.Log));

    // Each mod's declared config entries, read from its manifest once per game launch (manifests do not change).
    private static readonly Dictionary<string, List<string>?> Declarations = new(StringComparer.Ordinal);

    /// <summary>
    /// The declared config of the loaded mods and the loaded mods <c>mod_state_exclude</c> leaves out (spgn-spec E13
    /// part C, key 4, and key 6 <c>"&lt;id&gt;: excluded"</c>). Entries that cannot be read are logged, not written.
    /// </summary>
    public DeclaredState ReadDeclared()
    {
        var left = new List<string>();
        var declared = new List<(string Mod, IReadOnlyList<string> Entries)>();
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        var scanned = new List<string>();
        ISettingsScan? scan = RecorderConfig.Current.ConfigScan ? BaseLibScan.Value : null;
        foreach (var mod in ModManager.GetLoadedMods())
        {
            if (mod.manifest?.id is not { Length: > 0 } id) continue;
            if (_excluded.Contains(id))
            {
                left.Add(DeclaredConfig.Excluded(id));
                continue;
            }
            folders[id] = mod.path;
            // A mod that says it does not affect gameplay has nothing to replay in its settings (E13 part C, scan).
            var settings = mod.manifest.affectsGameplay ? scan?.Settings(id) : null;
            if (settings != null) scanned.Add(id);
            if (DeclaredConfig.Merge(DeclaredEntries(id, mod.path), settings) is { } entries) declared.Add((id, entries));
        }
        TMap? config = null;
        if (declared.Count > 0)
        {
            string? userData = null;
            try { userData = Godot.OS.GetUserDataDir(); }
            catch { /* user: entries are then not found */ }
            var unread = new List<string>();
            config = DeclaredConfig.Read(declared, new LiveConfigSource(folders, userData), _privacy, left, unread);
            foreach (string u in unread) ModEntry.Log($"Mod config not recorded: {u}.");
        }
        return new DeclaredState(config, left, scanned);
    }

    /// <summary>
    /// The mod's declared <c>spgn.config</c>: from its manifest (<c>&lt;id&gt;.json</c> in its folder, else the folder's
    /// JSON file with its ID), or, when the manifest has no <c>spgn</c> key, from the recorder's built-in list
    /// (<c>ModDeclarations.json</c>). The manifest always wins.
    /// </summary>
    private static List<string>? DeclaredEntries(string id, string folder)
    {
        lock (Declarations)
        {
            if (Declarations.TryGetValue(id, out var cached)) return cached;
            List<string>? entries = null;
            bool hasKey = false;
            try
            {
                var files = Directory.EnumerateFiles(folder, "*.json", SearchOption.TopDirectoryOnly)
                    .Where(f => new FileInfo(f).Length <= 256 * 1024)
                    .OrderBy(f => string.Equals(Path.GetFileNameWithoutExtension(f), id, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(f => f, StringComparer.Ordinal);
                foreach (string file in files)
                {
                    string text = File.ReadAllText(file);
                    if (!text.Contains("\"spgn\"", StringComparison.Ordinal) || !DeclaredConfig.HasSpgnKey(text, id)) continue;
                    hasKey = true;
                    entries = DeclaredConfig.FromManifest(text, id);
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ModEntry.LogError($"Could not read the manifest of {id} for declared config: {ex.Message}");
            }
            if (!hasKey && BuiltIn.Value.TryGetValue(id, out var builtIn))
            {
                entries = builtIn;
                ModEntry.Log($"{id} declares no mod config in its manifest; using Cairn Recorder's built-in declaration ({string.Join(", ", builtIn)}).");
            }
            return Declarations[id] = entries;
        }
    }

    /// <summary>The recorder's built-in declarations for mods whose manifests have no <c>spgn</c> key yet.</summary>
    private static readonly Lazy<Dictionary<string, List<string>>> BuiltIn = new(() =>
    {
        try
        {
            using var stream = typeof(ModStateCapture).Assembly.GetManifestResourceStream("CairnRecorder.ModDeclarations.json")
                               ?? throw new FileNotFoundException("CairnRecorder.ModDeclarations.json is not embedded.");
            using var reader = new StreamReader(stream);
            return DeclaredConfig.FromBuiltIn(reader.ReadToEnd());
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            ModEntry.LogError($"Could not read the built-in mod declarations: {ex.Message}");
            return new Dictionary<string, List<string>>(StringComparer.Ordinal);
        }
    });

    /// <summary>A model by its save ID, through <c>ModelDb</c>; the owning mod through <c>AssemblyInfo.ModForType</c>.</summary>
    private static SavedModel? LookupModel(string id)
    {
        lock (Models)
        {
            if (Models.TryGetValue(id, out var cached)) return cached;
            SavedModel? model = null;
            try
            {
                if (ModelDb.GetByIdOrNull<AbstractModel>(ModelId.Deserialize(id)) is { } found)
                {
                    var type = found.GetType();
                    var mod = AssemblyInfo.ModForType(type, out bool isBaseGame);
                    model = new SavedModel(mod?.manifest?.id, !isBaseGame,
                        ModSaveWalker.GameSavedPropertyNames(type, typeof(AbstractModel).Assembly));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ModEntry.LogError($"Could not look up model {id} for mod state (its saved properties are left out): {ex.Message}");
            }
            return Models[id] = model;
        }
    }
}

/// <summary>
/// Part C at a run start or resume (spgn-spec E13 3.2): the config values the loaded mods declare in their manifests,
/// and the loaded mods <c>mod_state_exclude</c> leaves out. Written in the run-start and resume ModState records.
/// </summary>
internal sealed record DeclaredState(TMap? Config, List<string> Left, List<string> Scanned)
{
    public bool IsEmpty => Config == null && Left.Count == 0;
}


/// <summary>Reads declared config from the live game: BaseLib's <c>ModConfigRegistry</c> and files, by reflection.</summary>
internal sealed class LiveConfigSource : IDeclaredConfigSource
{
    private const long MaxFileBytes = 1 << 20;
    private readonly Dictionary<string, string> _modFolders;
    private readonly string? _userData;

    public LiveConfigSource(Dictionary<string, string> modFolders, string? userData)
    {
        _modFolders = modFolders;
        _userData = userData;
    }

    public string? BaseLibValue(string mod, string name)
    {
        var registry = AccessTools.TypeByName("BaseLib.Config.ModConfigRegistry");
        var get = registry?.GetMethod("Get", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, new[] { typeof(string) });
        if (get?.Invoke(null, new object?[] { mod }) is not { } config) return null;
        var property = config.GetType().GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
        if (property?.GetMethod == null) return null;
        object? value = property.GetValue(null);
        return System.ComponentModel.TypeDescriptor.GetConverter(property.PropertyType).ConvertToInvariantString(value);
    }

    public string? FileText(string mod, bool user, string relativePath)
    {
        string? root = user ? _userData : _modFolders.GetValueOrDefault(mod);
        if (string.IsNullOrEmpty(root)) return null;
        string full = Path.GetFullPath(Path.Combine(root, relativePath));
        string rootFull = Path.GetFullPath(root).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return null;
        var info = new FileInfo(full);
        if (!info.Exists || info.Length > MaxFileBytes) return null;
        return File.ReadAllText(full);
    }
}
