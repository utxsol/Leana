.PHONY: test-wire test-sandbox check

# Full Agent 2 gate: codec, corpus, firewall, bridge, leana-verify (plain + sanitizers).
test-wire:
	nix develop -c bash corpus/check-all.sh

# Full Agent 3 gate: sandbox red-team suite, contracts, solver oracles.
# Runs inside the pinned toolchain so cadical is on PATH.
test-sandbox:
	nix develop -c bash host/Leana.TacticSandbox.Tests/test-sandbox.sh

check: test-wire test-sandbox
