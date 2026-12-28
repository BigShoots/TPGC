#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 3 ]]; then
    echo "Usage: $0 <ICC Tools source> <SDL3 MinGW x64 directory> <output directory>" >&2
    exit 2
fi

icc_source=$(realpath "$1")
script_dir=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
branding_patch="$script_dir/tpgc-branding.patch"
sdl=$(realpath "$2")
out=$(realpath -m "$3")
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# Stage the shared sources so the TPGC resource and title changes stay with
# the TPGC build even when the ICC Tools checkout has the standalone names.
cp -R "$icc_source"/{Common,Linux,macOS,Windows} "$work/"
cp "$script_dir/../../img/tpgc_app_icon.ico" "$work/favicon.ico"
# Windows checkouts can contain CRLF files while Git emits an LF patch.
while IFS= read -r path; do
    if [[ -f "$work/$path" ]]; then
        sed -i 's/\r$//' "$work/$path"
        chmod 0644 "$work/$path"
    fi
done < <(git apply --numstat "$branding_patch" | cut -f3)
# Older ICC Tools sources need the Windows 10 and UTF-8 fixes before branding.
for patch in windows10-profile windows-unicode; do
    if ! git -C "$work" apply --reverse --check "$script_dir/$patch.patch" 2>/dev/null; then
        git -C "$work" apply "$script_dir/$patch.patch"
    fi
done
# The resource strings and APP_VERSION are context lines in the branding patch.
version=$(sed -n 's/^#define APP_VERSION "\([0-9.]*\)"$/\1/p' "$work/Common/pgen-icc-companion.c")
[[ -n "$version" ]]
sed "s/1[.]4[.]29/$version/g" "$branding_patch" > "$work/branding.patch"
branding_patch="$work/branding.patch"
if ! git -C "$work" apply --reverse --check "$branding_patch" 2>/dev/null; then
    git -C "$work" apply "$branding_patch"
fi
git -C "$work" apply "$script_dir/tpgc-direct-profile-install.patch"
git -C "$work" apply "$script_dir/loader-diagnostics.patch"
git -C "$work" apply "$script_dir/shared-display.patch"
sed -i 's@<description>PGenerator+ Patch Companion</description>@<description>TPGC Pattern Generator</description>@' "$work/Windows/pgen-icc-companion.manifest"
sed -i 's@<description>PGenerator+ Profile Loader</description>@<description>TPGC ICC Profile Loader</description>@' "$work/Windows/pgen-profile-loader.manifest"

(
    cd "$work/Windows"
    x86_64-w64-mingw32-windres -DTPGC_BRANDING pgen-icc-companion.rc -O coff -o "$work/companion_rc.o"
    x86_64-w64-mingw32-windres -DTPGC_BRANDING pgen-profile-loader.rc -O coff -o "$work/loader_rc.o"
)

x86_64-w64-mingw32-gcc -O2 -std=gnu11 -DUNICODE -D_UNICODE -DTPGC_BRANDING \
    -DSDL_MAIN_CALLBACK_STANDARD -I"$sdl/include" -I"$work/Linux" \
    "$work/Common/pgen-icc-companion.c" "$work/companion_rc.o" \
    -o "$work/PGeneratorPlusPatchCompanion.exe" -L"$sdl/lib" -municode -mwindows \
    -lSDL3 -ldxguid -lws2_32 -ld3d11 -ldxgi -lcomctl32 -lmscms \
    -lole32 -luuid -lgdi32 -luser32 -lshell32 -ladvapi32 -lshlwapi -ldwmapi

x86_64-w64-mingw32-gcc -O2 -std=gnu11 -DUNICODE -D_UNICODE -DTPGC_BRANDING \
    "$work/Windows/pgen-profile-loader.c" "$work/loader_rc.o" \
    -o "$work/PGenProfileLoader.exe" -municode -mwindows \
    -lcomctl32 -lcomdlg32 -lshell32 -lmscms -luxtheme -ldwmapi \
    -lsetupapi -lgdi32 -luser32 -ladvapi32 -lole32 -luuid

mkdir -p "$out"
install -m 0755 "$work/PGeneratorPlusPatchCompanion.exe" "$work/PGenProfileLoader.exe" "$sdl/bin/SDL3.dll" "$out/"
