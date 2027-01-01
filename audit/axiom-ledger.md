# Axiom Ledger — Stage 1-4 Verified Kernel (Gate G1)

Per `docs/LTCB-AUDIT.md` section 4, this ledger records the assumptions underlying the verified
kernel and the static syscall and cost constants of the frozen target. All specifications below
are at **`v1.0.3-frozen`**. Its definitions are not evidence that a later stage is implemented.

## F* source assumptions

All 27 modules use the pinned F* and Z3 with `--report_assumes error --fuel 0 --ifuel 0
--z3rlimit 10 --quake 3`, from an empty cache, judged by exit code. No module has local solver
options or a custom Trusted/Axioms module. The source scan, including an explicit check for the
`assume val` that `--report_assumes` does not catch, gives:

| Form | Occurrences | Status |
|---|---|---|
| `assume val` | 0 | none |
| `assume (...)` | 0 | none |
| `admit ()` / `admit()` | 0 | none |
| `--lax` / `--admit_smt_queries true` | 0 | none |
| Custom axioms (Trusted/Axioms module) | 0 | no such module exists |

The gate's negative control against a smuggled `assume val` is recorded in
`audit/kernel-proofs/negative-controls.log`.

## Trusted computing base outside the F* sources

These are the ATCB-01/02/03 assumptions of `docs/LTCB-AUDIT.md` section 2B:

1. **F* 2026.12.20 + Pulse + Custard**, including its Z3 build, pinned by `flake.lock` and the
   evidence manifest's tool digests and versions.
2. **The pinned F* standard and Pulse libraries** (`Prims`, `FStar.*`, `Pulse.*`), including
   machine-integer, sequence, array and memory semantics. These rely on upstream assurance.
3. **The root-owned formal specification**: `kernel/Leana.Spec.*.fst` transcribes
   `docs/.kcert.md` sections 1-5 and 8 at `v1.0.3-frozen`. The kernel's soundness is proved
   relative to that specification; its adequacy remains TCB-04.
4. **Clang and .NET 10**, which compile the extracted C11/F#, with the recorded versions and
   binary digests.
5. **Custard's C11/F# code generation**. Generated files are read-only build artifacts and are
   deterministically regenerated; the gate never accepts hand-edited extraction.
6. **The small C11 wrapper and F# untrusted shell** are not proof terms. The extracted kernel
   entry validates unrefined inputs; the wrapper enforces bounded reads and scratch allocation,
   exact verdict exit codes, rejected unknown statuses and safe buffer lifetimes. The bridge
   performs explicit boundary validation rather than relying on erased F* refinements.

The F* proofs do not assume the sBPF v3 interpreter, JIT or the architecture of an Agave host.
Differential execution tests compare emitted programs with those targets; they do not make native
execution a new formal axiom, nor substitute for the verified Stage 6 that remains G2 work.

## sBPF v3 SIMD feature matrix at `v1.0.3-frozen`

The specification baseline is SIMD-0500. "Host construction" below is deliberately kept separate
from **verified Stage 6**, which is not implemented yet.

| SIMD | Frozen role and relevant rule | Host construction at G1 | Stage 6 |
|---|---|---|---|
| **0500** | Finalized sBPF v3 baseline; no v2 PQR class, no dynamic frames/gaps, restored v3 encodings. | The LLIR resource limits and sBPF emitter/self-check construct this subset; differential tests exercise it. No proof is claimed from those checks. | **G2, not implemented** |
| **0178** | Static syscalls: `0x85, src=0` and the little-endian Murmur32 hash of the ASCII name; whitelist mask bits. | Static C-ABI name registry and emission below. No dynamic syscall resolver; Rust-ABI CPI excluded in v1.0. | **G2, not implemented** |
| **0189** | Stricter ELF: `EM_BPF`, `e_flags=3`, no dynamic-link sections or runtime relocations, canonical `.rodata`/`.text`. | `Leana.Codegen.SBPF/Elf.fs` and ELF compliance tests construct/reject this format. The emitted-backend check is not a kernel proof. | **G2, not implemented** |
| **0377** | Upstream v3 compatibility: standard ALU/memory encoding, `lddw`, negation/endian and 32-bit branches; PQR removal. Callx remains forbidden by Leana's stricter static subset. | The assembler and independent `BytecodeCheck` admit the listed static subset, canonicalize unused fields, reject PQR and callx, and reject zero divisors/out-of-range shifts. Differential classes test arithmetic and control flow. | **G2, not implemented** |
| **0339** | The active Agave CU schedule used by the CPI rule, notably 946 CU base invocation cost plus translation and callee reserve. | No CPI emission or cost constant is active: LLIR cannot currently express the CPI/pointer-vector argument contract; `worstCaseCost` returns `ValueNone` and emission is refused. | **G2, not implemented** |

Stage 4 carries declared sBPF flags and the syscall mask; accepting it does not validate any of
the above sBPF semantics. `leana-verify`'s success explicitly prints that Stages 5 and 6 were not
checked.

## Exact static syscall name table (LSBPF section 5)

The host uses standard MurmurHash3_x86_32 initialized to seed 0, little-endian 4-byte chunks,
rotations/multipliers and the final avalanche of `Leana.Codegen.SBPF/Murmur3.fs`. It emits the
unsigned 32-bit result into slot bytes 4..7 in little-endian byte order, as `uint32 {hash}`
below. For example, `sol_log_` emits `85 00 00 00 bd 59 75 20`, and `abort` emits
`85 00 00 00 11 1a fc b6`.

