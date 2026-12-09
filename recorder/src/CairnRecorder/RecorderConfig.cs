using System.Text.Json;
using System.Text.Json.Serialization;
using Godot;

namespace CairnRecorder;

/// <summary>Where the recorder keeps its files: <c>%APPDATA%\SlayTheSpire2\cairn-recorder</c> on Windows.</summary>
internal static class RecorderPaths
{
    public static string Root => Path.Combine(UserDataDir, "cairn-recorder");

    /// <summary>The folder used before the rename to Cairn Recorder. Read once, never written.</summary>
    public static string FormerRoot => Path.Combine(UserDataDir, "spgn-recorder");

    /// <summary>
    /// Godot's user data folder, asked once: it does not change while the game runs, and a write still running off the
    /// game thread when the game exits (the last in-progress tape) cannot ask Godot any more ("Cannot access a disposed
    /// object. Object name: 'Godot.OSInstance'").
    /// </summary>
    private static string UserDataDir => _userDataDir ??= OS.GetUserDataDir();
    private static string? _userDataDir;
    public static string Journals => Path.Combine(Root, "journals");
    public static string Tapes => Path.Combine(Root, "tapes");
    /// <summary>Journals that could not be turned into a tape are moved here instead of being deleted.</summary>
    public static string Failed => Path.Combine(Root, "failed");
    public static string ConfigFile => Path.Combine(Root, "config.json");
}

/// <summary>
/// The first launch after the rename copies the settings and the journals of unfinished runs from the former folder,
/// so saved runs keep recording into the same journal. Nothing in the former folder is changed or removed, and
/// its tapes stay where they are.
/// </summary>
internal static class FormerFolder
{
    public static void CopyOnce()
    {
        if (Directory.Exists(RecorderPaths.Root) || !Directory.Exists(RecorderPaths.FormerRoot)) return;
        try
        {
            Directory.CreateDirectory(RecorderPaths.Root);
            string config = Path.Combine(RecorderPaths.FormerRoot, "config.json");
            if (File.Exists(config)) File.Copy(config, RecorderPaths.ConfigFile);
            string journals = Path.Combine(RecorderPaths.FormerRoot, "journals");
            int copied = 0;
            if (Directory.Exists(journals))
            {
                Directory.CreateDirectory(RecorderPaths.Journals);
                foreach (string journal in Directory.GetFiles(journals, "*.journal"))
                {
                    File.Copy(journal, Path.Combine(RecorderPaths.Journals, Path.GetFileName(journal)));
                    copied++;
                }
            }
            ModEntry.Log($"Copied settings and {copied} unfinished-run journal(s) from {RecorderPaths.FormerRoot}; " +
                         "that folder is left as it was.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ModEntry.LogError($"Could not copy from {RecorderPaths.FormerRoot}. {ex.Message}");
        }
    }
}

/// <summary>Settings in <c>cairn-recorder/config.json</c>. A default file is written on first launch.</summary>
internal sealed class RecorderConfig
{
    public static RecorderConfig Current { get; private set; } = new();

    /// <summary>Master switch.</summary>
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;

    /// <summary>Write the game's checksum after each action (record kind 7). Small.</summary>
    [JsonPropertyName("record_checksums")] public bool RecordChecksums { get; set; } = true;

    /// <summary>Also write the full combat state with each checksum. Makes tapes many times larger.</summary>
    [JsonPropertyName("dump_combat_states")] public bool DumpCombatStates { get; set; }

    /// <summary>Record runs that do not save, such as replays started by the SPGN Replay mod.</summary>
    [JsonPropertyName("record_unsaved_runs")] public bool RecordUnsavedRuns { get; set; }

    /// <summary>
    /// Test option, off by default: also record runs a replay drives (Cairn Playback's <c>IsReplaying</c>), each into
    /// a journal of its own (<c>&lt;journal key&gt;_rerecord_&lt;UTC time&gt;.journal</c>), so a test can compare the
    /// re-recorded tape with the tape that was replayed. The replayed run's own journal is never touched.
    /// </summary>
    [JsonPropertyName("record_replays")] public bool RecordReplays { get; set; }

    /// <summary>
    /// A journal for a saved run that was not resumed for this many days is finalized as an abandoned, incomplete
    /// tape at launch. Resuming it afterwards starts a new tape.
    /// </summary>
    [JsonPropertyName("stale_journal_days")] public int StaleJournalDays { get; set; } = 30;

