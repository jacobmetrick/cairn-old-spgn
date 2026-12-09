# SPGN specification

A specification of the `.spgn` replay tape format for Slay the Spire 2: the format Spirebird's recorder writes, and
the extensions Cairn Recorder adds, written down so that producers can agree on one standard.

**Status: draft.** The core describes Spirebird's format 0.2 as we understand it from tapes and two implementations.
Spirebird has not reviewed it. Cairn's extensions are proposals.

| File | What |
|---|---|
| [`spec/core.md`](spec/core.md) | **Normative.** The baseline: container, CBOR profile, header, record framing, anchors, every record kind, boundaries, state anchors and deck checksum, RNG counters, rules for unknown data, versioning. Each Spirebird fact is labelled **[tape]**, **[decompile]** or **[inferred]**. |
| [`spec/extensions/cairn.md`](spec/extensions/cairn.md) | **Proposed.** Each Cairn Recorder addition: what it is, why we added it that way, and how a reader without it behaves. |
| [`spec/open-questions.md`](spec/open-questions.md) | Open questions for Spirebird: number allocation, skipping rules, versioning, semantics we could not confirm. |
| [`design/`](design/) | **Design notes** for extensions not built yet, e.g. [`mod-declared-data.md`](design/mod-declared-data.md) (mod builds and mod state, proposed E13). |
| [`schema/spgn.cddl`](schema/spgn.cddl) | CDDL (RFC 8610) for the header and every record. |
| [`schema/container.ksy`](schema/container.ksy) | Kaitai Struct description of the binary framing around the CBOR. |
| [`vectors/`](vectors/) | Golden test vectors: small synthetic tapes and their decoded JSON. |
| [`tools/spgn-dump/`](tools/spgn-dump/) | A schema-free reader written from this spec: dumps any tape as JSON, summarises its structure, and regenerates the vectors. |
| [`tools/check-schemas.py`](tools/check-schemas.py) | Checks tapes against both schemas: the `.ksy` interpreted, the CDDL with [cddl-cat](https://crates.io/crates/cddl-cat) through [`tools/spgn-cddl/`](tools/spgn-cddl/). On the vectors it also checks that broken copies of them are rejected. |
| [`tools/check-readers.py`](tools/check-readers.py) | Checks that Cairn Playback's reader (`spgn-info`) and `spgn-dump` read the same tapes the same way. |

## Short answers

- **Encoding.** A 10-byte binary preamble (`SPGN`, version 0.2, u32 LE header length), a CBOR header map, a profile
  byte `V`, a u32 LE body length, a definite-length CBOR array of records, and a trailing CRC-32C. Each record is
  one CBOR map with integer keys: key 0 is the kind, key 1 the anchor.
- **Do records carry a length, so unknown kinds can be skipped?** No. There is no per-record length prefix. Records can
  still be skipped, because each record is exactly one self-delimiting CBOR item: a reader skips an unknown kind by
  parsing past one CBOR item, with no schema. Readers MUST skip unknown kinds and ignore unknown keys and values
  (core section 9).
- **How do two producers' numbers not clash?** Today, by producer: any number the core does not define means what
  the recorder named in header key 6 says it means, and nothing on another producer's tapes (core 9.3). Cairn Playback
  already reads this way. A shared allocation scheme is the first open question for Spirebird.

## Why this schema approach

- **Prose is the source of truth.** Much of what matters is behaviour, not layout: anchors restart at each session,
  checksums share the previous anchor, records after the last room entry before a resume were undone, readers interpret
  numbers by producer. A schema language cannot say these things, so `spec/core.md` uses RFC 2119 wording and the
  schemas are non-normative aids.
- **CDDL for the data, because the data is CBOR.** Everything inside the header and body is plain CBOR maps with integer
  keys, which is exactly what CDDL (RFC 8610, made for CBOR) describes, including optional keys, open maps for
  extensibility (`* int => any`) and choices of record kinds. Kaitai Struct would have to re-implement CBOR to describe
  the same data.
- **Kaitai only for the framing.** The container is a fixed custom binary layout (magic, version bytes, little-endian
  lengths, profile byte, CRC). That is small, but it is binary and not CBOR, so it gets a short `.ksy`.
- **Vectors to pin it down.** The vectors are decoded to JSON by the tool here and were read with Cairn Playback's
  reader, so an implementation can test itself against both the prose and the bytes.

Both schemas are checked by `tools/check-schemas.py` in the spec's fast check (`tools/check-vectors.ps1`), on every
vector and on broken copies of them that must be rejected, and in the full test tier on every regression tape (Cairn,
its former name spgn-recorder, and Spirebird). The `.ksy` is interpreted by the script rather than compiled; the CDDL
is validated with cddl-cat, which follows RFC 8610 where the `cddl` crate did not. That check found the schema's
known keys unchecked: without a cut (`N ^ => type`) a key with a value of the wrong type still matches the map's
`* int => any`, so every known key now has one.

## Where the facts come from

- **Spirebird's recorder** (`spirebird-recorder` 0.8.0 in Spirebird Stats 1.1.0 and 1.3.0, by Jorbs,
  https://spirebird.com). Spirebird publishes no source or specification and has no license. No Spirebird code is in
  this repo. Facts come from tapes (Cairn Recorder's encoder reproduces four of them byte for byte), from notes taken on
  2026-11-14 while reading a decompile of Stats 1.1.0, re-checked on 2026-11-29 against Stats 1.3.0 by decompile diff,
  and from what the values line up with in the game.
- **Cairn Recorder** (formerly SpgnRecorder, repo `spgn-recorder`): the writer source at branch
  `claude/spgn-coop-capture-75c48f`, commit `915dbc8`, and its format notes (`docs/FORMAT.md`).
- **Cairn Playback** (repo `spgn-replay`): the reader in `src/Spgn` at branch `claude/v0114-codex-v9-826ae1`, commit
  `a797050`, and its notes (`docs/FORMAT.md`, `docs/COOP-PLAN.md`).

Game-side names (`ActionExecutor`, `PacketWriter`, `RunRngType` and so on) are from Slay the Spire 2 builds v0.111 to
v0.114.

## Using the tool

```powershell
dotnet run --project tools/spgn-dump -- dump path\to\tape.spgn --max-bytes 32
```

```powershell
dotnet run --project tools/spgn-dump -- summary path\to\tape.spgn
```

```powershell
dotnet run --project tools/spgn-dump -- vectors vectors
```

`summary` prints only structure (kinds, key sets, key order, anchor behaviour), not values. `dump` prints everything,
including player net IDs, which can be account IDs on online co-op tapes: don't publish a dump of a real tape without
replacing them.

## License

- Spec and documentation: [CC BY 4.0](LICENSES/CC-BY-4.0.txt). Copy, adapt and republish freely, with credit.
- Schemas and test vectors: [CC0 1.0](LICENSES/CC0-1.0.txt). Public domain: embed them anywhere, no credit needed.
- Tools: [MIT](LICENSES/MIT.txt).

Details in [`LICENSE`](LICENSE).

## Contributing a change

A change to the core needs evidence (a tape, or agreement with Spirebird) and an updated vector where the bytes
change. A new extension number needs an entry in its producer's extension file, saying what, why and how a reader
without it behaves.
