# Cover note for Spirebird's author (draft, not sent)

Everything substantive lives in the spec: the format as we understand it in [`spec/core.md`](../spec/core.md), our
extensions in [`spec/extensions/cairn.md`](../spec/extensions/cairn.md), and every question for Spirebird in
[`spec/open-questions.md`](../spec/open-questions.md). This note only introduces it. Update the spec, not this note,
when something changes.

---

Subject: An open spec for the .spgn tape format

Hi Jorbs,

I've been using Spirebird Stats, and I've built two local-only Slay the Spire 2 mods around its `.spgn` tapes: Cairn
Recorder, which records tapes without stats or uploads, and Cairn Playback, which replays a tape in the game, co-op
runs included. Neither contains any of Spirebird's code; both were written from the tapes themselves.

I'd like to stay compatible with your format rather than fork it, so I've written down the format as I understand it,
and the additions my recorder makes, as an open specification:

https://github.com/jacobmetrick/spgn-spec

- `spec/core.md` describes Spirebird's format 0.2, with each fact marked as seen on tapes or inferred. My encoder
  reproduces Spirebird 1.1.0 tapes byte for byte, including the CRC.
- `spec/extensions/cairn.md` lists what Cairn adds (custom-run flag, card-upgrade rewards, modifier settings, co-op
  owners, per-player unlocks and more). Readers that don't know these keys skip them.
- `spec/open-questions.md` collects what I'd like to agree with you: number allocation, skipping rules, versioning,
  a few fields I may have misread (rollbacks always read 0, for example), co-op, and whether you'd publish a license.

Nothing there needs a reply in full. Even a note on which numbers you'd like other producers to stay away from would
help. And if you'd rather the spec say something differently, or not exist at all, I'd like to know that too.

Thanks for building the format; recording every input with RNG checkpoints is what made a replayer possible at all.

[your name]
