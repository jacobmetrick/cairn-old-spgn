# Agent instructions

- After mod changes, build and install with `./build.ps1 -Install`; the script checks that the installed DLL and JSON hashes match `content/CairnRecorder`. A full game restart is needed to load new code.
- Run `dotnet test tests/CairnRecorder.Tests -c Release` after changes to the writer or records. Every tape the recorder writes must parse with `SpgnTape.Parse` and a valid CRC.
- Never stop or close the user's game. If the installed DLL is locked, stage the new DLL beside it, move the old one outside the scanned `mods` folder, and move the staged one into place. The Ultimate Custom Run repository's `AGENTS.md` ("Local installation") describes the procedure.
- Tapes and run files are the user's data. Copy them into `tapes/` (git-ignored) for tests. Never commit them, never write into Spirebird's folders.
- Spirebird has no license. Its tapes and the format description may be used to stay compatible; never copy its code.
- The mod makes no network requests and uploads nothing. Keep it that way.
- Do not publish to the Workshop without an explicit request.
- Use English for code, comments and docs. Separate confirmed facts from inferences in docs.
- `src/Spgn` is a copy of the reader library from the `spgn-replay` repository. Keep the two in sync when either changes.
