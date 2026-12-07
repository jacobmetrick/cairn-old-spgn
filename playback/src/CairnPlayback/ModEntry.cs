using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CairnPlayback.Tests")]

namespace CairnPlayback;

[ModInitializer(nameof(Initialize))]
public static class ModEntry
{
    public const string HarmonyId = "cairnplayback.CairnPlayback";
    public const string LogPrefix = "[Cairn Playback]";

    /// <summary>The mod's version and the game build it was compiled for, as the log shows them.</summary>
    public static string BuildLabel =>
        $"{typeof(ModEntry).Assembly.GetName().Version?.ToString(3)} for game v{GameBuild.Target}";

    /// <summary>False when the running game is not the build this copy was compiled for: nothing is patched then.</summary>
    public static bool Enabled { get; private set; }

    public static void Initialize()
    {
        string running = GameBuild.RunningVersion ?? "unknown";
        if (!GameBuild.Matches(GameBuild.RunningVersion))
        {
            // Patching another build's methods fails partway or patches the wrong thing, so the mod stays off.
            LogError($"{BuildLabel}.x, but this game is {running}. Not loaded: install the Cairn Playback build for {running}.");
            return;
        }
        new Harmony(HarmonyId).PatchAll(typeof(ModEntry).Assembly);
        SimSeek.Register();
        Enabled = true;
        LiveModBuilds.StartHashing();
        GD.Print($"{LogPrefix} {BuildLabel}.x loaded on game {running}. Open the main menu and choose \"Replay tape\".");
    }

    internal static void Log(string message) => GD.Print($"{LogPrefix} {message}");

    internal static void LogError(string message) => GD.PrintErr($"{LogPrefix} {message}");
}
