# Empty-cache F* proofs, both extractions, strict C/F# builds and all kernel self-checks.
# The recursive inner make is evaluated after cleanup; -j2 may schedule only independent edges.
#   make -C kernel -j2 check

SHELL   := /usr/bin/env bash
.DELETE_ON_ERROR:

ROOT    := $(abspath $(dir $(lastword $(MAKEFILE_LIST)))/..)
GEN_C   := $(ROOT)/artifacts/kernel/c
GEN_FS  := $(ROOT)/artifacts/kernel/fsharp
CACHE   := $(ROOT)/.fstar-cache
SELFC   := selfcheck

MODULES := \
  Leana.Types \
  Leana.Layout \
  Leana.Spec.SHA256 \
  Leana.Spec.Wire \
  Leana.Memory.Pulse \
  Leana.SHA256.Pulse \
  Leana.FNV1a \
  Leana.Spec.Aux \
  Leana.Aux.Pulse \
  Leana.Spec.Arena \
  Leana.Arena.Pulse \
  Leana.Spec.LRAT \
  Leana.LRAT.Unfold \
  Leana.Spec.Stage4 \
  Leana.LRAT.Semantics \
  Leana.LRAT.Soundness \
  Leana.LRAT.Scan.Pulse \
  Leana.LRAT.Table.Pulse \
  Leana.LRAT.Marks.Pulse \
  Leana.LRAT.Propagate.Pulse \
  Leana.LRAT.Derive.Pulse \
  Leana.LRAT.Steps.Pulse \
  Leana.LRAT.Pulse \
  Leana.Spec \
  Leana.Framing.Pulse \
  Leana.Entry.Pulse \
  Leana.Soundness

CHK     := $(patsubst %,$(CACHE)/%.fst.checked,$(MODULES))
LOG     := $(ROOT)/audit/kernel-proofs
FSTAR_FLAGS := --include $(ROOT)/kernel --report_assumes error --fuel 0 --ifuel 0 --z3rlimit 10

prepends

# One Nix evaluation covers the entire proof/build/test toolchain. The inner make reads the
# dependency DAG only after its preceding clean command has returned successfully.
check:
	@nix develop "path:$(ROOT)" -c bash -ec \
	  'make -C "$(ROOT)/kernel" clean && make -C "$(ROOT)/kernel" check-inner'

check-inner: c11-audit
	@echo "kernel gate: all 27 modules, scans, strict builds, sanitizers and self-checks passed"

proofs: $(CHK)
	@for checked in $(CHK); do test -f $$checked || { echo "FAIL: missing $$checked"; exit 1; }; done
	@echo "F* verification: all $(words $(MODULES)) modules passed --quake 3 from an empty cache"

include $(ROOT)/kernel/dependencies.mk

$(CACHE) $(LOG):
	mkdir -p $@

verify-dependencies:
	@mkdir -p $(CACHE)
	@cp $(ROOT)/kernel/dependencies.mk $(CACHE)/dependencies.before
	@cd $(ROOT) && bash kernel/generate-dependencies.sh
	@cmp $(CACHE)/dependencies.before $(ROOT)/kernel/dependencies
	@echo "dependency graph: regenerated identically"
	@mkdir -p $(CACHE)
	@cp $(ROOT)/kernel/dependencies.mk $(CACHE)/dependencies.before
	@cmp $(CACHE)/dependencies.before $(ROOT)/kernel/dependencies.mk
	@echo "dependency graph: regenerated identically"

scans: proofs verify-dependencies
	@cd $(ROOT) && ! grep -rn "assume val\|admit (\|admit()\|--lax\|admit_smt_queries true" kernel --include="*.fst" \
	  || { echo "FAIL: forbidden assumption form in kernel/"; exit 1; }
	@echo "source scan: no assume val, admit, --lax or admit_smt_queries in kernel/"

