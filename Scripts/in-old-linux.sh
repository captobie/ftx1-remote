#!/bin/bash
# Runs a command inside a small copy of Ubuntu 22.04, the oldest system the Linux
# packages support, without administrator rights. What is compiled there works
# there and on everything newer; compiled on a newer system it would not start on
# an older one. Only the repository is visible inside, in its usual place.
#
# Usage: Scripts/in-old-linux.sh <command> [argument]...
#   Scripts/in-old-linux.sh Scripts/build-rigctld-linux.sh releases/hamlib-4.7.2.tar.gz
#   Scripts/in-old-linux.sh Scripts/build-native-linux.sh
# For the kind of computer it runs on (x86_64 or aarch64). The first run downloads
# about 150 MB into ~/.cache/ftx1-old-linux; delete that folder to start again.
# Needs: bwrap (bubblewrap), curl.
set -euo pipefail

[ $# -gt 0 ] || { sed -n '2,/^set/p' "$0" | sed '$d; s/^# \{0,1\}//' >&2; exit 2; }
for tool in bwrap curl; do
  command -v "$tool" > /dev/null || { echo "error: $tool not found (sudo apt install bubblewrap curl)" >&2; exit 1; }
done

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
RELEASE=22.04.5
case "$(uname -m)" in
  x86_64) ARCH=amd64; SHA256=242cd8898b33ea806ef5f13b1076ed7c76f9f989d18384452f7166692438ff1a ;;
  aarch64) ARCH=arm64; SHA256=075d4abd2817a5023ab0a82f5cb314c5ec0aa64a9c0b40fd3154ca3bfdae979f ;;
  *) echo "error: no image for $(uname -m)" >&2; exit 1 ;;
esac
CACHE="${XDG_CACHE_HOME:-$HOME/.cache}/ftx1-old-linux"; SYSTEM="$CACHE/$RELEASE-$ARCH"

inside() {  # <root folder> <command>...
  local system="$1"; shift
  bwrap --bind "$system" / --dev /dev --proc /proc --tmpfs /tmp --bind "$ROOT" "$ROOT" \
    --ro-bind /etc/resolv.conf /etc/resolv.conf --unshare-user --uid 0 --gid 0 --unshare-pid --die-with-parent \
    --clearenv --setenv PATH /usr/sbin:/usr/bin:/sbin:/bin --setenv HOME /tmp --setenv LC_ALL C.UTF-8 --setenv TAR_OPTIONS --no-same-owner \
    ${JOBS:+--setenv JOBS "$JOBS"} --chdir "$ROOT" "$@"
}

if [ ! -d "$SYSTEM" ]; then
  mkdir -p "$CACHE"
  image="$CACHE/ubuntu-base-$RELEASE-$ARCH.tar.gz"
  [ -f "$image" ] || { curl -fsSL -o "$image.part" \
    "https://cdimage.ubuntu.com/ubuntu-base/releases/22.04/release/ubuntu-base-$RELEASE-base-$ARCH.tar.gz"; mv "$image.part" "$image"; }
  echo "$SHA256  $image" | sha256sum --check --quiet
  new="$(mktemp -d "$CACHE/new-XXXXXX")"
  trap 'rm -rf "$new"' EXIT
  tar -xzf "$image" -C "$new" --no-same-owner --exclude='dev/*'
  rm -f "$new/etc/resolv.conf"; : > "$new/etc/resolv.conf"
  echo "==> Installing the build tools into Ubuntu $RELEASE"
  # apt as the one user there is; nothing may start.
  inside "$new" /bin/bash -ec 'echo "APT::Sandbox::User \"root\";" > /etc/apt/apt.conf.d/99one-user
    printf "#!/bin/sh\nexit 101\n" > /usr/sbin/policy-rc.d; chmod 755 /usr/sbin/policy-rc.d
    export DEBIAN_FRONTEND=noninteractive
    { apt-get update && apt-get install -y --no-install-recommends build-essential curl ca-certificates patch autoconf automake libtool; } > /tmp/apt.log 2>&1 \
      || { tail -n 30 /tmp/apt.log >&2; exit 1; }'
  chmod 755 "$new"; mv "$new" "$SYSTEM"
  trap - EXIT
fi

inside "$SYSTEM" "$@"
