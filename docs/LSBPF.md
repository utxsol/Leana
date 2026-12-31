Leana sBPF v3 Formal Target Specification (LSBPF v1.0) defines the exact Solana sBPF v3 bytecode subset, ABI, memory map, syscall contract, and compute-unit model verified inside Leana.SBPF.Pulse (Stage 6 of .kcert v1.0 verification, status codes 0x0501–0x0508).
1. Solana sBPF v3 Baseline & Critical v2 Reversals
Leana targets the finalized Solana sBPF v3 standard enforced for all new Mainnet deployments and upgrades under SIMD-0500, comprising SIMD-0178 (static syscalls), SIMD-0189 (stricter ELF headers), and SIMD-0377 (upstream eBPF v3 ISA compatibility).
Builder agents must not carry over legacy sBPF v1 or v2 assumptions—sBPF v3 is not a superset of v2 and explicitly reverts prior Solana-specific ISA divergences:
 * No v2 PQR Arithmetic: The sBPF v2 PQR class (udiv, urem, sdiv, srem, lmul) is removed. Standard eBPF ALU64/ALU32 multiplication, unsigned division, and modulo encodings apply.
 * Restored Standard eBPF Operations: lddw (128-bit double-slot immediate load), neg, le, and standard eBPF memory instruction encodings are restored.
 * No Dynamic Stack Frames or Stack Gaps: sBPF v3 drops v1/v2 dynamic stack frames and disables legacy v0 virtual stack frame gaps.
 * Strict ELF Container Contract (leana-codegen-sbpf output): Emitted .so artifacts must declare e_flags = 0x3 and e_machine = EM_BPF (247), omit all dynamic linking sections (PT_DYNAMIC, runtime relocations), and conform to the canonical two-segment v3 layout (.rodata + .text).
2. Verified sBPF v3 Instruction-Set Subset
Every standard instruction occupies one 64-bit word (2 x u32 in .kcert Section 4): opcode (8 bits), dst (4 bits), src (4 bits), offset (16-bit signed), and imm (32-bit signed). Only lddw consumes two consecutive 64-bit slots (128 bits total).
Permitted Instruction Classes
| Class | Allowed Operations in Leana Verified Subset | Kernel Verification Rules & Invariants |
|---|---|---|
| ALU64 (0x07 / 0x0f) | add, sub, mul, div, mod, or, and, lsh, rsh, arsh, neg, xor, mov (both _imm and _reg) | All arithmetic uses 64-bit two's-complement wrapping semantics; register shift amounts are masked mod 64; an immediate shift must be below the operand width (64 or 32), because Agave rejects the program at load otherwise (0x0502); div/mod require a proven non-zero divisor (@0 proof or non-zero immediate) |
| ALU32 (0x04 / 0x0c) | Same 32-bit ALU set plus be16, be32, be64 (byte-swap) and le16, le32, le64 (truncate to width, no swap) endian conversions | Zero-extends 32-bit result into 64-bit dst register; div32/mod32 require proven non-zero 32-bit divisor |
| 64-Bit Load Immediate (0x18) | lddw (occupies slots pc and pc + 1) | Second slot must have opcode = 0, dst = 0, src = 0, offset = 0; no jump or call target may land on slot pc + 1 (ERR_SBPF_JUMP_OUT_OF_BOUNDS, 0x0503) |
| Memory Load / Store | Standard eBPF encodings: ldxb/ldxh/ldxw/ldxdw and stxb/stxh/stxw/stxdw (plus stb/sth/stw/stdw immediate stores) | Base register must carry an active @1 LinearRegion proof covering [base + offset, base + offset + width) with matching R or W permission (ERR_SBPF_MEMORY_SANDBOX, 0x0505) |
| 64-Bit & 32-Bit Branches | Unconditional ja; conditional 64-bit (jeq, jgt, jge, jset, jne, jsgt, jsge, jlt, jle, jslt, jsle) and SIMD-0377 32-bit (jeq32..jsle32) | Static PC-relative target pc + 1 + offset must stay within 0 .. insn_count - 1 and never split a lddw (0x0503); backward edges require a verified loop-bound annotation (0x0506) |
| Internal Calls (0x85, src = 1) | Direct PC-relative static function call | Target must be a valid function entrypoint in .text; static call graph must be acyclic (or bounded) with total call depth at most 64 (0x0504) |
| Static Syscalls (0x85, src = 0) | SIMD-0178 compile-time Murmur32 syscall dispatch | imm must match the Murmur32 hash of a syscall enabled in syscall_mask_lo/hi (ERR_SBPF_FORBIDDEN_SYSCALL, 0x0507) |
| Function Return (0x95) | exit / return | Must be the terminal instruction on every control-flow path; all @1 linear stack tokens must be closed and returned |
Explicitly Forbidden Instructions (Rejected with ERR_SBPF_ILLEGAL_OPCODE, 0x0502)
 * Indirect Calls (callx, 0x8d): Although SIMD-0377 defines callx with the target register in dst, Leana's verified v1.0 subset forbids indirect function calls entirely so the call graph, call depth, and worst-case CU bound remain 100% statically decidable without runtime CFI checks.
 * Removed v2 PQR & Legacy Encodings: Any sBPF v2 PQR opcode (lmul, udiv, sdiv, urem, srem), or non-canonical zero fields in unused instruction bits are rejected immediately.
 * Unchecked Division by Zero: Even though the Solana runtime traps on division by zero, Leana forbids runtime traps in verified code—every div/mod must carry a static non-zero divisor proof.
 * Writing to r10: Any instruction naming r10 as its destination register is rejected (ERR_SBPF_STACK_FRAME_BREACH, 0x0504).
