#!/usr/bin/env bash
# Run from the product checkout. The disposable website checkout holds the Pages credentials.
set -euo pipefail
git -C website config user.name 'MirrorPulse Docs Bot'
git -C website config user.email 'docs-bot@mirrorpulse.github.io'
for attempt in 1 2 3; do
  git -C website fetch origin main
  git -C website switch --detach FETCH_HEAD
  test ! -L website/content
  test ! -L website/content/mp
  old=website/content/mp/manifest.json
  if test -f "$old"; then
    previous=$(jq -er .sourceCommit "$old")
    [[ "$previous" =~ ^[0-9a-f]{40}$ ]]
    git merge-base --is-ancestor "$previous" "$GITHUB_SHA"
  fi
  rsync -a --delete artifacts/docs/mp/ website/content/mp/
  node eng/docs/check.mjs website/content/mp
  git -C website add -f -A -- content/mp
  if git -C website diff --cached --quiet; then exit 0; fi
  git -C website diff --cached --no-renames --name-only | awk '!/^content\/mp\// {exit 1}'
  git -C website commit -m "docs(mp): sync $GITHUB_SHA"
  test "$(gh api repos/mirrorpulse/MirrorPulse/commits/main --jq .sha)" = "$GITHUB_SHA"
  if git -C website push origin HEAD:main; then exit 0; fi
done
exit 1
