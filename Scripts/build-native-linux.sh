#!/bin/bash
# Builds the two native libraries the C# app P/Invokes, for the Linux machine
# this runs on (x86_64 or aarch64), into Vendor/linux/<arch>/:
#   - ft8lib.so    the vendored ft8_lib + kissfft (Sources/CFT8Lib) behind
#                  Apps/Windows/Tools/ft8native/ft8win.c — the Linux
#                  counterpart of build-ft8lib.ps1.
#   - ftx1rade.so  FreeDV RADE V1 behind Scripts/rade/ftx1_rade.h — the Linux
#                  counterpart of build-rade.sh, whose pinned commits and
#                  sha256s it reads, so there is one place to change them.
# See build-rade.sh for what goes into RADE and why.
#
# Usage: Scripts/build-native-linux.sh [ft8|rade]   (default: both)
# Needs: gcc g++ make, and for RADE also curl patch autoconf automake libtool.
set -euo pipefail

WHAT="${1:-all}"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
OUT_DIR="$REPO_ROOT/Vendor/linux/$(uname -m)"
CACHE="$REPO_ROOT/releases/rade-sources"
mkdir -p "$OUT_DIR"
WORK="$(mktemp -d -t build-native-XXXXXX)"
trap 'rm -rf "$WORK"' EXIT

need() {
  for tool in "$@"; do
    command -v "$tool" >/dev/null || {
      echo "error: $tool not found (sudo apt install build-essential curl patch autoconf automake libtool)" >&2
      exit 1; }
  done
}

# RADE's weight tables are large sources: about one job per 700 MB available.
JOBS=$(awk '/MemAvailable/ {print int($2 / 700000)}' /proc/meminfo)
[ "$JOBS" -lt 1 ] && JOBS=1
[ "$JOBS" -gt "$(nproc)" ] && JOBS=$(nproc)