3. Register Conventions & Calling ABI
sBPF v3 provides eleven 64-bit architectural registers (r0–r10) plus the hidden 64-bit program counter (pc). Leana.SBPF.Pulse tracks exact abstract ownership and type states for every register at every basic-block boundary.
| Register(s) | Architectural Role | Calling Convention | Leana Kernel & QTT Tracking Rule |
|---|---|---|---|
| r0 | Return value / scratch | Caller-saved | Must hold a valid u64 status code (0 for success) at program exit; holds syscall/callee return value immediately after call |
| r1 – r5 | Function & syscall arguments (up to 5) | Caller-saved (clobbered by calls) | At program entry, r1 holds MM_INPUT_START (0x4_0000_0000) bound to the root Sealevel input @1 LinearRegion; r2–r5 are uninitialized until written |
| r6 – r9 | General-purpose preserved registers | Callee-saved (saved/restored by VM call frames) | Preserved across internal calls and syscalls; ideal for holding long-lived @1 LinearRegion base pointers and account cursors |
| r10 | Read-only stack frame pointer | VM-managed, strictly read-only | Points to the top of the current 4,096-byte stack frame; accessed exclusively via negative offsets [-stack_frame_bytes .. -1] |
Internal Return Convention (clarified in v1.0.2)
This convention applies only to internal Leana calls (0x85 with src = 1). Syscalls, the program entrypoint and every public Solana interface are unchanged: at program exit only r0 has a meaning.
 * Single Return: A function that returns one component returns it in r0. After the call r1–r5 are uninitialized.
 * Pair Return: A function that returns an LLIR Pair(T_a, T_b) returns the first component in r0 and the second in r1. After the call r2–r5 are uninitialized, and r1 is an initialized caller-saved register that the next call clobbers.
 * No Memory Traffic: The caller reserves no stack slot, passes no hidden return buffer, and the callee never writes to the caller's frame.
 * Linear Transfer: Returning a region moves its @1 capability from callee to caller exactly once. A region of the callee's own stack frame must never be returned.
 * Mandatory Stage 6 Requirement (G2): For every internal call, Stage 6 must check that the callee establishes this convention on every return path and that the caller reads only the return registers the callee's type defines. This adds no status code.
