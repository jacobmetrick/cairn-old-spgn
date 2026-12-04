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
