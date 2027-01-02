#!/bin/bash
# Fails if a program or library in a folder needs a newer C library than a package
# says it does: such a package installs on an older system and then doesn't work.
#
# Usage: Scripts/check-glibc.sh <folder> <version>      (e.g. build/deb 2.35)
set -euo pipefail
FOLDER="${1:?usage: $0 <folder> <version>}"; MAX="${2:?usage: $0 <folder> <version>}"
bad=0; seen=0
while IFS= read -r -d '' file; do
  [ "$(head -c 4 "$file" | tr -d '\0')" = $'\x7fELF' ] || continue
  seen=$((seen + 1))
  needs="$( { LC_ALL=C grep -aoE 'GLIBC_[0-9]+\.[0-9]+' "$file" || true; } | sed 's/GLIBC_//' | sort -uV | tail -n 1)"
  [ -n "$needs" ] || continue
  [ "$(printf '%s\n' "$needs" "$MAX" | sort -V | tail -n 1)" = "$MAX" ] && continue
  echo "error: $(basename "$file") needs glibc $needs, the package says $MAX: build it with Scripts/in-old-linux.sh" >&2
  bad=1
done < <(find "$FOLDER" -type f -print0)
[ "$seen" -gt 0 ] || { echo "error: no programs in $FOLDER" >&2; exit 1; }
exit $bad
