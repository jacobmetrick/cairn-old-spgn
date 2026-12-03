using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;

namespace CairnPlayback;

/// <summary>
/// THROWAWAY prototype for spgn-spec E13 open question 1 (restore mod state through the resume path). Not for main.
/// Triggered by <c>e13proto.txt</c> beside this DLL: one line, <c>capture|fill|restore &lt;json path&gt;</c>.
/// At a replay's first room entry:
/// <list type="bullet">
/// <item><c>capture</c>: writes the run's own save JSON (<c>RunManager.ToSave</c>) to the path: the "recording".</item>
/// <item><c>fill</c>: fills the live mod modifiers with the captured modifiers' props (<c>SavedProperties.Fill</c>).</item>
/// <item><c>restore</c>: puts the captured mod modifiers' props into the run's own save at their JSON Pointer
/// (<c>/modifiers/i/props</c>), stops the replay, goes to the main menu and loads that save with the main menu
/// Continue's steps (saving off, as <see cref="RunSetup.StartFromSave"/>).</item>
/// </list>
/// Each mode writes <c>e13proto-result.txt</c> beside this DLL: the mod modifiers' props before and after, compared with
/// the captured ones. A mod modifier is one whose type's assembly is not the game's.
/// </summary>
internal static class E13Prototype
{
    private static readonly string Dir = Path.GetDirectoryName(typeof(E13Prototype).Assembly.Location)!;
    private static string? _pendingRestoreJson;
    private static bool _done;

    private static (string Mode, string Path)? Trigger()
    {
        string file = Path.Combine(Dir, "e13proto.txt");
        if (!File.Exists(file)) return null;
        var parts = File.ReadAllText(file).Trim().Split(' ', 2);
        return parts.Length == 2 ? (parts[0], parts[1].Trim()) : null;
    }

    private static void Result(string line)
    {
        ModEntry.Log("E13 proto: " + line);
        File.AppendAllText(Path.Combine(Dir, "e13proto-result.txt"), $"{DateTime.Now:HH:mm:ss} {line}\n");
    }

    private static JsonTypeInfo<T> Info<T>() => (JsonTypeInfo<T>)JsonSerializationUtility.Options.GetTypeInfo(typeof(T));

    private static List<(int Index, ModifierModel Model)> ModModifiers(RunState state) =>
        state.Modifiers.Select((m, i) => (i, m)).Where(x => x.m.GetType().Assembly != typeof(RunState).Assembly).ToList();

    private static string PropsJson(ModifierModel m) =>
        SavedProperties.From(m) is { } p ? JsonSerializer.Serialize(p, Info<SavedProperties>()) : "null";

    /// <summary>Called from the replay's room-entered handler.</summary>
    public static void OnRoomEntered(ReplayController controller)
    {
        if (_done || Trigger() is null) return;
        _done = true;
        TaskHelper.RunSafely(WaitForModModifierAsync(controller));
    }

    /// <summary>A mod may add its modifier after the first room entry (ARAM: Mayhem does, after <c>NGame.StartRun</c>).</summary>
    private static async Task WaitForModModifierAsync(ReplayController controller)
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        for (int i = 0; i < 200; i++)
        {
            if (RunManager.Instance.DebugOnlyGetState() is { } s && ModModifiers(s).Count > 0) break;
            await tree.ToSignal(tree.CreateTimer(0.1, processAlways: true, processInPhysics: false, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);
        }
        Act(controller);
    }

