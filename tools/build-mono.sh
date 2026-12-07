#!/usr/bin/env bash
# How the Cairn monorepo was first built (Phase A of CUTOVER.md), kept for reference and for the re-sync in B1.
# It builds a NEW monorepo from fresh mirror clones of the three local repos (never their working checkouts).
# Usage (Git Bash, git-filter-repo on PATH): tools/build-mono.sh WORKDIR NEW_MONOREPO_FOLDER
set -euo pipefail
export PATH="$HOME/.local/bin:$PATH"
W="$1"; M="$2"; DEV=/c/Users/jacob/Development
rm -rf "$W"; mkdir -p "$W"
declare -A REPO=([recorder]=cairn-recorder [playback]=cairn-playback [spec]=spgn-spec)

for comp in recorder playback spec; do
  src="$DEV/${REPO[$comp]}"
  git clone -q --mirror "$src" "$W/$comp.git"
  cd "$W/$comp.git"
  # Keep main and every branch not merged into main; drop remote-tracking refs (the local repo's main is ahead of
  # origin; Playback's diverged origin/main commit 5187a89 is on claude/hunt-daily-note, which is kept).
  git for-each-ref --format='%(refname)' refs/remotes | xargs -r -n1 git update-ref -d
  keep=$(git -C "$src" branch --no-merged main --format='%(refname:short)')
  for b in $(git for-each-ref --format='%(refname:short)' refs/heads); do
    [ "$b" = main ] && continue
    echo "$keep" | grep -qxF "$b" || git update-ref -d "refs/heads/$b"
  done
  echo "$comp: source commits on kept refs: $(git rev-list --count --all), main: $(git rev-list --count main), tags: $(git tag | wc -l)"
  git rev-list --count --all > "$W/$comp.count-before"
  git filter-repo --force --quiet --to-subdirectory-filter "$comp" --tag-rename ":$comp-"
  echo "$comp: filtered commits: $(git rev-list --count --all), main: $(git rev-list --count main)"
  git rev-list --count --all > "$W/$comp.count-after"
done

git init -q -b main "$M"
cd "$M"
git config core.autocrlf false
GIT_AUTHOR_DATE="2026-12-07T12:00:00" git commit -q --allow-empty -m "Cairn monorepo: Recorder, Playback and the SPGN spec in one repository

Each component's history is kept under its folder (git filter-repo --to-subdirectory-filter), merged below.

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"
for comp in recorder playback spec; do
  git fetch -q "$W/$comp.git" "+refs/heads/*:refs/heads/$comp/*" "+refs/tags/*:refs/tags/*"
done
for comp in recorder playback spec; do
  git merge -q --no-ff --allow-unrelated-histories -m "Merge ${REPO[$comp]} history into $comp/

From the local main of ${REPO[$comp]} (github.com/jacobmetrick/${REPO[$comp]}), every commit kept.

Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>" "$comp/main"
done
# The component mains now live in main; their unmerged branches stay as <comp>/<branch>.
for comp in recorder playback spec; do git branch -q -D "$comp/main"; done
git branch --list
git log --oneline -6
