# Open questions for Spirebird

Things to agree with Spirebird's author before SPGN can be a shared standard rather than one producer's format with
another producer reading along. Each question says what we do today and what we would propose.

## 1. Number allocation

Today: any producer can use any unused kind, key or enum value, and readers interpret numbers outside the core by the
producer named in header key 6 ([`core.md`](core.md) 9.3). Cairn's numbers (kind 13, result 3, integrity 8, boundary
12 and the rest, see [`extensions/cairn.md`](extensions/cairn.md)) are therefore safe from Spirebird's future numbers
only as long as every reader keys on the producer. Spirebird's own reader probably does not.

Questions:

1. Will Spirebird reserve ranges for other producers? Proposal: Spirebird keeps kinds 0–63, keys 0–63 in every map and
   enum values below 64; values 64–127 are allocated on request in this repo's registry; 128 and above are private to
   the producer named in key 6 and never allocated.
2. Can Cairn's current numbers be adopted into the core as they are, or must they move? If Spirebird has already used
   kind 13, result 3, integrity key 8, boundary key 12, RewardClaim key 9, ShopBuy key 8, RestOption key 5, Action key
   6, aux keys 8–10, run params key 7, reward type 7 or record keys 22–28 (E12, on every kind) in an unreleased version, we would rather move than clash.
3. Should aux types (text) have a registry too, or a prefix rule (`cairn.action_resumed`) for new ones?
4. Who keeps the registry: this repo, a Spirebird page, or both?

## 2. Skipping rules

1. Does Spirebird's reader (server-side emulator, site) skip unknown record kinds and keys, or reject the tape? If it
   rejects, a Cairn tape uploaded to Spirebird would fail. (Cairn tapes are never uploaded today: Cairn has no
   uploader and writes to its own folder.)
2. Can we agree on [`core.md`](core.md) section 9 as written: skip unknown kinds as one CBOR item, ignore unknown keys,
   treat unknown enum values as unknown, interpret non-core numbers by producer?
3. Should a record be able to say "you may not skip me" (a critical flag), for extensions a reader must understand to
   replay correctly? We have not needed one; in-progress tapes (result 3) come closest, and are handled by keeping
   them out of other producers' folders.
4. Should a per-record length prefix be added in a future major version, so a reader can skip a record without a
   CBOR parser? Our view: not needed, since CBOR is self-delimiting and every reader already needs a CBOR parser.

## 3. Versioning

1. What does a format minor bump (0.2 → 0.3) promise? Proposal: a minor bump only adds kinds, keys and values;
   a reader for 0.x reads every 0.y. A major bump may change the container or remove meanings.
2. Did format 0.1 exist, and did it differ?
3. What are header key 4 ("enum version", always 0) and key 102 ("anchor model", always 0) for? Do they version the
   numbering of game enums (`GameMode`, RNG stream types) and the anchor counting?
4. How should tapes record that a game enum (for example `GameMode`, which was renumbered between v0.111 and v0.113)
   follows a particular build's numbering? Today a reader has to know the build from header key 2.
5. Header key 103 is `"net:" + game version`. Is it meant to name a payload vocabulary that could differ from the game
   version?
6. **Bump the recorder version when recorder behaviour changes.** Stats 1.3.0 still writes recorder `0.8.0`, but its
   audited-version list is longer, it adds a reset-policy entry to header key 3, and it records every treasure pick
   round. Readers can only tell from the `spirebird_stats` mod entry. Would Spirebird bump the version in key 6 for
   changes like these?
7. **Metadata in the mods list.** `spirebird-reset-policy` rides in header key 3 as a fake mod entry. Would Spirebird
   move run metadata like this to a header key of its own, or agree on an id rule (for example a producer-name prefix)
   so readers can tell metadata from mods?

## 4. Core semantics we could not confirm