| Bit | ASCII syscall name | Murmur32 (`0x`, little-endian in instruction) |
|---:|---|---:|
| 0 | `sol_log_` | `0x207559bd` |
| 1 | `sol_log_64_` | `0x5c2a3178` |
| 2 | `sol_log_compute_units_` | `0x52ba5096` |
| 3 | `sol_memcpy_` | `0x717cc4a3` |
| 4 | `sol_memmove_` | `0x434371f8` |
| 5 | `sol_memcmp_` | `0x5fdcde31` |
| 6 | `sol_memset_` | `0x3770fb22` |
| 7 | `sol_invoke_signed_c` | `0xa22b9c85` |
| 8 | `sol_create_program_address` | `0x9377323c` |
| 9 | `sol_try_find_program_address` | `0x48504a38` |
| 10 | `sol_sha256` | `0x11f49d86` |
| 11 | `sol_keccak256` | `0xd7793abb` |
| 12 | `sol_blake3` | `0x174c5122` |
| 13 | `sol_get_clock_sysvar` | `0xd56b5fe9` |
| 14 | `sol_get_rent_sysvar` | `0xbf7188f6` |
| 15 | `sol_set_return_data` | `0xa226d3eb` |
| 16 | `sol_get_return_data` | `0x5d2245e4` |
| 17 | `abort` | `0xb6fc1a11` |

All 18 hashes are distinct, checked by `Leana.Codegen.SBPF.Tests/ElfTests.fs` and by independent
re-encoding in the emitter's post-emit check. Bits 18–63 are reserved and zero.

The frozen table's bit 17 is labelled `abort / sol_panic_`, but **the current host's exact
18-name table selects only `abort`**. Its `name`, `bit` and `Murmur3.hash` functions have no
`sol_panic_` mapping, and the host provides no file/line metadata or CU formula for it. This is a
current implementation boundary, not permission to add another hash to Stage 6 before its v1.0
profile is specified. `sol_invoke_signed_rust` is likewise intentionally excluded by LSBPF.

## Stage 6 CU cost ledger (LSBPF section 6)

**No Stage 6 CU constants are implemented in the verified kernel at all.** Stage 6 is a
**G2** requirement, not G1 or G3. There is no `Leana.SBPF.Pulse`, no verified sBPF CFG/CU
analysis and no verified `max_cu_budget` assertion today. Stage 5 typing, linearity and goal
binding are also still **G2**, not implemented by the Stages 1-4 verifier.

The following are therefore the **frozen target constants**, with the host's current, unverified
compiler status; they are not certified assumptions and not an assertion of Stage 6 completion.

| Frozen category/cost rule | Exact value or formula | Current host status |
|---|---|---|
| Standard sBPF instruction | 1 CU per executed instruction | Host sBPF CU analysis charges 1; unverified |
| `lddw` | 1 CU per logical instruction, not 2 for its two slots | Host analysis counts one; unverified |
| Internal call and return | 1 CU for the call plus callee bound; return emits as 1 CU | Host priced CFG adds instruction and callee costs; unverified |
| `sol_log_` | `max(100, byte_len)` | Host formula exists |
| `sol_log_64_`, `sol_log_compute_units_` | 100 flat | Host formula exists |
| `sol_memcpy_`, `sol_memmove_`, `sol_memcmp_`, `sol_memset_` | `max(10, floor(byte_len / 250))` | Host formula exists for the bulk memory contract |
| CPI `sol_invoke_signed_c` | **946 base** plus account/data translation overhead and caller-declared callee CU reserve, per active SIMD-0339 | **No active constant/emission:** argument contract and `worstCaseCost` are `ValueNone`; compiler refuses if reached |
| PDA `sol_create_program_address` | **1,500** per invocation | **No active constant/emission:** contract and cost `ValueNone` |
| PDA `sol_try_find_program_address` | **1,500 × max_bumps**, with worst-case **384,000 = 256 × 1,500** if unbounded | **No active constant/emission:** contract and cost `ValueNone` |
| `sol_sha256`, `sol_keccak256`, `sol_blake3` | **85 base + Σ max(10, floor(slice_len / 2))** over each input slice | **No active constant/emission:** pointer-vector contract and cost `ValueNone` |
| `sol_get_clock_sysvar` | **140 = 100 + 40** | Host formula exists |
| `sol_get_rent_sysvar` | **124 = 100 + 24** | Host formula exists |
| `sol_set_return_data` | `100 + floor(len / 250)` | Host formula exists |
| `sol_get_return_data` | `100 + floor((max_len + 32) / 250)` | Host formula exists |
| `abort` | **0** syscall metering (execution terminates) | Host formula returns `ValueSome 0`; its separate syscall-argument contract is `ValueNone` (`trap_abort` handles divergence) |
| `sol_panic_` | Proven file-name byte length under the frozen target | **Not in the host name table; not emittable; no host formula** |

The host's resource validation checks each declared `MaxCu` against `Limits.MaxCu` (**1,400,000**),
and `SbpfCompiler.checkClaims` checks the emitted worst-case cost against that declaration. These
are **not a verified Stage 6 `max_cu_budget` proof**. The default 200,000 CU per instruction is the
specification's runtime context, not a kernel constant. The host's CU arithmetic detects overflow
(`WorstCase`), scans actual emitted instruction listings, and refuses unsupported syscalls before
emitting. However, the sBPF CU-bound comparison with Agave is a **differential test**, not a proof
or a Stage 6 replacement.

## Release-boundary statement

The complete specification-to-proof traceability index and two independent-machine
reproducibility attestation are G3 release requirements under the user's 2027-01-01 ruling; they
are not claimed by this G1 ledger. A G1 completion claim still requires accurate exact-digest
manifests, complete fresh-clone gates, final independent review and evidence validation.

Acceptance by the present kernel establishes **Stages 1-4 only**. It does not establish Stage 5
well-typedness, Stage 6 sBPF safety, sound CU bounds, or safe execution under every Mainnet
future change. Stage 6 and its formal CU cost ledger remain **G2** work.