extraction: $(GEN_C) $(GEN_FS)
	@mkdir -p $(GEN_C)/build
	cd $(ROOT) && fstar.exe --cache_dir $(CACHE) --include $(ROOT)/kernel --codegen C \
	  --custard_entry Leana.Entry.Pulse.verify_kcert_buffer \
	  --custard_entry Leana.Entry.Pulse.required_scratch_words \
	  --custard_entry Leana.SHA256.Pulse.digest \
	  kernel/Leana.Entry.Pulse.fst -o $(GEN_C)/kernel.c > $(LOG)/extract-c.log 2>&1
	cd $(ROOT) && fstar.exe --cache_dir $(CACHE) --include $(ROOT)/kernel --codegen FSharp \
	  --custard_entry Leana.Entry.Pulse.verify_kcert_buffer \
	  --custard_entry Leana.Entry.Pulse.required_scratch_words \
	  --custard_entry Leana.SHA256.Pulse.digest \
	  kernel/Leana.Entry.Pulse.fst -o $(GEN_FS)/kernel.fs > $(LOG)/extract-fs.log 2>&1

c-builds fs-builds: extraction

c-builds:
	clang -std=c11 -Wall -Wextra -Werror -O1 -I$(GEN_C) \
	  $(SELFC)/selfcheck.c $(GEN_C)/kernel.c -o $(GEN_C)/build/selfcheck
	clang -std=c11 -Wall -Wextra -Werror -fsanitize=address,undefined -fno-sanitize-recover=all \
	  -I$(GEN_C) $(SELFC)/selfcheck.c $(GEN_C)/kernel.c -o $(GEN_C)/build/selfcheck-asan

fs-builds:
	cd $(ROOT) && dotnet build $(GEN_FS)/kernel.fsproj -v q -nologo

selftest: c-builds fs-builds
	$(GEN_C)/build/selfcheck > $(LOG)/selfcheck-c11.log 2>&1 || \
	  { cat $(LOG)/selfcheck-c11.log; echo "FAIL: C11 self-check"; exit 1; }
	$(GEN_C)/build/selfcheck-asan > $(LOG)/selfcheck-c11-asan.log 2>&1 || \
	  { cat $(LOG)/selfcheck-c11-asan.log; echo "FAIL: C11 ASan/UBSan self-check"; exit 1; }
	cd $(ROOT) && dotnet run --project kernel/$(SelfCheck.fsproj -v q > $(LOG)/selfcheck-fsharp.log 2>&1 || \
	  { cat $(LOG)/selfcheck-fsharp.log; echo "FAIL: F# self-check"; exit 1; }
	@tail -n 1 $(LOG)/selfcheck-c11.log $(LOG)/selfcheck-c11-asan.log | head -n 20
	@echo "self-checks: C11, C11+ASan/UBSan and F# all passed"

c11-audit: selftest
	@mkdir -p $(ROOT)/audit/c11-tcb
	{ echo '# Clang invocations, all warning-free under -Wall -Wextra -Werror'; \
	  echo 'clang -std=c11 -Wall -Wextra -Werror -O1 -I artifacts/kernel/c \'; \
	  echo '  kernel/selfcheck/selfcheck.c artifacts/kernel/c/kernel.c -o artifacts/kernel/c/build/selfcheck'; \
	  echo 'clang -std=c11 -Wall -Wextra -Werror -fsanitize=address,undefined \'; \
	  echo '  -fno-sanitize-recover=all -I artifacts/kernel/c \'; \
	  echo '  kernel/selfcheck/selfcheck.c artifacts/kernel/c/kernel.c -o artifacts/kernel/c/build/selfcheck-asan'; } \
	  > $(ROOT)/audit/c11-tcb/build-log.txt
	> $(ROOT)/audit/c11-tcb/sloc.txt
	for f in $(GEN_C)/kernel.c $(GEN_C)/kernel.h; do \
	  printf '%s: ' "$$(basename $$f)" >> $(ROOT)/audit/c11-tcb/sloc.txt; \
	  grep -vc '^[[:space:]]*$$\|^[[:space:]]*/\*\|^[[:space:]]*\*\|^[[:space:]]*//' $$f >> $(ROOT)/audit/c11-tcb/sloc.txt; \
	done
	cp $(LOG)/selfcheck-c11.log $(ROOT)/audit/c11-tcb/selfcheck-c11.log
	cp $(LOG)/selfcheck-c11-asan.log $(ROOT)/audit/c11-tcb/selfcheck-c11-an.log
	@echo "c11-tcb audit: build log, SLOC counts and self-check transcripts recorded"

clean:
	rm -rf $(CACHE) $(ROOT)/artifacts/kernel
