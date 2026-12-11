# next-format-measure

The measurement tool behind `spec/design/next-format.md` (2026-12-10). Not a prototype of the format: it only
compresses existing tapes and saves in the ways the design weighs, with .NET's own `BrotliEncoder`, and prints sizes.

```powershell
dotnet run -c Release -- <data dir>
```

`<data dir>` holds `tapes/` (copies of `.spgn` tapes) and `saves/<cache key>/f*.cairnstart.json` (copies of Cairn
Playback's kept room-entry saves, `cairn-playback/seek-cache`). Use copies of test data only: tapes and saves are the
user's data and are never committed. A second argument (any) runs only the decode timing.

`results-2026-12-10.txt` is its output on N5WQALPVD6BR and 7X40QM2N7HKV (Cairn Recorder lean tapes, their repro tapes
with full dumps, 48 saves each from the `gameseek-proto` env) and the largest Spirebird tape in the corpus (37 MB).
