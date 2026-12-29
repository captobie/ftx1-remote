#!/bin/bash
# Builds the rigctld that comes with the ftx1-hub package, for the Linux
# machine this runs on (x86_64 or aarch64), into Vendor/linux/<arch>/rigctld:
# static apart from the C library, from the same Hamlib release as the Mac's
# (version and sha256 are read from build-rigctld.sh, so there is one place to
# change them). Debian's own Hamlib is older than 4.7 and doesn't know the FTX-1.
#
# Usage: Scripts/build-rigctld-linux.sh <path/to/hamlib-X.Y.Z.tar.gz>
# Needs: gcc make. JOBS=n sets how many compile jobs run (default: all cores).
set -euo pipefail

TARBALL="$(readlink -f "${1:?usage: $0 <hamlib-X.Y.Z.tar.gz>}")"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
pin() { sed -n "s/^$1=\"\(.*\)\"$/\1/p" "$REPO_ROOT/Scripts/build-rigctld.sh"; }
VERSION="$(pin HAMLIB_VERSION)"; SHA256="$(pin DEFAULT_SHA256)"
[ -n "$VERSION" ] && [ -n "$SHA256" ] || { echo "error: no version or sha256 in build-rigctld.sh" >&2; exit 1; }
echo "$SHA256  $TARBALL" | sha256sum --check --quiet

OUT="$REPO_ROOT/Vendor/linux/$(uname -m)/rigctld"
WORK="$(mktemp -d -t build-rigctld-XXXXXX)"
trap 'rm -rf "$WORK"' EXIT
tar -xzf "$TARBALL" -C "$WORK"
cd "$WORK/hamlib-$VERSION"
./configure --prefix=/usr --disable-shared --enable-static \
  --without-cxx-binding --without-libusb --without-readline --without-indi > "$WORK/configure.log" 2>&1 \
  || { tail -20 "$WORK/configure.log" >&2; exit 1; }
make -j"${JOBS:-$(nproc)}" > "$WORK/make.log" 2>&1 || { tail -30 "$WORK/make.log" >&2; exit 1; }

BIN=tests/rigctld
strip "$BIN"
# grep reads to the end: with -q, pipefail would fail on the closed pipe.
"./$BIN" --version | grep -F "$VERSION" > /dev/null || { echo "error: not version $VERSION" >&2; exit 1; }
"./$BIN" -l | grep -E "^ *1051 " > /dev/null || { echo "error: no model 1051 (FTX-1)" >&2; exit 1; }
if readelf -d "$BIN" | grep NEEDED | grep -vE "lib(c|m)\.so|ld-linux"; then
  echo "error: needs more than the C library" >&2; exit 1
fi
mkdir -p "$(dirname "$OUT")"
install -m 755 "$BIN" "$OUT"
ls -l "$OUT"
