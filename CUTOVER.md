# Cutover plan: three repositories to the Cairn monorepo

Status (2026-12-07): **Phase A done, Phase B not started.** This repository exists only locally at
`C:\Users\jacob\Development\cairn`; nothing has been pushed, created, archived or changed on GitHub, in `sts2-envs`
or in `mentor-accuracy`. Every Phase B step below waits for the user's go-ahead, and each outward-facing step
(creating the GitHub repository, pushing, archiving, moving issues, Workshop pages) is confirmed separately.

## What Phase A built

| | |
|---|---|
| Built from | fresh `git clone --mirror` of the local repositories (never the working checkouts), snapshot of 2026-12-07 ~16:00: `cairn-recorder` main `3979e3c`, `cairn-playback` main `2d701f3`, `spgn-spec` main `64361bf` (each local main was ahead of GitHub's; Playback's had diverged, see below) |
| Method | `tools/build-mono.sh`: `git filter-repo --to-subdirectory-filter <folder> --tag-rename ':<folder>-'` per repository, then three `git merge --allow-unrelated-histories` onto an empty root commit |
| Branches | `main`, plus every branch not merged into its repository's main, as `<folder>/<branch>`. Recorder and spec had none; Playback had 8 (below) |
| Tags | none existed in any of the three (local or GitHub), so none were renamed; `--tag-rename` makes future imports give `recorder-v…`, `playback-v…`, `spec-v…` |
| Engine | `git subtree add --prefix engine <fork commit 8ea2672…> --squash`: `docs/ENGINE-SUBTREE.md` |
| Rewire | one commit: root `.githooks/pre-push` + `tools/check-touched.ps1`, spec ↔ playback paths, engine build from `engine/`, root `CLAUDE.md`, `README.md`, `.gitignore`, path-filtered `.github/workflows/engine-*.yml` |
| Private data | none committed. Every path ever in the three histories was checked: no tapes, `.spgn` outside the synthetic vectors, saves, DLLs or mod builds. The Steam64-like numbers in Recorder's tests are synthetic. The user's test tapes were copied (not moved) into `playback/tapes/` and `recorder/tapes/`, which the folders' `.gitignore` files ignore |

### Checks

- **Commit counts** match: Recorder 81 → 81, Playback 333 → 333 (main 321 + 12 on the kept branches), spec 104 → 104.
  Monorepo main has 510 = 81 + 321 + 104 + root + 3 merges, then the engine squash, its merge and the rewire commit.
- **Trees match exactly**: before the rewire commit, `HEAD:recorder`, `HEAD:playback` and `HEAD:spec` equal the source
  mains' trees, and each `playback/claude/*` branch's `playback/` equals the source branch's tree. `HEAD:engine`
  equals the fork commit's tree (`4f5a885…`).