Stack Frame & Call Depth Invariants (ERR_SBPF_STACK_FRAME_BREACH, 0x0504)
 * Fixed Frame Ceiling: Every function frame is capped at 4,096 bytes (STACK_FRAME_SIZE). Declared stack_frame_bytes in .kcert Section 4 must be a multiple of 8 and at most 4,096.
 * Maximum Call Depth: Static call-graph analysis inside Pulse proves that maximum nested internal call depth from entrypoint_pc never exceeds 64.
 * Definite Initialization: No register (r0–r9) or stack slot may be read prior to a dominating write on all incoming control-flow paths, preventing uninitialized stack leakage across calls.
4. Memory-Region Layout & sBPF v3 Null-Dereference Hardening
Solana sBPF v3 partitions the 64-bit virtual address space into five canonical 4 GiB-strided segments. Every memory access verified by Leana.SBPF.Pulse must statically resolve into a declared SBPF_REGION record (Section 2, record_kind = 0x0003) nested inside one of these five segments:
| Region | Canonical Base Virtual Address | Hardware Permissions | Size & Alignment Bounds | Leana Kernel Policy |
|---|---|---|---|---|
| .rodata (Read-Only Data) | 0x0_0000_0000 (MM_RODATA_START) | R only (perm = 1) | Exact .rodata byte length (rodata_byte_len) | Mandatory Null-Guard: Valid regions must satisfy base >= 8 (see hardening rule below) |
| .text (Bytecode) | 0x1_0000_0000 (MM_BYTECODE_START) | X only (perm = 4) | insn_count * 8 bytes | Non-readable as data, non-writable (W^X strictly enforced) |
| Stack | 0x2_0000_0000 (MM_STACK_START) | RW (perm = 3) | 64 contiguous frames × 4,096 B (256 KiB, no stack gaps) | Accessed only via r10 - offset within the active function's stack_frame_bytes |
| Heap | 0x3_0000_0000 (MM_HEAP_START) | RW (perm = 3) | 32 KiB default (up to 256 KiB via RequestHeapFrame) | Disabled by default in Leana's zero-allocator linear profile unless an explicit static bump-region descriptor is declared |
| Input (Sealevel Accounts) | 0x4_0000_0000 (MM_INPUT_START) | RW at VM level; per-slice R or RW in Leana | Bounded by transaction loaded-account data size | Partitioned at entrypoint via split_at into disjoint @1 LinearRegions per account, instruction data, and program ID |
Critical sBPF v3 Hardening Rule: The Address-Zero Hazard
In sBPF v3, Solana moved .rodata to virtual address 0x0_0000_0000. Although the linker pads address 0 with 8 zero bytes so no symbol sits at 0, address 0 is mapped and readable—meaning a null-pointer read that previously trapped under sBPF v0 silently reads zeros and continues execution under sBPF v3.
 * Leana's Kernel Rule: Leana.SBPF.Pulse enforces that every SBPF_REGION targeting .rodata must declare base_vaddr >= 8 (and base_vaddr + byte_len <= rodata_byte_len). Any .rodata region starting at 0 or any pointer arithmetic that can yield address 0..7 is rejected with ERR_SBPF_MEMORY_SANDBOX (0x0505).
General Sandbox Invariants (0x0505)
 * Strict W^X: No SBPF_REGION may set both W (2) and X (4).
 * Zero Wraparound: For every region, base_vaddr + byte_len must not overflow u64 and must remain entirely within a single canonical 4 GiB segment—cross-segment pointer arithmetic is illegal.
 * Disjoint Writable Regions: All writable @1 LinearRegion descriptors active simultaneously must be pairwise disjoint; overlapping writable account aliases (duplicate mutable account keys in Solana transactions) must be guarded by a verified runtime key-inequality check before splitting into independent writable tokens.
