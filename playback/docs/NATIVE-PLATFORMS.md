# Seek by simulation on Windows, Linux and macOS

Seek by simulation (SimSeek.cs, since 0.9.34) calls Spire Mentor's engine, a Rust library built from the fork's
`cairn-sim` crate (C ABI `cairn_sim_call` / `cairn_sim_free`). It is native code, so each OS needs its own file.
`SimSeek.LibraryPath()` picks it by the OS the game reports and loads it with `NativeLibrary.TryLoad` on the full path
in the mod folder:

| OS the game runs as | File in `mods/CairnPlayback/` | Built by | Kept in |
|---|---|---|---|
| Windows (and Linux under Proton) | `cairn_sim.dll` (x64, MSVC, static C runtime) | the fork's CI, `tools/fetch-cairn-sim.ps1`; or `tools/build-cairn-sim.ps1`, locally | `native/win-x64/` |
| Linux, native build | `libcairn_sim.so` (x86_64, glibc >= 2.28) | the fork's CI, `tools/fetch-cairn-sim.ps1` | `native/linux-x64/` |
| macOS (Apple Silicon and Intel) | `libcairn_sim.dylib` (universal: arm64 + x86_64, macOS >= 11) | the fork's CI, `tools/fetch-cairn-sim.ps1` | `native/osx-universal/` |

One zip carries all three. The game loads only `CairnPlayback.dll` and reads every `.json` in the mod folder as a
manifest; the libraries are inert files to it. Any failure to load or call the library (missing, wrong architecture,
blocked by the OS) makes the seek fall back to fast-forwarding, with the reason in the replay log.

## Which platforms the game ships on

Confirmed (Steam store page for app 2868840, read 2026-12-05):

- Three platform tabs: Windows, macOS, SteamOS + Linux.
- Windows: Windows 10 64-bit.
- macOS: minimum macOS 12.0, "Intel Core i5 (dual-core)"; recommended macOS 15.0, "Apple Silicon M1 / Intel Core i5".
  So both Intel and Apple Silicon Macs are supported.
- SteamOS + Linux: Ubuntu 20.04 LTS (minimum) / 22.04 (recommended) / SteamOS 3.0, x86_64 CPU. Ubuntu 20.04 has
  glibc 2.31.
- The local Windows install has one depot, 2868841, and a Godot .NET layout (`data_sts2_windows_x86_64/` with
  `coreclr.dll`, `GodotSharp.dll`).

Not confirmed: the depot list per OS (SteamDB refuses automated reads), and so whether the macOS depot is one
universal app or two builds, and whether the Linux build runs inside a Steam Linux Runtime container.

Inferences:

- **macOS: one universal dylib.** Whatever the app's architecture, the game process is arm64 on Apple Silicon (or
  x86_64 under Rosetta if the build is Intel-only or the user forces Rosetta), and x86_64 on Intel Macs. A universal
  dylib loads in each case; `SimSeek.LibraryPath()` takes one name per OS, so one file is also what the code expects.
