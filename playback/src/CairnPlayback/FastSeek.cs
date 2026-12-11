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
/// and the frame rate is uncapped (the replay waits frame by frame);</item>
/// <item>the switches of <see cref="FastCheckOptions"/>: in an unattended check and in a Back's fast-forward (<see cref="BackLoad"/>) also game time x25, the game's
/// <c>NonInteractiveMode</c>, no combat replay files and no combat asset preload; always no hit stop.</item>
/// </list>
/// Not used: <c>TestMode</c>, which picks rewards and card selections by itself and builds no room nodes, and
/// <c>NetGameType.Replay</c>, under which the game drops the inputs the replay makes (docs/FAST-HEADLESS.md). Every
/// boundary is still checked during a seek, so a seek that changed the run would show divergences.
/// <para>The player's settings come back when the seek ends, however it ends. Should the game save its preferences
/// meanwhile, it saves the player's own fast mode, not Instant (<see cref="PrefsGuard"/>).</para>
/// </summary>
internal sealed class FastSeek
{
    /// <summary>Game time multiplier of a fast-forward watched in the window.</summary>
    public const double TimeScale = 4;

    /// <summary>Game time multiplier of an unattended check (<see cref="BulkCheck"/>), where nothing is watched: x25, as
    /// UndoAndRedo replays a room (x4 until 0.9.33; docs/FAST-HEADLESS.md).</summary>
    public const double CheckTimeScale = 25;

    private readonly FastModeType _fastMode;
    private readonly double _timeScale;
    private readonly int _maxFps;
    private readonly DisplayServer.VSyncMode _vsync;

    public static FastSeek? Current { get; private set; }

    public int TargetFloor { get; }
    public ulong StartedMsec { get; }

    /// <summary>The player's own fast mode, which preferences are saved with while a seek runs.</summary>
    public FastModeType PlayersFastMode => _fastMode;

    /// <summary>The speed switches of this fast-forward (<see cref="FastCheckOptions"/>).</summary>
    public FastCheckOptions Options { get; }

    private FastSeek(int targetFloor, FastCheckOptions options)
    {
        TargetFloor = targetFloor;
        Options = options;
        StartedMsec = Time.GetTicksMsec();
        _fastMode = SaveManager.Instance.PrefsSave.FastMode;
        _timeScale = Engine.TimeScale;
        _maxFps = Engine.MaxFps;
        _vsync = DisplayServer.WindowGetVsyncMode();
    }

    public static FastSeek Begin(int targetFloor, FastCheckOptions options)
    {
        Current?.End();
        var seek = new FastSeek(targetFloor, options);
        Current = seek;
        SaveManager.Instance.PrefsSave.FastMode = FastModeType.Instant;
        Engine.TimeScale = options.TimeScale;
        Engine.MaxFps = 0;
        DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        if (options.NonInteractive) NonInteractiveSwitch.Install();
        return seek;
    }

