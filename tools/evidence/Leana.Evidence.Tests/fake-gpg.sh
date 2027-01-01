#!/usr/bin/env bash
# Stands in for `gpg` in the tests: signs with a placeholder and reports every signature as good.
set -euo pipefail
if [[ "$*" == *--verify* ]]; then
  echo 'gpg: Good signature' >&2
  echo '[GNUPG:] GOODSIG 0000000000000000 test'
else
  cat > /dev/null
  echo '[GNUPG:] SIG_CREATED D 1 8 00 0 0' >&2
  printf -- '-----BEGIN PGP SIGNATURE-----\n\ntest\n-----END PGP SIGNATURE-----\n'
fi
