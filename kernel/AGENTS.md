# Kernel (F* and Pulse, trusted)

- Gate: `make -C kernel check`. It checks every module from an empty cache with `--quake 3 --fuel 0 --ifuel 0 --z3rlimit 10`. Do not raise these limits.
- No `admit`, `assume`, `assume val`, `--lax` or `--admit_smt_queries true`. `--report_assumes` misses `assume val`; the source scan catches it. The current count of axioms is zero (`audit/axiom-ledger.md`).
- Scope any solver option with `#push-options` and `#pop-options`.
- `Leana.Spec*.fst` state the meaning; `*.Pulse.fst` implement it. A change to a spec module needs its own review against the frozen section it transcribes.
- Exported entry points accept any input and validate it themselves, because extraction erases refinements.
- `artifacts/kernel/` is generated. Fix the F* source and extract again; never edit it.
- When debugging one proof, check that module alone and read its log by error location. Do not load the full set of proof logs.