- **Linux: x86_64 only, old glibc.** The store lists x86_64 CPUs only. Linking against glibc 2.28 (Debian 10) covers
  Ubuntu 20.04 (2.31), SteamOS 3 (newer), and the Steam Linux Runtime containers (sniper: Debian 11, 2.31; soldier:
  Debian 10, 2.28). The library needs only libc, libm, libgcc_s and the dynamic loader (see the CI's `readelf` step).
- **Proton is already covered.** Under Proton the game is the Windows build running in Wine: .NET reports Windows, so
  SimSeek loads `cairn_sim.dll` through Wine's loader. The DLL imports only KERNEL32, ntdll, bcryptprimitives and
  `api-ms-win-core-synch-l1-2-0`, all of which Wine/Proton provide as built-ins. Not run under Proton here.
- **No Visual C++ redistributable needed** (since 0.9.39, engine b2ed246). The game ships no copy of
  `VCRUNTIME140.dll` and its own .NET runtime does not need one, so up to 0.9.38, whose DLL imported it (and the
  `api-ms-win-crt-*` sets), seek fell back to fast-forwarding on a PC without the redistributable. The DLL is now
  built with the static C runtime (`-C target-feature=+crt-static`): `dumpbin /dependents` lists only
  `bcryptprimitives.dll`, `KERNEL32.dll`, `ntdll.dll` and `api-ms-win-core-synch-l1-2-0.dll`, all part of every
  Windows 10 and 11. Checked in a Nano Server container, which has no `vcruntime140.dll` (see Load checks).

## Builds

The fork's workflow `.github/workflows/cairn-sim-native.yml` (jacobmetrick/spire-mentor, cairn/* branches only; it
never runs on the fork's main or upstream) does, for each pushed commit:

- **win-x64** (windows-latest, Windows Server 2025): `cargo nextest run -p cairn-sim`; `cargo build -p cairn-sim --lib
  --profile pyext --target x86_64-pc-windows-msvc` with `RUSTFLAGS=-C target-feature=+crt-static` (the explicit
  `--target` keeps the flag off build scripts and proc macros; the rest of the fork's workspace, the sts2-py Python
  module included, keeps the dynamic runtime); fails if `dumpbin /dependents` shows any `VCRUNTIME*`, `MSVCP*`,
  `ucrtbase` or `api-ms-win-crt-*` import; checks the exports; then the .NET load check on the runner and again,
  published self-contained, inside a `mcr.microsoft.com/windows/nanoserver` container (process isolation), which has
  no Visual C++ runtime.
- **linux-x64** (ubuntu-24.04): `cargo nextest run -p cairn-sim`; `cargo zigbuild -p cairn-sim --lib --profile pyext
  --target x86_64-unknown-linux-gnu.2.28`; checks the exports (`nm -D`), the needed libraries and that no symbol needs
  a glibc newer than 2.28; then the load checks below, including one inside a `debian:buster-slim` container (glibc
  2.28).
- **osx-universal** (macos-15, Apple Silicon): `cargo nextest run -p cairn-sim`; builds `aarch64-apple-darwin` and
  `x86_64-apple-darwin` with `MACOSX_DEPLOYMENT_TARGET=11.0`, joins them with `lipo`, checks the exports per
  architecture (`nm -gU -arch`), install name and signature; then the load checks on macos-15 (arm64) and
  macos-15-intel (x86_64).
- Artifacts `cairn-sim-<commit>-win-x64`, `cairn-sim-<commit>-linux-x64` and `cairn-sim-<commit>-osx-universal`, each
  the library plus
  `commit.txt`, kept 90 days. `CAIRN_SIM_COMMIT` is set, so the library's `version` reports the commit without running
  git.

The profile is `pyext` (release, thin LTO, `panic = "unwind"`): the C ABI wraps every call in `catch_unwind`, so a
panic must unwind, not abort.

Local cross-compiling from this Windows machine was not set up: there is no WSL and no zig here, and macOS targets
need Apple's SDK and linker. CI is the simpler path.

`tools/fetch-cairn-sim.ps1` (needs `gh`, signed in) finds the successful run for the commit in
`native/cairn-sim.lock`, downloads the three artifacts, checks their `commit.txt` against the lock and fills
`native/win-x64/`, `native/linux-x64/` and `native/osx-universal/`. `tools/build-cairn-sim.ps1` remains the local
alternative for the Windows DLL: it sets the same flag for its own build only (`CARGO_ENCODED_RUSTFLAGS`, with
`--target x86_64-pc-windows-msvc`, output in `target/x86_64-pc-windows-msvc/pyext/`, so it neither invalidates nor
changes the workspace's other builds) and needs Rust plus the MSVC build tools. Release 0.9.39 ships the CI DLL. `build.ps1` packages every library present (warning on one from
another commit); `build.ps1 -RequireSim` fails unless all three are present and from the locked commit. An expired
artifact needs the workflow re-run (push a `cairn/*` branch at that commit, or `gh workflow run`).

## Load checks

`sts2-rs/crates/cairn-sim/ffi-check/` in the fork:

- `dlopen_check.c`: `dlopen()` on the library's full path, `dlsym` of both functions, `version`, then `seek` to
  floor 6 of `tests/fixtures/first-floors.jsonl` (v0.114.0); passes when both return 0 and the seek returns a save.
- `dotnet/`: a .NET 9 console program that loads the library as SimSeek.cs does (a `DllImport` resolver calling
  `NativeLibrary.TryLoad` on the full path, then `cairn_sim_call` / `cairn_sim_free` through `DllImport`) and makes the
  same two calls. Also run on Windows against `cairn_sim.dll` (engines 9270f4e and 1d327fc): both calls returned 0.

Results for engine 1d327fc (run 47511884722, 2026-12-05), all passing:

| Where | What |
|---|---|
| ubuntu-24.04 | nextest -p cairn-sim 37/37; `libcairn_sim.so` ELF x86-64, exports `cairn_sim_call`/`cairn_sim_free`, needs libc, libm, libpthread, libdl, ld-linux only, newest symbol GLIBC_2.28; dlopen check ok; .NET 9 `TryLoad` = True, version and seek ok |
| debian:buster-slim (glibc 2.28) | dlopen check ok |
| macos-15 (arm64) | nextest -p cairn-sim 37/37; universal (x86_64 + arm64), both slices export `_cairn_sim_call`/`_cairn_sim_free`, links only libSystem, minos 11.0, ad-hoc signature; dlopen check ok; .NET 9 `TryLoad` = True, version and seek ok |
| macos-15-intel (x86_64) | dlopen check ok; .NET 9 `TryLoad` = True, version and seek ok |

Results with the Windows job added, all passing: engine bd49da5 (1d327fc plus the job; run 47515172860, 2026-12-05)
below, and engine b2ed246 (b19b3f5 plus the job, the one 0.9.39 ships; run 47516511165) with the same results:

| Where | What |
|---|---|
| windows-latest (Server 2025, 26100) | nextest -p cairn-sim 37/37 (39/39 on b2ed246); `cairn_sim.dll` imports api-ms-win-core-synch-l1-2-0, bcryptprimitives, KERNEL32, ntdll only, exports `cairn_sim_call`/`cairn_sim_free`; .NET 9 `TryLoad` = True, version and seek ok |
| nanoserver:ltsc2025 (no `vcruntime140.dll`: `dir` says File Not Found) | self-contained .NET harness: `TryLoad` = True, version and seek ok |
| ubuntu-24.04, debian:buster-slim, macos-15, macos-15-intel | as for 1d327fc |
| This PC (Windows 11, 26300) | the locally built static DLL (`build-cairn-sim.ps1`, same imports) through the .NET harness: ok. Playback with the CI DLL in a lean sts2-envs v0.114.0 environment, headless `check -NoSim -SimSeek 20` on one single-player tape: the engine made the floor-20 save, replay clean 844/844 (bd49da5; 0.9.39 with b2ed246: the same) |

Windows Sandbox is not available on this PC (Windows 11 Home), so the clean-Windows check is the Nano Server one.

The seek answers record 143 with a save on every platform, as on Windows. (The dylib's install name is the CI build
path; harmless, since it is loaded by full path and nothing links against it.)

## macOS: Gatekeeper, quarantine and signing

The dylib is not signed with a Developer ID and not notarized. Inferences, none tried on a Mac running the game:

- **Code signature.** Apple Silicon refuses to run arm64 code with no signature at all; Apple's linker gives every
  arm64 output an ad-hoc ("linker-signed") signature, which is enough for `dlopen` in an ordinary process. The CI
  prints `codesign -dv` for the universal file.
- **Library validation.** If the game's executable is signed with the hardened runtime and library validation (and
  without the `com.apple.security.cs.disable-library-validation` entitlement), macOS refuses any dylib not signed by
  Apple or by the game's own team, whatever we do short of the game's developer signing it. `NativeLibrary.TryLoad`
  then returns false and the seek falls back. Whether the game's Mac build is signed that way is unknown; it is the
  main risk for macOS. Check on a Mac with `codesign -d --entitlements - "Slay the Spire 2.app"`.