    /// <summary>
    /// Keep a tape of the run in progress (<c>…_inprogress.spgn</c> in the tapes folder), rewritten after each room
    /// entry and on save and quit, and removed when the run's final tape is written.
    /// </summary>
    [JsonPropertyName("write_in_progress_tapes")] public bool WriteInProgressTapes { get; set; } = true;

    /// <summary>
    /// Record the mod-owned parts of the run save (spgn-spec E13: ModState records and the room-entry digest). Never
    /// reads config files; names that look like secrets and strings holding local folders are left out.
    /// </summary>
    [JsonPropertyName("mod_state")] public bool ModState { get; set; } = true;

    /// <summary>Mod IDs whose mod state is not recorded.</summary>
    [JsonPropertyName("mod_state_exclude")] public List<string>? ModStateExclude { get; set; } = new();

    /// <summary>
    /// After each run save whose mod state differs from the state built up from the earlier ModState records, write
    /// only what changed (ModState occasion 3). On by default; false turns it off.
    /// </summary>
    [JsonPropertyName("mod_state_changes")] public bool ModStateChanges { get; set; } = true;

    /// <summary>
    /// At each run start and resume, record every setting the loaded mods register with BaseLib's config registry, not
    /// only the ones they declare (spgn-spec E13 part C, ModState keys 4 and 8). On by default; false records only
    /// declared config. Mods whose manifest says they do not affect gameplay are not scanned.
    /// </summary>
    [JsonPropertyName("config_scan")] public bool ConfigScan { get; set; } = true;

    /// <summary>
    /// spgn-spec E17 key 33: screens, hovers, emotes and pings, written on the next record. On by default; none of it
    /// changes the run.
    /// </summary>
    [JsonPropertyName("record_attention")] public bool RecordAttention { get; set; } = true;

    /// <summary>spgn-spec E17 key 34: what the game offered (card rewards, shops, relics, event options). On by default.</summary>
    [JsonPropertyName("record_offers")] public bool RecordOffers { get; set; } = true;

    /// <summary>Hovers shorter than this many ms are not written (E17 key 33).</summary>
    [JsonPropertyName("min_hover_ms")] public int MinHoverMs { get; set; } = 250;

    private const int CurrentConfigVersion = 2;

    /// <summary>
    /// Written as 2 since 0.4.5. A file without it was written by an earlier recorder, whose <c>mod_state_changes</c>
    /// had another meaning (see <see cref="Load"/>).
    /// </summary>
    [JsonPropertyName("config_version")] public int ConfigVersion { get; set; } = CurrentConfigVersion;

    /// <summary>
    /// Debug option: also write the call site (the first mod frame when the screen was pushed) as key 4 of each
    /// ModChoice record (spgn-spec E13 part E). Off by default to keep tapes small.
    /// </summary>
    [JsonPropertyName("mod_choice_call_site")] public bool ModChoiceCallSite { get; set; }

    public static void Load()
    {
        FormerFolder.CopyOnce();
        try
        {
            Directory.CreateDirectory(RecorderPaths.Root);
            if (File.Exists(RecorderPaths.ConfigFile))
            {
                string text = File.ReadAllText(RecorderPaths.ConfigFile);
                Current = JsonSerializer.Deserialize<RecorderConfig>(text) ?? new RecorderConfig();
                // Before 0.4.5, mod_state_changes meant "also write the whole state at room entries", off by default,
                // and the first launch wrote that default into this file. Such a false is the old default, not a choice
                // against change records, which are on by default now.
                if (System.Text.Json.Nodes.JsonNode.Parse(text) is System.Text.Json.Nodes.JsonObject raw
                    && raw.ContainsKey("mod_state_changes") && !raw.ContainsKey("config_version"))
                {
                    Current.ModStateChanges = true;
                    Current.ConfigVersion = CurrentConfigVersion;
                    File.WriteAllText(RecorderPaths.ConfigFile,
                        JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
                    ModEntry.Log("config.json: mod_state_changes now means change records after each save, on by default; set to true.");
                }
            }
            else
            {
                File.WriteAllText(RecorderPaths.ConfigFile,
                    JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            ModEntry.LogError($"Could not read {RecorderPaths.ConfigFile}; using defaults. {ex.Message}");
            Current = new RecorderConfig();
        }
    }
}
