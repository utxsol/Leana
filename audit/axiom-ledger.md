# Axiom Ledger — Stage 1-4 Verified Kernel (Gate G1)

Per `docs/LTCB-AUDIT.md` section 4, this file enumerates every assumption the kernel's
verification rests on. The target for Phase 1 Window 1A is **zero custom axioms**, and
that target is met.

## F* source assumptions

`grep` over `kernel/*.fst` finds no `assume val`, no `assume (...)`, no `admit ()`, and no
`#push-options` blocks (all modules verify at `--fuel 0 --ifuel 0 --z3rlimit 10` without
local option overrides):

| Form | Occurrences | Status |
|---|---|---|
| `assume val` | 0 | none |
| `assume (...)` | 0 | none |
| `admit ()` / `admit()` | 0 | none |
| `--lax` / `--admit_smt_queries true` | 0 | none |
| Custom axioms (Trusted/Axioms module) | 0 | no such module exists |

Every module is checked with `--report_assumes error`, which turns any residual `assume`
form into a hard error. A negative control confirmed the gate's source scan catches a
smuggled `assume val` that `--report_assumes error` alone accepts (F* exits 0 on a bare
`assume val`); see `audit/kernel-proofs/negative-controls.log`.

## Trusted computing base outside the F* sources

These are the pieces of ATCB-01/02/03 from `docs/LTCB-AUDIT.md` section 2B that this
kernel's assurance rests on:

1. **F* 2026.12.20 + Pulse + Custard** (Nix-pinned in `flake.lock`), including the Z3
   build F* links against. All 27 modules verify with `--report_assumes error
   --fuel 0 --ifuel 0 --z3rlimit 10 --quake 3` from an empty cache; proof stability is
   the `--quake 3` result, judged by exit code.
2. **The F* standard library and Pulse library** as shipped in the pinned F* (`Prims`,
   `FStar.*`, `Pulse.*`): machine-integer semantics, `Seq`, `Array`, the memory model.
   These carry F*'s own upstream assurance, not project proofs.
3. **The functional spec of `.kcert` v1.0** (`kernel/Leana.Spec.*.fst`) is a direct
   transcription of `docs/.kcert.md` sections 1-5 and 8 at tag `v1.0.1-frozen`; the
   soundness of the *kernel* relative to that spec is proved, the spec's own adequacy
   is TCB-04 (root-owned).
4. **The C and F# toolchains** that compile the extraction (Clang 22, .NET 10): the
   extraction is verified, the compilers are trusted.
5. **Custard's C11/F# code generation**: the generated sources are treated as
   read-only artifacts and never hand-edited; the gate regenerates them.

## What acceptance by this kernel does NOT establish

Per the scopes of Phase 1 Window 1A: a certificate the kernel accepts has passed
Stages 1-4 only. It is **not** thereby shown to be well-typed (Stage 5, Gate G2) nor
sBPF-safe (Stage 6, Gate G3). The entry module states this on its first line.
