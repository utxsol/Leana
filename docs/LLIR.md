Leana Linear Intermediate Representation (LLIR v1.0) is the canonical, post-erasure intermediate layer sitting directly between Leana's Stage 5 verified Core Typechecker (LCTT v1.0) and both native backends (Leana.Codegen.SBPF and Leana.Codegen.X64).
Its sole job is to hold only runtime-executable, statically proven-safe operations in a target-neutral form where every @0 proof has already been erased, every @1 linear resource is explicitly threaded, and every lowering rule preserves bit-exact equivalence across Solana sBPF v3 and System V AMD64 x86-64.
1. Architectural Role & Pipeline Boundary
LLIR is not a general-purpose untyped optimizer IR like LLVM IR. It is a strictly typed, linear Static Single Assignment (SSA) representation with four hard design constraints:
 * Complete @0 Erasure Before LLIR Entry: Zero Prop terms, universe levels, dependent indices, or LRAT witnesses exist as runtime values inside LLIR. Their verified consequences survive solely as immutable compile-time metadata attached to LLIR types and instructions (such as region lengths, permission masks, non-zero divisor tags, and loop trip-count ceilings).
 * Zero Implicit Allocation & Zero Exceptions: LLIR has no heap allocator instruction, no dynamic stack allocation (alloca), no garbage collection safepoints, and no unwinding/exception edges.
 * Single Portable Core with Explicit Target Profiles: Every LLIR module declares one of two profiles:
   * PORTABLE_DUAL (Default): Compiles identically to both sBPF v3 and x86-64 for cross-target differential verification (leana-diff --cross-target); modules using syscall_static compile to x86-64 only from G2. Caps function parameters at 5, enforces .rodata base ≥ 8, enforces 4,096-byte frames, and forbids external C calls.
   * NATIVE_X64_EXT: Relaxes the parameter cap to 6 and permits whitelisted PLT32 C-ABI calls (extern_c_call) for off-chain F# host libraries and bots.
 * Pre-Codegen Structural Gate: A deterministic linear-pass LLIR validator checks SSA dominance, linear token conservation, static frame bounds, and CU monotonicity before either backend runs.
2. Value Forms & Linear Type System
Every SSA value in LLIR belongs to exactly one of three disjoint value classes, preserving the @ω vs. @1 boundary from LCTT v1.0 all the way to register allocation.
Value & Type Classification
| Value Class | LLIR Type Forms | Multiplicity | Runtime Machine Representation | Rules & Restrictions |
|---|---|---|---|---|
| Unrestricted Scalars | bv8, bv16, bv32, bv64 | @ω (Copyable) | Single 64-bit integer GPR (zero-extended for widths below 64) | Two's-complement wrapping arithmetic only; no floats, no SIMD vectors, no signed/unsigned type distinction (signedness lives on operations) |
| Linear Memory Capabilities | Region(len, align, perm) | @1 (Linear) | Single 64-bit base-address GPR | perm ∈ {R, RW} (never X or WX); len and align are compile-time constants (u32) carried for bounds validation; never duplicated or dropped |
| Static Stack Capabilities | StackSlot(slot_id, size, align) | @1 (Linear) | Zero runtime registers (compiles to static negative offset from r10 or rbp) | Bound to a fixed slot inside the function's 4,096-byte frame; must be explicitly released via stack_free before ret |
| Compute-Unit Token | CuToken(budget_remaining) | @1 (Linear) | Zero runtime registers (compile-time ghost resource) | Threaded linearly through every basic block, call, and syscall; guarantees deterministic static CU accounting for Stage 6 (LSBPF v1.0) and erases completely in LX64-ABI |
| Constant References | RodataRef(sym_id, offset, len, align) | @ω (Immutable) | Materialized via lddw (sBPF) or lea [rip + sym] (x86-64) | Requires offset ≥ 8 in PORTABLE_DUAL mode to enforce sBPF v3's null-dereference guard |
| Unboxed Linear Pairs | Pair(T_a, T_b) | @1 if either element is @1 | Two GPRs (returned directly in (rax, rdx) on x86-64 or (r0, r1) on sBPF) | Strictly non-nested; exists solely to return (scalar, Region) or (Region, Region) from memory loads and reg_split_at without touching memory |
Explicit Non-Existence Rules
 * No First-Class Function Pointers: Function symbols are static compile-time IDs only, structurally eliminating indirect jumps and indirect calls (callx / call r64).
 * No Raw Untagged Pointers: Arbitrary integer-to-pointer casts are illegal in LLIR; every memory address originates from a Sealevel entrypoint input token, a verified stack_alloc, or a RodataRef.
