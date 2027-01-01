.PHONY: test-wire test-sandbox test-evidence assert-clean check

# Full Agent 2 gate: codec, corpus, firewall, bridge, leana-verify (plain + sanitizers).
test-wire:
	nix develop -c bash corpus/check-all.sh

# Full Agent 3 gate: sandbox red-team suite, contracts, solver oracles.
# Runs inside the pinned toolchain so cadical is on PATH.
test-sandbox:
	nix develop -c bash host/Leana.TacticSandbox.Tests/test-sandbox.sh

# Tests of the evidence archive tool and of what the kernel gate logs. Archiving a gate is a
# separate, explicit step: see audit/README.md.
test-evidence:
	nix develop -c dotnet test tools/evidence/Leana.Evidence.Tests -c Release -p:RestoreLockedMode=true --nologo
	bash tools/evidence/test-kernel-logs.sh
	bash tools/evidence/test-c-sloc.sh

# Gates write only to ignored paths; CI runs this after each of them.
assert-clean:
	@git status --porcelain
	@test -z "$$(git status --porcelain)"

check: test-wire test-sandbox test-evidence
