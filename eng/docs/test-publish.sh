#!/usr/bin/env bash
# Exercise the real publisher against disposable local Git remotes, without credentials.
set -euo pipefail
test ! -e website
fixture=$(mktemp -d)
git init -q --bare -b main "$fixture/site.git"
git clone -q "$fixture/site.git" "$fixture/other"
other() { git -C "$fixture/other" -c user.name=Fixture -c user.email=test@example.org "$@"; }
mkdir -p "$fixture/other/content/"{adapter,cfsharp}
echo adapter > "$fixture/other/content/adapter/index.html"
echo cfsharp > "$fixture/other/content/cfsharp/index.html"
other add content
other commit -qm initial
other push -q origin main
git clone -q "$fixture/site.git" website

# Simulate a different publisher winning between our fetch and push.
gh() {
  if ! test -f "$fixture/raced"; then
    touch "$fixture/raced"
    echo newer > "$fixture/other/content/adapter/index.html"
    other commit -qam concurrent
    other push -q origin main
  fi
  echo "$GITHUB_SHA"
}
publish() ( source eng/docs/publish.sh )
publish
test "$(cat website/content/adapter/index.html)" = newer
test "$(cat website/content/cfsharp/index.html)" = cfsharp
test "$(git -C website rev-list --count HEAD)" = 3
previous=$(git -C website rev-parse HEAD)
publish
test "$previous" = "$(git -C website rev-parse HEAD)"
other pull -q --ff-only
echo unrelated > "$fixture/other/content/cfsharp/index.html"
other commit -qam unrelated
other push -q origin main
other restore --source=HEAD^ --worktree --staged -- content/cfsharp
other commit -qm rollback
other push -q origin main
other diff --exit-code "$previous" HEAD -- content
# A late job cannot replace a newer or unknown source revision.
sed -i "s/$GITHUB_SHA/1111111111111111111111111111111111111111/g" "$fixture/other/content/mp/manifest.json"
other commit -qam unknown
other push -q origin main
set +e
publish
result=$?
set -e
test "$result" -ne 0
test "$(other rev-parse HEAD)" = "$(git -C website rev-parse HEAD)"
