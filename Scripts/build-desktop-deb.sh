#!/bin/bash
# Builds the ftx1-remote package, the Linux desktop app (docs/linux-port.md, phase 3),
# with .NET inside. Writes build/ftx1-remote_<version>_<arch>.deb; installs nothing.
#
# Usage: Scripts/build-desktop-deb.sh [version]     (default: the project's version)
#   ARCH=amd64 for a PC (the default), ARCH=arm64 for a Raspberry Pi.
# Needs: the .NET 10 SDK (DOTNET=path, default ~/.dotnet/dotnet or dotnet), dpkg-deb.
set -euo pipefail
umask 022
GLIBC=2.35   # Ubuntu 22.04, the oldest system the packages are for

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
APP="$ROOT/Apps/FTX1Remote.Desktop"; PKG="$APP/package"
DOTNET="${DOTNET:-$([ -x ~/.dotnet/dotnet ] && echo ~/.dotnet/dotnet || command -v dotnet)}"
ARCH="${ARCH:-amd64}"
case "$ARCH" in
  arm64) RID=linux-arm64; MACHINE=aarch64 ;;
  amd64) RID=linux-x64; MACHINE=x86_64 ;;
  *) echo "error: ARCH is arm64 or amd64" >&2; exit 1 ;;
esac
VERSION="${1:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$APP/FTX1Remote.Desktop.csproj")}"
[[ "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "error: version '$VERSION' isn't like 0.1.0" >&2; exit 1; }

RIGCTLD="$ROOT/Vendor/linux/$MACHINE/rigctld"
[ -x "$RIGCTLD" ] || { echo "error: no $RIGCTLD: run Scripts/build-rigctld-linux.sh" >&2; exit 1; }
# The exact Hamlib sources are pinned there; its notice has to name the ones shipped.
pin() { sed -n "s/^$1=\"\(.*\)\"$/\1/p" "$ROOT/Scripts/build-rigctld.sh"; }
grep -aqF "$(pin HAMLIB_VERSION)" "$RIGCTLD" || { echo "error: $RIGCTLD isn't Hamlib $(pin HAMLIB_VERSION)" >&2; exit 1; }

for file in ft8lib.so ftx1rade.so LICENSE-{ft8lib,kissfft,rade_c,opus,freedv-backend}.txt; do
  [ -f "$ROOT/Vendor/linux/$MACHINE/$file" ] || { echo "error: no Vendor/linux/$MACHINE/$file: run Scripts/build-native-linux.sh on that kind of computer" >&2; exit 1; }
done

WORK="$(mktemp -d -t build-desktop-deb-XXXXXX)"
trap 'rm -rf "$WORK"' EXIT
T="$WORK/deb"; LIB="$T/usr/lib/ftx1-remote"; DOC="$T/usr/share/doc/ftx1-remote"

"$DOTNET" publish "$APP" -c Release -r "$RID" --self-contained -p:Version="$VERSION" \
  -p:DebugType=none -p:PublishReadyToRun=true -o "$WORK/app" --nologo -v quiet

# ONNX Runtime brings its Windows libraries along, 17 MB.
rm -f "$WORK/app/onnxruntime.dll" "$WORK/app/onnxruntime_providers_shared.dll"

mkdir -p "$(dirname "$LIB")" "$DOC/hamlib" "$DOC/dotnet" "$DOC/skiasharp" "$DOC/harfbuzzsharp" "$DOC/onnxruntime" "$DOC/ft8lib" "$DOC/freedv" "$T/usr/bin" "$T/usr/share/applications" "$T/DEBIAN"
cp -r "$WORK/app" "$LIB"
find "$LIB" -type f -exec chmod 644 {} +
chmod 755 "$LIB/ftx1-remote"
install -D -m 755 "$RIGCTLD" "$LIB/hamlib/rigctld"
[ -f "$LIB/ft8/ft8lib.so" ] || { echo "error: ft8lib.so isn't in the build" >&2; exit 1; }
[ -f "$LIB/rade/ftx1rade.so" ] || { echo "error: ftx1rade.so isn't in the build" >&2; exit 1; }
[ ! -e "$LIB/createdump" ] || chmod 755 "$LIB/createdump"
ln -s ../lib/ftx1-remote/ftx1-remote "$T/usr/bin/ftx1-remote"
install -m 644 "$PKG/ftx1-remote.desktop" "$T/usr/share/applications/"
for size in 16 32 128 256 512; do
  install -D -m 644 "$ROOT/Apps/Mac/FTX1RemoteMac/Assets.xcassets/AppIcon.appiconset/icon_${size}x$size.png" \
    "$T/usr/share/icons/hicolor/${size}x$size/apps/ftx1-remote.png"
done

install -m 644 "$PKG/README.md" "$PKG/OFL-Inter.txt" "$ROOT/LICENSE" "$DOC/"
install -m 644 "$ROOT/Apps/Windows/FTX1RemoteWindows/Assets/Fonts/DSEG-LICENSE.txt" "$DOC/OFL-DSEG.txt"
install -m 644 "$ROOT/Vendor/hamlib/COPYING" "$ROOT/Vendor/hamlib/COPYING.LIB" "$ROOT/Vendor/hamlib/LICENSE" "$DOC/hamlib/"
sed "s/@HAMLIB@/$(pin HAMLIB_VERSION)/g; s/@SHA256@/$(pin DEFAULT_SHA256)/" "$PKG/copyright" > "$DOC/copyright"
SDK="$(dirname "$(readlink -f "$DOTNET")")"
install -m 644 "$SDK/LICENSE.txt" "$SDK/ThirdPartyNotices.txt" "$DOC/dotnet/"
# The notices of the versions that were built in.
version_of() { python3 -c 'import json,sys
print(next(k.split("/")[1] for k in json.load(open(sys.argv[1]))["libraries"] if k.lower().startswith(sys.argv[2]+"/")))' "$LIB/ftx1-remote.deps.json" "$1"; }
for name in skiasharp harfbuzzsharp; do
  from="${NUGET_PACKAGES:-$HOME/.nuget/packages}/$name.nativeassets.linux/$(version_of "$name.nativeassets.linux")"
  install -m 644 "$from/LICENSE.txt" "$from/THIRD-PARTY-NOTICES.txt" "$DOC/$name/"
done

install -m 644 "${NUGET_PACKAGES:-$HOME/.nuget/packages}/microsoft.ml.onnxruntime/$(version_of microsoft.ml.onnxruntime)"/{LICENSE,ThirdPartyNotices.txt} "$DOC/onnxruntime/"

install -m 644 "$ROOT/Vendor/linux/$MACHINE"/LICENSE-{ft8lib,kissfft}.txt "$DOC/ft8lib/"
install -m 644 "$ROOT/Vendor/linux/$MACHINE"/LICENSE-{rade_c,opus,freedv-backend}.txt "$DOC/freedv/"

"$ROOT/Scripts/check-glibc.sh" "$T" "$GLIBC"

# ICU: .NET needs it for the languages, any version. X11 and fontconfig: Avalonia.
# pipewire-alsa: without it ALSA's default device isn't the desktop's.
# libwebkit2gtk: only for receivers' web pages; the app says so where it is missing.
cat > "$T/DEBIAN/control" <<CONTROL
Package: ftx1-remote
Version: $VERSION
Architecture: $ARCH
Maintainer: FTX1Remote <https://github.com/captobie/ftx1-remote>
Section: hamradio
Priority: optional
Installed-Size: $(du -sk "$T" | cut -f1)
Depends: libc6 (>= $GLIBC), libgcc-s1, libstdc++6, libicu78 | libicu77 | libicu76 | libicu74 | libicu72 | libicu70, libfontconfig1, libx11-6, libice6, libsm6, libxext6, libxi6, libxrandr2, libxcursor1, libasound2t64 | libasound2
Recommends: pipewire-alsa | pulseaudio | libasound2-plugins, libwebkit2gtk-4.1-0
Homepage: https://github.com/captobie/ftx1-remote
Description: Remote control for the Yaesu FTX-1
 Controls a Yaesu FTX-1 on this computer's USB, or connected to another
 computer over the network: both receivers with audio, meters, split and memories, voice with this computer's
 microphone, CW with a key plugged into it, CW, RTTY and PSK by keyboard,
 FreeDV digital voice, and decoded FT8 and FT4.
CONTROL
find "$T" -type d -exec chmod 755 {} +
mkdir -p "$ROOT/build"
OUT="$ROOT/build/ftx1-remote_${VERSION}_$ARCH.deb"
dpkg-deb --root-owner-group -Zxz --build "$T" "$OUT"
ls -l "$OUT"