- **Quarantine.** Files a browser downloads get the `com.apple.quarantine` attribute, which unzipping passes on. A
  quarantined, unnotarized dylib can be blocked on load, possibly with a "cannot be opened because the developer
  cannot be verified" dialog. Steam is not known to quarantine what it downloads, so a Workshop install should not
  carry the attribute. For a manual install: `xattr -dr com.apple.quarantine <mods>/CairnPlayback`.

## Linux: permissions

`dlopen` needs the `.so` readable, not executable, and a mod folder on a filesystem not mounted `noexec`. The zip
`build.ps1` makes on Windows stores no Unix permissions; unzip tools then use the default file mode (0644), which is
enough.

## Linux: a game null dereference is fatal

On native Linux, a modded game dies with signal 11 at the first NullReferenceException that comes from a fault
(a member used on null), because the game's Sentry shutdown leaves SIGSEGV at its default action. On Windows the same
exception is only logged. Seen with Playback on the co-op host tape `0HMKWXD21573_host_cairn` (the game's own
`NPingButton` race). Cause, evidence and the test-env workaround (`override.cfg` with an empty Sentry DSN):
[LINUX-NULL-DEREF-CRASH.md](LINUX-NULL-DEREF-CRASH.md).

## Not verified

- No run of the game on Linux, under Proton or on macOS: the libraries were loaded and called by test programs (C and
  .NET 9) on CI machines, not by the game's own .NET runtime in a Godot process.
- The game's macOS signing (library validation) and how Steam Workshop files arrive on a Mac (quarantine).
- Whether the Linux game uses a Steam Linux Runtime container, and which.
