Leana Trusted Computing Base Audit Manifest & v1.0 Release Checklist (LTCB-AUDIT v1.0) establishes the exact security boundary of a certified Leana v1.0 build. By dual-extracting a single verified F* + Pulse kernel into both in-process .NET 10 F# and a freestanding C11 binary (leana-verify), Leana achieves a two-tier trust model: interactive development runs at .NET JIT speed, while final production certification strips .NET, user tactics, external solvers, and the entire F# compiler out of the deployment Trusted Computing Base.
1. Comparative TCB Architecture: Leana Standalone C11 vs. Lean 4 vs. Standard F*
Security auditors must distinguish between two separate trust questions: Deployment TCB (what software must be trusted when checking a finished proof and binary before Solana deployment) and Assurance TCB (what tools were used to verify the checker itself).
| TCB Dimension | Leana Standalone C11 (leana-verify) | Lean 4 (with lean-svm / bv_decide) | Standard F* (Low* / Pulse Workflow) |
|---|---|---|---|
| Final Authoritative Verifier | Freestanding C11 binary (leana-verify), zero GC, zero .NET CLR | Small hand-written C++ proof kernel (plus optional independent checkers) | Full F* compiler, normalizer, VC generator, and Z3 (~500K+ LOC) |
| SMT / SAT Solver in Deployment TCB | No. CaDiCaL and cvc5 are untrusted oracles; leana-verify checks binary LRAT certificates directly | No for core proofs; bv_decide brings Lean's compiler/runtime into TCB via ofReduceBool for LRAT reduction | Yes. Z3 is directly trusted without kernel proof reconstruction |
| Host Language & Compiler in Deployment TCB | No for sBPF v3. F# parser, elaborator, JIT tactics, LLIR, and Leana.Codegen.SBPF sit outside the TCB | No for elaborator and tactics; certified lowering proofs reside in the kernel | Yes. KaRaMeL / Custard extraction and downstream C/Rust compiler are trusted |
| Kernel Correctness Basis | Dual Guarantee: Machine-checked in F* + Pulse (Assurance TCB) and compact, flat-array C11 inspectable directly by human auditors (Deployment TCB) | Human-audited C++ kernel + independent third-party re-implementations | Trusted F* typechecker + Z3 + extractor |
| Target Binary Binding (sBPF v3) | leana-verify directly parses the deployable SIMD-0189 .so and checks byte-exact .text/.rodata parity plus Stage 6 sandbox and CU invariants | Verified compiler emits certified .so directly from Lean | Relies on unverified Clang/LLVM lowering from extracted C to sBPF |
| Native Host Target Trust (x86-64 v1.0) | Stage 5 math verified by leana-verify; machine-code equivalence grounded by LX64-ABI binary audit + cross-target differential testing (explicit v1.0 caveat) | Verified JIT (lean-svm-jit) proves x86-64 lowering in Lean | Relies on unverified Clang/rustc backend |
The Core Auditor Choice in Leana
Because Custard emits small, freestanding, flat-array C11 with zero runtime library dependencies, an external auditor has two independent ways to establish trust in leana-verify:
 * Minimal Deployment TCB Path (Lean-Equivalence Mode): Audit the generated C11 leana-verify source directly. Under this path, F*, Z3, and Custard drop completely out of the TCB, leaving only a compact C11 checker, Clang, and the formal ISA specification.
 * Verified Assurance TCB Path (Proof-Driven Mode): Trust the pinned F* + Pulse + Z3 + Custard build pipeline (0 admits) to guarantee that leana-verify refines Leana.Spec, focusing manual review solely on Leana.Spec and the C11 CLI framing wrapper.
