# Agent instructions

- After mod changes, build and install with `./build.ps1 -Install`, then check that the installed DLL and JSON hashes match `content/CairnPlayback`. A full game restart is needed to load new code.
- Never stop or close the user's game. If the installed DLL is locked, stage the new DLL beside it, move the old one outside the scanned `mods` folder, and move the staged one into place. The Ultimate Custom Run repository's `AGENTS.md` ("Local installation") describes the procedure.
- Tapes and run files are the user's data. Read originals only; copy them into `tapes/` (git-ignored) for tests. Never commit them.
- Spirebird has no license: use it only as a format reference and never copy its code. RunReplays is MIT; attribute anything reused.
- Do not publish to the Workshop without an explicit request.
- Use English for code, comments and docs. Separate confirmed facts from inferences in docs.