- **`git log --follow`** reaches the first commit for `recorder/README.md` (2026-11-14), `recorder/src/SpgnWriter/TapeRecords.cs`,
  `playback/src/CairnPlayback/SimSeek.cs`, `playback/tests/CairnPlayback.Tests/TestTapes.cs` and `spec/spec/core.md`,
  with the same commits as the source (the sources have since gained one commit each, the Linux session's E20 work).
- **T0** from the monorepo, against `sts2-envs\builds`: all OK, from the main checkout and from a worktree; details in
  "T0 results" at the end of this file.

## Decisions for the user before Phase B

1. **Name and visibility.** Proposed: `jacobmetrick/cairn`. The brief says the old repositories are public, but on
   GitHub only `spgn-spec` (and the `spire-mentor` fork) are public; **`cairn-recorder` and `cairn-playback` are
   private.** A public monorepo publishes Recorder's and Playback's whole history. Choose public (as the brief says)
   or private (as two of three are today). The history was checked for private data (above); the docs mention local
   paths such as `C:\Users\jacob\Development`, as they do today.
   **Decided 2026-12-07: public**, as `jacobmetrick/cairn` (B2 uses `--public`).
2. **Licence for `recorder/` and `playback/`.** They have no licence file today and none was added. A public repository
   without one is "all rights reserved"; say if you want one.
   **Decided 2026-12-07: MIT** for both, with a root `LICENSE` listing every folder's licence; both packages ship it.
3. **Playback's diverged main.** GitHub's `cairn-playback` main is at `5187a89` (0.9.92, combat loader card hook), which
   local main does not contain; local main has 12 commits GitHub lacks, three of them the same changes as GitHub's
   other three. `5187a89` is on `playback/claude/hunt-daily-note` and `playback/claude/busy-bhabha-559319`, so it is
   not lost. Merge it into main before or after cutover.
4. **Unmerged Playback branches** (imported as `playback/claude/<name>`; decide merge, keep or drop):

   | Branch | Ahead | Last | Worktree | Note |
   |---|---|---|---|---|
   | `busy-bhabha-559319` | 5 | 12-07 | `hopeful-elbakyan-6c40b4` | WIP: Back over event options; on top of GitHub's `5187a89` |
   | `charming-agnesi-958998` | 2 | 12-07 | none | the two GitHub-main commits that local main has as other commits |
   | `e13-restore-prototype` | 1 | 12-03 | `e13-restore-proto` | "THROWAWAY … not for main" |
   | `hunt-daily-note` | 4 | 12-07 | `determined-tu-085d36` | GitHub's main `5187a89` |
   | `loader-swipe` | 5 | 12-07 | `loader-swipe` | moves the engine to fork commit `8b6ab750` (fork `cairn/modifiers`), see 5 |
   | `replay-mode-spike` | 1 | 12-05 | none | spike, off by default (also on GitHub) |
   | `sweep-trials` | 1 | 12-07 | none | sweeps `-Trials` |
   | `unseen-encounters` | 2 | 12-07 | `unseen-encounters` | header row key 105 for the simulator; pairs with fork `cairn/unseen-encounters` |

   Every other branch of the three repositories (Recorder 29, Playback 68, spec 37) is merged into its main, so its
   commits are in the monorepo's main; they were not imported as branches. 87 worktrees exist across the three; none
   had uncommitted changes to tracked files, and every detached one is at a commit some branch holds.
5. **Fork branches with commits not in the squashed engine** (`8ea2672`). Not squashed in. In the fork's local clone
   (`mentor-accuracy\.cache\spire-mentor`), by patch (`git cherry`):

   | Branch | On GitHub? | New commits | What |
   |---|---|---|---|
   | `cairn/modifiers` (GitHub tip `8b6ab750`) | yes | 1 | room saves write Pael's Wing and Sea Glass props; Playback `loader-swipe` pins it |
   | `cairn/modifiers` (local tip `37f7b674`) | **no**, diverged from GitHub | 5 | first-run refusal, golden skips, modded-modifier refactor, locked epochs, golden reconverted |
   | `cairn/first-run` | no | 3 | the first three of those |
   | `cairn/locked-epochs` | no | 5 | same five as local `cairn/modifiers` |
   | `cairn/epoch-content` | no | 6 | those five + model room-content locked epochs instead of refusing |
   | `cairn/unseen-encounters` | no | 6 | those five + unseen encounters (key 105) pick bosses in discovery order |
   | `cairn/first-run-rules` | no | 7 | `unseen-encounters` + the first-run (tutorial) rules |
   | `cairn/static-crt` | yes | 0 by patch | its one commit is already in `8ea2672` (rebased) |
   | `fix/dual-wield-choice` | yes | 2 | let the player pick Dual Wield's card (upstream-style fix) |
   | `claude/parity-benchmark-fixes-i78j0a`, `docs/ironclad-e2e-ppo-plan`, `feat/workbench-import-live-state`, `fix/mod-game-discovery-baselib` | yes | 172 / 82 / 29 / 27 | older non-Cairn work (October–November) |

   The six unpushed `cairn/*` branches form one stack (`first-run` ⊂ `locked-epochs` ⊂ `epoch-content`, `unseen-encounters`
   ⊂ `first-run-rules`) that sessions are working on now (worktrees under `mentor-accuracy\.cache\spire-mentor-*`).
   Suggested: finish that stack in the fork, then one `git subtree pull` from the fork (it descends from `8ea2672`);
   after the cutover, new engine work happens in `engine/` here.
6. **mentor-accuracy and the engine**: option A or B below.

## Phase B

Preconditions: the user said go in the Phase A session; a quiet period, no session with unmerged work in the three
repositories (`list_sessions` and the worktree list); the session "Linux builds: assembly hash and test data folder"
has merged into the three mains.

### B1. Re-sync from the final mains (local, no outside effect)

`git filter-repo` is deterministic, so re-filtering the updated repositories reproduces every commit already here
with the same hash and adds the new ones (checked in Phase A: a re-filter of the updated `cairn-recorder` has the
imported Recorder main `521f367` as an ancestor of its new main). For each repository:

1. `git clone --mirror <local repo> <scratch>\<folder>.git`, delete its `refs/remotes/*`, then
   `git filter-repo --force --to-subdirectory-filter <folder> --tag-rename ':<folder>-'` (as in Phase A).
2. Check: the second parent of this repository's "Merge <repo> history into <folder>/" commit is an ancestor of the
   scratch `main` (`git merge-base --is-ancestor`).
3. Here: `git fetch <scratch>\<folder>.git main:refs/resync/<folder>` and `git merge refs/resync/<folder>`
   ("Sync <folder>/ from <repo> main <sha>"). Resolve any conflict with the rewire commit (likely
   `playback/CLAUDE.md`, `spec/tools/check-vectors.ps1`, the test path lookups), and import each branch still
   unmerged there as `<folder>/<branch>` (`git fetch <scratch>\<folder>.git <branch>:<folder>/<branch>`); delete
   imported branches that were merged meanwhile.
4. If `native/cairn-sim.lock` moved in Playback, `git subtree pull` the engine to that fork commit and update
   `commit=` and `tree=` (`docs/ENGINE-SUBTREE.md`).
5. Re-run the checks (counts, trees, T0 with `tools\check-touched.ps1 -All` minus the engine, plus `cargo nextest -p cairn-sim`).

### B2. Create and push the GitHub repository (outward: confirm first)

```
gh repo create jacobmetrick/cairn --public --description "Cairn: record and replay Slay the Spire 2 runs (Recorder, Playback, the SPGN format, the engine)" --disable-wiki
git remote add origin https://github.com/jacobmetrick/cairn.git
git push -u origin main
git push origin 'refs/heads/playback/*:refs/heads/playback/*'     # the unmerged branches the user keeps
git push origin --tags                                            # none today
```

Then on GitHub: default branch `main`; Actions on (the engine workflows are path-filtered and run only on `engine/`
changes); no self-hosted runner workflows (CI comes later). Branch protection, if wanted, after the first green run.

### B3. Local checkouts and sessions

- The monorepo's main checkout stays at `C:\Users\jacob\Development\cairn`; `git config core.hooksPath .githooks` there.
- **Freeze**: no new work in the old checkouts once B2 is pushed. Tell running sessions (they work in old worktrees)
  to finish and merge first, or to move:
  - a branch already imported: `git -C cairn worktree add .claude\worktrees\<name> <folder>/<branch>`;
  - a branch with commits made after the import: in the old repo
    `git format-patch main..<branch> -o <dir>`, then in a monorepo worktree `git am --directory=<folder> <dir>\*.patch`.
- Copy the user's test data, never move it: `cairn-playback\tapes` → `cairn\playback\tapes`, `cairn-recorder\tapes`
  → `cairn\recorder\tapes` (done in Phase A for the T0 runs; refresh before cutover).
- Engine libraries: `playback\tools\build-cairn-sim.ps1` in the monorepo (Rust), or copy `native\win-x64\` from an old
  Playback checkout whose `commit.txt` equals the lock's commit.
- After a week without use: `git worktree remove` the old worktrees, then rename the old checkouts to
  `cairn-recorder.old` and so on (kept until the user deletes them).

### B4. sts2-envs (only these edits)

| File | Today | After |
|---|---|---|
| `tools\Test.ps1` (`$Repos`, ~line 375) | `playback`, `recorder`, `spec` dirs `cairn-playback`, `cairn-recorder`, `spgn-spec`; `engine` = `mentor-accuracy\.cache\spire-mentor\sts2-rs` | one entry `cairn = @{ dir = Join-Path $Dev 'cairn'; script = 'tools\check-touched.ps1' }` (it picks the folders and engine crates itself); keep `engine` only while mentor-accuracy keeps its own engine (option A) |
| `tools\Test.ps1` `Test-Changed` | `git status` / `@{u}..HEAD` per repo | unchanged for the one `cairn` entry |
| `tools\Test.ps1` ~433 | `cairn-playback\tools\spgn-info\bin\…` | `cairn\playback\tools\spgn-info\bin\…` |
| `tools\Test.ps1` ~597–598, `tools\Smoke-Check.ps1` 43–44, 92–176 | two pinned build worktrees, `cairn-playback\.claude\worktrees\smoke` and `cairn-recorder\.claude\worktrees\smoke`, and `-PlaybackRef` / `-RecorderRef` | one, `cairn\.claude\worktrees\smoke`; `$pbWt = <wt>\playback`, `$rcWt = <wt>\recorder`; one `-Ref` (keep both parameters as aliases of it). `Get-EngineDll`: dot-source `playback\tools\engine-id.ps1`; reuse a `native\win-x64` whose `commit.txt` equals `Get-EngineId`, else run `playback\tools\build-cairn-sim.ps1` when the id is `engine-tree-…`, else `fetch-cairn-sim.ps1` as today |
| `sts2env.ps1` 114, 692 | `$RecorderRepo = …\cairn-recorder`; sweep default `…\cairn-playback` | `…\cairn\recorder`; `…\cairn\playback` |
| `sts2env.ps1`, `Test.ps1`, `rerecord-rules.json` comments | repository names | folder names |
| `TESTING.md` T0 table and A-rows | three repos, three hooks | one row for the monorepo (`tools\check-touched.ps1`, root hook), the per-folder commands under it, engine row pointing at `engine/` |
| `mod-builds\` | build outputs | unchanged (only where they are built from changes) |

`playback\tools\sweeps\Invoke-Sweep.ps1` finds `sts2-envs` beside the main checkout; that still holds, no change.

### B5. mentor-accuracy (only these edits)

- `tape-convert\tape-convert.csproj`: `PlaybackRoot` default `$(DevRoot)cairn-playback/` → `$(DevRoot)cairn/playback/`.
- `setup-worktree.ps1`: its comment on `DevRoot` (the converter still finds Playback from `DevRoot`).
- The engine, choose one:
  - **A (minimal, suggested for the cutover):** keep `.cache\spire-mentor` as the fork clone. Cairn engine changes are
    made in the monorepo's `engine/` and reach the fork with `git subtree split` (`docs/ENGINE-SUBTREE.md`) when
    mentor-accuracy needs them. Risk: two places to edit the same crate; agree that Cairn's crate changes go in the
    monorepo first.
  - **B (later):** `.cache\spire-mentor` becomes a directory junction to a monorepo worktree's `engine\` (the main
    checkout's to `cairn\engine`; `setup-worktree.ps1` makes a monorepo worktree per mentor-accuracy worktree and links
    its `engine\`). `pyproject.toml`'s `.cache/spire-mentor/sts2-rs/crates/sts2-py` path is unchanged. One home for
    engine work.

### B6. Archive the old repositories (outward: confirm each)

For each of `cairn-recorder`, `cairn-playback`, `spgn-spec`:

1. Issues and pull requests: none open or closed in any of the three (checked 2026-12-07), so nothing to transfer.
   If some appear: `gh issue transfer <n> jacobmetrick/cairn -R jacobmetrick/<old>` (same owner, so it works);
   open pull requests are re-opened from the monorepo branch.
2. A last commit on the old main replacing the README's top with a pointer, pushed:
   `> Moved to https://github.com/jacobmetrick/cairn/tree/main/<folder> on 2026-12-.., with its full history. This repository is archived and read-only.`
3. Repository description: "Moved to jacobmetrick/cairn (<folder>/)". Then `gh repo archive jacobmetrick/<old> --yes`.
   An archived repository keeps its URL, code, releases and history, so old links keep working.

Not archived: the `spire-mentor` fork (the engine's upstream-facing home, `docs/ENGINE-SUBTREE.md`).

### B7. Workshop pages and other links

- The mods' manifests (`content\*\*.json`) and READMEs contain no Workshop or GitHub links today (checked). The Steam
  Workshop item descriptions, edited on Steam by the user, should link to `https://github.com/jacobmetrick/cairn/tree/main/recorder`
  and `…/playback` on the next update. Publishing stays a manual, explicit step (each folder's `AGENTS.md`).
- `spec/LICENSE` names "SPGN specification, https://github.com/jacobmetrick/spgn-spec" as the attribution; keep it (the
  archived repository still resolves) or change it to the monorepo's `spec/` with the spec website.

### B8. Optional, later: `spgn-spec` as a read-only mirror

Instead of archiving `spgn-spec` in B6, keep it as a mirror of `spec/` updated on spec releases:

- Tag spec releases here as `spec-v<version>`.
- A workflow on `push: tags: ['spec-v*']` runs `git subtree split --prefix spec -b spec-mirror` and pushes it to
  `jacobmetrick/spgn-spec` `main` (and the tag without the prefix), with a fine-grained token or deploy key for that one
  repository as a secret. A GitHub-hosted runner is enough (no game needed).
- In `spgn-spec`: README pointer ("mirror of jacobmetrick/cairn spec/; propose changes there"), issues and pull
  requests off. Whether the split continues the old history without a force-push depends on it reproducing the old
  commit hashes; `filter-repo` also rewrote commit IDs quoted in messages, so some may differ. Test the split against
  the old `main` before turning it on; if it does not fast-forward, the first mirror push is a force-push (or goes to
  a new branch).

The spec walkthrough website (later) can be the monorepo's GitHub Pages; the engine's own Pages workflow is not
carried over (removed 2026-12-07 with the engine's non-Rust CI jobs).

## T0 results (Phase A, 2026-12-07)

All against `sts2-envs\builds` (v0.111.0, v0.113.1, v0.114.0), nothing installed. Run from the main checkout and again
from a worktree (`.claude\worktrees\t0-check`, since removed), with identical results:

| Check | Result |
|---|---|
| `recorder\tools\check-all-targets.ps1` | OK: v0111 184 passed, 1 skipped; v0113 on v0.113.1 and v0.114.0 185 passed |
| `playback\tools\check-all-targets.ps1` | OK: v0111 291 passed, 20 skipped; v0113 292/19; v0114 296/19. Before the user's tapes were copied in: 217 passed, 86–88 skipped, which shows the tape lookup (also from the worktree) finds `playback\tapes` |
| `spec\tools\check-vectors.ps1` | OK: 9 vectors regenerated, no diff; Playback's reader from `..\playback`: 2 passed |
| `playback\tools\build-cairn-sim.ps1` | built `cairn_sim.dll` from `engine\` (1 min 54 s cold); `commit.txt` = `8ea2672…` because `engine\`'s tree equals the lock's `tree=`; lock unchanged |
| `cargo nextest run -p cairn-sim` + `cargo test --doc -p cairn-sim` | 62 passed; no doc tests |
| `playback\build.ps1 -GamePath <builds\v0.114.0>` (no install) | packaged with `cairn_sim.dll (8ea2672…)`, no engine mismatch warning; Linux and macOS libraries absent, as before |
| `tools\check-touched.ps1 -List` | picks recorder, playback, spec and `cairn-sim` with no `origin/main`; a push to a branch other than main passes the hook untouched |

## Phase B log

**B1 re-sync, 2026-12-07 ~17:25 (local only).** Before it: all three local mains equal GitHub's (Recorder `abb992a`,
Playback `15eaebe`, spec `0b861ba`); no worktree had uncommitted or untracked files; the sessions with unmerged work
pushed it (Playback `busy-bhabha-559319`, `loader-swipe` `845ab84`, `unseen-encounters`; fork `cairn/first-run`,
`locked-epochs`, `epoch-content`, `first-run-rules`, `unseen-encounters`, `modifiers` `5b8f109b`). Not on GitHub, by
choice: Playback `sweep-trials` (superseded; its session was not allowed to push) and `e13-restore-prototype`
(throwaway); both are imported here.

- Re-filtered each repository; each imported main is an ancestor of its re-filtered main (same hashes).
- Merged: "Sync recorder/ …" (1 commit, E20), "Sync playback/ …" (6, including GitHub's former `5187a89`), "Sync spec/ …" (1).
  No conflicts.
- Commit counts match: Recorder 82, Playback 336 (main + the 6 kept branches), spec 105. Monorepo main: 528 commits.
- The only differences between each folder and its source main are this repository's own edits (rewire and licences).
- Imported branches now: `playback/claude/` `busy-bhabha-559319`, `e13-restore-prototype`, `loader-swipe`,
  `replay-mode-spike`, `sweep-trials`, `unseen-encounters`; each tree equals the source branch. `charming-agnesi-958998`
  and `hunt-daily-note` were merged in the source meanwhile and dropped.
- Engine unchanged: Playback main still pins `8ea2672`, so `engine/` needs no pull. `loader-swipe` pins `5b8f109b`
  (fork `cairn/modifiers`, a descendant of `8ea2672`): merging it here needs a `git subtree pull` from the fork with it.
- T0 after the re-sync: Recorder OK (190/191 passed, 1/0 skipped), Playback OK (302–307 passed, 19–20 skipped),
  spec OK (10 vectors, Playback's reader 2 passed).

**B2 create and push, 2026-12-07 (approved by the user: public; main and all 6 branches).**
`gh repo create jacobmetrick/cairn --public --disable-wiki`; pushed `main` (`c96123b`; the pre-push hook ran every
T0 and `cairn-sim`'s nextest, all OK, 62 s) and the 6 `playback/claude/*` branches. Default branch `main`. No tags exist.
No workflow ran on the first push.

**B4 and B5, 2026-12-07: on branches, not merged.** sts2-envs `claude/monorepo-paths` (`ec241e6`) and mentor-accuracy
`claude/monorepo-paths` (`6b7bca8`), each in a worktree under its `.claude\worktrees\monorepo-paths`. Checked:
`Test.ps1 fast -Path <monorepo>` runs each folder's T0 (all ok) and finds changes per folder (a file in one engine crate
ran only `engine`, for `cairn-sim`); Smoke-Check's new functions made `cairn\.claude\worktrees\smoke-playback` and
reused the engine build; tape-convert builds against `cairn\playback`. Not run: a full Smoke-Check (game launches,
about 30 min). Side fix in `Test.ps1`: the engine T0 never found a touched crate (root-relative paths vs `^crates/`).
Merging both branches is the switch-over: after it, sts2-envs builds and tests from `cairn\`, not the old checkouts.

**Sync, 2026-12-07 evening: Playback 0.9.96 and engine `8e745feb`.** `claude/loader-swipe` was merged in the old repo
(GitHub main `fe119ea`; the local main checkout was left alone, and the import took GitHub's main as a fast-forward of
it). Merged "Sync playback/ … fe119ea" (5 commits; the lock conflict resolved to the new pin in this repo's format),
then `git subtree pull --prefix engine <fork> cairn/modifiers --squash` to `8e745feb` (descends from `8ea2672`;
`HEAD:engine` equals its tree `05d8df2…`, now the lock's `tree=`). Checks: Playback T0 OK (302–307 passed), spec OK,
nextest for `cairn-sim` and `sts2-content` 4677 passed, `build-cairn-sim.ps1` builds `cairn_sim.dll` named `8e745feb`.
`playback/claude/loader-swipe` is gone from the local import (merged); its copy on GitHub here is stale.

## For the later CI and solomon work: the regression tapes (noted 2026-12-07)

- **Where they are:** `sts2-envs\regression\tapes\<set>\` on the user's Windows machine only. `.gitignore` excludes
  them (line 8), and most were copied from local env folders and `smoke-tapes\` (also ignored). Tracked:
  `regression\manifest.json` (175 entries at sts2-envs `2e2d9d4`; its `file` paths are relative to the tape folder),
  `regression\mod-configs\`, baselines and results, and the played originals in `played-tapes\`.
- **Consequence:** a fresh clone, a worktree on another machine, solomon or GitHub CI has the manifest but no tapes,
  so `Test.ps1` cannot replay there. Before game-needing checks run on solomon, give the runners a tape store,
  mounted read-only like the game archive (copy `regression\tapes\` as it is), and point `Test.ps1`'s `$TapeDir`
  at it.
- **Privacy:** tapes are the user's play data (Steam IDs among them). Keep them out of this public repository and
  out of GitHub Actions artifacts and logs; game-needing checks belong on the private repo's self-hosted runners.
- **Backup (done 2026-12-07):** solomon, `/mnt/array/data/Games/Slay the Spire 2/cairn-tapes/regression/`,
  jacob-only (`drwx------`): 327 files, 721 MB, an exact copy of `sts2-envs\regression\tapes\` (SHA-256 checksums
  match file by file). It is the read-only tape store the later runners mount, with `Test.ps1`'s `$TapeDir` pointed
  at it. It is not kept in sync automatically: new tapes need copying, or a sync step.
- **B4 merge:** rebase sts2-envs `claude/monorepo-paths` onto `origin/master` first and keep the manifest as it is
  there (B4 does not touch it).

**Fork sync, 2026-12-08 (user: "one combined sync").** Merged the no-Python engine work (`claude/cairn-sim-no-python`:
`cairn-sim why-not`, `check`, `run-all --spgn`) into main, after the engine-ci fixes and narrowing. Checks on the
result: fmt and clippy clean, nextest 8930 passed (cairn-sim and its six engine crates), `cairn_sim` builds. Then
`git subtree split --prefix engine` -> `0bc71e1a` (3 commits on `8e745feb`, tree equal to `HEAD:engine`), pushed to
the fork's `cairn/modifiers` as a fast-forward (`8e745feb..0bc71e1a`, no force). The lock now pins `0bc71e1a` with its
tree, so `engine-id.ps1` names the engine by that fork commit again and the fork's CI libraries match it.

**B4 and B5 merged: the switch-over, 2026-12-08 (user: "yes, both").**
- sts2-envs: `claude/monorepo-paths` rebased onto master (`01318b3`), the no-Python commit cherry-picked on top
  (`0d383b4`; the only conflict was the step-3 comment in `tools\Smoke-Check.ps1`), master fast-forwarded and pushed
  (`2e2d9d4..0d383b4`, private repo; it also carried another session's `cc7f043`). sts2-envs now builds and tests
  from `cairn\`, and its simulator steps call mentor-accuracy's `sim-check.ps1` / `tape-run-all.ps1` (no Python).
- mentor-accuracy (local only, no remote): `claude/monorepo-paths` rebased onto main after the no-Python merge and
  fast-forwarded (`834c2af`); `.cache\tape-convert` rebuilt from `cairn\playback`.
- Checked: `sts2env.ps1 sim reg-cairn114` (20 to the end, 15 skipped, as before) and `Test.ps1 fast` finding `cairn\`
  on its own. Not run: a full `Smoke-Check` / `Test.ps1 full`.
- Left: B3 (move or finish the sessions still in the old checkouts, freeze them) and B6 (README pointers, archive the
  three old repositories).

**mentor-accuracy split up, 2026-12-08 (the user, through the coordinator session).**
- Into this repository, with history (21 commits): `tape-convert/` (builds Playback's reader from `../playback`;
  `tools\check-touched.ps1` builds it when `tape-convert/` or `playback/` changes) and `docs/engine/` (RESEARCH.md,
  RUST-DRIVER.md, EMBEDDING.md).
- Into sts2-envs `sim\`, with history: `common.ps1`, `sim-check.ps1`, `tape-run-all.ps1`, `tape-results.json/.md`,
  `triage.json`, `sweep-results.md`. They build tape-convert and `cairn-sim` from this repository; the tape corpus
  moved on 2026-12-08 from `mentor-accuracy\work\tapes` to `<Development>\cairn-tapes`, outside every repository (939 MB,
  1,654 files). `CAIRN_TAPES` is set to it as a user variable, and `sim\common.ps1` falls back to it.
- The engine patches in mentor-accuracy are all covered by `engine/`: hand-enchantment and crystal-sphere-clicks are
  in; save-parts only exposed `cairn-sim`'s `debug_save_parts` to Python; dual-wield-choice is superseded by
  upstream's own Dual Wield pick (GH #1609, with tests).
- Checked: the golden test with `CAIRN_TAPES` on the real tapes (69/69, `run_all_matches_golden` included),
  `sim-check` on reg-cairn114 (same verdicts), `tape-run-all` on a work copy.

**B6 done, 2026-12-08 (user: "after this finishes, run B6 as well").** README pointers pushed to each old repository's
main as a fast-forward (cairn-recorder `48af0df`, cairn-playback `c938ae2`, spgn-spec `b7a3b02`), descriptions set to
"Moved to jacobmetrick/cairn (<folder>/) …", then `gh repo archive` on all three: archived, read-only, URLs and
history kept. No issues or pull requests existed to move. The local checkouts stay frozen (B3); rename or delete them
when nothing needs them.

**mentor-accuracy retired, 2026-12-08 (user: "Yes, all three").** The tape corpus moved first to
`<Development>\cairn-tapes` (`CAIRN_TAPES`; sim-check on reg-cairn114 20 end / 15 skipped, golden test 69/69). The fork
clone `.cache\spire-mentor` and its 29 worktrees (5 `.cache\spire-mentor-*`, 5 under cairn-playback `.scratch`, the
rest in mentor-accuracy's own worktrees) were deleted after checking that nothing was uncommitted, every branch was on
the fork and there were no stashes. mentor-accuracy `a8d644c` adds a README pointer and drops the engine patches and
`setup-worktree.ps1`; it is local only, so archiving means freezing: `core.hooksPath` points at `.git\frozen-hooks`
(all 20 worktrees refuse commits; undo in `.git\frozen-hooks\restore.txt`). `work\`, `discussion-draft.md`, the built
`.cache\tape-convert*` and the uncommitted `tape-results.*` changes from 12-07 were left as they are.

**main ruleset, 2026-12-08 (user: "Post it without linear history").** Ruleset `main: no force push, no deletion`
(id 29017541, active, targets the default branch) blocks force pushes (`non_fast_forward`) and deleting `main`. No
linear-history rule (the engine `git subtree pull --squash` makes a merge commit) and no required status check
(`engine-ci` is filtered to `engine/**`). The repository admin role has `always` bypass, so the owner's own pushes,
including force pushes, are not blocked. Change it in Settings → Rules → Rulesets, or with
`gh api repos/jacobmetrick/cairn/rulesets/29017541` (`-X PUT` to edit, `-X DELETE` to remove).

**Fork sync, 2026-12-08 (mod state skip).** `claude/sim-mod-state-skip`: cairn-sim no longer refuses a tape for mod
state (kind 14) when its build inventory has no mod affecting gameplay (spgn-spec `design/mod-declared-data.md` 7.1).
`git subtree split --prefix engine` -> `9f5a33ac` (1 commit on `0bc71e1a`, tree equal to `HEAD:engine`), pushed to the
fork's `cairn/modifiers` as a fast-forward (`0bc71e1a..9f5a33ac`). The lock now pins `9f5a33ac` with its tree.

## Status: migration complete (2026-12-08)

B1 to B6 are done, mentor-accuracy is retired, and the solomon CI runs from this repository (sts2-envs
`ci/solomon/README.md`). What is left is the user's to do, or optional:

- **B3, last step (after about 2026-12-15, a week without use):** remove the old checkouts and their worktrees, or rename
  them to `*.old`: `cairn-recorder`, `cairn-playback`, `spgn-spec`, `spgn-spec-wt-*`, `cairn-playback-wt` and the
  frozen `mentor-accuracy`. Check first that none has uncommitted work; mentor-accuracy's `work\`,
  `discussion-draft.md` and its uncommitted `tape-results.*` were left there on purpose.
- **B7:** point the Workshop descriptions at `recorder/` and `playback/` here at the next update (the user, on Steam).
  `spec/LICENSE` still attributes to `github.com/jacobmetrick/spgn-spec`; that archived URL still resolves.
- **B8:** optional, not started.
