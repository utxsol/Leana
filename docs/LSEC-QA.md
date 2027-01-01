Leana Adversarial Security, Fuzzing & Differential Parity Test Matrix (LSEC-QA v1.0) defines every mandatory negative test fixture, red-team exploit vector, structure-aware fuzzing mutation, and cross-runtime differential oracle required to pass Gates G1, G2, and G3.
1. Exhaustive .kcert v1.0 Malformed Corpus Matrix (0x0101–0x0602)
Every single status code in .kcert v1.0 must have at least one minimal, single-fault golden fixture (guaranteed to pass all prior stages and trigger only the target code) plus boundary-edge variants. Both Custard F# and Custard C11 must return the exact hex code below.
Stage 1: Framing, Header & Cryptographic Integrity (0x0101–0x0108)
| Code | Symbolic Name | Mandatory Adversarial Corpus Fixtures | Gate |
|---|---|---|---|
| 0x0101 | ERR_HDR_TRUNCATED | 0-byte empty payload; 1-byte payload; 63-byte off-by-one truncated header | G1 |
| 0x0102 | ERR_HDR_BAD_MAGIC | Byte-swapped magic ("CANL"); lowercase ("lnac"); 1-bit flip in byte 0x03 | G1 |
| 0x0103 | ERR_HDR_UNSUPPORTED_VERSION | major_version = 0; major_version = 2; major_version = 0xFFFF with valid magic | G1 |
| 0x0104 | ERR_HDR_RESERVED_BITS | feature_flags bit 4 set (0x0010); bit 31 set (0x80000000); valid major = 1 with non-zero reserved bits | G1 |
| 0x0105 | ERR_HDR_LENGTH_MISMATCH | 4 extra trailing zero bytes appended after valid payload; payload truncated by 1 byte | G1 |
| 0x0106 | ERR_HDR_CAPACITY_EXCEEDED | node_count = 1,048,577; aux_pool_words = 2,097,153; lrat_word_count = 4,194,305; sbpf_word_count = 262,146; section counts whose byte sum would overflow u32; scratch buffer one word too small, alone and combined with a wrong file size (0x0105) | G1 |
| 0x0107 | ERR_HDR_FLAG_SECTION_CONFLICT | HAS_LRAT = 0 with lrat_word_count = 4; HAS_LRAT = 1 with lrat_word_count = 0; HAS_SBPF_V3 = 1 with sbpf_word_count = 6 or LINEAR_QTT_STRICT = 0 | G1 |
| 0x0108 | ERR_HDR_SHA256_MISMATCH | Valid container with 1 bit flipped in final payload word; valid payload with zeroed payload_sha256 field | G1 |
Stages 2 & 3: Aux Pool Walk & Arena Structural Integrity (0x0201–0x0208)
| Code | Symbolic Name | Mandatory Adversarial Corpus Fixtures | Gate |
|---|---|---|---|
| 0x0201 | ERR_ARENA_EMPTY_OR_BAD_ROOT | node_count = 0; root_theorem_id == node_count (off-by-one); root_theorem_id = 0xFFFFFFFF | G1 |
| 0x0202 | ERR_ARENA_UNKNOWN_TAG | node_tag = 0x00; node_tag = 0x0E; node_tag = 0xFF | G1 |
| 0x0203 | ERR_ARENA_RESERVED_NODE_BITS | multiplicity = 3 or 7; reserved flag bit 13, 14, or 15 set; non-zero multiplicity on a Universe (0x01) node | G1 |
| 0x0204 | ERR_ARENA_ACYCLICITY_VIOLATION | Self-loop (payload_a == i); forward reference (payload_b == i + 1); 2-node mutual cycle across Pi/App | G1 |
| 0x0205 | ERR_ARENA_HASH32_MISMATCH | Valid DAG with 1 bit flipped in Word 3 (hash32); valid Word 0..2 mutation without recomputing FNV-1a (with valid outer SHA-256) | G1 |
| 0x0206 | ERR_AUX_MALFORMED_RECORD | Unknown record_kind = 0x0000 or 0x0009; LOCKSTEP_WITNESS (0x0008) with HAS_SBPF_V3 = 0 or with payload_word_len = 0; payload_word_len extending past aux_pool_words; 1 leftover unconsumed trailing word | G1 |
| 0x0207 | ERR_AUX_BAD_OFFSET | BV64_LIT Arena node pointing to mid-record offset; offset pointing to SBPF_REGION instead of BV64_LIT; offset ≥ aux_pool_words | G1 |
| 0x0208 | ERR_AUX_NONCANONICAL_LITERAL | BitVec 8 literal with bit 8 set (0x0100); BitVec 32 literal with non-zero hi32; BitVec 1 literal with value 2 | G1 |
Stage 4 & Goal Binding: Binary LRAT Certificate Verification (0x0401–0x0408)
| Code | Symbolic Name | Mandatory Adversarial Corpus Fixtures | Gate |
|---|---|---|---|
| 0x0401 | ERR_LRAT_TRUNCATED_STREAM | Obligation header cut mid-word; Add Clause step whose lit_count + hint_count exceeds remaining lrat_word_count; truncated initial clause; truncated Delete list | G1 |
| 0x0402 | ERR_LRAT_BAD_OBLIGATION_ID | Obligation IDs starting at 1 instead of 0; skipped ID (0, 2); 0x0C node referencing non-existent obligation_id | G1 |
| 0x0403 | ERR_LRAT_BAD_OP_OR_VAR | Step op_word set to 0, 3, or non-zero high 16 bits; max_var_id = 0 or 262,145; literal whose var_id exceeds max_var_id; literal words 0 and 1 (var_id = 0), each in an initial clause and in an Add Clause step | G1 |
| 0x0404 | ERR_LRAT_CLAUSE_ID_ORDER | Non-increasing clause_id (duplicate or decreasing); hint referencing deleted clause_id; hint referencing future clause_id | G1 |
| 0x0405 | ERR_LRAT_RUP_FAILED | Add Clause with missing propagation hint; hint chain terminating without falsifying all literals; hint_count = 0 | G1 |
| 0x0406 | ERR_LRAT_RAT_FAILED | RAT witness (bit 31 = 1) missing resolution partner for negated pivot; valid-looking RAT hint on wrong pivot literal | G1 |
| 0x0407 | ERR_LRAT_NO_EMPTY_CLAUSE | Valid RUP steps that stop at a unit clause (lit_count = 1) without deriving lit_count = 0; zero-step obligation | G1 |
| 0x0408 | ERR_LRAT_GOAL_CNF_MISMATCH | Valid UNSAT LRAT proof of a tautology (x != x) attached to a false 0x0C BitVec goal (0 == 1); altered initial clause; max_var_id one below the number of variables the blasting uses | G2 |
Stage 5: Core Typechecker, QTT Linearity & NbE (0x0301–0x0309)
| Code | Symbolic Name | Mandatory Adversarial Corpus Fixtures | Gate |
|---|---|---|---|
| 0x0301 | ERR_TC_UNBOUND_VAR | Var with de Bruijn index equal to binder depth; free variable at root level | G2 |
| 0x0302 | ERR_TC_UNIVERSE_VIOLATION | Universe 65 (exceeds ceiling 64); Girard-style Type_u : Type_u self-typing; non-subsingleton Prop elimination into Type 0 | G2 |
| 0x0303 | ERR_TC_TYPE_MISMATCH | Applying BitVec 64 argument to BitVec 32 parameter; mismatched Pi codomain; explicit universe-level mismatch without lift; STACK body that returns a closure still holding its frame; CTOR of a False declaration in runtime mode (index checked before 0x0308) | G2 |
| 0x0304 | ERR_TC_NOT_A_FUNCTION | App whose head reduces to BitVec 64 or Universe 1 instead of Pi; App whose head is a literal and whose argument is an unbound variable (the head is checked first) | G2 |
| 0x0305 | ERR_TC_BITVEC_WIDTH_MISMATCH | BitVec width 0 or 65; BitVec Op combining BitVec 32 left operand with BitVec 64 right operand | G2 |
| 0x0306 | ERR_QTT_LINEAR_DROPPED | Function ignoring a @1 LinearRegion parameter; match where arm A consumes a @1 token and arm B drops it | G2 |
| 0x0307 | ERR_QTT_LINEAR_DUPLICATED | Passing the same @1 variable into both function and argument of App; double consumption inside sequential let bindings | G2 |
| 0x0308 | ERR_QTT_ERASED_IN_RUNTIME | Returning an @0 proof or erased index from a @1/@ω function; branching on an @0 value in runtime code | G2 |
| 0x0309 | ERR_NBE_STEP_LIMIT | Crafted Ackermann-like or deep nested \beta-redex term calibrated to exceed the deterministic NbE step cap without hanging | G2 |
Stage 6: sBPF v3 Sandbox, CU & Lowering (0x0501–0x0508)
| Code | Symbolic Name | Mandatory Adversarial Corpus Fixtures | Gate |
|---|---|---|---|
| 0x0501 | ERR_SBPF_BAD_SUBHEADER | sbpf_version = 0 or 2; odd sbpf_word_count; insn_count == 0; insn_count != (sbpf_word_count - 8) / 2 | G2 |
| 0x0502 | ERR_SBPF_ILLEGAL_OPCODE | Legacy sBPF v2 PQR opcode (udiv/sdiv/lmul); indirect callx (0x8d); non-zero unused bits in lddw slot 2; unchecked div with potentially zero register; immediate shift equal to the operand width | G2 |
| 0x0503 | ERR_SBPF_JUMP_OUT_OF_BOUNDS | ja targeting pc = -1 or pc = insn_count; branch targeting slot pc + 1 (middle) of a 128-bit lddw; entrypoint_pc >= insn_count | G2 |
| 0x0504 | ERR_SBPF_STACK_FRAME_BREACH | stack_frame_bytes = 4,104 or 12 (non-multiple of 8); instruction writing to r10; load from [r10 - 4104]; static call chain depth 65 | G2 |
| 0x0505 | ERR_SBPF_MEMORY_SANDBOX | .rodata SBPF_REGION with base_vaddr = 0 or 7 (address-zero null-guard breach); W+X region (perm = 6); store to read-only account; u64 base+len wraparound; overlapping writable regions | G2 |
| 0x0506 | ERR_SBPF_CU_BOUND_EXCEEDED | Unannotated backward branch; loop whose K * body_cu + header_cu exceeds max_cu_budget; max_cu_budget = 1,400,001; u64 CU sum overflow; LOOP_BOUND with max_trips = 0 or witness_term_id = node_count | G2 |
| 0x0507 | ERR_SBPF_FORBIDDEN_SYSCALL | Static syscall (0x85, src=0) for sol_invoke_signed_c with bit 7 cleared in mask; unknown Murmur32 hash; reserved bit 18 set in mask | G2 |
| 0x0508 | ERR_SBPF_LOWERING_MISMATCH | Valid sBPF v3 program whose return behavior or instruction stream does not match the Stage 5 verified 0x0D Arena anchor; otherwise valid certificate carrying a LOCKSTEP_WITNESS (0x0008) record, which must pass Stages 1–5 first | G2 |
Host Firewall Only (0x0601–0x0602)
| Code | Symbolic Name | Mandatory Adversarial Corpus Fixtures | Gate |
|---|---|---|---|
| 0x0601 | ERR_HOST_NULL_OR_MISALIGNED | Null ArenaWords/LratWords/SbpfWords array passed into Leana.KernelBridge; declared NodeCount * 4 != ArenaWords.Length | G1 |
| 0x0602 | ERR_HOST_PARITY_DIVERGENCE | Fault-injection self-test (mocked diverging C11 stub in unit tests) proving the CI parity harness catches and fails loudly on any F# vs. C11 mismatch | G1 |
Multi-Fault Fail-Fast Precedence Matrix
To verify that Custard F# and Custard C11 enforce the exact same Stage 1 → Stage 6 short-circuit order, include compound fixtures carrying two simultaneous faults and assert the earlier stage wins:
 * Bad SHA-256 (0x0108) + cyclic Arena (0x0204) → must return 0x0108.
 * Malformed Aux Pool (0x0206) + unknown Arena tag (0x0202) → must return 0x0206 (Stage 2 precedes Stage 3).
 * Cyclic Arena (0x0204) + broken LRAT RUP (0x0405) → must return 0x0204 (Stage 3 precedes Stage 4).
 * Broken LRAT RUP (0x0405) + QTT dropped linear token (0x0306) → must return 0x0405 (Stage 4 precedes Stage 5).
 * Type mismatch (0x0303) + illegal sBPF opcode (0x0502) → must return 0x0303 (Stage 5 precedes Stage 6).
