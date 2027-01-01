The Leana 3-Phase Build Order sequences all four builder-agent workstreams around a single organizing rule: freeze wire and IR contracts on Day 0, verify the stable deterministic cores first (framing, DAG, LRAT, ELF), and defer full dependent-type NbE verification to Phase 2 once the dual-extraction pipeline and JIT sandbox are proven green. This eliminates the #1 failure mode of proof-assistant projects—re-proving shifting kernel abstractions before the toolchain, parity harness, and backends exist.
1. Day 0 Prerequisite: Contract Freeze (Unlock Gate G0)
Before any builder agent begins Phase 1 implementation, a brief single-owner synchronization pass pins the environment and locks four immutable interface contracts. Once tagged v1.0-frozen, all four agents execute in parallel with zero cross-workstream code coupling.
 * Pinned Toolchain Manifest: Exact commit/version locks for F* (Custard + Pulse), Z3, .NET 10 SDK, Clang (sbpfv3 + Linux AMD64), lld, CaDiCaL, and Agave/LiteSVM (zero Python dependencies anywhere in the build or CI graph).
 * Frozen Wire & Status Contract: .kcert v1.0 binary layout (64-byte header, 16-byte arena nodes, Section 2–4 framing) and exact status-code registry (0x0000–0x0602) with fail-fast stage precedence.
 * Frozen Capability & IR Boundaries: ITacticHost capability contract (opaque GoalId/ExprId, zero IO/Reflection) and LLIR v1.0 schema (PORTABLE_DUAL and NATIVE_X64_EXT profiles).
