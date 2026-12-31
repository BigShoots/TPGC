#!/usr/bin/env bash
# Copies the ICC Tools sources to a work folder and applies the TPGC patches there,
# so the names and window handling stay with the TPGC build.
# Usage: prepare-source.sh <ICC Tools source> <work folder>
set -euo pipefail
icc_source=$(cd "$1" && pwd)
work=$(cd "$2" && pwd)
script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
branding_patch="$script_dir/tpgc-branding.patch"

cp -R "$icc_source"/{Common,Linux,macOS,Windows} "$work/"
cp "$script_dir/../../img/tpgc_app_icon.ico" "$work/favicon.ico"
# Windows checkouts can contain CRLF files while Git emits an LF patch.
while IFS= read -r path; do
    if [[ -f "$work/$path" ]]; then
        perl -pi -e 's/\r$//' "$work/$path"
        chmod 0644 "$work/$path"
    fi
done < <(git apply --numstat "$branding_patch" | cut -f3)
# Older ICC Tools sources need these fixes before branding.
for patch in windows10-profile windows-unicode macos-display-colour; do
    if ! git -C "$work" apply --reverse --check "$script_dir/$patch.patch" 2>/dev/null; then
        git -C "$work" apply "$script_dir/$patch.patch"
    fi
done
# The resource strings and APP_VERSION are context lines in the branding patch.
version=$(sed -n 's/^#define APP_VERSION "\([0-9.]*\)"$/\1/p' "$work/Common/pgen-icc-companion.c")
[[ -n "$version" ]]
sed "s/1[.]4[.]29/$version/g" "$branding_patch" > "$work/branding.patch"
if ! git -C "$work" apply --reverse --check "$work/branding.patch" 2>/dev/null; then
    git -C "$work" apply "$work/branding.patch"
fi
for patch in tpgc-direct-profile-install loader-diagnostics shared-display; do
    git -C "$work" apply "$script_dir/$patch.patch"
done
