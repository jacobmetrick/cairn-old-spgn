using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Settings;

namespace CairnPlayback;

/// <summary>
/// Fast-forwarding a replay to a chosen floor (docs/PLAN.md, "Fast seek"). While seeking:
/// <list type="bullet">
/// <item>the replay performs every step without its own pacing;</item>
/// <item>the game's fast mode is Instant (<c>FastModeType.Instant</c>): <c>Cmd.Wait</c> and <c>Cmd.CustomScaledWait</c>,
/// the waits of nearly every command, return at once, and screen transitions, map travel and effects shorten. In the
/// v0.114.0 code fast mode only changes timing and effects (and a card's attack delay), never game logic or a random
/// draw. The game turns Instant into Fast at every launch, so it is not offered in its settings;</item>
/// <item>game time runs <see cref="TimeScale"/> times faster (<see cref="CheckTimeScale"/> in an unattended check) (tweens, timers and animations the waits do not cover),
/// and the frame rate is uncapped (the replay waits frame by frame).</item>
/// </list>
/// Not used: <c>NonInteractiveMode</c> (the AutoSlayer's), which also changes how actions run and throws where the game
/// otherwise logs, and <c>TestMode</c>, which picks rewards and card selections by itself. Every boundary is still
/// checked during a seek, so a seek that changed the run would show divergences.
/// <para>The player's settings come back when the seek ends, however it ends. Should the game save its preferences
/// meanwhile, it saves the player's own fast mode, not Instant (<see cref="PrefsGuard"/>).</para>
/// </summary>
internal sealed class FastSeek
{
    /// <summary>Game time multiplier of a fast-forward watched in the window.</summary>
    public const double TimeScale = 4;

    /// <summary>Game time multiplier of an unattended check (<see cref="BulkCheck"/>), where nothing is watched.</summary>
    public const double CheckTimeScale = 4;

    private readonly FastModeType _fastMode;
    private readonly double _timeScale;
    private readonly int _maxFps;
    private readonly DisplayServer.VSyncMode _vsync;

    public static FastSeek? Current { get; private set; }

    public int TargetFloor { get; }
    public ulong StartedMsec { get; }

    /// <summary>The player's own fast mode, which preferences are saved with while a seek runs.</summary>
    public FastModeType PlayersFastMode => _fastMode;

    private FastSeek(int targetFloor)
    {
        TargetFloor = targetFloor;
        StartedMsec = Time.GetTicksMsec();
        _fastMode = SaveManager.Instance.PrefsSave.FastMode;
        _timeScale = Engine.TimeScale;
        _maxFps = Engine.MaxFps;
        _vsync = DisplayServer.WindowGetVsyncMode();
    }

    public static FastSeek Begin(int targetFloor, double timeScale)
    {
        Current?.End();
        var seek = new FastSeek(targetFloor);
        Current = seek;
        SaveManager.Instance.PrefsSave.FastMode = FastModeType.Instant;
        Engine.TimeScale = timeScale;
        Engine.MaxFps = 0;
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        return seek;
    }

    /// <summary>Restores the player's settings. Safe to call more than once.</summary>
    public void End()
    {
        if (Current != this) return;
        Current = null;
        SaveManager.Instance.PrefsSave.FastMode = _fastMode;
        Engine.TimeScale = _timeScale;
        Engine.MaxFps = _maxFps;
        DisplayServer.WindowSetVsyncMode(_vsync);
    }

    public double ElapsedSeconds => (Time.GetTicksMsec() - StartedMsec) / 1000.0;
}

/// <summary>Saves the player's own fast mode, never a seek's Instant, if the game writes its preferences during a seek.</summary>
[HarmonyPatch(typeof(PrefsSaveManager), nameof(PrefsSaveManager.SavePrefs))]
internal static class PrefsGuard
{
    [HarmonyPrefix]
    public static void Prefix(PrefsSaveManager __instance, out FastModeType? __state)
    {
        __state = null;
        if (FastSeek.Current is not { } seek) return;
        __state = __instance.Prefs.FastMode;
        __instance.Prefs.FastMode = seek.PlayersFastMode;
    }

    [HarmonyPostfix]
    public static void Postfix(PrefsSaveManager __instance, FastModeType? __state)
    {
        if (__state is { } during) __instance.Prefs.FastMode = during;
    }
}

/// <summary>
/// No card trails during a fast-forward. <c>NCardTrail</c> adds points along the distance its card moved since the last
/// frame; when that distance is huge it never stops adding them. An unattended check at game time x10 with an uncapped
/// frame rate ran the game out of memory this way (0VSKKWZQY9D2, step 583). Trails are only drawn, so a fast-forward
/// skips them.
/// </summary>
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Vfx.NCardTrail), nameof(MegaCrit.Sts2.Core.Nodes.Vfx.NCardTrail._Process))]
internal static class NoTrailsWhileSeeking
{
    [HarmonyPrefix]
    public static bool Prefix(MegaCrit.Sts2.Core.Nodes.Vfx.NCardTrail __instance)
    {
        if (FastSeek.Current == null) return true;
        if (__instance.GetPointCount() > 0) __instance.ClearPoints();
        return false;
    }
}

/// <summary>
/// Keeps the frame rate uncapped during a fast-forward. When the window loses focus, <c>NBackgroundModeHandler</c> caps
/// the game at 30 frames a second (and restores its own saved cap when focus returns); the replay advances a frame at a
/// time, so a fast-forward in a background window ran at about half speed (first windowed check, 0.9.4). The handler
/// does nothing in a headless game.
/// </summary>
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.NBackgroundModeHandler), nameof(MegaCrit.Sts2.Core.Nodes.NBackgroundModeHandler._Notification))]
internal static class UncappedWhileSeeking
{
    [HarmonyPostfix]
    public static void Postfix()
    {
        if (FastSeek.Current != null) Engine.MaxFps = 0;
    }
}
