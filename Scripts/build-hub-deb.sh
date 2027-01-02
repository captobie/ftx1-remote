#!/bin/bash
# Builds the ftx1-hub package for a Raspberry Pi (docs/linux-port.md, phase 2):
# the hub with .NET inside, rigctld, and the audio and CW keying scripts from Pi/, with
# their services. Writes build/ftx1-hub_<version>_<arch>.deb; installs nothing.
#
# Usage: Scripts/build-hub-deb.sh [version]     (default: the project's version)
#   ARCH=amd64 builds it for a PC instead of arm64.
# Needs: the .NET 10 SDK (DOTNET=path, default ~/.dotnet/dotnet or dotnet),
# dpkg-deb, and Vendor/linux/<arch>/rigctld from build-rigctld-linux.sh.
set -euo pipefail
umask 022
GLIBC=2.35   # Ubuntu 22.04, the oldest system the packages are for

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
HUB="$ROOT/Apps/FTX1Remote.Hub"; PKG="$HUB/package"
DOTNET="${DOTNET:-$([ -x ~/.dotnet/dotnet ] && echo ~/.dotnet/dotnet || command -v dotnet)}"
ARCH="${ARCH:-arm64}"
case "$ARCH" in
  arm64) RID=linux-arm64; MACHINE=aarch64 ;;
  amd64) RID=linux-x64; MACHINE=x86_64 ;;
  *) echo "error: ARCH is arm64 or amd64" >&2; exit 1 ;;
esac
VERSION="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$HUB/FTX1Remote.Hub.csproj")}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "error: version '$VERSION' isn't like 0.1.0" >&2; exit 1; }
RIGCTLD="$ROOT/Vendor/linux/$MACHINE/rigctld"
[ -x "$RIGCTLD" ] || { echo "error: $RIGCTLD is missing: run Scripts/build-rigctld-linux.sh on that kind of machine" >&2; exit 1; }
pin() { sed -n "s/^$1=\"\(.*\)\"$/\1/p" "$ROOT/Scripts/build-rigctld.sh"; }
# Reads the version out of the file: an arm64 program doesn't run here.
grep -aqF "$(pin HAMLIB_VERSION)" "$RIGCTLD" || { echo "error: $RIGCTLD isn't Hamlib $(pin HAMLIB_VERSION)" >&2; exit 1; }

WORK="$(mktemp -d -t build-hub-deb-XXXXXX)"
trap 'rm -rf "$WORK"' EXIT
T="$WORK/deb"; LIB="$T/usr/lib/ftx1-hub"; DOC="$T/usr/share/doc/ftx1-hub"

"$DOTNET" publish "$HUB" -c Release -r "$RID" --self-contained -p:Version="$VERSION" \
  -p:DebugType=none -o "$WORK/hub" --nologo -v quiet

mkdir -p "$LIB" "$DOC/hamlib" "$DOC/dotnet" "$T/usr/bin" "$T/usr/lib/systemd/system" "$T/usr/lib/udev/rules.d" "$T/DEBIAN"
cp -r "$WORK/hub" "$LIB/hub"
# Not only among the docs: slimmed-down systems install without those, and postinst copies it.
mv "$LIB/hub/hub.example.json" "$LIB/"
ln -s ../../../lib/ftx1-hub/hub.example.json "$DOC/"
find "$LIB/hub" -type f -exec chmod 644 {} +
chmod 755 "$LIB/hub/ftx1-hub"
[ ! -e "$LIB/hub/createdump" ] || chmod 755 "$LIB/hub/createdump"
ln -s ../lib/ftx1-hub/hub/ftx1-hub "$T/usr/bin/ftx1-hub"
install -m 755 "$RIGCTLD" "$LIB/rigctld"
install -m 755 "$PKG/ftx1-hub-ports" "$T/usr/bin/"
install -m 644 "$ROOT/Pi/ftx1-audiostream.py" "$ROOT/Pi/ftx1-txaudio.py" "$ROOT/Pi/ftx1-cwkey.py" "$LIB/"
# Read through ALSA_CONFIG_PATH instead of ALSA's own file, so it has to bring
# that in; /etc/asound.conf stays the operator's.
{ echo '</usr/share/alsa/alsa.conf>'; cat "$ROOT/Pi/asound-ftx1.conf"; } > "$LIB/asound.conf"
install -m 644 "$PKG"/*.service "$T/usr/lib/systemd/system/"
install -m 644 "$PKG/70-ftx1-hub.rules" "$T/usr/lib/udev/rules.d/"
install -m 644 "$PKG/README.md" "$ROOT/LICENSE" "$DOC/"
install -m 644 "$ROOT/Vendor/hamlib/COPYING" "$ROOT/Vendor/hamlib/COPYING.LIB" "$ROOT/Vendor/hamlib/LICENSE" "$DOC/hamlib/"
install -m 644 "$(dirname "$(readlink -f "$DOTNET")")/LICENSE.txt" "$(dirname "$(readlink -f "$DOTNET")")/ThirdPartyNotices.txt" "$DOC/dotnet/"
sed "s/@HAMLIB@/$(pin HAMLIB_VERSION)/g; s/@SHA256@/$(pin DEFAULT_SHA256)/" "$PKG/copyright" > "$DOC/copyright"
install -m 755 "$PKG/postinst" "$PKG/prerm" "$PKG/postrm" "$T/DEBIAN/"
"$ROOT/Scripts/check-glibc.sh" "$T" "$GLIBC"

cat > "$T/DEBIAN/control" <<CONTROL
Package: ftx1-hub
Version: $VERSION
Architecture: $ARCH
Maintainer: FTX1Remote <https://github.com/captobie/ftx1-remote>
Section: hamradio
Priority: optional
Installed-Size: $(du -sk "$T" | cut -f1)
Depends: libc6 (>= $GLIBC), libgcc-s1, libstdc++6, python3, python3-alsaaudio, libasound2t64 | libasound2, systemd, udev, init-system-helpers
Homepage: https://github.com/captobie/ftx1-remote
Description: Hub for the FTX1 Remote iPad and iPhone apps
 Controls a Yaesu FTX-1 on this computer's USB and serves it, with its audio,
 to the FTX1 Remote apps on the home network or over Tailscale.
CONTROL
find "$T" -type d -exec chmod 755 {} +
mkdir -p "$ROOT/build"
OUT="$ROOT/build/ftx1-hub_${VERSION}_$ARCH.deb"
dpkg-deb --root-owner-group -Zxz --build "$T" "$OUT"
ls -l "$OUT"