2. Phase 1: Vertical Skeleton, Stable Cores & Trust Firewalls
Objective: De-risk every foundational architectural bet end-to-end—Custard F# vs. C11 dual extraction, .kcert binary firewalling, .NET 10 JIT tactic sandboxing, and SIMD-0189 sBPF v3 + x86-64 ELF emission—using a minimal monomorphic bitvector/linear-region subset before introducing full dependent types.
Parallelization Window 1A (Full 4-Way Concurrency)
| Workstream Agent | Phase 1 Deliverables | Upstream Dependency |
|---|---|---|
| Agent 1: Kernel (F* + Pulse) | Implement and verify .kcert Stages 1–4: header/SHA-256 framing (0x0101–0x0108), Aux Pool walker (0x0206–0x0208), DAG acyclicity + FNV-1a hash32 (0x0201–0x0205), and the complete verified binary LRAT checker (0x0401–0x0407). Dual-extract via Custard to both .NET 10 F# and freestanding C11 (libleana_kernel.so + minimal leana-verify). | G0 Contract Freeze only |
| Agent 2: Wire & Parity (F# .NET 10) | Build Leana.Wire (canonical little-endian .kcert encoder/decoder), Leana.KernelBridge (defensive array-clone firewall + C11 native interop bridge), and the Phase 1 golden + corrupted .kcert corpus covering every Stage 1–4 error code. | G0 Contract Freeze (integrates Agent 1 artifacts in Window 1B) |
| Agent 3: JIT Sandbox (F# .NET 10) | Build Leana.TacticContracts, restricted Tactic IR, PersistedAssemblyBuilder safe CIL emitter with loop-fuel injection, pre-JIT ILVerify + ECMA-335 TypeRef/PInvoke whitelist gate, collectible AssemblyLoadContext lifecycle manager, CaDiCaL binary LRAT oracle adapter, and adversarial escape test suite. | G0 Contract Freeze only |
| Agent 4: Frontend, LLIR & Codegen (F# .NET 10) | Build minimal surface parser/elaborator (flat functions, BitVec 32/64, LinearRegion), LLIR v1.0 linear-SSA validator, minimal SIMD-0189 1- and 2-segment sBPF v3 .so emitter (with 8-byte .rodata null-guard and SIMD-0178 static syscalls), baseline System V AMD64 .o/.so emitter (LX64-ABI), and leana-diff smoke runner against LiteSVM. | G0 Contract Freeze only |
Convergence Window 1B (Integration Handoffs)
 * Kernel → Wire/Parity: Agent 2 links Agent 1's Custard F# assembly and Custard C11 .so into Leana.KernelBridge and executes the Stage 1–4 parity suite.
 * Sandbox → Kernel: Agent 3 routes CaDiCaL LRAT certificates through Leana.Wire into Agent 1's verified Pulse LRAT checker.
 * Codegen → Parity/LiteSVM: Agent 4 runs the first PORTABLE_DUAL bitvector test program through both LiteSVM (sBPF v3 .so) and F# native interop (x86-64 .so).
Hard Go/No-Go Gate G1 ("Skeleton Certified")
Phase 2 cannot start until all four binary checks pass in CI:
 * Zero-Admit Kernel Gate: F* verifies Stages 1–4 with admit_smt_queries = false, fuel = 0, ifuel = 0, bounded z3rlimit, every proof passing --quake 3 from an empty cache, and warning-free Clang C11 compilation (-Wall -Wextra -Werror).
 * Dual-Extraction Parity Gate: 100% identical status codes between Custard F# and Custard C11 across at least 50 valid and malformed Stage 1–4 .kcert fixtures (zero 0x0602 divergences).
 * Sandbox Containment Gate: 100% rejection of adversarial PE escape attempts (System.IO, System.Reflection, Unsafe, P/Invoke, unsafe opcodes), deterministic fuel termination of infinite loops, and WeakReference proof that collectible AssemblyLoadContext instances unload cleanly.
 * Dual-Target Smoke Gate: At least one verified bitvector program compiles cleanly to both a LiteSVM-accepted SIMD-0189 sBPF v3 .so and a Linux x86-64 .so with bit-exact return parity and exit 0 from standalone C11 leana-verify.
3. Phase 2: Full Calculus (LCTT), Linear sBPF v3 Verifier & Interactive IDE
Objective: Complete the full mathematical and systems core of Leana—Stage 5 Quantitative Dependent Typechecking and Stage 6 sBPF v3 sandbox/CU verification inside Pulse—while scaling the host into an ergonomic compiler, Sealevel ABI generator, and live IDE server (leana-lsp).
Parallelization Window 2A (High Concurrency Over Locked Phase 1 Plumbing)
| Workstream Agent | Phase 2 Deliverables | Upstream Dependency |
|---|---|---|
| Agent 1: Kernel (F* + Pulse) | Implement and verify Stage 5 (LCTT v1.0: de Bruijn checking, universe ceiling 0..64, proof irrelevance, QTT @0/@1/@ω splitting and branch conservation, hash-consed NbE with step ceiling, 0x0C LRAT goal-to-CNF matching — codes 0x0301–0x0309, 0x0408) and Stage 6 (LSBPF v1.0: full v3 ISA subset, r10 4,096-byte frame & call-depth ≤ 64 checks, W^X + .rodata >= 8 null-guard, 18-syscall bitmask, static CFG & loop-bound CU metering — codes 0x0501–0x0508). | G1 passed |
| Agent 2: Wire & Parity (F# + C11 CLI) | Extend standalone C11 leana-verify to parse SIMD-0189 .so headers directly and enforce byte-exact .text/.rodata binding against .kcert Section 4. Expand the parity corpus to trigger every single status code (0x0101–0x0508) and assert exact Stages 1 → 6 fail-fast precedence. | G1 passed; syncs with Agent 1 as Stages 5 & 6 land |
| Agent 3: JIT Sandbox (F# .NET 10) | Complete the full Tactic DSL (intro, apply, destruct, induction, rewrite, simp, split_region, frame_linear, prove_bounds, prove_cu, bv_decide, checkpoint/rollback) lowering through the audited CIL emitter; integrate secondary cvc5 proof-producing oracle alongside CaDiCaL. | G1 passed |
| Agent 4: Frontend, LLIR & Codegen (F# .NET 10) | Complete the full surface elaborator (implicits, traits, pattern-match desugaring, explicit universe lifting, QTT grade inference). Implement the full Sealevel zero-copy account-deserialization prologue (LELF-ABI v1.0: unrolled fixed-account specialization, align = 1 trailing program_id, duplicate-account non-aliasing guard). Ship leana-lsp with live interactive goal panels and leanac multi-module builds. Implement deterministic x86-64 host shims for the applicable syscall contracts (LLIR section 5) with parity against the pinned sBPF runtime. | G1 passed; consumes Agent 3's tactic runtime for leana-lsp |
Convergence Window 2B (Full End-to-End Pipeline Closure)
 * Interactive Loop: Connect leana-lsp → elaborator → JIT tactic sandbox → CaDiCaL/cvc5 → .kcert → in-process Custard F# kernel for sub-second interactive theorem proving.
 * Deployment Loop: Connect leanac → Stage 5/6 certified LLIR → sBPF v3 .so + x86-64 .o/.so → standalone C11 leana-verify <cert> <program.so>.
 * Reference Solana Program: Author and compile a real multi-account Solana vault/escrow program exercising PDA verification, CPI (sol_invoke_signed_c), writable/read-only account separation, duplicate-account rejection, and static lamport conservation.
Hard Go/No-Go Gate G2 ("Full Calculus & Sealevel Certified")
Phase 3 cannot start until all four binary checks pass in CI:
 * Complete 6-Stage Zero-Admit Gate: F* verifies all 6 .kcert stages (0x0000–0x0508) with zero admits and every proof passing --quake 3 from an empty cache across clean rebuilds.
 * 100% Error-Registry Parity Gate: Every status code from 0x0101 through 0x0508 has a dedicated positive and negative corpus trigger where Custard F# == Custard C11 identically, including multi-fault payloads testing strict fail-fast stage precedence.
 * End-to-End Solana Certification Gate: The multi-account Solana vault/escrow program compiles via leanac, executes successfully on Agave/LiteSVM with zero runtime violations, and passes external zero-CLR leana-verify <vault.kcert> <vault.so> with exit code 0.
 * IDE Stability Gate: leana-lsp sustains at least 1,000 automated rapid edit/re-elaboration cycles with active JIT tactics showing zero AssemblyLoadContext retention leaks and bounded memory growth.
4. Phase 3: Adversarial Fuzzing, Differential Hardening & v1.0 Release
Objective: Subject every trust boundary, sanitizer, solver oracle, and machine-code backend to high-volume fuzzing and consensus differential testing against Agave/LiteSVM until the final TCB is audit-ready.
Parallelization Window 3A (Independent Hardening Blitz)
| Workstream Agent | Phase 3 Deliverables | Upstream Dependency |
|---|---|---|
| Agent 1: Kernel (F* + Pulse) | Optimize NbE hash-consing and Pulse array loops for proof-checking latency; eliminate brittle Z3 quantifier triggers; run Clang AddressSanitizer and UndefinedBehaviorSanitizer (ASan/UBSan) across standalone C11 leana-verify; produce the formal TCB audit manifest enumerating every trusted component and axiom. | G2 passed |
| Agent 2: Wire & Parity (F# + C11) | Deploy structure-aware .kcert mutation fuzzing (length-boundary edges, SHA-256 bit-flips, cyclic DAG injection, malformed LRAT hints, lddw-splitting jump offsets, invalid SBPF_REGION overlaps) asserting zero C11 crashes/UB and 100% Custard F# == Custard C11 agreement. | G2 passed |
| Agent 3: JIT Sandbox (F# .NET 10) | Execute full red-team penetration suite against Leana.TacticSandbox: crafted malformed ECMA-335 PE streams, invalid CIL stack transitions, reflection/delegate smuggling, hostile ITacticHost argument fuzzing, fuel-exhaustion DoS, and concurrent LSP cancellation races. | G2 passed |
| Agent 4: Frontend, LLIR & Codegen (F# .NET 10) | Run continuous leana-diff differential fuzzing over thousands of generated PORTABLE_DUAL programs testing both (a) Agave/LiteSVM consensus parity (bit-exact r0 + account bytes and actual_agave_cu ≤ proven_max_cu) and (b) sBPF v3 vs. x86-64 cross-target parity; validate NATIVE_X64_EXT .o/.so .eh_frame unwinding and deterministic release packaging. | G2 passed |
Hard Go/No-Go Gate G3 ("v1.0 Production & Audit Release")
Release artifacts cannot be tagged v1.0.0 until all four release gates pass simultaneously:
 * Fuzzing & Sanitizer Gate: Zero crashes, zero ASan/UBSan findings in standalone C11 leana-verify, and zero F# vs. C11 parity divergences across at least 100,000 fuzzed .kcert payloads.
 * Consensus & Cross-Target Parity Gate: Zero state divergences and zero CU-bound underestimates (actual_agave_cu ≤ proven_max_cu in 100% of traces) across at least 10,000 randomized Agave/LiteSVM and sBPF-vs-x86-64 differential executions.
 * Red-Team Sandbox Gate: 100% pass rate on the adversarial JIT sandbox penetration suite with zero boundary escapes and zero leaked collectible load contexts.
 * Reproducible Clean-Room Gate: Clean build from the pinned Nix/Ubuntu environment on a fresh host reproduces bit-deterministic leana-verify, leanac, and leana-lsp binaries with zero F* admits and zero compiler warnings.
5. Critical-Path Discipline & Anti-Blocking Rules
Four explicit scheduling rules prevent agents from idling on each other across Phases 1–3:
 * Agent 4 Never Waits on Stage 5 Proofs to Build Backends: Because LLIR v1.0 and .kcert v1.0 freeze at G0, Agent 4 builds the complete sBPF v3 and x86-64 ELF emitters in Phase 1 using hand-crafted and minimal-frontend LLIR fixtures—catching SIMD-0189 and ABI bugs weeks before Stage 5 NbE finishes.
 * Agent 3 Never Imports Leana.KernelBridge: By keeping the JIT tactic sandbox strictly dependent on Leana.TacticContracts and Leana.Wire, Agent 3 iterates at full speed in parallel with Agent 1 without ever breaking on kernel proof refactors.
 * Agent 1 Verifies Stable Cores First: Completing Stages 1–4 (especially binary LRAT) in Phase 1 locks down Custard dual-extraction hygiene (no Error 395 stdlib leaks, clean C11 array extraction) before tackling the highest proof-complexity module (Stage 5 QTT + NbE) in Phase 2.
 * Gates Are Hard Stops, Never Advisory: If a dual-extraction parity mismatch (0x0602), a Z3 timeout, or an Agave CU underestimate appears at G1 or G2, all downstream feature work halts until the invariant is restored.
Use the interactive build-order diagram below to inspect every milestone's exact deliverables, upstream dependencies, and phase gate criteria, or filter down to the critical path or a single builder agent's swimlane.
