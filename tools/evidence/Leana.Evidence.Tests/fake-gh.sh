#!/usr/bin/env bash
# Stands in for `gh` in the tests: releases are directories next to this script's copy.
# Files there set its behaviour: `visibility` and `immutable` hold the repository settings,
# `failure` holds an error message that every call then fails with, and `delay` slows `create`.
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
  "api repos/someone/evidence/releases?per_page=100")
    [[ $3 == --paginate && $4 == --jq ]]
    tag=${5#*'tag_name == "'}
    tag=${tag%%'"'*}
    for release in "$state/releases/$tag" "$state/releases/$tag".dup-*; do
      if [[ -d $release ]]; then echo "${release##*/}"; fi
    done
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
    if [[ -f $state/delay ]]; then sleep 1; fi
    # GitHub accepts another draft under a tag that already has one.
    release=$state/releases/$3
    mkdir "$release" 2> /dev/null || release=$(mktemp -d "$release.dup-XXXXXX")
    cp "$4" "$release/"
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
