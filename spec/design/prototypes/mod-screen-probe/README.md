# Mod screen probe (test only)

The prototype for [`../../mod-screen-choices.md`](../../mod-screen-choices.md). It is a Slay the Spire 2 mod with
Harmony postfixes on `NOverlayStack.Push` and `Remove`, and it knows no mod by name. For each screen pushed that is not
from the game's own assembly, it logs the screen's `TaskCompletionSource<T>` fields and, when each one completes, its
result as model IDs.

If a file named `answer.txt` sits beside the DLL, it also completes each task 20 ms after the push, using the first item
it finds in a list member of the screen.

It writes `probe.log` beside its DLL. Install it only into an `sts2-envs` environment's `game\mods`, never into the
real mods folder. `GameDataPath` in the `.csproj` points to the cached v0.114.0 build. Build with:

```powershell
dotnet build -c Release -v q
```
