# Cairn (old world: SPGN)

> **Frozen, superseded (2026-12-10).** This repository was `jacobmetrick/cairn` and is now `jacobmetrick/cairn-old-spgn`.
> The Cairn mods are being rebuilt on a new tape format, `.cairn`, in the new
> [jacobmetrick/cairn](https://github.com/jacobmetrick/cairn) (design: [`spec/design/next-format.md`](spec/design/next-format.md)).
> The mods here stay as they are, to replay `.spgn` tapes and to re-record old scenarios into the new format.

Recording and replaying Slay the Spire 2 runs: two game mods, the file format they share, and the engine that
fast-forwards a replay.

| Folder | What | Was |
|---|---|---|
| [`recorder/`](recorder/README.md) | **Cairn Recorder**, the mod that writes `.spgn` tapes | [jacobmetrick/cairn-recorder](https://github.com/jacobmetrick/cairn-recorder) |
| [`playback/`](playback/README.md) | **Cairn Playback**, the mod that replays them, steps back and seeks | [jacobmetrick/cairn-playback](https://github.com/jacobmetrick/cairn-playback) |
| [`spec/`](spec/README.md) | **SPGN**, the tape format: specification, schemas, golden vectors, `spgn-dump` | [jacobmetrick/spgn-spec](https://github.com/jacobmetrick/spgn-spec) |
| [`engine/`](docs/ENGINE-SUBTREE.md) | **Spire Mentor**'s engine; Playback builds its `cairn-sim` crate as `cairn_sim` for seek by simulation | squashed subtree of [jacobmetrick/spire-mentor](https://github.com/jacobmetrick/spire-mentor) (upstream [tfriedel/spire-mentor](https://github.com/tfriedel/spire-mentor)) |
| [`tape-convert/`](tape-convert/tape-convert.csproj) | converts `.spgn` tapes to the JSONL rows `cairn-sim` replays (and lists tape headers); compiles Playback's reader from `playback/`. Used by sts2-envs' simulator checks; notes on the engine and its tape driver are in [`docs/engine/`](docs/engine/RUST-DRIVER.md) | the local mentor-accuracy repository (history kept) |

The three Cairn repositories were merged here on 2026-12-07 with their full history: each one's commits are under its
folder (`git log --follow recorder/README.md` reaches back to the first commit). They changed together (a spec
extension needs the writer and the reader), so they now land in one commit. The engine keeps its history in the fork;
`docs/ENGINE-SUBTREE.md` says how to sync it and send changes upstream.

## Building and packaging

Each mod is still built and packaged for the Steam Workshop from its own folder, as before:

```
powershell -ExecutionPolicy Bypass -File recorder\build.ps1
powershell -ExecutionPolicy Bypass -File playback\build.ps1
```

Each writes its package to `<folder>\content\` and a zip to `<folder>\artifacts\`; see each folder's README for the
game targets. `playback\tools\build-cairn-sim.ps1` builds the engine library from `engine\` first (needs Rust).

## Checks

`tools\check-touched.ps1` runs the fast check (T0) of each folder a branch changes: `recorder\tools\check-all-targets.ps1`,
`playback\tools\check-all-targets.ps1`, `spec\tools\check-vectors.ps1`, and `cargo nextest` for touched engine crates.
`git config core.hooksPath .githooks` makes it run before every push to main. The checks compile against copies of the
game in `sts2-envs\builds` beside this checkout (or `STS2_BUILDS`), never the Steam install.

On GitHub, `engine-ci.yml` and `engine-cairn-sim-native.yml` run the game-free engine checks. Checks that need the game
run on a self-hosted runner on solomon, attached to the private sts2-envs repository: each push to main that touches a
mod, the spec or the engine asks it (`solomon-dispatch.yml`) to build, `dotnet test` and replay the premerge tapes on the
native Linux game, and it runs the full regression nightly. See `ci/solomon/README.md` in sts2-envs.

## Licences

By folder; [`LICENSE`](LICENSE) at the root lists them. `recorder/` and `playback/` are MIT (added 2026-12-07,
covering their whole history), `spec/` keeps its licences (CC BY 4.0 for the text, CC0 for schemas and vectors, MIT
for tools), and `engine/` keeps Spire Mentor's MIT licence and `NOTICE`. Each mod's Workshop package carries its
`LICENSE`; Playback's also carries Spire Mentor's.

Contributions are accepted under the licence of the folder they change.
