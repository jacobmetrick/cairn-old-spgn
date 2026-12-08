# Known game issue: on native Linux a managed null dereference kills the game (signal 11)

Found 2026-12-08 on solomon (native Linux v0.114.0, headless), replaying the co-op host tape
`0HMKWXD21573_host_cairn.spgn` (regression entry `groups-v0114-0HMKWXD21573_host_cairn`). The game dies with signal
11 right after `Preloading 'Standard Merchant Room' Complete`, after step 69 (player 2's map vote), with no
backtrace, no exception and no minidump. On Windows the same tape is clean 87/87. This is the game's bug, not
Cairn's: two of its own faults happen together.

## 1. The game's own NullReferenceException (all platforms)

`MegaCrit.Sts2.Core.Nodes.Combat.NPingButton` (v0.114.0, decompiled):

```csharp
private void AfterPlayerEndedTurn(...) { ... _showCancelTokenSource = new CancellationTokenSource();
                                         TaskHelper.RunSafely(AnimInAfterDelay()); }
private async Task AnimInAfterDelay() {
    await Task.Delay(500, _showCancelTokenSource.Token);
    if (!_showCancelTokenSource.IsCancellationRequested) SetState(State.Enabled);   // <- null here
}
public override void _ExitTree() { ...; _showCancelTokenSource?.Cancel(); _showCancelTokenSource = null; ... }
```

If the 500 ms delay has already finished, and the continuation is queued on Godot's synchronization context, when
the combat room leaves the tree, `_ExitTree` sets the field to null. Then the continuation reads
`_showCancelTokenSource.IsCancellationRequested` on null. This happens when the local player ends the turn and the
room changes within about half a second, which is common when a replay fast-forwards a co-op combat's last turn. On Windows it
is harmless: `TaskHelper` logs it and the game goes on. The sts2-envs Windows logs of this host tape all show it, for
example `envs/reg-codexcoop114/host/.../godot.log`:

```
[INFO] Preloading 'Standard Merchant Room' Complete: assets=1 time_elapsed=119ms
[ERROR] System.NullReferenceException: Object reference not set to an instance of an object.
   at MegaCrit.Sts2.Core.Nodes.Combat.NPingButton.AnimInAfterDelay()
   at MegaCrit.Sts2.Core.Helpers.TaskHelper.LogTaskExceptions(Task task)
```

## 2. Sentry's shutdown removes .NET's SIGSEGV handler (native Linux only)

On Linux, .NET turns a null dereference in managed code into a `NullReferenceException` through its own SIGSEGV
handler. The game breaks that. Traced on solomon with `catch syscall rt_sigaction` (signal 11) under gdb:

| Order | Who installs the SIGSEGV handler | Handler |
|---|---|---|
| 1 | `coreclr_initialize` (libcoreclr.so) | .NET's: turns hardware faults in managed code into exceptions |
| 2 | `csharp_interop_sdk_init` → `sentry_init` → `crashpad::CrashpadClient::StartHandler` → `Signals::InstallCrashHandlers` (libsentry.linux.release.x86_64.so, sentry-native 0.15.3 for Godot) | crashpad's, which chains to .NET's |
| 3 | `SentryService.AfterGameInit` → `Shutdown` → `sentry_close` → `crashpad::Signals::InstallDefaultHandler` | **SIG_DFL** |

After step 3, nothing puts .NET's handler back. `AfterGameInit` shuts Sentry down whenever event reporting is off:
Steam not initialized, full console on, or **any mod loaded** (`ShouldStayAliveAfterInit`). So in every modded
native-Linux session, the first null dereference in managed code kills the process with the default action:
signal 11, core dumped, no log line. An explicit `throw` is unaffected; only hardware faults (a field or method used
on null) are.

The core dump of the crash agrees: the faulting thread is the main thread, in JIT code
`NPingButton+<AnimInAfterDelay>d__24::MoveNext()` + 0x102 (mapped with `DOTNET_PerfMapEnabled=3`), at
`mov 0xa0(%rax),%rdi; cmp %edi,(%rdi)` with `rdi = 0`: the null check before the property call on the nulled field.

The race (1) is timing-dependent: under gdb, or with the full perf map on, the replay passed clean. Plain runs
crashed 3 times out of 3, and once out of 2 with the light perf map.

## Effect on Cairn

- Playback: on native Linux, replaying a co-op tape from the host's seat can crash the game at a combat that ends
  right after the local player's end turn. The co-op host tape `0HMKWXD21573_host_cairn` does this every time on
  solomon. Its joiner tape and the solo tapes in the same env were clean.
- Any other game null dereference behaves the same on modded native Linux, so a Linux-only signal 11 with no log
  line is most likely this. Look for the same fault on Windows, where the log shows the exception.
- Not Cairn's code, and not mod-specific. Cairn can't restore .NET's handler: after `sentry_close` the old action
  is gone.

## Workaround (tested)

Keep Sentry from starting, so the SIGSEGV handler stays .NET's. Put an `override.cfg` next to the game's executable
with an empty DSN:

```
[sentry]

config/dsn=""
```

The log then shows `[Sentry.NET] Disabled: no DSN configured in project settings`. The NullReferenceException is
caught and logged, as on Windows. On solomon, two replays of the host tape this way were both clean (87/87, and 88/88
as player 2); a third was killed by an unrelated `pkill`. The game's crash handler (crashpad uploading minidumps)
is off then, which is what modded sessions end up with anyway once `AfterGameInit` runs. Never put this file in a
player's real game folder unless they ask; for test environments only.

## Reproduce

On solomon (bash): a copy of a v0114 env with Cairn Playback and only the host tape, launched as `cairnci.py` does
(`./SlayTheSpire2 --force-steam off --headless --audio-driver Dummy --cairn-check <tapes>`, with `XDG_*`/`HOME`
pointing into the env). `coredumpctl list` shows each crash. The `rt_sigaction` trace is
`catch syscall rt_sigaction` + `condition 1 $rdi == 11 && $rsi != 0` + `bt`. Note that `kernel.yama.ptrace_scope=1`
means attaching to a running game fails; launch it under gdb instead.
