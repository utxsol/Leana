Leana sBPF v3 Binary & Sealevel ABI Specification (LELF-ABI v1.0) defines the exact byte-for-byte ELF64 container, SIMD-0189 headers, SIMD-0178 static syscall linking, and Sealevel zero-copy account-deserialization contract that Leana.Codegen.SBPF must emit and Leana.SBPF.Pulse must certify.
1. Canonical sBPF v3 ELF File Structure
Under SIMD-0189 and SIMD-0500, Solana validators do not support legacy dynamic ELF structures (PT_DYNAMIC, runtime relocations, symbol tables) for new sBPF v3 deployments: Agave rejects PT_DYNAMIC where it reads the program headers and ignores trailing ones, while Leana forbids it anywhere (Canonical Program Header Policy, section 1). Leana.Codegen.SBPF emits a strictly contiguous, stripped ELF64 file with zero inter-segment gaps and zero section headers in production artifacts.
Two canonical file layouts are valid depending on whether the compiled program contains read-only constant data:
| Layout Mode | e_phnum | Contiguous File Byte Order (Offset 0x00 to EOF) | First Segment File Offset |
|---|---|---|---|
| 2-Segment Mode (.rodata non-empty) | 2 | Elf64_Ehdr (64 B) → Phdr[0] .rodata (56 B) → Phdr[1] .text (56 B) → .rodata bytes → .text bytes | 0xB0 (176 bytes; divisible by 8) |
| 1-Segment Mode (.rodata empty) | 1 | Elf64_Ehdr (64 B) → Phdr[0] .text (56 B) → .text bytes | 0x78 (120 bytes; divisible by 8) |
Explicitly Omitted ELF Artifacts: PT_DYNAMIC, .dynamic, .dynsym, .dynstr, .rel.dyn, .rela.dyn, .bss, writable .data, and section header tables (validator ignores section headers under SIMD-0189; optional debug metadata may only be appended in non-canonical debug builds).
Canonical Program Header Policy: a Leana sBPF v3 binary has exactly the e_phnum PT_LOAD program headers laid out above and no other program header. The pinned Agave v3 loader, including its deployment path, accepts an appended PT_DYNAMIC program header whose other offsets are adjusted to match; Leana is deliberately stricter, and leana-verify MUST reject it.
2. SIMD-0189 ELF64 File Header (Elf64_Ehdr, 64 Bytes)
Every emitted .so file must be at least 64 bytes and populate offsets 0x00–0x3F in little-endian byte order:
| Byte Offset | Size | Field | SIMD-0189 Validator Requirement | Leana Canonical Emitted Value |
|---|---|---|---|---|
| 0x00 | 4 B | e_ident.ei_mag | Must equal [0x7F, 0x45, 0x4C, 0x46] | 0x7F, 'E', 'L', 'F' |
| 0x04 | 1 B | e_ident.ei_class | Must equal ELFCLASS64 (0x02) | 0x02 |
| 0x05 | 1 B | e_ident.ei_data | Must equal ELFDATA2LSB (0x01) | 0x01 |
| 0x06 | 1 B | e_ident.ei_version | Must equal EV_CURRENT (0x01) | 0x01 |
| 0x07 | 1 B | e_ident.ei_osabi | Must equal ELFOSABI_NONE (0x00) | 0x00 |
| 0x08 | 1 B | e_ident.ei_abiversion | Must equal 0x00 | 0x00 |
| 0x09 | 7 B | e_ident.ei_pad | Must equal seven 0x00 bytes | [0x00; 7] |
| 0x10 | 2 B | e_type | Not checked by validator | ET_DYN (0x0003) for readelf/llvm-objdump compatibility |
| 0x12 | 2 B | e_machine | Must equal EM_BPF (0x00F7 / 247) | 0x00F7 |
| 0x14 | 4 B | e_version | Must equal EV_CURRENT (0x00000001) | 0x00000001 |
| 0x18 | 8 B | e_entry | Must fall within .text segment virtual bounds | 0x0000_0001_0000_0000 + (entrypoint_pc * 8) (8-byte aligned) |
| 0x20 | 8 B | e_phoff | Must equal 64 (0x40) | 0x0000_0000_0000_0040 |
| 0x28 | 8 B | e_shoff | Not checked by validator | 0x0000_0000_0000_0000 (stripped canonical binary) |
| 0x30 | 4 B | e_flags | Must equal 0x00000003 (sBPF v3 per SIMD-0161 / SIMD-0377) | 0x00000003 |
| 0x34 | 2 B | e_ehsize | Must equal 64 (0x0040) | 0x0040 |
| 0x36 | 2 B | e_phentsize | Must equal 56 (0x0038) | 0x0038 |
| 0x38 | 2 B | e_phnum | Must be at least 1; e_phoff + e_phnum * 56 <= file_len | 2 (if .rodata non-empty) or 1 (if .rodata empty) |
| 0x3A | 2 B | e_shentsize | Not checked by validator | 0x0000 |
| 0x3C | 2 B | e_shnum | Not checked by validator | 0x0000 |
| 0x3E | 2 B | e_shstrndx | Not checked by validator | 0x0000 |
3. Two-Segment .rodata / .text Program Header Layout (Elf64_Phdr, 56 Bytes Each)
SIMD-0189 locks the exact program header order, permissions, virtual addresses, and contiguity rules. If Phdr[0].p_flags is not PF_R, the validator skips the .rodata slot and treats Phdr[0] directly as .text (PF_X).
Program Header Entry Specifications
| Field (Offset, Size) | Phdr[0] — .rodata (Optional; 2-Segment Mode Only) | Phdr[1] (or Phdr[0] in 1-Segment Mode) — .text (Required) |
|---|---|---|
| p_type (+0x00, 4 B) | PT_LOAD (0x00000001) | PT_LOAD (0x00000001) |
| p_flags (+0x04, 4 B) | PF_R (0x00000004, read-only) | PF_X (0x00000001, execute-only) |
| p_offset (+0x08, 8 B) | 0xB0 (176 bytes = 64 + 2 * 56) | 0xB0 + rodata.p_filesz (2-segment) or 0x78 (1-segment) |
| p_vaddr (+0x10, 8 B) | 0x0000_0000_0000_0000 (0 << 32) | 0x0000_0001_0000_0000 (1 << 32) |
| p_paddr (+0x18, 8 B) | Must equal p_vaddr (0x0) | Must equal p_vaddr (0x1_0000_0000) |
| p_filesz (+0x20, 8 B) | rodata_byte_len (divisible by 8, at least 16, strictly less than 2^32) | insn_count * 8 (divisible by 8, at least 8, strictly less than 2^32) |
| p_memsz (+0x28, 8 B) | Must equal p_filesz | Must equal p_filesz |
| p_align (+0x30, 8 B) | Ignored by validator; Leana emits 8 | Ignored by validator; Leana emits 8 |
Mandatory .rodata Layout & Null-Guard Invariant
Because .rodata maps to virtual address 0x0_0000_0000 in sBPF v3, address 0 is readable memory rather than an unmapped trap page. Leana.Codegen.SBPF enforces three strict rules whenever .rodata is present:
 * 8-Byte Zero Null-Guard: Bytes 0..7 of .rodata (virtual addresses 0x0..0x7) must be zero-filled padding. No program constant, string, pubkey, or lookup table may be placed below virtual address 0x8.
 * 8-Byte Tail Padding: Total .rodata length must be padded with zero bytes to an exact multiple of 8 bytes so rodata.p_filesz % 8 == 0 and .text begins on an 8-byte file offset.
 * Exact .kcert Mirroring: Every constant slice referenced by .text must match a declared SBPF_REGION record (perm = R, base_vaddr >= 8, base_vaddr + byte_len <= rodata_byte_len) in .kcert Section 2.
