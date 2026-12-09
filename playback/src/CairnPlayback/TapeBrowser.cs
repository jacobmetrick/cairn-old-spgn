using System.Text.RegularExpressions;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using Spgn;

namespace CairnPlayback;

/// <summary>
/// Adds a "Replay tape" button to the main menu and a list of tapes found in every profile's Spirebird outbox
/// and in the mod's own tape folder. The selected tape is copied into the mod's folder before it is read, so the
/// originals are never opened for writing.
/// </summary>
[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class TapeBrowser
{
    private static Control? _panel;

    /// <summary>The mod's working folder: copied tapes in <c>tapes/</c>, replay logs in <c>logs/</c>.</summary>
    public static string WorkDir => Path.Combine(OS.GetUserDataDir(), WorkFolder);

    private const string WorkFolder = "cairn-playback";
    /// <summary>The working folder before the rename from SPGN Replay; its copies are still listed.</summary>
    private const string OldWorkFolder = "spgn-replay";
    /// <summary>Cairn Recorder's folder, then its folder from before the rename (SPGN Recorder).</summary>
    private static readonly string[] RecorderFolders = { "cairn-recorder", "spgn-recorder" };

    [HarmonyPostfix]
    public static void Postfix(NMainMenu __instance)
    {
        // Returning to the main menu ends any replay.
        ReplayController.Active?.Stop("returned to the main menu");
        ReplayOverlay.Hide();
        if (StepBack.OnMainMenu()) return;
        BulkCheck.OnMainMenu();

        var button = ReplayOverlay.MakeButton("Replay tape…", "Replay a .spgn tape or a Spire Codex journal", () => Open(__instance));
        button.AnchorLeft = 0; button.AnchorTop = 1; button.AnchorRight = 0; button.AnchorBottom = 1;
        button.OffsetLeft = 24; button.OffsetTop = -64; button.OffsetRight = 204; button.OffsetBottom = -24;
        button.Name = "CairnPlaybackButton";
        __instance.AddChild(button);
    }

    private sealed record TapeEntry(string Path, string Seed, string When, string Result, long Size, string Source);

    private static readonly Regex TapeName = new(@"^(?<seed>.+?)_(?<when>\d{8}T\d{6}Z)_(?<result>[a-z]+)\.spgn$", RegexOptions.Compiled);

    private static List<TapeEntry> FindTapes()
    {
        var result = new List<TapeEntry>();
        string root = OS.GetUserDataDir();
        var dirs = new List<(string Dir, string Source)>();
        if (Directory.Exists(root))
            foreach (string outbox in Directory.EnumerateDirectories(root, "outbox", SearchOption.AllDirectories))
                if (Path.GetFileName(Path.GetDirectoryName(outbox)) == "spirebird")
                    dirs.Add((outbox, Path.GetRelativePath(root, outbox)));
        // Spire Codex keeps its journals beside the game folder, in %APPDATA%/SpireCodex/replays, unless
        // SPIRECODEX_DATA_DIR moves its data folder (a test copy of the game does this).
        string codexData = System.Environment.GetEnvironmentVariable("SPIRECODEX_DATA_DIR") is { Length: > 0 } moved
            ? moved
            : Path.Combine(Path.GetDirectoryName(root.TrimEnd('/', '\\')) ?? root, "SpireCodex");
        string codex = Path.Combine(codexData, "replays");
        if (Directory.Exists(codex)) dirs.Add((codex, "SpireCodex/replays (best effort)"));
        // Cairn Recorder writes finished tapes, and an in-progress tape of each ongoing run, to cairn-recorder/tapes;
        // before the rename (SPGN Recorder) it wrote them to spgn-recorder/tapes. Both are listed.
        foreach (string name in RecorderFolders)
        {
            string recorder = Path.Combine(root, name, "tapes");
            if (Directory.Exists(recorder)) dirs.Add((recorder, $"{name}/tapes"));
        }
        // Copies made by this mod, and those made before its rename (SPGN Replay, spgn-replay/tapes).
        foreach (string name in new[] { WorkFolder, OldWorkFolder })
        {
            string own = Path.Combine(root, name, "tapes");
            if (Directory.Exists(own)) dirs.Add((own, $"{name}/tapes (copies)"));
        }
        // The same file in two folders (a tape moved or copied between them) is listed once, from the first folder. An
        // in-progress tape keeps one name while its run goes on, so it is matched by name alone: a run saved before the
        // rename and continued after it has one in each recorder folder, and the newer cairn-recorder one wins.
        var seen = new HashSet<(string, long)>();
        foreach (var (dir, source) in dirs)
        {
            foreach (string file in Directory.EnumerateFiles(dir, "*.spgn").Concat(Directory.EnumerateFiles(dir, "*.jsonl")))
            {
                string key = Path.GetFileName(file).ToLowerInvariant();
                long size = key.EndsWith(InProgressSuffix) ? -1 : new FileInfo(file).Length;
                if (!seen.Add((key, size))) continue;
                if (file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(CodexEntry(file, source));
                    continue;
                }
                if (file.EndsWith(InProgressSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(InProgressEntry(file, source));
                    continue;
                }
                var m = TapeName.Match(Path.GetFileName(file));
                string when = m.Success
                    ? DateTime.ParseExact(m.Groups["when"].Value, "yyyyMMdd'T'HHmmss'Z'", null).ToString("yyyy-MM-dd HH:mm")
                    : File.GetLastWriteTimeUtc(file).ToString("yyyy-MM-dd HH:mm");
                result.Add(new TapeEntry(file, m.Success ? m.Groups["seed"].Value : Path.GetFileNameWithoutExtension(file), when,
                    m.Success ? m.Groups["result"].Value : "?", new FileInfo(file).Length, source));
            }
        }
        return result.OrderByDescending(t => t.When).ToList();
    }

    private const string InProgressSuffix = "_inprogress.spgn";

    /// <summary>
    /// An in-progress tape (Cairn Recorder, <c>&lt;journal name&gt;_inprogress.spgn</c>, rewritten as the run goes on). The
    /// journal name starts with the seed, but daily seeds contain underscores, so the seed and the resume floor are
    /// read from the tape's header.
    /// </summary>
    private static TapeEntry InProgressEntry(string file, string source)
    {
        string when = File.GetLastWriteTimeUtc(file).ToString("yyyy-MM-dd HH:mm");
        string seed = Path.GetFileName(file)[..^InProgressSuffix.Length];
        string result = "in progress";
        try
        {
            var header = SpgnTape.Load(file).Header;
            seed = header.Seed;
            if (header.ClaimedFloor is { } floor) result = $"in progress, resumes at floor {floor}";
        }
        catch (Exception e) when (e is IOException or FormatException or InvalidDataException) { result = "in progress (unreadable)"; }
        return new TapeEntry(file, seed, when, result, new FileInfo(file).Length, source);
    }

    private static readonly Regex CodexName = new(@"^(?<seed>[A-Z0-9]+)-(?<start>\d+)\.jsonl$", RegexOptions.Compiled);

    /// <summary>A Spire Codex journal, named <c>SEED-STARTUNIXTIME.jsonl</c>; the result is read from its last line.</summary>
    private static TapeEntry CodexEntry(string file, string source)
    {
        var m = CodexName.Match(Path.GetFileName(file));
        string when = m.Success && long.TryParse(m.Groups["start"].Value, out long unix)
            ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime.ToString("yyyy-MM-dd HH:mm")
            : File.GetLastWriteTimeUtc(file).ToString("yyyy-MM-dd HH:mm");
        string result = "codex";
        try
        {
            string? last = File.ReadLines(file).LastOrDefault(l => l.Length > 0);
            var reason = last == null ? null : Regex.Match(last, "\"terminal_reason\":\"(?<r>[a-z_]+)\"");
            if (reason is { Success: true }) result = "codex " + reason.Groups["r"].Value;
        }
        catch (IOException) { }
        return new TapeEntry(file, m.Success ? m.Groups["seed"].Value : Path.GetFileNameWithoutExtension(file), when, result, new FileInfo(file).Length, source);
    }

    private static void Open(NMainMenu menu)
    {
        if (_panel != null && GodotObject.IsInstanceValid(_panel)) _panel.QueueFree();
        var tapes = FindTapes();

        var panel = new PanelContainer
        {
            AnchorLeft = 0.5f, AnchorRight = 0.5f, AnchorTop = 0.5f, AnchorBottom = 0.5f,
            OffsetLeft = -460, OffsetRight = 460, OffsetTop = -330, OffsetBottom = 330,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        var style = new StyleBoxFlat { BgColor = new Color(0.06f, 0.06f, 0.09f, 0.96f) };
        style.SetCornerRadiusAll(10);
        style.SetContentMarginAll(16);
        panel.AddThemeStyleboxOverride("panel", style);
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 8);

        var title = new Label { Text = "Replay a Spirebird tape" };
        title.AddThemeFontSizeOverride("font_size", 24);
        box.AddChild(title);

        var notes = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Text = "The tape is copied to the mod's folder first; originals are only read. The replay run is not saved: " +
                   "no current-run save, run history, progress or achievements. Tapes recorded on another game version will diverge.",
        };
        notes.AddThemeFontSizeOverride("font_size", 14);
        box.AddChild(notes);
        var loaded = ModManager.GetLoadedMods().Select(m => m.manifest?.id).ToHashSet();
        var recorders = new List<string>();
        if (loaded.Contains("spirebird_stats")) recorders.Add("Spirebird Stats (as a new tape in its outbox)");
        if (loaded.Contains("SpireCodex")) recorders.Add("Spire Codex (as a new journal in SpireCodex\\replays; inferred, not checked)");
        if (recorders.Count > 0)
        {
            var warn = new Label
            {
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                Text = "Loaded recorders will also record this replay: " + string.Join("; ", recorders) + ".",
            };
            warn.AddThemeColorOverride("font_color", new Color(1f, 0.7f, 0.4f));
            warn.AddThemeFontSizeOverride("font_size", 14);
            box.AddChild(warn);
        }

        var list = new ItemList { SizeFlagsVertical = Control.SizeFlags.ExpandFill, SelectMode = ItemList.SelectModeEnum.Single };
        list.AddThemeFontSizeOverride("font_size", 15);
        foreach (var t in tapes)
            list.AddItem($"{t.When}   {t.Seed,-14} {t.Result,-10} {t.Size / 1024.0 / 1024.0,6:0.0} MB   {t.Source}");
        if (tapes.Count == 0) list.AddItem("No .spgn tapes found. Put copies in " + Path.Combine(WorkDir, "tapes"));
        box.AddChild(list);

        // A co-op tape can be watched from any player's side; the recording player's is the default.
        var viewRow = new HBoxContainer { Visible = false };
        viewRow.AddThemeConstantOverride("separation", 8);
        var viewLabel = new Label { Text = "Watch as:" };
        viewLabel.AddThemeFontSizeOverride("font_size", 15);
        viewRow.AddChild(viewLabel);
        var view = new OptionButton();
        view.AddThemeFontSizeOverride("font_size", 15);
        viewRow.AddChild(view);
        box.AddChild(viewRow);

        // Fast-forward: play the tape at the game's top speed and pause at the first decision of this floor.
        var seekRow = new HBoxContainer();
        seekRow.AddThemeConstantOverride("separation", 8);
        var seekLabel = new Label { Text = "Fast-forward to floor (0 = watch from the start):" };
        seekLabel.AddThemeFontSizeOverride("font_size", 15);
        seekRow.AddChild(seekLabel);
        var seekFloor = new SpinBox { MinValue = 0, MaxValue = 99, Step = 1, Value = 0 };
        seekRow.AddChild(seekFloor);
        box.AddChild(seekRow);
        // Shown for a recording that reports its own damage, before Replay is pressed; it can still be replayed.
        var warning = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        warning.AddThemeColorOverride("font_color", new Color(1f, 0.7f, 0.4f));
        warning.AddThemeFontSizeOverride("font_size", 14);
        box.AddChild(warning);
        list.ItemSelected += index => ShowSelected(index >= 0 && index < tapes.Count ? tapes[(int)index] : null, viewRow, view, warning);

        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        status.AddThemeColorOverride("font_color", new Color(1f, 0.55f, 0.5f));
        box.AddChild(status);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        Button? start = null;
        start = ReplayOverlay.MakeButton("Replay", "Start a run from the selected tape", () =>
        {
            var selected = list.GetSelectedItems();
            if (selected.Length == 0 || selected[0] >= tapes.Count) { status.Text = "Select a tape first."; return; }
            start!.Disabled = true;
            status.Text = "Loading tape…";
            int? viewSlot = viewRow.Visible && view.Selected >= 0 ? view.GetItemId(view.Selected) : null;
            int? seek = seekFloor.Value > 0 ? (int)seekFloor.Value : null;
            var entry = tapes[selected[0]];
            // A tape refused for a missing mod replays anyway on the second press (spgn-spec E13 design 7.1).
            bool anyway = _refusedPath == entry.Path;
            TaskHelper.RunSafely(StartAsync(entry, viewSlot, seek, status, start, panel, anyway));
        });
        _refusedPath = null;
        list.ItemSelected += _ =>
        {
            _refusedPath = null;
            start!.Text = "Replay";
        };
        row.AddChild(start);
        row.AddChild(ReplayOverlay.MakeButton("Open folder", "Open the mod's folder (copies and logs)", () =>
        {
            Directory.CreateDirectory(WorkDir);
            OS.ShellOpen(WorkDir);
        }));
        row.AddChild(ReplayOverlay.MakeButton("Close", "Close this list", () => panel.QueueFree()));
        box.AddChild(row);

        panel.AddChild(box);
        menu.AddChild(panel);
        _panel = panel;
    }

    /// <summary>
    /// Warns when the selected recording reports its own damage, and lists a co-op tape's players to watch the replay as, the recording player first selected. Hidden for
    /// single-player tapes and journals, co-op journals without the action stream, and co-op tapes that do not say who recorded them.
    /// </summary>
    private static void ShowSelected(TapeEntry? entry, Control row, OptionButton view, Label warning)
    {
        view.Clear();
        warning.Visible = false;
        row.Visible = false;
        if (entry == null) return;
        try
        {
            // A co-op Spire Codex journal translates into a tape that lists its players.
            var (journal, loaded) = Recording.Load(entry.Path);
            if (RecordingDamage.Of(journal, loaded) is { } damage)
            {
                warning.Text = damage.Warning();
                warning.Visible = true;
            }
            if (loaded is not { } tape || tape.PlayerIds.Count < 2 || tape.LocalPlayerId is not { } recording) return;
            var characters = tape.Header.RunParams.Characters;
            for (int slot = 0; slot < tape.PlayerIds.Count; slot++)
            {
                string character = characters.ElementAtOrDefault(slot) is { } c ? Title(c) : "?";
                bool recorded = tape.PlayerIds[slot] == recording;
                view.AddItem($"Player {slot + 1}, {character}" + (recorded ? " (recorded this tape)" : ""), slot);
                if (recorded) view.Selected = slot;
            }
            row.Visible = true;
        }
        catch (FormatException ex)
        {
            // A tape that cannot be read (for example one cut short, copied while it was still being recorded) says so
            // as soon as it is selected; starting it would only refuse it with the same message.
            warning.Text = $"Warning: this recording cannot be read. {ex.Message}";
            warning.Visible = true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or System.Text.Json.JsonException)
        {
            // An unreadable or unplayable recording shows its error when it is started.
        }
    }

    /// <summary>CHARACTER.FOOL as Fool.</summary>
    private static string Title(string id)
    {
        string name = id.StartsWith("CHARACTER.", StringComparison.Ordinal) ? id["CHARACTER.".Length..] : id;
        return string.Join(' ', name.Split('_').Select(w => w.Length == 0 ? w : w[0] + w[1..].ToLowerInvariant()));
    }

    /// <summary>The tape last refused for a missing mod: pressing Replay again with it selected replays anyway.</summary>
    private static string? _refusedPath;

    private static async Task StartAsync(TapeEntry entry, int? viewSlot, int? seekFloor, Label status, Button start, Control panel, bool replayAnyway)
    {
        try
        {
            string copy = CopyTape(entry.Path);
            await ReplayController.StartAsync(copy, viewSlot, seekFloor, replayAnyway: replayAnyway);
            _refusedPath = null;
            if (GodotObject.IsInstanceValid(panel)) panel.QueueFree();
        }
        catch (ModBuildRefusedException ex)
        {
            ModEntry.Log(ex.Message);
            _refusedPath = entry.Path;
            if (GodotObject.IsInstanceValid(status)) status.Text = $"Cannot replay this tape as is: {ex.Message}";
            if (GodotObject.IsInstanceValid(start))
            {
                start.Text = "Replay anyway";
                start.Disabled = false;
            }
        }
        catch (Exception ex)
        {
            ModEntry.LogError(ex.ToString());
            if (GodotObject.IsInstanceValid(status)) status.Text = $"Cannot replay this tape: {ex.Message}";
            if (GodotObject.IsInstanceValid(start)) start.Disabled = false;
        }
    }

    /// <summary>Copies a tape into the mod's folder, reading the original only, and returns the copy's path.</summary>
    internal static string CopyTape(string source)
    {
        string dir = Path.Combine(WorkDir, "tapes");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, Path.GetFileName(source));
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return target;
        // An in-progress tape keeps its name while the run goes on, so an older copy of it is always replaced.
        bool inProgress = source.EndsWith(InProgressSuffix, StringComparison.OrdinalIgnoreCase);
        if (inProgress || !File.Exists(target) || new FileInfo(target).Length != new FileInfo(source).Length)
        {
            using var input = new FileStream(source, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite);
            using var output = new FileStream(target, FileMode.Create, System.IO.FileAccess.Write);
            input.CopyTo(output);
        }
        return target;
    }
}

/// <summary>Keeps a replay from touching the profile: no achievements and no "card seen" or "relic seen" marks while replaying.</summary>
[HarmonyPatch]
internal static class ProfileGuards
{
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Platform.AchievementsUtil), nameof(MegaCrit.Sts2.Core.Platform.AchievementsUtil.Unlock))]
    [HarmonyPrefix]
    public static bool BlockAchievements() => ReplayController.Active == null;

    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Saves.SaveManager), nameof(MegaCrit.Sts2.Core.Saves.SaveManager.MarkCardAsSeen))]
    [HarmonyPrefix]
    public static bool BlockCardSeen() => ReplayController.Active == null;

    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Saves.SaveManager), nameof(MegaCrit.Sts2.Core.Saves.SaveManager.MarkRelicAsSeen))]
    [HarmonyPrefix]
    public static bool BlockRelicSeen() => ReplayController.Active == null;
}