3. Basic-Block Control-Flow Graph (CFG) Structure
LLIR represents every function body as an explicit Block-Argument SSA CFG (eliminating traditional \phi-nodes, which obscure linear ownership transfers across join points).
Function Container Metadata
Every LLIR function declares a fixed immutable header consumed by both backends and mirrored into .kcert Section 2 (SBPF_LOWER_MAP / X64_LOWER_MAP):
 * Signature: Ordered parameter list (max 5 in PORTABLE_DUAL, max 6 in NATIVE_X64_EXT), explicit return type (single scalar, Region, or non-nested Pair), and visibility (internal or exported_entrypoint).
 * Static Frame Descriptor: Exact list of fixed StackSlot declarations summing to frame_bytes (rounded to a multiple of 16 bytes for x86-64 alignment compliance, capped at 4,096 bytes for both targets).
 * Static Resource Claims: max_cu_claim (proven worst-case CU upper bound), max_call_depth (at most 64), max_cumulative_stack (at most 256 KiB), and required_syscall_mask (64-bit capability bitmask).
Basic Block & Block-Argument Invariants
 * Block Entry Signature: Each basic block bb_k declares an explicit list of typed block parameters. Entry block bb_0 receives the function's parameters plus the initial @1 CuToken.
 * Exact Linear Conservation Across Edges: Every predecessor terminator targeting bb_k must supply arguments matching bb_k's parameter types in exact order. Every live @1 value (Region, StackSlot, CuToken) visible in a block must be accounted for exactly once: either consumed by an instruction in the block, passed into the outgoing terminator's target arguments, or returned at ret.
 * Dominance Without Implicit Linear Capture: A @ω scalar defined in a dominating block may be read freely in dominated blocks. A @1 linear value cannot be implicitly captured across a branch merge—it must be explicitly threaded through block arguments so ownership stays locally verifiable per block.
Exhaustive Terminator Set
| Terminator | Operands | Control-Flow & Linearity Semantics |
|---|---|---|
| br | bb_target(args...) | Unconditional forward jump; forwards all live @1 tokens explicitly |
| br_cond | cmp_op, lhs, rhs, bb_true(args_t...), bb_false(args_f...) | Conditional jump on 32-bit or 64-bit integer comparison (eq, ne, ult, ule, ugt, uge, slt, sle, sgt, sge, bit_test); both outgoing edges must consume the exact same set of live @1 tokens from the current block |
| br_loop_back | loop_bound_id, max_trips (K ≥ 1), cond, bb_header(args_loop...), bb_exit(args_exit...) | The only permitted backward edge in LLIR. Must target a strictly dominating loop header and carry a Stage 5-verified maximum trip count K \ge 1. Unannotated backward br/br_cond edges are rejected before codegen |
| ret | return_val, cu_token | Terminates function; forbids any unreleased StackSlot tokens; binds final CuToken surplus to function postcondition |
| trap_abort | reason_code | Diverging termination (abort static syscall on sBPF v3; ud2/abort stub on x86-64); cleanly discharges live linear tokens on unreachable or fatal-guard paths |
4. Core Operations & Linear Region Primitives
Every instruction inside a basic block is pure with respect to @ω scalars and strictly linear-threaded with respect to @1 capabilities.
1. Integer ALU & Bitvector Operations (@ω → @ω)
 * 64-Bit & 32-Bit Wrapping ALU: add, sub, mul, and, or, xor, neg, not, shl, lshr, ashr (width-tagged 32 or 64; 32-bit ops explicitly zero-extend into 64-bit registers on both targets).
 * Proven-Safe Unsigned Division & Modulo: udiv_nz(lhs, rhs) and urem_nz(lhs, rhs) (32-bit and 64-bit). Carrying the _nz suffix certifies that Stage 5 proved rhs ≠ 0, guaranteeing zero runtime traps on both sBPF v3 and x86-64.
 * Endianness & Width Conversions: bswap16, bswap32, bswap64, zext (bv8/16/32 → bv64), and trunc (bv64 → bv32/16/8).