4. SIMD-0178 Static Syscall Linking & Call Encoding
Under SIMD-0178, runtime relocation patching is eliminated. Every call instruction uses opcode 0x85 and distinguishes external syscalls from internal function calls strictly through the src register nibble:
| Call Kind | opcode (8 b) | dst (4 b) | src (4 b) | offset (16 b) | imm (32 b, little-endian) | Linker / Codegen Resolution Rule |
|---|---|---|---|---|---|---|
| Static Syscall | 0x85 | 0x0 | 0x0 | 0x0000 | Unsigned 32-bit Murmur32 hash of the exact ASCII syscall name | Resolved directly at compile time from Leana's fixed v1.0 syscall table; no symbol entry or relocation emitted |
| Internal Function Call | 0x85 | 0x0 | 0x1 | 0x0000 | Signed 32-bit PC-relative instruction offset: target_pc - (call_pc + 1) | Resolved at codegen time against .text function offsets; must never target slot pc + 1 of a lddw |
Reference Static Syscall Byte Encodings (Verification Test Vectors)
 * abort: Murmur32("abort") → little-endian instruction bytes 85 00 00 00 11 1A FC B6.
 * sol_log_: Murmur32("sol_log_") → little-endian instruction bytes 85 00 00 00 BD 59 75 20.
