#!/usr/bin/env bash
# Stands in for `chattr +i` and `lsattr` in the tests, which run without root:
#   fake-attributes.sh STATE lock FILE      remembers FILE as immutable in the directory STATE
#   fake-attributes.sh STATE inspect FILE   prints its attributes the way lsattr does
# A file named `broken` in STATE makes `lock` do nothing.
set -euo pipefail

mark=$1/$(sha256sum <<< "$3" | cut -d' ' -f1)

case $2 in
  lock)
    [[ -f $1/broken ]] || touch "$mark"
    ;;
  inspect)
    if [[ -f $mark ]]; then echo "----i---------e------- $3"; else echo "--------------e------- $3"; fi
    ;;
  *)
    exit 2
    ;;
esac
