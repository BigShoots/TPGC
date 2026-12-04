#!/bin/bash
# Copy the application tree into the development runtime root (run inside the
# TPGC MSYS2 runtime). The runtime root plays the part of the Pi's root file
# system: /usr/share/PGenerator, /etc/PGenerator, /var/lib/PGenerator, /tmp.
set -euo pipefail
here=$(cd "$(dirname "$0")/.." && pwd)
cp -a "$here/app/usr/." /usr/
mkdir -p /etc/PGenerator /var/lib/PGenerator /var/log/PGenerator /var/run/PGenerator
for f in "$here"/app/etc/PGenerator/*; do [[ -e /etc/PGenerator/$(basename "$f") ]] || cp -a "$f" /etc/PGenerator/; done
if [[ -d "$here/platform/windows/root" ]]; then cp -a "$here/platform/windows/root/." /; fi
chmod +x /usr/bin/*.pl /usr/bin/*.sh /usr/bin/*.py /usr/sbin/* 2>/dev/null || true
echo "deployed $(cat "$here/app/UPSTREAM_COMMIT" | cut -c1-9) to $(cygpath -w /)"