Link-Time Completeness Contract
 * Zero Unresolved Symbols: Leana.Codegen.SBPF fails compilation immediately if any external symbol is not present in Leana's fixed v1.0 syscall table (equivalent to -z defs).
 * Bitmask Coupling: Every static syscall hash emitted into .text must have its corresponding bit (0..17) enabled in .kcert Section 4's syscall_mask_lo/hi, or Stage 6 rejects the artifact with ERR_SBPF_FORBIDDEN_SYSCALL (0x0507).
5. Sealevel Zero-Copy Account-Deserialization ABI
At program entry (e_entry), the Solana VM sets r1 = 0x4_0000_0000 (MM_INPUT_START), pointing to the aligned input buffer constructed by Agave's serialize_parameters_aligned(). Leana's generated entrypoint prologue parses this buffer in place with zero heap allocation, converting raw byte slices directly into disjoint @1 LinearRegion tokens.
Top-Level Input Buffer Layout (MM_INPUT_START)
 * Account Count (+0x00, 8 bytes): Little-endian u64 specifying num_accounts (0 <= num_accounts <= 255 per Solana's instruction account reference limit).
 * Serialized Account Entries (num_accounts sequential records): Every entry begins on an 8-byte aligned address. Each entry's first byte (dup_marker) determines its layout:
   * Case A — Duplicate Account (dup_marker != 0xFF, 8 bytes total):
     * Byte +0 (1 B): dup_marker (u8 in 0 .. current_index - 1), identifying the index of the first occurrence of this account in the instruction.
     * Bytes +1..+7 (7 B): Alignment padding.
   * Case B — Unique Account (dup_marker == 0xFF, variable size, 8-byte aligned end):
| Relative Offset | Size (Bytes) | Field | Type / Representation | Leana QTT Permission & Handling |
|---|---|---|---|---|
| +0 | 1 | dup_marker | u8 (0xFF) | Read-only (R) |
| +1 | 1 | is_signer | u8 (0 or 1) | Read-only (R) |
| +2 | 1 | is_writable | u8 (0 or 1) | Read-only (R); governs permission mask of lamports/data/owner |
| +3 | 1 | executable | u8 (0 or 1) | Read-only (R) |
| +4 | 4 | original_data_len | [0u8; 4] (zero-initialized by runtime) | Reserved / SDK scratch slot; untouched unless tracking realloc delta |
| +8 | 32 | key | 32-byte Pubkey | Read-only (R) |
| +40 | 32 | owner | 32-byte Pubkey | RW only if is_writable == 1, else R |
| +72 | 8 | lamports | u64 (little-endian) | RW only if is_writable == 1, else R |
| +80 | 8 | data_len | u64 (little-endian) | RW only if is_writable == 1 (for realloc), else R |
| +88 | data_len | data | [u8; data_len] | @1 LinearRegion with RW if is_writable == 1, else R |
| +88 + data_len | 10,240 + pad | realloc_space + align_pad | Zero-filled MAX_PERMITTED_DATA_INCREASE (10,240 B) + alignment padding | Zero-filled growth capacity for realloc; pad = (8 - (data_len mod 8)) mod 8 so next field is 8-byte aligned (BPF_ALIGN_OF_U128 = 8) |
| +88 + data_len + 10,240 + pad | 8 | rent_epoch | u64 (little-endian; u64::MAX for default/exempt accounts) | Read-only (R) |
 * Trailing Instruction Payload & Program ID (immediately after the final account's rent_epoch):
   * Instruction Data Length (8 bytes): Little-endian u64 (ix_data_len), guaranteed 8-byte aligned.
   * Instruction Data (ix_data_len bytes): Raw instruction payload exposed as a read-only (R) @1 LinearRegion.
   * Program ID (32 bytes): Executing program's Pubkey, placed immediately after instruction_data with zero alignment padding.
Critical Zero-Copy ABI Rules for Leana.Codegen.SBPF
 * Unaligned program_id Hazard: Because no padding sits between instruction_data and program_id, program_id has 1-byte alignment whenever ix_data_len % 8 != 0. Codegen must type the program_id LinearRegion with align = 1 (never align = 8).
 * Account Cursor Advancement Formula: For a unique account with data_len = L, total entry byte stride is exactly 96 + 10,240 + L + ((8 - (L mod 8)) mod 8) (equivalently 10,336 + ((L + 7) & ~7)). Because 88 and 10,240 are both multiples of 8, the alignment rounding simplifies cleanly to rounding L up to the next 8-byte multiple—minimizing prologue CU cost.
 * Duplicate Account Non-Aliasing Guard: When the prologue encounters dup_marker != 0xFF for an account expected to be writable (@1 RW), it must either reject the instruction immediately with an error code in r0 (default safe profile) or bind an explicit alias handle without minting a second @1 LinearRegion—preserving QTT disjointness without runtime borrow-flag overhead.
 * Static Account-Count Specialization: When a Leana entrypoint declares a fixed expected account count N (with optional trailing accounts), codegen emits a straight-line unrolled prologue (matching Pinocchio-style zero-overhead deserialization) whose worst-case CU cost is statically exact for Stage 6 verification.
6. Runtime Write-Back Contract & .kcert-to-ELF Binding
Sealevel Write-Back Rules (deserialize_parameters_aligned)
When the program executes exit with r0 == 0, Agave reads modified state back from MM_INPUT_START and enforces five consensus invariants that Leana's type system models at compile time:
 * Only Writable Accounts Commit: Changes to lamports, data, data_len, or owner are applied strictly to accounts with is_writable == 1; writing to any is_writable == 0 account aborts the transaction.
 * Owner-Gated Mutations: Only the current owner program may debit lamports, modify data, resize data_len, or reassign owner. Any program may credit lamports to a writable account.
 * Lamport Conservation: Total sum of lamports across all accounts before and after execution must be identical.
 * Realloc Growth Ceiling: Updated data_len may increase by at most MAX_PERMITTED_DATA_INCREASE (10,240 bytes) per account per instruction (and 20 MiB total across the transaction), and must stay within the pre-allocated zeroed realloc slice.
 * Non-Zero Exit Aborts All State: Returning any non-zero u64 in r0 discards all input-buffer mutations atomically.
Binding Between Emitted .so and .kcert Section 4
To ensure leana-verify certifies the exact deployable .so binary rather than a detached bytecode array:
 * Exact .text Byte Identity: The raw instruction stream stored in .kcert Section 4 (words 8..end) must be byte-for-byte identical to the .text segment (Phdr[1] or Phdr[0] in 1-segment mode) of the emitted .so.
 * Exact .rodata Byte Identity: In 2-segment mode, the concatenated RODATA_DATA records in .kcert Section 2 must be byte-for-byte identical to the .rodata segment (Phdr[0]). In 1-segment mode, no RODATA_DATA record may be present.
 * Header & Metadata Consistency: e_entry in Elf64_Ehdr must equal 0x1_0000_0000 + (Section4.entrypoint_pc * 8); Phdr[0].p_filesz (when present) must equal Section4.rodata_byte_len; and Phdr[.text].p_filesz must equal Section4.insn_count * 8.
 * Final Certification Gate (leana-verify <file.kcert> <program.so>): The standalone C11 verifier validates .kcert Stages 1–6, parses the .so against every SIMD-0189 rule in Sections 2–3 above, confirms byte-exact .text and .rodata parity, and exits 0 only when both the mathematical proof and the deployable Solana ELF binary match identically.