5. Syscall Whitelist Contract (syscall_mask_lo / syscall_mask_hi)
Under SIMD-0178, every syscall is a static call instruction (opcode = 0x85, src = 0) whose 32-bit immediate is the little-endian Murmur32 hash of the syscall's ASCII name.
To keep the Pulse verifier compact and auditable, .kcert Section 4 declares a 64-bit capability bitmask (syscall_mask_lo for bits 0..31, syscall_mask_hi for bits 32..63). Any syscall whose bit is 0—or whose Murmur32 hash is not in Leana's fixed v1.0 syscall table—is rejected with ERR_SBPF_FORBIDDEN_SYSCALL (0x0507).
Core v1.0 Syscall Bitmask Assignments & Linear Contracts
| Bit | Syscall Name | Register Signature & @1 LinearRegion Preconditions | Kernel Side-Effect & Return Contract |
|---|---|---|---|
| 0 | sol_log_ | r1: R region ptr, r2: len (len <= region.len) | Read-only; returns 0 in r0; preserves region |
| 1 | sol_log_64_ | r1–r5: five @ω u64 scalars | Pure scalar telemetry; zero memory reads |
| 2 | sol_log_compute_units_ | None | Pure telemetry; returns 0 in r0 |
| 3 | sol_memcpy_ | r1: W dst region, r2: R src region, r3: len; requires disjoint dst and src | Writes len bytes into dst; returns both linear tokens |
| 4 | sol_memmove_ | r1: W dst region, r2: R src region, r3: len | Permits overlapping slices inside a single owned RW region |
| 5 | sol_memcmp_ | r1: R a, r2: R b, r3: len, r4: W 4-byte i32 result slot | Compares len bytes; writes comparison outcome to r4 |
| 6 | sol_memset_ | r1: W dst region, r2: fill byte (u8), r3: len | Fills len bytes in dst; preserves dst ownership |
| 7 | sol_invoke_signed_c | r1: R C-ABI instruction desc, r2: R account-info array, r3: acc_len, r4: R signer seeds, r5: seeds_len | Validates all descriptor slices, bounds CPI depth (<= 4), accounts for writable account mutations upon return |
| 8 | sol_create_program_address | r1: R seeds, r2: seeds_len (<= 16), r3: R 32B program ID, r4: W 32B out pubkey | Writes derived PDA to r4 if off-curve; returns error code in r0 otherwise |
| 9 | sol_try_find_program_address | Same as bit 8 plus r5: W 1-byte bump slot | Writes PDA and canonical bump; charged worst-case 256-iteration CU ceiling unless bounded |
| 10 | sol_sha256 | r1: R slice-vec, r2: vals_len, r3: W 32B hash out | Deterministic SHA-256 over validated input slices |
| 11 | sol_keccak256 | Same as bit 10 | Deterministic Keccak-256 |
| 12 | sol_blake3 | Same as bit 10 | Deterministic BLAKE3 |
| 13 | sol_get_clock_sysvar | r1: W 40-byte, 8-byte-aligned Clock buffer, outside the Input region | Populates Clock sysvar (slot, epoch, unix_timestamp) |
| 14 | sol_get_rent_sysvar | r1: W 24-byte, 8-byte-aligned Rent buffer, outside the Input region (Agave writes the padded 24-byte struct, not the 17-byte serialized form) | Populates Rent sysvar |
| 15 | sol_set_return_data | r1: R data slice, r2: len (<= 1,024 B) | Writes CPI return buffer |
| 16 | sol_get_return_data | r1: W data out, r2: max_len, r3: W 32B program ID out | Returns actual byte length in r0 |
| 17 | abort / sol_panic_ | None (or R file/line metadata for sol_panic_) | Diverging (False return); terminates execution immediately |
| 18–63 | Reserved | Must be 0 in .kcert v1.0 | Any non-zero reserved mask bit triggers ERR_SBPF_FORBIDDEN_SYSCALL (0x0507) |
(Note: Rust-ABI CPI sol_invoke_signed_rust is intentionally excluded in v1.0 in favor of sol_invoke_signed_c, whose flat C-struct layout maps deterministically to zero-copy LinearRegion slices without Rust slice-fat-pointer assumptions.)
6. Static Compute-Unit (CU) Metering Rules
Because Solana transactions fail atomically if execution exhausts the requested compute budget (default 200,000 CU per instruction, maximum 1,400,000 CU per transaction), Leana.SBPF.Pulse proves a sound static upper bound guaranteeing that no valid input can exceed the max_cu_budget declared in .kcert Section 4 (ERR_SBPF_CU_BOUND_EXCEEDED, 0x0506).
1. Per-Instruction Cost Model
 * Standard Instructions: Every executed sBPF v3 instruction costs exactly 1 CU.
 * lddw Accounting: Although lddw occupies two 64-bit slots in .text, it executes as a single logical instruction (1 CU in Agave); the verifier increments pc by 2 and adds 1 CU.
 * Internal call / exit: Counted as 1 CU for the call instruction plus the callee's verified worst-case CU upper bound, plus 1 CU for exit.
