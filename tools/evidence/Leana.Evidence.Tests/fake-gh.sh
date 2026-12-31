#!/usr/bin/env bash
# Stands in for `gh` in the tests: releases are directories next to this script's copy.
# Files there set its behaviour: `visibility` and `immutable` hold the repository settings, and
# `failure` holds an error message that every call then fails with.
set -euo pipefail

state=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)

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
  "api repos/someone/evidence")
    cat "$state/visibility"
    ;;
  "api repos/someone/evidence/immutable-releases")
    cat "$state/immutable"
    ;;
  "release view")
    require_release "$3"
    draft=true
    locked=false
    if [[ -f $state/releases/$3/published ]]; then
      draft=false
      locked=$(cat "$state/immutable")
    fi
    echo "{\"isDraft\":$draft,\"isImmutable\":$locked}"
    ;;
  "release create")
    [[ $5 == --draft ]]
    mkdir -p "$state/releases"
    mkdir "$state/releases/$3"
    cp "$4" "$state/releases/$3/"
    ;;
  "release edit")
    require_release "$3"
    [[ $4 == --draft=false ]]
    touch "$state/releases/$3/published"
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
