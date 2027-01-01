Leana x86-64 Native Target & ELF Object Specification (LX64-ABI v1.0) defines the exact System V AMD64 instruction subset, canonical register allocation, stack-frame discipline, and relocatable ELF64 object ABI emitted by Leana.Codegen.X64. It lowers from the exact same verified linear/quantitative IR as Solana sBPF v3 (LSBPF v1.0), ensuring bit-exact semantic parity between on-chain Solana programs and off-chain native binaries or F# P/Invoke libraries.
1. Architectural Baseline & Linear IR Parity Rules
To guarantee that verified Leana modules execute with identical semantics on both Solana sBPF v3 and Linux x86-64 (including Ubuntu VPS hosts and CI runners) without CPU-model drift, Leana.Codegen.X64 targets the baseline x86-64 integer ISA (x86-64-v1) with zero runtime allocator and zero hidden reference counting.
 * Exact Semantic Alignment with sBPF v3:
   * Wrapping Bitvector Arithmetic: All 64-bit and 32-bit integer operations use two's-complement wrapping semantics (BitVec 64 / BitVec 32).
   * Native 32-Bit Zero Extension: Writing any 32-bit general-purpose register (eax..r15d) in x86-64 automatically clears upper bits 32..63, matching sBPF v3 ALU32 semantics with zero extra masking instructions.
   * Native Shift Masking: x86-64 hardware masks shift counts modulo 64 for 64-bit shifts and modulo 32 for 32-bit shifts, matching sBPF v3 lsh/rsh/arsh natively.
   * Trap-Free Division: Core linear IR division and modulo are strictly unsigned (div, matching sBPF v3 after the removal of v2 sdiv/srem) and require a Stage 5 @0 proof that the divisor is non-zero. If signed division is lowered at the IR level, codegen must additionally require a proof excluding INT_MIN / -1 so x86-64 never raises a #DE hardware exception.
   * Memory Model: All @1 LinearRegion accesses lower to ordinary little-endian x86-64 loads and stores (TSO memory ordering). No atomic lock prefixes or SIMD registers are required for v1.0 single-threaded linear regions.
2. Verified x86-64 Instruction Subset
Leana.Codegen.X64 emits strictly from this compact, auditable baseline integer subset. Every instruction maps cleanly from a single verified linear IR node or structured lowering sequence.
Permitted Instruction Classes
| IR / sBPF v3 Analog | Permitted x86-64 Instructions | Lowering & Verification Constraints |
|---|---|---|
| ALU64 (add, sub, mul, or, and, xor, neg, mov) | 64-bit add, sub, imul (2- and 3-operand), or, and, xor, neg, not, mov | Two-address destructiveness resolved by register allocator or r10/r11 scratch moves; no reliance on eflags across non-branch instructions |
| ALU32 & Endianness | 32-bit add, sub, imul, or, and, xor, neg, mov; bswap (32/64-bit) and rol r16, 8 (16-bit byte-swap) | Automatically zero-extends 32-bit results to 64 bits |
| Unsigned Division & Modulo | 64-bit div r64 and 32-bit div r32 (preceded by xor edx, edx) | Requires Stage 5 non-zero divisor proof; allocator isolates rax/rdx across the instruction |
| Variable & Immediate Shifts | shl, shr, sar (both imm8 and cl operand forms) | Variable shift count placed in rcx/ecx; hardware mod-64 / mod-32 masking guaranteed |
| 64-Bit Constant Materialization (lddw) | movabs r64, imm64 (full 64-bit), mov r32, imm32 (unsigned 32-bit), mov r64, sign_ext_imm32 | Uses smallest canonical encoding; zero self-modifying immediates |
| Memory Loads & Stores | mov (32/64-bit load; 8/16/32/64-bit store), movzx (8/16-bit zero-extending load), lea (pure address arithmetic only) | Restricted to canonical [base + disp32] or [rip + disp32] (for .rodata) where base holds a verified @1 LinearRegion or rbp stack anchor |
| Comparisons & Branches | cmp, test, jmp rel32, conditional jcc rel32 (je, jne, ja, jae, jb, jbe, jg, jge, jl, jle), cmovcc, setcc | All branch targets must stay strictly within the enclosing function's .text bounds and land on valid instruction boundaries |
| Direct Calls & Returns | call rel32, ret | Direct PC-relative calls only; rsp must be 16-byte aligned immediately prior to every call |
| Optional Hardening Prefix | endbr64 (only when CET_ENDBR64_ENABLED is set in abi_flags) | Emitted exclusively at exported global function entrypoints for Linux Intel CET compatibility |
Explicitly Forbidden x86-64 Instructions (Rejected by Native Verifier)
 * Indirect Control Flow: call r64, call [mem], jmp r64, jmp [mem], and jump tables are forbidden in v1.0, preserving a 100% static call graph identical to sBPF v3.
 * Direct Kernel / Privileged Traps: syscall, sysenter, int, ud2 (outside an explicitly whitelisted diverging abort path), hlt, rdtsc, and I/O port instructions are forbidden.
 * Floating-Point & Vector Units (v1.0): x87, MMX, SSE, and AVX instructions are excluded from the v1.0 verified subset so register state and calling conventions remain purely integer-GPR and 1:1 comparable with sBPF v3.
 * Mid-Body Stack Manipulation: push, pop, enter, leave, sub rsp, and add rsp are forbidden outside the function prologue and epilogue, keeping the stack pointer static across the entire function body.
 * Segment Overrides & String Ops: fs:/gs: thread-local overrides, rep movs*/stos*, and unaligned-lock atomics are excluded; bulk memory operations lower through explicit bounded loops or whitelisted memcpy/memmove/memset primitives.