2. Syscall Cost Model
Every permitted syscall deducts a deterministic static cost from the caller's @1 CU Budget Token using Agave's Mainnet compute-budget constants:
| Syscall Category | Static CU Cost Formula Verified by Kernel |
|---|---|
| Logging (sol_log_) | max(100, byte_len) CU (requires static upper bound on byte_len) |
| Scalar Log (sol_log_64_, sol_log_compute_units_) | 100 CU flat |
| Memory Ops (sol_memcpy_, memmove, memcmp, memset) | max(10, floor(byte_len / 250)) CU (charged against proven max_len) |
| CPI (sol_invoke_signed_c) | 946 CU base invocation cost (per active SIMD-0339) + per-account/data translation overhead + caller-declared callee CU reserve |
| PDA Derivation (create / try_find) | 1,500 CU per create_program_address; 1,500 * max_bumps (worst-case 256 * 1,500 if unbounded) for try_find_program_address |
| Hashing (sha256, keccak256, blake3) | 85 CU base for all three + max(10, floor(slice_len / 2)) CU for each input slice, using proven slice count and lengths |
| Sysvars | 100 CU + in-memory struct size: 140 CU for Clock, 124 CU for Rent |
| Return Data | set: 100 + floor(len / 250) CU; get: 100 + floor((max_len + 32) / 250) CU |
| Diverging (abort, sol_panic_) | 0 CU for abort; proven file-name byte length for sol_panic_ |
3. Control-Flow Graph (CFG) Accumulation & Loop Bounds
Leana.SBPF.Pulse computes the program's worst-case CU bound in a single deterministic pass over the verified CFG:
 * Straight-Line Basic Blocks: Sum the exact CU cost of all instructions and syscalls within the block.
 * Acyclic Branches (if/match): At every merge point, take the max of incoming path CU totals (preventing path explosion while remaining strictly sound).
 * Bounded Loops (Backward Edges): Unbounded backward branches are rejected (0x0506). Every backward jump in .text must match a LOOP_BOUND record (record_kind 0x0006) in Section 2 proving an exact maximum iteration count K \ge 1 (derived either from a compile-time constant bound or a decreasing @0 integer variant checked in Stage 5). The verifier charges K * worst_case_body_cu + loop_header_cu and checks for u64 overflow.
 * Global Ceiling Assertion: The resulting root entrypoint upper bound must satisfy proven_worst_case_cu <= max_cu_budget and max_cu_budget <= 1_400_000.
4. Differential Validation Against Agave / LiteSVM
Because formal CU constants and sBPF v3 edge cases (such as exact syscall byte-rounding and SIMD feature gates) are defined by Solana consensus rather than pure mathematics, leana-diff continuously executes compiled .so artifacts on Agave / LiteSVM across randomized account fixtures and asserts two invariants:
 * Bit-Exact State Parity: Final return register r0 and writable account bytes match Leana's formal sBPF v3 semantics identically.
 * Soundness of CU Upper Bound: For every fuzzed execution trace, actual_agave_cu_consumed <= proven_worst_case_cu (flagging any Solana runtime cost-schedule update immediately as a CI failure).
