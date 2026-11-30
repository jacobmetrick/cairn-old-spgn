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

    public static void Initialize()
    {
        new Harmony(HarmonyId).PatchAll(typeof(ModEntry).Assembly);
        GD.Print($"{LogPrefix} Loaded. Open the main menu and choose \"Replay tape\".");
    }

    internal static void Log(string message) => GD.Print($"{LogPrefix} {message}");

    internal static void LogError(string message) => GD.PrintErr($"{LogPrefix} {message}");
}
