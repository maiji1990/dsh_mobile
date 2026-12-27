#!/usr/bin/env bash
# Keep the lookup order and revision check in sync with resolve-ndk.ps1.
set -euo pipefail
revision="$1"
props="$(cd "$(dirname "$0")" && pwd)/local.properties"

prop() {
  local line bs='\'
  [[ -f "$props" ]] || return 0
  while IFS= read -r line || [[ -n "$line" ]]; do
    [[ "$line" == "$1="* ]] || continue
    line="${line#*=}"
    line="${line%$'\r'}"
    line="${line//${bs}:/:}"
    printf '%s' "${line//${bs}${bs}/${bs}}"
    return
  done < "$props"
}

matches_revision() {
  [[ -n "$1" && -f "$1/source.properties" ]] || return 1
  awk -v expected="$revision" '
    /^[[:space:]]*Pkg\.Revision[[:space:]]*=/ {
      sub(/^[^=]*=[[:space:]]*/, ""); sub(/[[:space:]]+$/, "")
      count++
      revision = $0
    }
    END { exit !(count == 1 && revision == expected) }
  ' "$1/source.properties"
}

ndk="$(prop ndk.dir)"
if [[ -z "$ndk" ]]; then
  if matches_revision "${ANDROID_NDK_HOME:-}"; then
    printf '%s\n' "$ANDROID_NDK_HOME"
    exit 0
  fi
  sdk="$(prop sdk.dir)"
  sdk="${sdk:-${ANDROID_HOME:-}}"
  if [[ -n "$sdk" ]]; then ndk="$sdk/ndk/$revision"; fi
fi
if ! matches_revision "$ndk"; then
  echo "NDK $revision not found or source.properties has a different Pkg.Revision (ndk.dir / ANDROID_NDK_HOME / sdk.dir / ANDROID_HOME)" >&2
  exit 1
fi
printf '%s\n' "$ndk"