build_ft8() {
  need gcc
  local src="$REPO_ROOT/Sources/CFT8Lib" tools="$REPO_ROOT/Apps/Windows/Tools/ft8native"
  echo "==> ft8lib.so"
  gcc -std=gnu11 -O2 -fPIC -shared -w -fvisibility=hidden \
    -include "$tools/ft8win_config.h" -I"$src" -I"$src/common" -I"$src/ft8" \
    "$src"/ft8/*.c "$src/common/monitor.c" "$src"/fft/*.c "$tools/ft8win.c" \
    -Wl,--no-undefined -lm -o "$OUT_DIR/ft8lib.so"
  cp "$src/LICENSE-ft8lib.txt" "$src/fft/LICENSE-kissfft.txt" "$OUT_DIR/"
}

fetch() {
  local url="$1" file="$CACHE/$2" expected="$3"
  mkdir -p "$CACHE"
  if [ ! -f "$file" ]; then
    echo "==> Downloading $2"
    curl -fsSL -o "$file.part" "$url"
    mv "$file.part" "$file"
  fi
  echo "$expected  $file" | sha256sum --check --quiet
}

build_rade() {
  need gcc g++ make curl patch autoreconf automake libtoolize
  # The pins, from the Mac script.
  eval "$(grep -E '^(RADE|OPUS|OPUS_MODEL|BACKEND)_(COMMIT|SHA256)=' "$REPO_ROOT/Scripts/build-rade.sh")"
  fetch "https://github.com/freedv/rade_c/archive/$RADE_COMMIT.tar.gz" "rade_c-$RADE_COMMIT.tar.gz" "$RADE_SHA256"
  fetch "https://github.com/xiph/opus/archive/$OPUS_COMMIT.tar.gz" "opus-$OPUS_COMMIT.tar.gz" "$OPUS_SHA256"
  fetch "https://media.xiph.org/opus/models/opus_data-$OPUS_MODEL_SHA256.tar.gz" "opus_data-$OPUS_MODEL_SHA256.tar.gz" "$OPUS_MODEL_SHA256"
  fetch "https://github.com/freedv/freedv-backend/archive/$BACKEND_COMMIT.tar.gz" "freedv-backend-$BACKEND_COMMIT.tar.gz" "$BACKEND_SHA256"

  local wrapper="$REPO_ROOT/Scripts/rade" rade="$WORK/rade_c-$RADE_COMMIT"
  local backend="$WORK/freedv-backend-$BACKEND_COMMIT" opus="$WORK/opus" obj="$WORK/obj"
  local text="$WORK/text/pipeline"
  mkdir -p "$opus" "$obj" "$text" "$WORK/text/util/logging"
  tar -xzf "$CACHE/rade_c-$RADE_COMMIT.tar.gz" -C "$WORK"
  tar -xzf "$CACHE/freedv-backend-$BACKEND_COMMIT.tar.gz" -C "$WORK"
  tar -xzf "$CACHE/opus-$OPUS_COMMIT.tar.gz" -C "$opus" --strip-components 1
  cp "$CACHE/opus_data-$OPUS_MODEL_SHA256.tar.gz" "$opus/"

  # Same lists as build-rade.sh.
  local rade_sources=(rade_api.c rade_enc.c rade_dec.c rade_enc_data.c rade_dec_data.c
                      rade_dsp.c rade_ofdm.c rade_bpf.c rade_acq.c rade_tx.c rade_rx.c)
  local text_sources=(rade_text.cpp ldpc_encode.cpp ldpc_decode.cpp)
  cp "$wrapper/ulog.h" "$WORK/text/util/logging/ulog.h"
  for f in "${text_sources[@]}" rade_text.h ldpc_encode.h ldpc_decode.h HRA_56_56.h; do
    cp "$backend/src/pipeline/$f" "$text/"
  done

  echo "==> Opus ($JOBS jobs)"
  (
    cd "$opus"
    patch -s dnn/nnet.h < "$rade/src/opus-nnet.h.diff"
    patch -s dnn/nnet.c < "$rade/src/opus-nnet.c.diff"
    # autogen.sh finds the model tarball already in place (checked above).
    ./autogen.sh > autogen.log 2>&1 || { tail -40 autogen.log >&2; exit 1; }
    ./configure --with-pic --enable-osce --enable-dred --disable-shared \
      --disable-doc --disable-extra-programs CFLAGS="-O2" \
      > configure.log 2>&1 || { tail -40 configure.log >&2; exit 1; }
    make -j"$JOBS" > make.log 2>&1 || { tail -40 make.log >&2; exit 1; }
  )

  echo "==> ftx1rade.so"
  local flags="-O3 -DNDEBUG -fPIC -w -I$rade/src -I$opus/include -I$opus/dnn -I$opus/celt -I$opus -I$text -I$wrapper"
  {
    for f in "${rade_sources[@]}"; do echo "gcc -std=gnu11 $flags -c $rade/src/$f -o $obj/${f%.c}.o"; done
    for f in "${text_sources[@]}"; do echo "g++ -std=gnu++17 $flags -c $text/$f -o $obj/${f%.cpp}.o"; done
    for f in ftx1_rade rade_v2_stubs; do echo "gcc -std=gnu11 $flags -c $wrapper/$f.c -o $obj/$f.o"; done
  } | xargs -P "$JOBS" -I{} sh -c '{}'
  # Export the wrapper's functions only.
  echo '{ global: ftx1_rade_*; local: *; };' > "$WORK/exports.map"
  g++ -shared -s -static-libstdc++ -static-libgcc -Wl,--no-undefined -Wl,--gc-sections \
    -Wl,--version-script="$WORK/exports.map" "$obj"/*.o "$opus/.libs/libopus.a" -lm \
    -o "$OUT_DIR/ftx1rade.so"
  cp "$rade/LICENSE" "$OUT_DIR/LICENSE-rade_c.txt"
  cp "$opus/COPYING" "$OUT_DIR/LICENSE-opus.txt"
  cp "$backend/LICENSE" "$OUT_DIR/LICENSE-freedv-backend.txt"
}

case "$WHAT" in
  ft8) build_ft8 ;;
  rade) build_rade ;;
  all) build_ft8; build_rade ;;
  *) echo "usage: $0 [ft8|rade]" >&2; exit 2 ;;
esac
ls -l "$OUT_DIR"/*.so
