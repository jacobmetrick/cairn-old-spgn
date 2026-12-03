using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Runs;

namespace CairnRecorder;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public const string HarmonyId = "cairnrecorder.CairnRecorder";
    public const string LogPrefix = "[Cairn Recorder]";

    public static void Initialize()
    {
        try
        {
            RecorderConfig.Load();
            ModBuilds.StartHashing();
            new Harmony(HarmonyId).PatchAll(typeof(ModEntry).Assembly);
            RunManager.Instance.RunStarted += RecordingSession.OnRunStarted;
            // Cairn Playback may load after this mod; OnRunStarted looks again if it is not found now.
            RecordingSession.LinkPlayback();
            Log($"Loaded {SpgnWriter.Recorder.Name} {SpgnWriter.Recorder.Version}. Tapes go to {RecorderPaths.Tapes}. " +
                "Nothing is uploaded; this mod makes no network requests.");
            RecordingSession.FinalizeStaleJournals(TimeSpan.FromDays(RecorderConfig.Current.StaleJournalDays));
        }
        catch (Exception ex)
        {
            LogError($"Initialization failed; recording is off for this launch. {ex}");
        }
    }

    internal static void Log(string message) => GD.Print($"{LogPrefix} {message}");

    internal static void LogError(string message) => GD.PrintErr($"{LogPrefix} {message}");
}
