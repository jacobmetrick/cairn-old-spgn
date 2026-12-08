# engine/: the Spire Mentor engine as a squashed subtree

`engine/` is a copy of the Spire Mentor fork, [jacobmetrick/spire-mentor](https://github.com/jacobmetrick/spire-mentor),
added with `git subtree add --squash`. Upstream is [tfriedel/spire-mentor](https://github.com/tfriedel/spire-mentor);
its maintainer reimplements changes rather than merging pull requests, so the fork carries Cairn's own engine work
(the `cairn-sim` crate and the fixes it needs) on `cairn/*` branches.

| | |
|---|---|
| Added | 2026-12-07, fork commit `8ea26722865881da02ee63c2d949999896599165` (the commit `playback/native/cairn-sim.lock` pinned; branch `cairn/hunt-load`) |
| Squash commit | `Squashed 'engine/' content from commit 8ea2672`, with the trailers `git-subtree-dir: engine` and `git-subtree-split: 8ea2672…`, which `git subtree` reads to find the last sync |
| History | not in this repository: one squashed commit per sync. The fork keeps the engine's history |
| Licence | `engine/LICENSE` (MIT) and `engine/NOTICE`, unchanged |

Keep `engine/` a plain copy of the fork: put Cairn notes about it here or in `playback/`, not in new files under
`engine/` (they would travel upstream with every split, and they change `engine/`'s tree, see below). The fork's
`.github/workflows` stay in `engine/.github/` unchanged; GitHub runs only the root copies in `.github/workflows/engine-*.yml`.
### What CI checks (narrowed 2026-12-07)

Cairn uses one crate of the engine, `cairn-sim` (Playback ships it as `cairn_sim`), and the engine crates it depends
on. `engine-ci.yml` checks only those: `cargo fmt --check`, `cargo clippy --all-targets -D warnings` and
`cargo nextest run` on `cairn-sim`, `sts2-core`, `sts2-content`, `sts2-wire`, `sts2-mcts`, `sts2-vocab` and
`sts2-srchash` (from `cargo tree -p cairn-sim -e normal,build,dev`, path crates only; update the workflow's `CRATES`
when that changes). It runs on pushes to main and pull requests that change `engine/**`. `engine-cairn-sim-native.yml`
is unchanged: it builds and load-checks `cairn_sim` on Windows, Linux and macOS.

Not checked: the fork's Python (`sts2-pycli`, and the `sts2-py` crate), the web app, the wasm workbench, `sts2-wiki`,
the CLI and training crates, and its Windows and Pages jobs. They come along in the subtree, but nothing in Cairn uses
them, and fixing upstream code there would only make subtree pulls conflict. The fixes made to pass the check
(formatting, and clippy fixes in `cairn-sim`, `sts2-content`, `sts2-core`, `sts2-wire`) are all inside the checked
crates. Send them to the fork (`git subtree split`, below) so the next pull from the fork doesn't conflict with them.

## How Playback uses it

`playback/tools/build-cairn-sim.ps1` builds `engine/sts2-rs` (crate `cairn-sim`, profile `pyext`) into
`playback/native/<rid>/`. `playback/native/cairn-sim.lock` holds the fork commit of the last sync (`commit=`) and that
commit's tree (`tree=`). `playback/tools/engine-id.ps1` names the engine: while `git rev-parse HEAD:engine` equals
`tree=` (and nothing under `engine/sts2-rs` is uncommitted), it is the fork commit, so the fork's CI libraries
(`playback/tools/fetch-cairn-sim.ps1`) and a local build are interchangeable. After any change to `engine/` it is
`engine-tree-<12 hex>`, and only a local build (or, later, CI artifacts fetched by tree) matches. `build.ps1` warns
(with `-RequireSim`: fails) when a library in `native/` is not from the checkout's engine.

## Engine work

Edit `engine/` in a monorepo branch like any other folder. T0 for it is `cargo nextest run -p <crate>` plus
`cargo test --doc -p <crate>` in `engine/sts2-rs` for the crates touched (`tools/check-touched.ps1` does this). Commits
may touch `engine/` and `playback/` together; that is the point of the monorepo.

## Sync from the fork (a `cairn/*` branch moved on there)

Only when the fork commit **descends from the last synced commit** (check: `git merge-base --is-ancestor 8ea2672 <new>`
in a fork clone):

```
git subtree pull --prefix engine https://github.com/jacobmetrick/spire-mentor <branch> --squash
```

Then set `commit=` and `tree=` in `playback/native/cairn-sim.lock` to the new fork commit and
`git rev-parse <new>^{tree}`, and commit that with the pull.

## Pull upstream (tfriedel/spire-mentor main)

**Do not** run `git subtree pull --prefix engine https://github.com/tfriedel/spire-mentor main --squash` directly while
`engine/` holds fork-only work. A squashed pull is a three-way merge whose base is the last synced fork commit, so every
fork change that upstream main lacks looks like an upstream deletion and is reverted. This was checked on a small
repository (2026-12-07): the plain pull from upstream deleted the fork-only file. It is right only once upstream holds
everything in `engine/`, and then it is a deliberate reset to upstream.

The safe way merges upstream in the fork first, then pulls the result:

```
# 1. Send the monorepo's engine changes since the last sync to the fork (see below).
git subtree split --prefix engine -b engine-split
git push https://github.com/jacobmetrick/spire-mentor engine-split:cairn/monorepo
# 2. In a clone of the fork: merge upstream into that branch, resolve, run its tests, push.
git fetch upstream && git checkout cairn/monorepo && git merge upstream/main
cargo nextest run --workspace     # in sts2-rs
git push origin cairn/monorepo
# 3. Back here: the fork branch now descends from the last sync, so this is the sync above.
git subtree pull --prefix engine https://github.com/jacobmetrick/spire-mentor cairn/monorepo --squash
```

then update the lock as above. The same steps without the merge in step 2 just send monorepo work to the fork.

## Send changes upstream (or to the fork)

```
git subtree split --prefix engine -b engine-split        # the commits that touched engine/, engine/ as the root
git push https://github.com/jacobmetrick/spire-mentor engine-split:cairn/<topic>
```

`split` needs the last synced fork commit as an object in this repository (it is the parent of the first split
commit). After a fresh clone, fetch it first: `git fetch https://github.com/jacobmetrick/spire-mentor <commit>`.
A commit that touched `engine/` and other folders arrives with only its `engine/` part, under the same message. Open the
pull request from the fork's `cairn/<topic>` to tfriedel/spire-mentor, or point the maintainer at the branch.

## Fork branches not in the squashed commit (2026-12-07)

Listed for a decision, not squashed in. See the Phase A report in `CUTOVER.md`.