2. Complete Enumeration of Trusted Components (In-TCB Inventory)
Every component whose defect could cause leana-verify to falsely emit exit code 0 (0x0000, OK_VERIFIED) for an unsound proof or unsafe Solana binary is listed below.
2A. Mandatory Deployment TCB (Required to Trust leana-verify)
| ID | Trusted Component | Exact Scope & Responsibility | Primary Mitigation / Audit Control |
|---|---|---|---|
| TCB-01 | Generated C11 Kernel (Leana.Entry.Pulse C11) | Executes .kcert Stages 1–6 (header/framing, Aux Pool walk, DAG acyclicity, binary LRAT RUP/RAT verification, LCTT v1.0 QTT + NbE typechecking, and LSBPF v1.0 sandbox/CU checking) | Proved memory-safe and sound in F* + Pulse; compiled under Clang -Wall -Wextra -Werror; tested under ASan/UBSan across 100,000+ fuzzed inputs |
| TCB-02 | Standalone C11 CLI & ELF Binder (leana-verify) | Reads .kcert and .so bytes from disk, validates SIMD-0189 ELF headers and 1-/2-segment layout (LELF-ABI v1.0), verifies byte-exact .text/.rodata match against .kcert Section 4, and maps status codes to OS exit codes | Minimal freestanding C11 wrapper with zero dynamic allocation beyond exact bounded file buffers; audited line-by-line |
| TCB-03 | Cryptographic Digest Primitive (SHA-256) | Verifies .kcert header payload_sha256 against bytes 0x40 to EOF (0x0108). (Note: Arena hash32 FNV-1a is solely an integrity/hash-consing digest and carries zero cryptographic soundness assumption.) | Verified HACL*/EverCrypt-grade C11 SHA-256 implementation tested against NIST KAT vectors |
| TCB-04 | Core Logical & Bit-Blasting Spec (LCTT v1.0) | Logical consistency of the predicative universe hierarchy (Prop, Type 0..63), proof irrelevance, subsingleton elimination, QTT @0/@1/@ω semiring rules, and deterministic Stage 5 CNF bit-blasting for 0x0C LRAT obligations | Kept minimal and aligned with standard published QTT and Martin-Löf metatheory; formally reviewed in the Audit Spec Binder |
| TCB-05 | Solana sBPF v3 ISA & CU Schedule (LSBPF v1.0) | Formal encoding of SIMD-0500, SIMD-0178 (Murmur32 syscall table), SIMD-0189, SIMD-0377, SIMD-0339 (946 CU CPI base), .rodata address-zero null-guard, and Sealevel write-back assumptions | Continuously validated against real Agave/LiteSVM via 10,000+ leana-diff runs proving bit-exact state parity and actual_agave_cu ≤ proven_max_cu |
| TCB-06 | C11 Compiler & Verification Host OS | Pinned Clang C11 compiler building leana-verify, minimal libc file IO, Linux kernel, and host CPU | Pinned compiler hashes; clean-room reproducible builds; optional second-compiler cross-check (GCC vs. Clang) on leana-verify |
| TCB-07 | Target Execution Environment | Solana Mainnet Agave validator runtime (for deployed sBPF v3 .so) or Linux AMD64 kernel/loader (for native x86-64 .o/.so) | External consensus/OS boundary explicitly documented as a platform assumption |
| TCB-08 | x86-64 Lowering Gap (Native Target Only) | In v1.0, leana-verify certifies Stage 5 math and X64_LOWER_MAP metadata, not x86-64 machine-code semantics directly. Therefore, native x86-64 builds temporarily trust Leana.Codegen.X64 and lld | Mitigated by LX64-ABI v1.0 automated binary disassembly audit and 10,000+ sBPF-vs-x86-64 cross-target differential tests; strictly excluded from Solana on-chain deployment TCB |
2B. Build-Time Assurance TCB (Trusted Only If Skipping Manual C11 Code Review)
| ID | Build-Time Component | Exact Role | Isolation Boundary |
|---|---|---|---|
| ATCB-01 | F* Typechecker & Pulse Elaborator | Verifies Leana.Spec and Leana.Entry.Pulse under --admit_smt_queries false, --fuel 0 --ifuel 0, --quake 3 from an empty cache | Runs strictly at kernel build time; zero F* runtime ships in leana-verify |
| ATCB-02 | Pinned Z3 SMT Solver | Discharges Pulse separation-logic and arithmetic verification conditions during make check | Never linked into leana-verify, leanac, or user proof verification; pinned exact binary; proof stability checked with --quake 3 from an empty cache |
| ATCB-03 | Custard C11 Extractor (--codegen C) | Translates verified Pulse ASTs into freestanding C11 source files | Output C11 is human-readable, diffable across releases, and validated by parity and sanitizer suites |
3. Complete Enumeration of Untrusted Components (Explicitly Outside the Final TCB)
A bug, logic flaw, or active compromise in any component below cannot forge a valid .kcert + .so pair accepted by standalone C11 leana-verify. At worst, a defect causes compilation failure, an incorrect IDE display, or a deterministic non-zero rejection code from leana-verify.
| Untrusted Component | Role in Leana | Why It Cannot Compromise Final Soundness |
|---|---|---|
| .NET 10 CLR, JIT, GC & F# Compiler (fsc) | Runs the host compiler, IDE server, and tactic engine | Completely absent from the standalone C11 leana-verify binary |
| Custard F# In-Process Kernel (Leana.Kernel.Extracted) | Provides fast interactive proof checking for leana-lsp and leanac | Treated as an untrusted convenience accelerator; final certification requires external C11 leana-verify, and CI enforces 100% parity (0x0602 guard) |
| Host Firewall (Leana.KernelBridge & Leana.Wire) | Serializes .kcert payloads and performs defensive array copies | Any framing bug, truncation, or digest error is caught independently by leana-verify Stage 1 (0x0101–0x0108) |
| Surface Frontend & Elaborator (Leana.Frontend) | Lexing, parsing, implicit resolution, trait search, QTT inference, pattern-match desugaring | Produces candidate untrusted Arena graphs only; every universe, de Bruijn, QTT, and NbE invariant is re-verified from scratch in Stage 5 (0x0301–0x0309) |
| Sandboxed JIT Tactic Engine (Leana.TacticSandbox) | Compiles user tactics via PersistedAssemblyBuilder, ILVerify, and collectible AssemblyLoadContext | Protected against host compromise by the 4-layer sandbox, and completely incapable of forging kernel verdicts because tactics emit only unverified proof states |
| External SAT/SMT Oracles (CaDiCaL, cvc5) | Solves bitvector and arithmetic subgoals | Every solver claim must arrive as an explicit binary LRAT certificate re-checked step-by-step in Stage 4 (0x0401–0x0408) |
| Compiler CLI & IDE Server (leanac, leana-lsp) | Orchestrates builds and interactive goal panels | Pure user-facing tooling with zero certificate-minting authority |
| LLIR v1.0 Validator & Leana.Codegen.SBPF | Lowers verified core terms into sBPF v3 bytecode and SIMD-0189 ELF .so | Emitted .so is independently parsed and re-verified byte-for-byte against .kcert Stage 6 (0x0501–0x0508) inside leana-verify |
| Differential Harness (leana-diff & LiteSVM) | Fuzzes consensus and cross-target parity in CI | Testing oracle only; strengthens confidence in TCB-05 and TCB-08 without entering production verification |
4. External Audit Artifact Package (Third-Party Handoff)
Every tagged v1.0.0 release publishes a self-contained, cryptographically signed External Audit Bundle enabling independent security firms, protocol teams, and Solana validators to verify every claim without trusting Leana's CI servers:
 * Pinned Reproducibility & Provenance Manifest (audit/repro-manifest.json):
   * Exact commit hashes and SHA-256 digests for F* (Custard + Pulse), Z3, .NET 10 SDK, Clang, lld, CaDiCaL, cvc5, and Agave/LiteSVM.
   * Clean-room rebuild attestation comparing output binary SHA-256 hashes across two independent build hosts.
 * Zero-Admit Kernel Source & Proof Transcript (audit/kernel-proofs/):
   * Complete kernel/*.fst files (Kestrel/Leana Types, Spec, Arena, LRAT, SBPF, Entry, CLI).
   * Full make check verification log from an empty cache with --quake 3, confirming --admit_smt_queries false, zero admit(), and bounded z3rlimit.
 * Auditable C11 Source Drop & Metrics (audit/c11-tcb/):
   * Exact Custard-generated C11 sources (kernel.c/.h) and the handwritten leana_verify.c, their exact paths and SHA-256 digests recorded in the evidence manifest, non-comment SLOC count per file, zero-warning Clang build log (-Wall -Wextra -Werror), and clean ASan/UBSan execution transcripts.
 * Axiom, Syscall & Cost-Schedule Ledger (audit/axiom-ledger.md):
   * Complete enumeration of every F* assume (target: zero in logic, strictly explicit ABI axioms if any), the pinned Solana SIMD feature-gate matrix (SIMD-0500, 0178, 0189, 0377, 0339), the exact 18-syscall Murmur32 hash table, and every Agave CU cost constant encoded in Stage 6.
 * Frozen Specification Binder (audit/specs/):
   * Locked v1.0 documents (.kcert v1.0, LCTT v1.0, LLIR v1.0, LSBPF v1.0, LELF-ABI v1.0, LX64-ABI v1.0, LSEC-QA v1.0, and LTCB-AUDIT v1.0) cross-indexed to exact Pulse verification routines and status codes 0x0000–0x0602.
 * Adversarial QA, Fuzzing & Differential Evidence (audit/qa-evidence/):
   * Full 43-code single-fault + 5-case multi-fault precedence .kcert corpus and dual-extraction parity log (0 0x0602 divergences).
   * Deterministic seed manifest and coverage summary for the 100,000+ .kcert fuzzing run, the complete JIT sandbox red-team penetration log (including WeakReference ALC unload proof), and the 10,000+ Agave/LiteSVM CU-soundness and sBPF-vs-x86-64 differential logs.
5. v1.0 Release Verification Checklist (Hard Gate G3 Sign-Off)
Every item below is a binary pass/fail release requirement. Any unchecked item blocks tagging v1.0.0.
A. Toolchain & Clean-Room Reproducibility
 * [ ] All toolchain inputs (F* Custard+Pulse, Z3, .NET 10 SDK, Clang, lld, CaDiCaL, cvc5, Agave/LiteSVM) are pinned by exact version/hash with zero floating dependencies and zero Python scripts in the build or CI graph.
 * [ ] Clean-room build from scratch on a fresh pinned Ubuntu/Nix host produces bit-for-bit identical SHA-256 digests for leana-verify, libleana_kernel.so, leanac, and leana-lsp.
 * [ ] All F# host .fsproj builds pass with warnings treated as errors and zero suppressed security analyzers.
B. Kernel Proof Hygiene & TCB Minimization
 * [ ] make check passes cleanly across all kernel/*.fst modules with --admit_smt_queries false, --fuel 0 --ifuel 0, bounded z3rlimit, and every proof passing --quake 3 from an empty cache.
 * [ ] Static scan of kernel/ confirms zero admit(), zero magic(), zero undocumented assume val, and zero F* stdlib option/tuple types crossing extracted Custard boundaries.
 * [ ] Standalone leana-verify binary inspection (ldd / readelf -d) confirms zero dependency on .NET, Z3, CaDiCaL, cvc5, or C++ standard libraries—linking only minimal system libc.
 * [ ] Generated C11 TCB SLOC count is recorded in audit/c11-tcb/ and reviewed for zero unexpected helper bloat or hidden dynamic allocators.
C. Dual-Extraction Parity & Wire Integrity
 * [ ] All 43 status codes (0x0101–0x0602) have verified single-fault corpus fixtures, and all 5 compound multi-fault fixtures confirm strict Stage 1 → Stage 6 fail-fast precedence.
 * [ ] Dual-extraction parity suite confirms 100% identical status codes between Custard F# (Leana.Kernel.Extracted), Custard C11 (libleana_kernel.so), and standalone leana-verify CLI with zero 0x0602 divergences.
 * [ ] Defensive-copy concurrency test confirms that mutating host arrays mid-verification cannot corrupt in-process Custard F# verdicts.
 * [ ] Standalone leana-verify rejects 100% of tampered .so binaries paired with valid .kcert files (flipped .text byte, shifted e_entry, wrong e_flags, injected PT_DYNAMIC, breached .rodata null-guard).
D. C11 Fuzzing & Sanitizer Hardening
 * [ ] At least 100,000 structure-aware mutated .kcert payloads (80% with recomputed hash32/SHA-256, 20% raw) complete with zero crashes and zero Custard F# vs. C11 divergences.
 * [ ] Clang ASan + UBSan (-fno-sanitize-recover=all) build of leana-verify and libleana_kernel.so records zero memory-safety or undefined-behavior findings across the entire golden corpus and fuzz campaign.
E. JIT Tactic Sandbox Red-Team Clearance
 * [ ] Pre-JIT SandboxGate metadata whitelist and ILVerify reject 100% of red-team PE escape vectors (System.IO, System.Net, System.Diagnostics, System.Reflection, Unsafe, Marshal, P/Invoke, calli, localloc, unmanaged pointers, and direct Leana.KernelBridge references).
 * [ ] Cooperative fuel injection terminates infinite/recursive tactic loops deterministically without stalling the host thread or LSP.
 * [ ] 1,000+ rapid automated leana-lsp edit/re-elaboration cycles with active JIT tactics and mid-flight cancellations pass with WeakReference proof of zero retained collectible AssemblyLoadContext instances.
F. Solana sBPF v3, Sealevel ABI & CU Soundness
 * [ ] Reference multi-account Solana vault/escrow program (exercising PDA derivation, sol_invoke_signed_c CPI, writable/read-only separation, duplicate-account rejection, and lamport conservation) compiles via leanac, executes cleanly on Agave/LiteSVM, and exits 0 under standalone C11 leana-verify.
 * [ ] All 18 enabled v1.0 static syscalls (SIMD-0178 Murmur32 hashes, bits 0..17) pass live LiteSVM execution tests, and reserved bits 18..63 trigger 0x0507.
 * [ ] Sealevel ABI stress tests confirm byte-exact deserialization across odd data_len values, odd ix_data_len values (align = 1 trailing program_id), and duplicate writable account rejection.
 * [ ] At least 10,000 randomized Agave/LiteSVM differential executions pass with 0 state divergences and 100.0% compliance with actual_agave_cu ≤ proven_worst_case_cu ≤ max_cu_budget.
G. x86-64 Native ABI & Cross-Target Parity
 * [ ] At least 10,000 PORTABLE_DUAL differential executions confirm bit-exact return and output-buffer parity between sBPF v3 (LiteSVM) and Linux x86-64 (F# native interop).
 * [ ] Automated readelf/llvm-objdump audit of all emitted .o/.so artifacts confirms strict LX64-ABI v1.0 compliance: zero indirect calls/jumps, zero red-zone accesses below rsp, frozen 16-byte aligned rsp, static frames ≤ 4,096 B, strictly PC32/PLT32 PIC relocations, non-executable .note.GNU-stack, zero .data/.bss/.init_array, and valid .eh_frame unwinding.
 * [ ] Release notes explicitly document TCB-08 (x86-64 machine-code lowering outside leana-verify Stage 6 in v1.0) so users never conflate x86-64 and sBPF v3 TCB guarantees.
H. External Audit Package & Signed Release
 * [ ] Complete audit/ bundle (repro manifest, zero-admit logs, C11 source drop, axiom ledger, frozen specs, QA/fuzz/diff logs) is assembled, checksummed, and verified for completeness.
 * [ ] Release binaries (leana-verify, libleana_kernel.so, leanac, leana-lsp) and the audit/ archive are cryptographically signed and tagged v1.0.0.
