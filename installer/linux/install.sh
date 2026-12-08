#!/bin/sh
# Installs TPGC for the current user: the app in ~/.local/opt/TPGC, a "tpgc"
# command in ~/.local/bin and a menu entry. Run it from the unpacked folder:
#   ./install.sh
# The meter access rule needs root once; the script asks for sudo for that step only.
set -eu

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
data=${XDG_DATA_HOME:-$HOME/.local/share}
# Not ~/.local/share/TPGC: that is where the app keeps settings and sessions.
dest=$HOME/.local/opt/TPGC
bin=$HOME/.local/bin

echo "Installing TPGC to $dest"
rm -rf "$dest"
mkdir -p "$dest" "$bin" "$data/applications" "$data/icons/hicolor/256x256/apps"
cp -R "$here/app/." "$dest/"
chmod +x "$dest/Tpgc.App" "$dest/patchgen/PGeneratorPlusPatchCompanion" "$dest/patchgen/PGenPatchCompanion.bin"
chmod +x "$dest"/argyll/spotread "$dest"/argyll/ccxxmake "$dest"/argyll/oeminst "$dest"/argyll/chartread \
         "$dest"/argyll/applycal "$dest"/argyll/colprof "$dest"/argyll/profcheck "$dest"/argyll/targen
cp "$here/uninstall.sh" "$dest/uninstall.sh"
chmod +x "$dest/uninstall.sh"

ln -sf "$dest/Tpgc.App" "$bin/tpgc"
cp "$dest/tpgc.png" "$data/icons/hicolor/256x256/apps/tpgc.png"
cat > "$data/applications/tpgc.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=TPGC
Comment=Test Pattern Generator and Calibration
Exec=$dest/Tpgc.App
Icon=tpgc
Terminal=false
Categories=Graphics;Utility;
EOF
cat > "$data/applications/tpgc-companion.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=TPGC Companion
Comment=Show the patches of TPGC on another computer
Exec=$dest/Tpgc.App --companion
Icon=tpgc
Terminal=false
Categories=Graphics;Utility;
EOF
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database "$data/applications" >/dev/null 2>&1 || true

# Colorimeters and spectrometers are USB devices that only root may open until
# this ArgyllCMS rule grants access to the logged-in user.
rules=/etc/udev/rules.d/55-Argyll.rules
if [ ! -f "$rules" ]; then
    echo "Installing the meter access rule ($rules); sudo may ask for your password."
    if sudo install -m 644 "$dest/argyll/55-Argyll.rules" "$rules"; then
        sudo udevadm control --reload-rules >/dev/null 2>&1 || true
        sudo udevadm trigger >/dev/null 2>&1 || true
        echo "Unplug and reconnect the meter once so the rule applies."
    else
        echo "Skipped. To read a meter without root later, run:"
        echo "  sudo install -m 644 $dest/argyll/55-Argyll.rules $rules"
    fi
fi

echo "Done. Start TPGC from the application menu or run: tpgc"
case ":$PATH:" in *":$bin:"*) ;; *) echo "($bin is not on your PATH; add it to run 'tpgc' from a terminal.)" ;; esac
