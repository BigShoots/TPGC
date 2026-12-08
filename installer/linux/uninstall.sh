#!/bin/sh
# Removes TPGC for the current user. Settings, sessions and profiles in
# ~/.local/share/TPGC are kept.
set -eu

data=${XDG_DATA_HOME:-$HOME/.local/share}
rm -rf "$HOME/.local/opt/TPGC"
rm -f "$HOME/.local/bin/tpgc" "$data/applications/tpgc.desktop" "$data/applications/tpgc-companion.desktop" "$data/icons/hicolor/256x256/apps/tpgc.png"
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true
echo "TPGC removed. Your settings and sessions are kept in $HOME/.local/share/TPGC; delete that folder to remove them too."
echo "The meter rule /etc/udev/rules.d/55-Argyll.rules is shared with other ArgyllCMS software and was left in place."
