using CairnPlayback;
using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using Xunit;

/// <summary>
/// A replay leaves the player's progress.save alone (ReplayProgress): seen 2026-12-09, one headless check of a tape with
/// four won fights added a win to eleven encounter and enemy stats. The guard's lifecycle, apart from the game, and the
/// game methods it patches, on every game target.
/// </summary>
public class ReplayProgressTests
{
    private sealed class Profile
    {
        public string Progress = "before";
        public int Restores;
        public readonly List<string> Log = new();

        public ProgressGuard Guard() => new(() => Progress, json => { Progress = json; Restores++; }, Log.Add);
    }

    [Fact]
    public void AReplaysRunWritesNothingAndItsProgressIsDropped()
    {
        var profile = new Profile();
        var guard = profile.Guard();
        Assert.True(guard.AllowSave(replayOwnsRun: false));
        guard.Begin();
        profile.Progress = "after four won fights";
        // The fights' saves, the game-over screen's, quitting the game while the replay still owns the run.
        Assert.False(guard.AllowSave(replayOwnsRun: true));
        Assert.False(guard.AllowSave(replayOwnsRun: true));
        guard.RunCleanedUp(replayDriving: false);
        Assert.Equal("before", profile.Progress);
        Assert.False(guard.Guarding);
        Assert.True(guard.AllowSave(replayOwnsRun: false));
        Assert.Equal(1, profile.Restores);
    }

    [Fact]
    public void AfterAHandOffThePlayersFightsCountAgain()
    {
        var profile = new Profile();
        var guard = profile.Guard();
        guard.Begin();
        profile.Progress = "replayed fights";
        guard.Release("the player has the run");
        Assert.Equal("before", profile.Progress);
        profile.Progress = "before + the player's own fight";
        Assert.True(guard.AllowSave(replayOwnsRun: false));
        // The run is cleaned up later: what the player did stays.
        guard.RunCleanedUp(replayDriving: false);
        Assert.Equal("before + the player's own fight", profile.Progress);
        Assert.Equal(1, profile.Restores);
    }

    [Fact]
    public void AStepBacksReplayKeepsTheProgressFromBeforeTheFirst()
    {
        var profile = new Profile();
        var guard = profile.Guard();
        guard.Begin();
        profile.Progress = "first replay's fights";
        // The step back's replay starts (and drives) while the first replay's run is cleaned up.
        guard.Begin();
        guard.RunCleanedUp(replayDriving: true);
        Assert.True(guard.Guarding);
        Assert.False(guard.AllowSave(replayOwnsRun: true));
        guard.RunCleanedUp(replayDriving: false);
        Assert.Equal("before", profile.Progress);
    }

    [Fact]
    public void AReplayThatNeverGotItsRunLetsTheNextSaveThrough()
    {
        var profile = new Profile();
        var guard = profile.Guard();
        guard.Begin();
        profile.Progress = "a seen card";
        Assert.True(guard.AllowSave(replayOwnsRun: false));
        Assert.Equal("before", profile.Progress);
        Assert.False(guard.Guarding);
    }

    [Fact]
    public void AFailedCaptureGuardsNothing()
    {
        var log = new List<string>();
        var guard = new ProgressGuard(() => throw new InvalidOperationException("no profile"), _ => throw new Exception("not called"), log.Add);
        guard.Begin();
        Assert.False(guard.Guarding);
        Assert.True(guard.AllowSave(replayOwnsRun: true));
        Assert.Single(log);
    }

    /// <summary>The game methods the guard patches and calls, on this game target.</summary>
    [Fact]
    public void TheGameMethodsExist()
    {
        Assert.NotNull(AccessTools.Method(typeof(ProgressSaveManager), nameof(ProgressSaveManager.SaveProgress), Type.EmptyTypes));
        Assert.NotNull(AccessTools.Method(typeof(RunManager), nameof(RunManager.CleanUp)));
        Assert.NotNull(AccessTools.PropertySetter(typeof(SaveManager), nameof(SaveManager.Progress)));
        Assert.NotNull(AccessTools.Method(typeof(ProgressState), nameof(ProgressState.ToSerializable)));
    }

    /// <summary>
    /// ReplayCombatFile: the game writes replays/latest.mcr through <c>RunManager.WriteReplay(bool)</c>, and the
    /// skipped write still stops the fight's recording, on this game target.
    /// </summary>
    [Fact]
    public void TheCombatFileMethodsExist()
    {
        var write = AccessTools.Method(typeof(RunManager), nameof(RunManager.WriteReplay), new[] { typeof(bool) });
        Assert.NotNull(write);
        Assert.Equal("stopRecording", write.GetParameters()[0].Name);
        Assert.NotNull(AccessTools.Method(typeof(MegaCrit.Sts2.Core.Multiplayer.Replay.CombatReplayWriter),
            nameof(MegaCrit.Sts2.Core.Multiplayer.Replay.CombatReplayWriter.StopRecording), Type.EmptyTypes));
        Assert.NotNull(AccessTools.PropertyGetter(typeof(RunManager), nameof(RunManager.CombatReplayWriter)));
    }
}