    /// <summary>Restores the player's settings. Safe to call more than once.</summary>
    public void End()
    {
        if (Current != this) return;
        Current = null;
        CombatReplaySwitch.Restore();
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
/// No punching show at the Punch Off event during a fast-forward. <c>PunchOff.AfterEventStarted</c> starts
/// <c>PunchEachOther</c>, a loop of attack animations, hit sparks and waits that runs until an option is chosen or the
/// room is left; it changes no game state (confirmed in the decompiled v0.111.0 and v0.114.0 code). In Instant fast mode
/// its <c>Cmd.Wait</c> calls return at once, so it spawns effects as fast as frames allow. An unattended v0.111 check
/// logged "Handle is not initialized" from this loop 15 times and then died with an access violation (0xC0000005) in
/// GXJ8RA5EJAU1; that the loop caused the crash is inferred from the log, not proven.
/// </summary>
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Models.Events.PunchOff), "PunchEachOther")]
internal static class NoPunchOffShowWhileSeeking
{
    [HarmonyPrefix]
    public static bool Prefix(ref Task __result)
    {
        if (FastSeek.Current == null) return true;
        __result = Task.CompletedTask;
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

/// <summary>
/// Hand cards jump straight to their place during a fast-forward. <c>NHandCardHolder</c> moves, turns and scales a card
/// each frame by <c>Lerp(target, delta * k)</c> (k = 7, 10, 8) with no limit on the weight: once game-time delta * k
/// passes 2, every frame overshoots further than the last and the card flies off towards infinity. At game time x10 that
/// happens on ordinary frames, and the card trail behind such a card ran the game out of memory (0VSKKWZQY9D2). The
/// UndoAndRedo mod (luojiesi/SLS2Mods) snaps hand cards the same way while replaying; this is written independently from
/// the v0.114.0 code. On arrival the position animation also enables the card's hitbox, so does this.
/// </summary>
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.Cards.Holders.NHandCardHolder))]
internal static class SnapHandCardsWhileSeeking
{
    private static readonly System.Reflection.FieldInfo? TargetAngle =
        AccessTools.Field(typeof(MegaCrit.Sts2.Core.Nodes.Cards.Holders.NHandCardHolder), "_targetAngle");
    private static readonly System.Reflection.FieldInfo? TargetScale =
        AccessTools.Field(typeof(MegaCrit.Sts2.Core.Nodes.Cards.Holders.NHandCardHolder), "_targetScale");

    [HarmonyPatch("AnimPosition")]
    [HarmonyPrefix]
    public static bool Position(MegaCrit.Sts2.Core.Nodes.Cards.Holders.NHandCardHolder __instance, ref Task __result)
    {
        if (FastSeek.Current == null) return true;
        __instance.Position = __instance.TargetPosition;
        if (!__instance.Hitbox.IsEnabled) __instance.Hitbox.SetEnabled(enabled: true);
        __result = Task.CompletedTask;
        return false;
    }

    [HarmonyPatch("AnimAngle")]
    [HarmonyPrefix]
    public static bool Angle(MegaCrit.Sts2.Core.Nodes.Cards.Holders.NHandCardHolder __instance, ref Task __result)
    {
        if (FastSeek.Current == null || TargetAngle?.GetValue(__instance) is not float angle) return true;
        __instance.RotationDegrees = angle;
        __result = Task.CompletedTask;
        return false;
    }

    [HarmonyPatch("AnimScale")]
    [HarmonyPrefix]
    public static bool Scale(MegaCrit.Sts2.Core.Nodes.Cards.Holders.NHandCardHolder __instance, ref Task __result)
    {
        if (FastSeek.Current == null || TargetScale?.GetValue(__instance) is not Vector2 scale) return true;
        __instance.Scale = scale;
        __result = Task.CompletedTask;
        return false;
    }
}

/// <summary>
/// The room fade-in takes the game's own Fast path during a fast-forward. With fast mode Instant, <c>NTransition.RoomFadeIn</c>
/// still plays its full 0.8 s fade plus a 0.2 s delay (only Fast shortens it to 0.3 s), and room entry waits for it.
/// The method reads the fast mode once, before its first wait, so it sees Fast and the seek's Instant comes back as soon
/// as it returns its task. Its end state (transition hidden, input released) is the game's own.
/// </summary>
[HarmonyPatch(typeof(MegaCrit.Sts2.Core.Nodes.NTransition), nameof(MegaCrit.Sts2.Core.Nodes.NTransition.RoomFadeIn))]
internal static class QuickRoomFadeIn
{
    [HarmonyPrefix]
    public static void Prefix(out bool __state)
    {
        __state = FastSeek.Current != null;
        if (__state) SaveManager.Instance.PrefsSave.FastMode = FastModeType.Fast;
    }

    [HarmonyPostfix]
    public static void Postfix(bool __state)
    {
        if (__state && FastSeek.Current != null) SaveManager.Instance.PrefsSave.FastMode = FastModeType.Instant;
    }
}