2. Linear Region Operations (@1 Capability Threading)
| LLIR Operation | Consumed Inputs | Produced Outputs | Static Compile-Time Preconditions | Runtime Cost |
|---|---|---|---|---|
| reg_load_{u8,u16,u32,u64} | reg : Region(len, align, perm), offset : bv32 | Pair(val : bvK, reg' : Region(len, align, perm)) | R ∈ perm; proven offset + width ≤ len; alignment check if strict mode | 1 load instruction |
| reg_store_{u8,u16,u32,u64} | reg : Region(len, align, perm), offset : bv32, val : bvK | reg' : Region(len, align, perm) | W ∈ perm; proven offset + width ≤ len | 1 store instruction |
| reg_split_at | reg : Region(len, align, perm), k : bv32 | Pair(Region(k, align, perm), Region(len - k, gcd(align, k), perm)) | Proven k ≤ len | 0 instructions (or 1 add/lea if dynamic k) |
| reg_join | reg_lo, reg_hi | Region(len_lo + len_hi, align_lo, perm) | Proven base_hi == base_lo + len_lo and identical perm | 0 instructions (pure type-level merge) |
| reg_downgrade_ro | reg : Region(len, align, RW) | reg_ro : Region(len, align, R) | None | 0 instructions |
| reg_from_rodata | RodataRef(sym, off, len, align) | reg_ro : Region(len, align, R) | off ≥ 8 in PORTABLE_DUAL mode | 1 address materialization (lddw / lea) |
| stack_alloc | (static slot declaration) | StackSlot(slot_id, size, align) | Slot declared in function header; total frame ≤ 4,096 B | 0 instructions (frame allocated once in prologue) |
| stack_as_region | StackSlot(slot_id, size, align) | Region(size, align, RW) (tagged with slot_id) | Definite initialization tracked per offset before first read | 0 instructions (uses r10/rbp fixed offset) |
| stack_free | Region(size, align, RW) (tagged with slot_id) | (void) | Restores and closes slot_id before ret | 0 instructions |
 * Proving adjacency for reg_join (G1): the validator accepts a join only when it can show from the module itself that both regions lie in one older region and that the high part starts where the low part ends. It carries a region's position through the operations that derive one region from another, through calls, where a result keeps its position only if every return path of the callee takes it from the same place in the same argument (worked out from the callee's body, never stated by an annotation), and through block parameters, where a parameter keeps its position only if every incoming path passes a region from the same place. The rule is deliberately conservative and rejects some correct programs, among them a join of two regions received as separate function parameters, whatever the callers pass, a join of two separate views of one constant, and a join of two block parameters whose incoming paths pass neighbouring pairs taken from different places. A position the validator cannot establish within its fixed bounds counts as unknown, and a join that needs it is rejected. No annotation or implicit precondition overrides a rejection.