    private static void Act(ReplayController controller)
    {
        if (Trigger() is not { } trigger) return;
        try
        {
            var state = RunManager.Instance.DebugOnlyGetState()!;
            var mods = ModModifiers(state);
            Result($"mode {trigger.Mode}; floor {state.TotalFloor}; room {state.CurrentRoom?.GetType().Name}; mod modifiers: " +
                   string.Join(", ", mods.Select(m => $"#{m.Index} {m.Model.Id} ({m.Model.GetType().FullName})")));
            string saveJson = JsonSerializationUtility.ToJson(RunManager.Instance.ToSave(null));
            switch (trigger.Mode)
            {
                case "capture":
                    File.WriteAllText(trigger.Path, saveJson);
                    foreach (var (i, m) in mods) Result($"captured #{i} props: {Describe(PropsJson(m))}");
                    controller.Stop("E13 prototype: captured");
                    break;
                case "fill":
                {
                    var captured = JsonNode.Parse(File.ReadAllText(trigger.Path))!["modifiers"]!.AsArray();
                    foreach (var (i, m) in mods)
                    {
                        string before = PropsJson(m);
                        var recorded = captured[i]!["props"]!.ToJsonString();
                        JsonSerializer.Deserialize(recorded, Info<SavedProperties>())!.Fill(m);
                        string after = PropsJson(m);
                        Result($"fill #{i}: before {Describe(before)}; recorded {Describe(recorded)}; after {Describe(after)}");
                        Compare(recorded, after, "after fill");
                    }
                    controller.Stop("E13 prototype: filled");
                    break;
                }
                case "restore":
                {
                    var captured = JsonNode.Parse(File.ReadAllText(trigger.Path))!["modifiers"]!.AsArray();
                    var live = JsonNode.Parse(saveJson)!;
                    foreach (var (i, m) in mods)
                    {
                        Result($"live #{i} before reload: {Describe(PropsJson(m))}");
                        // The E13 save-entry: pointer /modifiers/i, member props.
                        live["modifiers"]![i]!["props"] = JsonNode.Parse(captured[i]!["props"]!.ToJsonString());
                    }
                    _pendingRestoreJson = live.ToJsonString();
                    Result($"patched {mods.Count} modifier(s); stopping the replay and reloading through the Continue path");
                    controller.Stop("E13 prototype: reloading");
                    break;
                }
                default:
                    Result($"unknown mode {trigger.Mode}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Result($"FAILED: {ex}");
        }
    }

    /// <summary>Called on the main menu before the check starts its next tape; true when it took over.</summary>
    public static bool OnMainMenu()
    {
        if (_pendingRestoreJson is not { } json) return false;
        _pendingRestoreJson = null;
        Callable.From(() => { TaskHelper.RunSafely(RestoreAsync(json)); }).CallDeferred();
        return true;
    }

    private static async Task RestoreAsync(string json)
    {
        try
        {
            var trigger = Trigger()!.Value;
            var read = SaveManager.FromJson<SerializableRun>(json);
            if (!read.Success || read.SaveData is not { } save) throw new InvalidDataException($"{read.Status} {read.ErrorMessage}");
            var state = RunState.FromSerializable(save);
            var service = new MegaCrit.Sts2.Core.Multiplayer.NetSingleplayerGameService();
            SavedRun.SetUp(state, save, service, disableCombatStateSync: false);
            NGame.Instance!.ReactionContainer.InitializeNetworking(service);
            await NGame.Instance.LoadRun(state, save.PreFinishedRoom);
            Result($"loaded: floor {state.TotalFloor}, room {state.CurrentRoom?.GetType().Name}");
            var tree = (SceneTree)Engine.GetMainLoop();
            await tree.ToSignal(tree.CreateTimer(5, processAlways: true), SceneTreeTimer.SignalName.Timeout);
            var live = RunManager.Instance.DebugOnlyGetState()!;
            var captured = JsonNode.Parse(File.ReadAllText(trigger.Path))!["modifiers"]!.AsArray();
            foreach (var (i, m) in ModModifiers(live))
            {
                string after = PropsJson(m);
                Result($"after reload #{i} ({m.GetType().Name}): {Describe(after)}");
                Compare(captured[i]!["props"]!.ToJsonString(), after, "after reload");
            }
            // What the game would save now.
            var resaved = JsonNode.Parse(JsonSerializationUtility.ToJson(RunManager.Instance.ToSave(null)))!;
            foreach (var (i, _) in ModModifiers(live))
                Compare(captured[i]!["props"]!.ToJsonString(), resaved["modifiers"]![i]!["props"]!.ToJsonString(), "in a save written after the reload");
        }
        catch (Exception ex)
        {
            Result($"FAILED to restore: {ex}");
        }
        finally
        {
            Result("done; quitting");
            ((SceneTree)Engine.GetMainLoop()).Quit();
        }
    }

    /// <summary>Each string prop by name and length, with the run-configuration one in full (settings, no personal data).</summary>
    private static string Describe(string propsJson)
    {
        var node = JsonNode.Parse(propsJson);
        if (node?["strings"] is not JsonArray strings) return $"{propsJson.Length} bytes, no strings";
        var parts = strings.Select(s => $"{s?["name"]}={s?["value"]?.ToString().Length ?? 0}ch").ToList();
        var config = strings.FirstOrDefault(s => s?["name"]?.ToString() == "SavedHextechRunConfigurationSnapshotJson")?["value"]?.ToString();
        return $"{propsJson.Length} bytes; strings {string.Join(" ", parts)}" + (config != null ? $"; config {config}" : "");
    }

    private static void Compare(string recorded, string actual, string when)
    {
        string Config(string p) => JsonNode.Parse(p)?["strings"] is JsonArray a
            ? a.FirstOrDefault(s => s?["name"]?.ToString() == "SavedHextechRunConfigurationSnapshotJson")?["value"]?.ToString() ?? "(none)"
            : "(none)";
        Result($"{when}: config snapshot {(Config(recorded) == Config(actual) ? "EQUALS" : "DIFFERS FROM")} the recorded one; " +
               $"whole props {(JsonNode.DeepEquals(JsonNode.Parse(recorded), JsonNode.Parse(actual)) ? "equal" : "differ")}");
    }
}