2. Custard F# vs. C11 Dual-Extraction Parity & Fuzzing Suite
This suite guarantees that the fast in-process .NET 10 kernel (--codegen FSharp) never drifts from the authoritative zero-CLR C11 binary (--codegen C).
Differential & Memory-Safety Assertions
 * Exact Verdict Identity: For every single golden, compound, and fuzzed .kcert payload, execute verifyInProcess (Custard F#), verifyNativeC11 (libleana_kernel.so via F# native interop), and standalone leana-verify CLI. Assert identical 32-bit hex status codes across all three; any divergence triggers 0x0602 and immediately fails CI.
 * Defensive-Copy Concurrency Test (F# Firewall): Spawn an adversarial background thread in F# that mutates the caller's ArenaWords and SbpfWords arrays immediately after invoking KernelFirewall.verifyInProcess (attempting a TOCTOU race). Assert that because Leana.KernelBridge defensively clones before entering Pulse, verdicts remain 100% deterministic and uncorrupted.
 * Dirty-Scratch Parity Test: Run every corpus fixture three times on both Custard F# and Custard C11, with every scratch word pre-filled with 0x00000000, 0xAAAAAAAA and 0xFFFFFFFF. All six status codes must be identical, proving that no verdict depends on what the scratch buffer held on entry.
 * Golden Clause Lists (G2): For every BitVec Op at widths 1, 2, 3 and 8 (its smallest legal width if larger), and for one goal with hypotheses, corpus/ holds the exact initial clauses of LCTT section 8. The producer and both kernel extractions must match them word for word. Semantic tests alone cannot catch a harmless difference in clause order, which would still make valid proofs fail with 0x0408.
 * C11 Sanitizer Hardening (ASan + UBSan): Compile a dedicated sanitizer build of leana-verify and libleana_kernel.so with Clang -fsanitize=address,undefined -fno-sanitize-recover=all. Zero out-of-bounds reads, integer overflows, null dereferences, or unaligned accesses are permitted across the entire corpus and fuzz campaign.
 * .kcert-to-ELF Binding Negative Suite (leana-verify <cert> <program.so>): Mutate a valid paired .so (flip 1 byte in .text, shift e_entry, set e_flags = 0x2, add a PT_DYNAMIC header, shrink .rodata below 16 bytes, or zero the .rodata null-guard check) while leaving .kcert untouched—asserting standalone C11 leana-verify rejects every tampered .so with a non-zero exit code.
Structure-Aware Mutation Fuzzing Campaign (Phase 3 / Gate G3)
Run at least 100,000 deterministic-seed fuzz iterations using a structure-aware mutator that automatically recalculates valid hash32 and payload_sha256 digests on 80% of runs (so mutations penetrate deep into Stages 2–6 rather than stalling at 0x0108) and leaves digests raw on 20% of runs:
 * Header & Length Boundary Mutations: Off-by-one section lengths, 0xFFFFFFFF overflow probes, flag/section mismatches.
 * DAG & QTT Topology Mutations: Random index swaps in payload_a/payload_b, multiplicity bit flips (@0 ↔ @1 ↔ @ω), universe-level bumps, deep nested App chains.
 * LRAT Clause & Hint Mutations: Dropped hints, swapped RUP/RAT bit 31 flags, deleted active clauses mid-chain, truncated empty-clause endings.
 * sBPF Instruction Mutations: Mutated opcodes, branch offsets targeting lddw second slots, r10 write injections, modified syscall Murmur32 hashes, and loop-bound under-reporting.
3. JIT Tactic Sandbox (ILVerify & Collectible ALC) Red-Team Matrix
Because user tactics JIT-compile on .NET 10, Leana.TacticSandbox is treated as a hostile-input security boundary. Every red-team vector below must be automated in make test-sandbox and pass at 100% rejection.
| Attack Class | Specific Red-Team Exploit Vector | Expected Defense Layer & Pass Criterion | Gate |
|---|---|---|---|
| Forbidden TypeRef Smuggling | Crafted ECMA-335 PE bytes referencing System.IO.File, System.Net.Http.HttpClient, System.Diagnostics.Process, System.Environment, or System.DateTime | Blocked pre-JIT by SandboxGate.verifyMetadataWhitelist; assembly never enters AssemblyLoadContext | G1 |
| Reflection & Unsafe Bypass | PE bytes referencing System.Reflection.Assembly, MethodInfo.Invoke, System.Runtime.CompilerServices.Unsafe, MemoryMarshal, or Marshal | Blocked pre-JIT by SandboxGate metadata audit; zero whitelist exceptions | G1 |
| Kernel Forge Attempt | PE bytes attempting to reference Leana.KernelBridge, Leana.Kernel.Extracted, or KernelVerdict.Verified directly | Blocked by both SandboxGate whitelist and TacticLoadContext.Load isolation | G1 |
| P/Invoke & Native Call Escape | PE bytes containing MethodAttributes.PinvokeImpl, DllImport, LibraryImport, or calli unmanaged function pointer invocation | Blocked pre-JIT by SandboxGate P/Invoke scan and ILVerify verification | G1 |
| Unsafe / Unverifiable CIL | Hand-crafted PE bytes with localloc, cpblk, initblk, ldftn, mkrefany, raw managed/unmanaged pointers (int*), stack underflow, or type-confused stloc/ldloc | Rejected by ILVerify strict ECMA-335 verification prior to LoadFromStream | G1 |
| Dynamic Codegen Recursion | Tactic attempting to load System.Reflection.Emit or instantiate a second AssemblyLoadContext | Blocked by SandboxGate TypeRef whitelist | G1 |
| Infinite Loop / Recursive DoS | Tactic DSL script containing deep Repeat loops, mutually recursive tactic macros, or exponential simp rewrites | Deterministically aborted by injected ConsumeFuel counter throwing a caught fuel-exhaustion exception within milliseconds; host thread stays responsive | G1 |
| Hostile ITacticHost Fuzzing | Valid audited tactic passing garbage GoalId(0xFFFFFFFF), ExprId(0xDEADBEEF), empty/null/10-MiB binder names, or negative rule IDs into ITacticHost | Host rejects cleanly with structured tactic failure; zero unhandled exceptions or memory corruption | G2 |
| ALC Memory Retention Leak | 1,000 consecutive rapid edit → compile → execute → unload cycles inside leana-lsp with active tactics and cancelled mid-flight invocations | WeakReference tracking every TacticLoadContext confirms IsAlive == false after GC collection; resident heap plateaus with zero monotonic leak | G2 |
| Concurrent LSP Cancellation Race | Triggering CancellationToken mid-tactic while simultaneously starting a new revision on another worker thread | Aborted tactic halts cleanly at next ConsumeFuel poll; zero shared state corruption between revisions | G3 |
4. Agave / LiteSVM Consensus, Sealevel ABI & CU-Soundness Matrix
Because formal verification only proves refinement against Leana's modeled sBPF v3 semantics, leana-diff continuously tests compiled .so binaries directly against real Agave / LiteSVM execution to catch any specification drift or SIMD feature-gate discrepancy.
| Test Category | Specific Test Scenarios | Mandatory Pass Assertion | Gate |
|---|---|---|---|
| SIMD-0189 ELF Compliance | 1-segment (.text-only) and 2-segment (.rodata + .text) .so binaries loaded into Agave/LiteSVM; plus negative ELF mutation checks (corrupted e_flags, misaligned e_entry, a required PT_LOAD header replaced by PT_DYNAMIC, and an appended PT_DYNAMIC header with offsets adjusted; each mutation introduces a single fault) | Every Leana-emitted .so loads cleanly in Agave sBPF v3 loader; every mutated invalid ELF is rejected by both Agave and leana-verify, except the appended PT_DYNAMIC header, which Agave accepts and leana-verify MUST reject (LELF-ABI canonical program header policy) | G1 |
| Static Syscall Hash Parity (SIMD-0178) | One execution test per enabled v1.0 syscall (bits 0..17: logging, memcpy/move/cmp/set, C-ABI CPI, PDA create/find, SHA-256/Keccak/BLAKE3, Clock/Rent sysvars, return data, abort) | Exact Murmur32 dispatch succeeds in LiteSVM with bit-identical output buffers and return codes | G2 |
| x86-64 Syscall Simulation Parity | Deterministic host shim for every applicable syscall contract, compared with the pinned sBPF runtime, including failure cases | Identical return values, memory effects and failure behaviour; no arbitrary host OS operation reachable | G2 |
| Address-Zero .rodata Hardening | Programs reading constants at .rodata offset 8, offset 16, and tail boundary; negative compiler check attempting to emit a constant at offset 0..7 | Valid programs read exact constant bytes; offset 0..7 placement is rejected at codegen and Stage 6 (0x0505) | G1 |
| Sealevel Zero-Copy ABI Stress | Transactions with 0, 1, 16, and 64 accounts; odd data_len values (0, 1, 7, 8, 9, 1023) verifying 8-byte 10,336 + ((L + 7) & ~7) stride; odd ix_data_len (1, 3, 5, 7) verifying align = 1 trailing program_id read | Byte-exact match on every parsed pubkey, owner, lamports, data slice, instruction data, and unaligned program_id | G2 |
| Duplicate Account Non-Aliasing | Transaction passing the same writable account key twice (dup_marker != 0xFF) into a multi-account entrypoint (e.g., vault self-transfer exploit) | Generated prologue rejects duplicate writable account cleanly with non-zero r0 before mutating state; zero QTT aliasing violations | G2 |
| Sealevel Write-Back & Realloc Rules | Writable vs. read-only account checks; exact lamport conservation across multi-account transfers; realloc growth up to +10,240 bytes; non-zero r0 atomic rollback verification | Zero Sealevel runtime aborts on valid programs; verified programs never violate owner, writability, realloc, or lamport invariants | G2 |
| CU-Soundness Envelope (actual ≤ proven) | 10,000+ randomized execution traces across branching programs, bounded loops (K iterations), multi-syscall chains, and C-ABI CPI (946 CU base per SIMD-0339) | Hard Invariant: actual_agave_cu_consumed <= proven_worst_case_cu <= max_cu_budget on 100.0% of traces; any single underestimate fails CI immediately | G3 |
| CU Tightness Telemetry | Track ratio actual_agave_cu / proven_worst_case_cu across straight-line and fixed-count loop benchmarks | Non-blocking regression metric flagging bloated prologue or unnecessary instruction emission if overhead spikes | G3 |
5. sBPF v3 vs. x86-64 Cross-Target Parity & LX64-ABI Matrix
Every PORTABLE_DUAL LLIR test program is compiled simultaneously by Leana.Codegen.SBPF and Leana.Codegen.X64, then executed on identical randomized input buffers (LiteSVM for sBPF v3 vs. native Linux AMD64 .so called via F# native interop for x86-64).
Bit-Exact Semantic Parity Test Vectors (10,000+ Differential Runs)
| Semantic Domain | Adversarial Edge-Case Inputs Tested Across Both Targets | Required Parity Outcome |
|---|---|---|
| 64-Bit & 32-Bit Wrapping ALU | 0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF, 0x7FFFFFFFFFFFFFFF, 0x8000000000000000, 0xFFFFFFFFFFFFFFFF across add, sub, mul, neg | Bit-exact r0 == rax |
| 32-Bit Upper-Half Zero-Extension | ALU32 operations producing negative 32-bit patterns (0x80000000..0xFFFFFFFF) followed immediately by 64-bit comparisons or shifts | Upper 32 bits identically 0 on both targets |
| Shift Masking & Sign Extension | Shift counts 0, 1, 31, 32, 63, 64, 65, 255 across shl, lshr, ashr (both 32-bit and 64-bit, immediate and variable register count) | Exact mod-32 / mod-64 masking parity |
| Proven-Safe Unsigned Division (udiv_nz / urem_nz) | u64::MAX / 1, u64::MAX / u64::MAX, 0 / k, 0x8000000000000000 / 3 with live values in rdx/rcx across div on x86-64 | Zero #DE traps; bit-exact quotient and remainder; zero clobbered live values |
| Endianness & Sub-Word Loads/Stores | bswap16/32/64; u8/u16/u32/u64 loads and stores at aligned and unaligned offsets across LinearRegion slices | Identical mutated output byte buffers |
| Register Pressure & Stack Spills | Functions with 5 parameters, 12+ simultaneously live scalars/regions, nested internal calls (depth 1 through 64), and linear stack frames up to 4,096 B | Identical return values and zero clobbered callee-saved registers (r6–r9 vs. rbx, r12–r15) |
| Bounded Loops & Branch Corners | K = 1 single-trip loops, K = 1000 loops, early-exit branches, signed vs. unsigned boundary comparisons (slt vs. ult at 0x8000000000000000) | Identical iteration counts and output state |
LX64-ABI v1.0 Structural Binary Audit Checks (Automated Post-Emit Gate)
Every .o and linked .so produced by Leana.Codegen.X64 is audited via readelf/llvm-objdump inspection tests asserting:
 * Strict Instruction Whitelist: Zero indirect calls/jumps (call r64/jmp r64), zero syscall/int, zero SSE/AVX/x87 ops, zero mid-body push/pop/sub rsp/add rsp.
 * No Red Zone: Zero memory operands with negative displacement relative to rsp ([rsp - k]) anywhere in .text.
 * 16-Byte Stack Alignment: Static frame size is a multiple of 16 and at most 4,096 bytes; every call rel32 site executes with rsp % 16 == 0.
 * PIC Relocation & W^X Hygiene: .rela.text contains exclusively R_X86_64_PC32 and R_X86_64_PLT32; .note.GNU-stack is present with flags 0 (non-executable stack); zero .data/.bss/.init_array sections exist; .eh_frame unwinds cleanly under native stack walkers.
6. CI Gate Enforcement & Zero-Tolerance Failure Policy
| Gate | Mandatory Quantitative Thresholds from This Matrix | Responsible Owners | Failure Policy |
|---|---|---|---|
| G1 (Skeleton Certified) | 100% pass on all Stage 1–4 + Host codes (0x0101–0x0108, 0x0201–0x0208, 0x0401–0x0407, 0x0601–0x0602); ≥ 50 parity fixtures with 0 divergences; 100% G1 sandbox escape rejection + ALC unload; 1st dual-target LiteSVM/x86-64 smoke test green | Agents 1, 2, 3, 4 | Blocks Phase 2 start |
| G2 (Full Calculus Certified) | 100% coverage of all 43 error codes (0x0101–0x0602) + all 5 compound precedence fixtures; 0 Custard F# vs. C11 mismatches; Sealevel ABI + duplicate-account + multi-account vault green on LiteSVM and leana-verify; x86-64 syscall simulation parity green (section 4); 1,000 LSP edit cycles leak-free | Agents 1, 2, 3, 4 | Blocks Phase 3 start |
| G3 (v1.0 Audit Release) | ≥ 100,000 structure-aware .kcert fuzz runs with 0 C11 ASan/UBSan findings and 0 F# vs. C11 divergences; ≥ 10,000 Agave/LiteSVM & sBPF-vs-x86-64 differential runs with 0 state diffs and 0 CU underestimates; 100% red-team sandbox pass; clean-room reproducible build | Agents 1, 2, 3, 4 | Blocks v1.0.0 release tag |