3. Bulk Memory, Calls & Sealevel ABI Operations
 * Disjoint & Overlapping Bulk Memory:
   * mem_copy_disjoint(dst : RW, src : R, len, cu) → (dst', src', cu'): Lowers to sol_memcpy_ (sBPF) or bounded inline loop / memcpy (x86-64). Linear ownership of two distinct tokens guarantees non-overlap by construction.
   * mem_set(dst : RW, byte : bv8, len, cu) → (dst', cu'): Lowers to sol_memset_ or bounded loop.
   * mem_cmp(a : R, b : R, len, cu) → (i32_res, a', b', cu'): Lowers to sol_memcmp_ or bounded loop.
 * Direct Function Call: call_direct(func_id, args..., cu) → (ret_val, cu'). Deducts callee's verified max_cu_claim plus call/exit overhead from cu; verified acyclic/depth-bounded call graph guarantees call depth at most 64.
 * Static Syscall (sBPF; PORTABLE_DUAL from G2): syscall_static(bit_idx, args..., cu) → (ret_val, returned_regions..., cu'). Validates bit_idx ∈ 0..17, enforces exact per-syscall R/W region contracts from LSBPF v1.0, and deducts exact Mainnet CU cost.
 * Sealevel Zero-Copy Entrypoint Cursor Ops: Structured prologue primitives (sealevel_read_account_count, sealevel_advance_account, sealevel_guard_non_dup_writable, sealevel_extract_ix_and_program_id) that split the root MM_INPUT_START @1 Region into disjoint account tokens, assign align = 1 to the trailing program_id, and compute the exact 8-byte aligned stride 10,336 + ((data_len + 7) & ~7) with statically exact CU cost.
5. Dual-Backend Lowering Invariants & Mapping Table
Both Leana.Codegen.SBPF and Leana.Codegen.X64 consume the identical validated LLIR graph and must satisfy every preservation invariant below.
Side-by-Side Lowering Contract
| LLIR Construct | Leana.Codegen.SBPF (LSBPF v1.0 / LELF-ABI v1.0) | Leana.Codegen.X64 (LX64-ABI v1.0) |
|---|---|---|
| Function Params (1–5) | r1–r5 | rdi, rsi, rdx, rcx, r8 (plus r9 in NATIVE_X64_EXT) |
| Return Value / Linear Pair | r0 (or (r0, r1) two-register pair on internal calls; LSBPF v1.0 section 3) | rax (or (rax, rdx) two-register pair directly) |
| Long-Lived Linear Tokens | Callee-saved r6–r9 | Callee-saved rbx, r12–r14 (plus r15) |
| Lowering Scratch Regs | None needed (3-operand / regular encoding) | Dedicated r10, r11 (never allocated to LLIR SSA values) |
| Static StackSlot Anchor | Read-only r10 ([r10 - offset], max 4,096 B) | Read-only rbp ([rbp - offset], max 4,096 B, no red zone, frozen 16-byte rsp) |
| RodataRef (off ≥ 8) | lddw dst, (0x0_0000_0000 + off) | lea dst, [rip + sym] (R_X86_64_PC32) |
| udiv_nz / urem_nz | Standard eBPF div / mod (ALU64/ALU32; no v2 PQR) | xor edx, edx + unsigned div r64/r32 (isolating rax/rdx) |
| br_loop_back | Backward ja/jcc + Section 2 loop-bound witness | Backward jmp/jcc rel32 within enclosing function .text |
| call_direct | 0x85 with src = 1, signed PC-relative imm | call rel32 (R_X86_64_PLT32), rsp % 16 == 0 enforced |
| syscall_static | 0x85 with src = 0, compile-time Murmur32 hash | Rejected with an explicit compilation error until G2; from G2, lowered to a deterministic host shim during leana-diff simulation |

Until G2, x86-64 compilation of a module that uses syscall_static MUST fail explicitly: no stub, fabricated return value or portability claim is permitted (trap_abort is unaffected). The G2 host shims implement the applicable syscall contracts, are verified against the pinned sBPF runtime for return values, memory effects and failure cases, and MUST NOT expose arbitrary host OS operations or weaken the ABI or sandbox restrictions.

Six Mandatory Lowering Preservation Invariants
 * Bit-Exact Operational Refinement: For every PORTABLE_DUAL function and every valid input buffer satisfying the entrypoint's preconditions, executing the emitted sBPF v3 .so (on Agave/LiteSVM) and the emitted x86-64 .o/.so (on Linux AMD64) must produce bit-for-bit identical return values and output Region bytes.
 * Zero Undocumented Control-Flow Edges: Neither backend may synthesize indirect jumps, jump tables, tail-call trampolines, or hidden helper calls not present in the LLIR call graph.
 * Definite Initialization Preservation: Backend register allocation and spill-slot reuse must never introduce a read from an uninitialized register or stack slot along any path.
 * Strict Stack & Alignment Conservation: Total emitted stack frame size must never exceed the LLIR header's frame_bytes (and never exceed 4,096 bytes). On x86-64, rsp remains frozen and 16-byte aligned across the entire body with zero accesses below rsp.
 * CU Monotonicity (sBPF v3): The instruction count and syscall costs emitted by Leana.Codegen.SBPF for every basic block and bounded loop must be less than or equal to the LLIR block's CuToken deduction—ensuring Leana.SBPF.Pulse Stage 6 certifies the actual emitted bytecode within max_cu_budget (0x0506).
 * .kcert Anchor Traceability: Every exported LLIR function binds 1:1 back to a Stage 5 verified Arena 0x0D (sBPF Anchor) node and emits exact lowering metadata into .kcert Section 2 (SBPF_LOWER_MAP and/or X64_LOWER_MAP) so standalone leana-verify audits the final binary without trusting the F# compiler or register allocator.