3. System V AMD64 Register Allocation & sBPF v3 Mapping
System V AMD64 provides sixteen 64-bit general-purpose registers—five more than sBPF v3's eleven registers (r0–r10). Leana exploits this surplus by establishing a canonical register partition that matches System V AMD64 C ABI directly (requiring zero wrapper shims for F# native interop / C11 calls) while dedicating two caller-saved registers exclusively to x86-64 lowering mechanics.
| x86-64 Register | System V ABI Role | Preservation | sBPF v3 Parallel | Leana Codegen Assignment |
|---|---|---|---|---|
| rax | Primary return value | Caller-saved | r0 | Return value (u64 status or scalar) and div quotient accumulator |
| rdi | Argument 1 | Caller-saved | r1 | Parameter 1 (e.g., primary @1 LinearRegion base pointer) |
| rsi | Argument 2 | Caller-saved | r2 | Parameter 2 |
| rdx | Argument 3 / 2nd return | Caller-saved | r3 | Parameter 3; also div high/remainder register (spilled/moved to r10/r11 when live across div) |
| rcx | Argument 4 | Caller-saved | r4 | Parameter 4; also variable shift count cl (shuffled via r10/r11 when live across variable shifts) |
| r8 | Argument 5 | Caller-saved | r5 | Parameter 5 |
| r9 | Argument 6 | Caller-saved | (x86-64 ext.) | Parameter 6 (supported for native C/F# FFI; unused in shared sBPF-portable modules) |
| r10, r11 | Volatile scratch | Caller-saved | (Reserved) | Dedicated Lowering Temporaries — never allocated to user IR values; reserved for movabs constants, div/cl operand staging, and 2-address copy resolution |
| rbx, r12, r13, r14 | General callee-saved | Callee-saved | r6 – r9 | Primary long-lived storage for @1 LinearRegion pointers and loop accumulators across calls |
| r15 | General callee-saved | Callee-saved | (x86-64 ext.) | Additional callee-saved slot for linear tokens or large-register-pressure loops |
| rbp | Frame pointer | Callee-saved | r10 | Strictly Read-Only Frame Anchor inside function bodies; all local stack slots address via [rbp - offset] |
| rsp | Stack pointer | Callee-saved | (VM-managed) | Strictly Frozen after prologue until epilogue; always 16-byte aligned at every call site |
Calling Convention Rules for Shared & FFI Functions
 * Scalar & Linear Region Passing: Every @ω BitVec scalar and every @1 LinearRegion pointer occupies one 64-bit integer register (rdi, rsi, rdx, rcx, r8, r9). All @0 proof arguments and region bounds are completely erased before register assignment.
 * Return Values: Functions returning a single scalar or status code return in rax. Functions returning a linear pair (scalar : @ω BitVec k, region : @1 LinearRegion) return directly in the System V two-register pair (rax, rdx) with zero memory traffic.
 * No Variadic Calls: Leana forbids calling or defining variadic C functions (...), eliminating the System V requirement to pass the SSE vector-register count in al.
 * Spill Discipline: Functions requiring more than 6 scalar/region arguments (or spilling beyond rbx, r12–r15) pass overflow arguments strictly per System V AMD64 right-to-left stack-slot rules above [rbp + 16], though shared sBPF-portable entrypoints are capped at 5 arguments to remain 100% isomorphic with sBPF v3.
4. Stack-Frame Layout & Alignment Discipline
Leana enforces a strictly fixed, static stack frame per function so that worst-case stack consumption is statically provable and mirrors sBPF v3's r10-relative addressing model.
Canonical Frame Layout (High Addresses to Low Addresses)
| Offset Relative to rbp | Contents | Alignment & Ownership Rule |
|---|---|---|
| [rbp + 16 .. +16 + 8k] | Caller-pushed stack arguments (only if more than 6 params) | Read-only from callee perspective |
| [rbp + 8] | 8-byte Return Address pushed by call | Untouchable by function body (W forbidden) |
| [rbp + 0] | Saved caller rbp pushed by prologue | Guaranteed 16-byte aligned (rbp % 16 == 0) |
| [rbp - 8 .. -8m] | Saved callee-saved registers (rbx, r12–r15, only those used by function) | Restored in exact reverse order in epilogue |
| [rbp - 8m - pad .. -frame_bytes] | Static @1 linear stack buffers and local spill slots | Total frame_bytes is a multiple of 16; accessed solely via verified negative offsets [rbp - offset] |
| rsp (rbp - frame_bytes) | Bottom of active frame | Guaranteed rsp % 16 == 0 throughout the entire function body and at every call site |
Mandatory Stack Hardening Rules
 * Red Zone Strictly Forbidden (NO_RED_ZONE): Although System V AMD64 permits leaf functions to read/write 128 bytes below rsp, Leana never accesses memory below rsp. Every live stack byte sits strictly inside [rsp, rbp), ensuring safety under async Linux signals, profiling interrupts, and formal range proofs.
 * Single-Page Guard & Frame Ceiling: Per-function frame_bytes is capped at 4,096 bytes (one x86-64 memory page, also matching Solana sBPF v3's STACK_FRAME_SIZE). Because no frame ever exceeds one 4 KiB guard page, stack allocation can never silently skip past Linux's unmapped stack guard page without needing dynamic __chkstk/stack-probe loops.
 * Static Call-Graph Depth Bound: Every function's frame_bytes is recorded in .kcert Section 2 (X64_LOWER_MAP). The static call-graph analyzer sums maximum frame sizes along all acyclic/bounded call chains and enforces a deterministic ceiling (default 256 KiB, matching sBPF v3's 64 × 4 KiB total stack footprint).
 * Definite Stack Initialization: Just as in sBPF v3, no local stack slot may be read before a dominating write, preventing stale stack data disclosure across calls.
5. Relocatable ELF64 Object ABI (.o) & Linking Contract
Unlike sBPF v3 (which ships a stripped 2-segment linked .so directly to Solana validators), Leana.Codegen.X64 emits standard Position-Independent (PIC) ELF64 Relocatable Object files (.o) that link seamlessly via lld or GNU ld into either standalone Linux x86-64 executables or shared libraries (.so) consumed by the F# .NET 10 host via F# native interop.
ELF64 File Header (Elf64_Ehdr)
| Field | Required Value | Purpose |
|---|---|---|
| e_ident | ELFCLASS64 (2), ELFDATA2LSB (1), EV_CURRENT (1), ELFOSABI_NONE (0) | Standard Linux System V AMD64 64-bit little-endian object |
| e_type | ET_REL (0x0001) | Standard relocatable object file |
| e_machine | EM_X86_64 (0x003E / 62) | AMD64 / x86-64 architecture |
| e_flags | 0x00000000 | No non-standard processor flags |
| e_entry / e_phoff / e_phnum | 0 | Relocatable .o files carry section headers, not program headers |
Required Sections & Exact Permissions
| Section Name | sh_type | sh_flags | Alignment | Contents & Contract |
|---|---|---|---|---|
| .text | SHT_PROGBITS | SHF_ALLOC + SHF_EXECINSTR | 16 bytes | Verified x86-64 machine code; every exported function starts on a 16-byte boundary |
| .rodata (if non-empty) | SHT_PROGBITS | SHF_ALLOC | 16 bytes | Immutable constants and lookup tables; addressed exclusively via RIP-relative [rip + disp32] |
| .rela.text (if relocs exist) | SHT_RELA | SHF_INFO_LINK | 8 bytes | Explicit-addend relocations targeting .text (strictly restricted to the two types below) |
| .symtab | SHT_SYMTAB | 0 | 8 bytes | Local internal functions (STB_LOCAL), exported Leana entrypoints (STB_GLOBAL, STT_FUNC, exact st_size), and whitelisted SHN_UNDEF host symbols |
| .strtab / .shstrtab | SHT_STRTAB | 0 | 1 byte | NUL-terminated ASCII symbol and section names |
| .note.GNU-stack | SHT_PROGBITS | 0 (empty, size 0) | 1 byte | Mandatory W^X Marker: Instructs Linux ld/lld to emit a non-executable PT_GNU_STACK (RW only) |
| .eh_frame (recommended) | SHT_PROGBITS | SHF_ALLOC | 8 bytes | Minimal DWARF Call Frame Information (rbp/rsp unwind rules) so perf, gdb, and .NET 10 native stack walkers unwind cleanly (zero C++ exception personality routines) |
(Note: .data, .bss, .init_array, .fini_array, and .ctors/.dtors are omitted—verified Leana modules carry zero mutable global state and execute zero static constructors on library load.)
Strict Relocation Whitelist (.rela.text)
Only two standard PIC-compatible ELF64 relocation types are allowed in .rela.text; any absolute 32-bit or text-modifying relocation (R_X86_64_32, R_X86_64_32S, R_X86_64_64) is forbidden so the object links cleanly into PIE executables and shared .so libraries without text relocations:
 * R_X86_64_PC32 (type 2): Used exclusively for RIP-relative .rodata references (lea reg, [rip + sym] or mov reg, [rip + sym] with addend -4) and internal cross-section symbols.
 * R_X86_64_PLT32 (type 4): Used exclusively for call rel32 instructions targeting exported or whitelisted external C-ABI functions (with addend -4).
Contrast with sBPF v3 Null-Guard Policy
Because Linux x86-64 unmaps page 0 (0x0000–0x0FFF) in hardware and the system linker places .rodata into a non-zero virtual page, .rodata does not suffer from sBPF v3's address-zero readability hazard. However, Leana's linear IR never constructs null pointers regardless of target, and .rodata symbols remain strictly non-zero in both backends.
6. .kcert v1.0 Binding & Cross-Target Parity Contract
The native x86-64 backend plugs cleanly into .kcert v1.0 without altering the core wire header or sBPF v3 verification flow:
.kcert Metadata Contract (X64_LOWER_MAP, Section 2 record_kind = 0x0005)
Whenever .kcert Header Flag Bit 3 (HAS_X64_METADATA, 0x0008) is set, Section 2 includes one X64_LOWER_MAP record (4 u32 words) per exported native function:
 * Word 0 (text_offset): Byte offset of the function's entrypoint inside the .o file's .text section (must be 16-byte aligned).
 * Word 1 (text_len): Exact byte length of the function's machine code inside .text.
 * Word 2 (frame_bytes): Proven static stack frame size (multiple of 16, at most 4,096).
 * Word 3 (abi_flags): Bitmask of target contract properties:
   * Bit 0 (0x0001) — SYS_V_AMD64_C_ABI: Function conforms to System V AMD64 C calling convention.
   * Bit 1 (0x0002) — NO_RED_ZONE: Mandatory (1) in v1.0; zero accesses below rsp.
   * Bit 2 (0x0004) — PIC_RIP_RELATIVE: Mandatory (1) in v1.0; strictly PC32/PLT32 relocations only.
   * Bit 3 (0x0008) — CET_ENDBR64_ENABLED: Function begins with 4-byte endbr64 landing pad.
   * Bit 4 (0x0010) — FREESTANDING_NO_EXT_CALLS: Function contains zero SHN_UNDEF external symbols (pure self-contained native code).
   * Bits 5–31: Reserved; must be 0.
Native Interop & Dual-Target Differential Verification
 * Zero-Overhead .NET 10 F# Interop: Linking the emitted .o into a shared library (lib<module>.so) via lld -shared exposes every exported Leana function directly to F# through F# native interop: explicit Cdecl delegates bound to the exports of a library loaded under the host's control, with correctly typed blittable arguments, explicit buffer lifetimes, and zero marshaling for pinned spans/buffers and scalar uint64/uint32 types. References to F# native interop in these specifications mean this mechanism; `[<LibraryImport>]` cannot serve it because its source generator emits only C#.
 * Cross-Architecture Parity Gate (leana-diff --cross-target): For every shared linear IR test program in corpus/, CI compiles the exact same verified IR to both sBPF v3 .so (executed on Agave / LiteSVM) and x86-64 .so (invoked via F# native interop on identical byte buffers), asserting 100% bit-exact equivalence on return values (r0 vs rax) and mutated @1 LinearRegion output buffers. Any divergence immediately flags a lowering bug in either Leana.Codegen.SBPF or Leana.Codegen.X64.
