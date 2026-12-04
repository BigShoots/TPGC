#!/bin/bash
# Import the PGenerator+ application files into app/ on the `upstream` branch.
#
# TPGC shares its application code with PGenerator+. The `upstream` branch
# holds the files exactly as PGenerator+ ships them (minus ARM binaries and
# appliance-only payloads); `main` merges `upstream` and carries the Windows
# changes on top. Re-running this for a newer PGenerator+ commit and merging
# keeps the two products in step.
#
# Usage: tools/import_upstream.sh [<PGenerator_plus repo>] [<ref>]
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
src=${1:-$here/../PGenerator_plus}
ref=${2:-HEAD}
G="git -c safe.directory=* -c core.autocrlf=false -c core.eol=lf"

sha=$($G -C "$src" rev-parse "$ref")
cd "$here"
wt=$(mktemp -d)/upstream
if $G show-ref --verify --quiet refs/heads/upstream; then $G worktree add -q "$wt" upstream; else $G worktree add -q --orphan -b upstream "$wt"; fi
trap '$G -C "$here" worktree remove --force "$wt" 2>/dev/null || true' EXIT
cd "$wt"

rm -rf app
mkdir -p app
$G -C "$src" archive --format=tar "$sha" \
  usr/share/PGenerator usr/bin usr/sbin etc/PGenerator etc/sudo/sudoers.d/PGenerator \
  src/lut_solver src/COPYING | tar -x -C app

# Drop what cannot be used on Windows: ELF binaries, other platforms'
# companion builds, the framebuffer splash, backups.
n=0
while IFS= read -r -d '' f; do
  if [[ "$(head -c 4 "$f" | od -An -c | tr -d ' ')" == '177ELF' ]]; then rm -f "$f"; n=$((n+1)); fi
done < <(find app -type f -print0)
rm -rf app/usr/share/PGenerator/icc-companion/linux-x64 app/usr/share/PGenerator/icc-companion/macos* \
       app/usr/share/PGenerator/splash.fb
find app -name '*.bak' -delete
echo "$sha" > app/UPSTREAM_COMMIT
echo "imported $sha; removed $n ELF binaries; $(find app -type f | wc -l) files, $(du -sh app | cut -f1)"

$G add -A app
if $G diff --cached --quiet; then echo "no change"; else $G commit -q -m "Import PGenerator+ $(echo "$sha" | cut -c1-9)"; fi
