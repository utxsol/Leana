#!/usr/bin/env bash
# Stands in for `gh` in the tests: releases are directories next to this script's copy.
# The files `visibility` and `failure` there set the reported visibility and force an error.
set -euo pipefail

state=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
echo "$*" >> "$state/calls"

if [[ -f $state/failure ]]; then
  cat "$state/failure" >&2
  exit 4
fi

require_release() {
  if [[ ! -d $state/releases/$1 ]]; then
    echo "release not found" >&2
    exit 1
  fi
}

case "$1 $2" in
  "repo view")
    cat "$state/visibility"
    ;;
  "release view")
    require_release "$3"
    ;;
  "release create")
    mkdir -p "$state/releases"
    mkdir "$state/releases/$3"
    cp "$4" "$state/releases/$3/"
    ;;
  "release download")
    require_release "$3"
    [[ $4 == --pattern && $6 == --output ]]
    cp "$state/releases/$3/$5" "$7"
    ;;
  *)
    echo "unexpected call: $*" >&2
    exit 2
    ;;
esac