1. **Rollbacks (integrity 2).** Spirebird writes 0 on every tape, including one with two resumes that went back in
   time. From the decompile notes, the scan reads key 3 of each record as an RNG map and stops at the first record
   where it is not, which is always the preamble (whose key 3 is the commit). Is that a bug? If so, should rollbacks
   mark a tape incomplete (Spirebird's apparent intent) or not (Cairn: a rollback is a normal save and quit)?
2. **Resume semantics.** Is the rule in [`core.md`](core.md) 6.5 right: everything between the last room entry and a
   session record is undone, and the boundaries after the session record are reload echoes?
3. **Body profile `C`.** Spirebird's self-check accepts it. What is it?
4. **Header key 8.** Unused on every tape. Reserved, or retired?
5. **Aux keys.** What do `reward_obtained` and `card_select` keys 4–6 hold exactly? Is recording every treasure pick
   round (Stats 1.3.0) intended, and should the final round be marked?
6. **Turn-start boundaries** are written for both sides' turns. Is that intended?
7. **Unaudited version list.** Should the flag mean "not in the producer's list" (each producer its own list, as
   now), or should producers share one list?

## 5. Co-op

1. Does Spirebird plan its own co-op recording? If so, would it record teammates' decisions as the game's network
   messages (Cairn's kind 13) or as one record per decision?
2. Should owners be added to RewardClaim, ShopBuy and RestOption in the core (Cairn's E2), so co-op tapes from any
   producer say whose decision each is?
3. Net IDs can be platform account IDs (Steam IDs) in online co-op. Should the format say anything about privacy,
   for example a way to publish a tape with net IDs replaced by slot numbers?
4. **Boundary key 9 on a joiner's tape.** Spirebird writes `players[0]` (the host) in key 9, while the rest of the
   tape is the local player's (core 7.2). Would Spirebird write the local player instead, as Cairn does? That makes
   key 9 mean the same thing on every tape. Until then a reader can't trust key 9 on a joiner's Spirebird tape.
5. **Shop purchase owner.** Aux `shop_purchase` key 3 is `players[0]` for every purchase on Spirebird tapes, the
   joiner's included (2026-11-30 co-op run: the joiner's Bubble Bubble is labelled player 0 on both sides' tapes).
   Would Spirebird write the buyer, as Cairn's E2 does?
6. **Wrong card on a co-op card reward.** On the 2026-11-30 co-op run (Stats 1.3.0), one card-reward RewardClaim on
   each side names a card the player didn't take: the host's floor-3 claim says Poisoned Stab where the host took
   Dagger Spray, and the joiner's floor-8 claim says Deadly Poison where the joiner took Acrobatics. The game's run
   history and Cairn's tapes agree on the cards taken. The other claims on those reward screens are right, so this
   looks like Spirebird reading the card from the wrong player's offer when both players pick. Worth reporting.
7. **Naming the local player.** Readers find who recorded a Cairn tape by matching key 9 against key 12, which needs
   a boundary where the players' states differ. Should the preamble or header name the local player's net ID
   outright? Cairn could add it as an extension; it would also settle 5.4 for older Spirebird tapes if Spirebird wrote
   it too.

## 6. Files and identity

1. Should in-progress tapes be a core concept, with a file-name rule that keeps uploaders from picking them up?
2. Should a producer write its name in the file name or folder, so tools can tell tapes apart without opening them?
3. **Who may write the reset policy?** Stats 1.3.0's `spirebird-reset-policy` entry (header key 3) says whether floor
   resets were allowed and whether the run broke that rule. spirebird.com uses it for its "NSQ only" stats ("resets
   disabled at run start"). Today only Spirebird writes it, because only Spirebird's mod enforces the rule and detects
   a violation; Cairn does not write it and does not claim NSQ. Questions: should other producers ever write this
   entry? If so, what exactly counts as a reset or a violation (a save and quit, a resume from an earlier floor, a
   crash), so that two producers' "clean" means the same thing? And would Spirebird trust the claim from a tape it did
   not record?

## 7. License and publication

1. **A license for the format.** Spirebird publishes no source, specification or license for `.spgn`. Would Spirebird
   publish one, or agree that this specification (CC BY 4.0, see the [README](../README.md#license)) describes the
   format as it stands? Either would let other tools read and write tapes without guessing at what is allowed.
2. **A format description from Spirebird.** If Spirebird would rather publish its own description, this repository
   would follow it and mark any differences as Cairn extensions.

## 8. Timing

1. **Per-record times.** Spirebird tapes have only the start time (preamble key 8) and resume times (session key 2),
   in whole seconds. Cairn's E12 adds a millisecond delta to every record and a think time to the player's decisions
   (keys 22–28, see [`extensions/cairn.md`](extensions/cairn.md)). Would Spirebird want times in the core, and if so,
   would it take E12's shape (a delta per record, clock segments started by key 24) or another?
2. **Keys shared by every kind.** E12 is the first extension whose keys mean the same on every record kind. Should
   the core reserve a range of record keys for such cross-kind keys, so a kind's own keys never collide with them?
