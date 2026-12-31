The Leana Certificate (.kcert) v1.0 wire contract defines the single authoritative, pointer-free binary boundary between the untrusted F# host (leana-lsp, leanac, JIT tactics, external solvers) and the dual-extracted F* + Pulse verification kernel (Custard F# in-process and standalone C11 leana-verify).
1. Global Wire & ABI Rules
Every producer (F# serializer) and consumer (Custard F# kernel, Custard C11 library, standalone leana-verify) must enforce these invariants identically:
 * Byte Order & Word Alignment: Strictly little-endian throughout, aligned to 4-byte (u32) words. Every section begins and ends on a 4-byte boundary so the Pulse kernel consumes flat u32 arrays directly across both .NET 10 and C11 with zero struct-padding ambiguity or byte-swapping overhead on x86-64, ARM64, and Solana sBPF (bpfel).
 * Canonical Exact Sizing: No trailing bytes, slack space, or uninitialized padding are permitted. Every reserved bit or reserved field must be 0; any non-zero reserved bit is an immediate rejection.
 * Zero-Pointer Representation: No memory addresses, strings, or object handles cross the wire. All cross-references use bounded u32 indices into flat sections.
 * Hard Capacity Ceilings: Every section length has a compile-time maximum enforced before allocation or indexing so Pulse proofs never risk u32 or size_t arithmetic overflow.
 * Two-Layer Split: On disk and in CI, .kcert is a single contiguous byte stream starting with the 64-byte header. At the in-process F# / C11 kernel entry point (Leana.Entry.Pulse.verify_kcert_buffer), the framing layer verifies the header and SHA-256 digest, defensively clones the slices in F#, and hands the four flat u32 payload arrays plus metadata scalars into the Pulse verifier.
2. Fixed File Header (64 Bytes / 16 u32 Words)
The header occupies byte offsets 0x00 through 0x3F (one CPU cache line). All payload sections begin immediately at offset 0x40.
| Byte Offset | Word Index | Size | Field Name | Specification & Constraints |
|---|---|---|---|---|
| 0x00 | 0 | 4 B (u32) | magic | Exact ASCII "LNAC" (0x4C, 0x4E, 0x41, 0x43; little-endian 0x43414E4C) |
| 0x04 | 1 (low) | 2 B (u16) | major_version | Must equal 1; any mismatch triggers immediate version rejection |
| 0x06 | 1 (high) | 2 B (u16) | minor_version | Currently 0; forward-compatible only if reserved bits remain 0 |
| 0x08 | 2 | 4 B (u32) | feature_flags | Bitmask of enabled sections/modes (defined below); bits 4–31 must be 0 |
| 0x0C | 3 | 4 B (u32) | root_theorem_id | Arena index of the top-level theorem/program; must be strictly less than node_count |
| 0x10 | 4 | 4 B (u32) | node_count | Number of 16-byte Arena nodes; must be at least 1 and at most 1,048,576 (16 MiB) |
| 0x14 | 5 | 4 B (u32) | aux_pool_words | Length of Section 2 in u32 words; at most 2,097,152 words (8 MiB) |
| 0x18 | 6 | 4 B (u32) | lrat_word_count | Length of Section 3 in u32 words; at most 4,194,304 words (16 MiB) |
| 0x1C | 7 | 4 B (u32) | sbpf_word_count | Length of Section 4 in u32 words; must be even and at most 262,144 words (1 MiB) |
| 0x20 | 8–15 | 32 B (8 x u32) | payload_sha256 | Full SHA-256 digest computed over all payload bytes from offset 0x40 to EOF |
Feature Flags (feature_flags bitmask):
 * Bit 0 (0x0001) — HAS_LRAT: Section 3 contains binary LRAT bitvector/SAT certificates. If 0, lrat_word_count must be 0. If 1, lrat_word_count must be greater than 0.
 * Bit 1 (0x0002) — HAS_SBPF_V3: Section 4 contains an sBPF v3 bytecode payload and sandbox metadata. If 0, sbpf_word_count must be 0. If 1, sbpf_word_count must be at least 8.
 * Bit 2 (0x0004) — LINEAR_QTT_STRICT: Enforces strict quantitative linearity (@0 erased proofs, @1 linear ownership) across the root theorem and lowered functions. Required whenever HAS_SBPF_V3 is set.
 * Bit 3 (0x0008) — HAS_X64_METADATA: Section 2 includes System V AMD64 lowering metadata records.
 * Bits 4–31: Reserved; must be 0.
Exact File Size Invariant:
Total file length in bytes must equal exactly 64 + (node_count * 16) + ((aux_pool_words + lrat_word_count + sbpf_word_count) * 4).
3. Section 1: Flat Term Arena (node_count * 4 Words)
Every expression, type, binder, and proof step lives in a flat array of fixed 16-byte (4 x u32) nodes.
 * Strict DAG Ordering Invariant: For every node at index i, every child term_id it references must be strictly less than i. Cycles and forward references are structurally impossible, guaranteeing linear-pass validation and bounded traversal without recursion.
 * Zero-Based De Bruijn Indexing: Bound variables reference enclosing binders by 0-based de Bruijn index.
16-Byte Node Word Layout
| Word | Bit Range | Field | Meaning |
|---|---|---|---|
| Word 0 | Bits 0..7 | node_tag | Node kind (0x01 through 0x0D, defined below) |
| Word 0 | Bits 8..10 | multiplicity | Quantitative Type Theory grade: 0 = Erased (@0), 1 = Linear (@1), 2 = Unrestricted (@ω), 3..7 = Reserved (0) |
| Word 0 | Bits 11..15 | flags | Bit 11 = PROOF_IRRELEVANT, Bit 12 = IMPLICIT_BINDER, Bits 13–15 = Reserved (0) |
| Word 0 | Bits 16..31 | aux16 | Tag-specific 16-bit immediate (e.g., bitvector width 1..64, primitive opcode, or universe shift) |
| Word 1 | Bits 0..31 | payload_a | Primary operand (child term_id, de Bruijn index, universe level, or aux_pool word offset) |
| Word 2 | Bits 0..31 | payload_b | Secondary operand (child term_id, body term_id, or LRAT obligation_id) |
| Word 3 | Bits 0..31 | hash32 | Deterministic 32-bit FNV-1a digest over (Word 0, Word 1, Word 2) verified by the kernel for hash-consed NbE |
Allowed Node Tags (node_tag)
| Tag | Name | aux16 | payload_a | payload_b | Structural Invariant |
|---|---|---|---|---|---|
| 0x01 | Universe | 0 | Universe level u32 (max 64) | 0 | Leaf node; multiplicity must be 0 |
| 0x02 | Var | 0 | De Bruijn index | 0 | Must be in scope of enclosing binders |
| 0x03 | Pi (Dependent Fn) | 0 | Domain term_id | Codomain term_id | Both children strictly less than i |
| 0x04 | Lambda | 0 | Parameter type term_id | Body term_id | Both children strictly less than i; usage must obey multiplicity |
| 0x05 | App | 0 | Function term_id | Argument term_id | Both children strictly less than i |
| 0x06 | Let | 0 | Bound value term_id | Body term_id | Type inferred/checked against aux_pool annotation if tagged |
| 0x07 | BitVec Type | Width (1..64) | 0 | 0 | Width 0 or greater than 64 rejected |
| 0x08 | BitVec Literal | Width (1..64) | aux_pool word offset | 0 | Points to a BV64_LIT record in Section 2 |
| 0x09 | BitVec Op | Op ID (ALU/shift/cmp) | Left operand term_id | Right operand term_id (or 0 if unary) | Operands must have matching bitwidths |
| 0x0A | Linear Region | Permissions bitmask | Byte length (u32) | Element type term_id | Requires multiplicity == 1 (@1) in strict QTT mode |
| 0x0B | Inductive / Match | Arity / arm count | Head or scrutinee term_id | aux_pool descriptor offset | Points to an IND_DESC record in Section 2 |
| 0x0C | LRAT Discharge | 0 | Proved goal term_id | obligation_id in Section 3 | Requires HAS_LRAT; goal CNF must match verified empty clause |
| 0x0D | sBPF Anchor | 0 | Verified function term_id | aux_pool lowering offset | Requires HAS_SBPF_V3; binds core term to Section 4 entrypoint |
4. Section 2: Auxiliary Constant & Metadata Pool (aux_pool_words Words)
Section 2 keeps Arena nodes fixed at 16 bytes while holding variable-width or 64-bit records. It consists of back-to-back self-describing word records, each starting with a 1-word header:
 * Record Header (u32): Bits 0..15 = record_kind (u16), Bits 16..31 = payload_word_len (u16, excluding the header word).
 * Exact Packing Rule: Walking sequential records from word 0 must land on exactly aux_pool_words with zero leftover words.
| record_kind | Name | Payload Length | Payload Layout |
|---|---|---|---|
| 0x0001 | BV64_LIT | 2 words | lo32, hi32 (little-endian 64-bit constant; bits above declared width must be 0) |
| 0x0002 | IND_DESC | 2 + N words | inductive_id, arm_count (N), followed by N Arena term_ids (all strictly less than referencing node) |
| 0x0003 | SBPF_REGION | 4 words | base_vaddr_lo, base_vaddr_hi, byte_len, perm_flags (R=1, W=2, X=4; W and X simultaneously forbidden) |
| 0x0004 | SBPF_LOWER_MAP | 4 words | entrypoint_pc, max_cu_claim, stack_bytes_claim, region_table_offset |
| 0x0005 | X64_LOWER_MAP | 4 words | text_offset, text_len, frame_bytes, abi_flags (requires HAS_X64_METADATA) |
5. Section 3: Binary LRAT Certificate Stream (lrat_word_count Words)
Rather than byte-oriented variable-length LEB128 (which complicates Pulse loop invariants and array slicing), Leana uses word-aligned binary LRAT. Every SAT/bitvector proof obligation emitted by untrusted CaDiCaL is framed as an independent obligation block:
 * Obligation Header (4 words):
   * obligation_id (u32, strictly sequential 0, 1, 2, ...)
   * max_var_id (u32, strictly positive, capped at 262,144)
   * initial_clause_count (u32)
   * step_count (u32, number of Add/Delete derivation steps following)
 * Derivation Steps (step_count sequential records):
   * Add Clause (op_word low 16 bits = 1, high 16 bits = 0):
     * clause_id (u32, strictly increasing above previous clause IDs)
     * lit_count (u32)
     * hint_count (u32, must be at least 1)
     * lit_count words of literals encoded as 2 * var_id (positive) or 2 * var_id + 1 (negated)—eliminating signed-integer overflow hazards inside Pulse
     * hint_count words of antecedent clause_id hints (bit 31 = 0 for RUP unit propagation, bit 31 = 1 for RAT witness marker)
   * Delete Clause (op_word low 16 bits = 2, high 16 bits = 0):
     * del_count (u32)
     * del_count words of active clause_ids to retire
 * Termination Invariant: The final Add Clause step of every obligation must have lit_count == 0 (the empty clause proving UNSAT), and the initial clauses must match the kernel's deterministic bit-blasting of the referencing 0x0C Arena node.
6. Section 4: sBPF v3 Bytecode & Sandbox Block (sbpf_word_count Words)
Present only when HAS_SBPF_V3 is set. Consists of a fixed 8-word (32-byte) sub-header followed immediately by raw 64-bit little-endian sBPF v3 instructions (2 words per instruction).
| Relative Word | Field | Specification & Constraints |
|---|---|---|
| 0 | sbpf_version | Must equal 3 (Solana sBPF v3) |
| 1 | insn_count | Must equal (sbpf_word_count - 8) / 2 and be at least 1 |
| 2 | entrypoint_pc | Instruction index of program entry; strictly less than insn_count |
| 3 | max_cu_budget | Proven upper bound on compute units for any input path |
| 4 | stack_frame_bytes | Static frame size; must be a multiple of 8 and within Solana's sBPF v3 per-frame stack limit |
| 5 | rodata_byte_len | Read-only data footprint validated against SBPF_REGION descriptors |
| 6 | syscall_mask_lo | Low 32 bits of whitelisted Solana syscall bitmask |
| 7 | syscall_mask_hi | High 32 bits of whitelisted Solana syscall bitmask |
| 8 .. end | instructions | insn_count raw 64-bit sBPF v3 instructions (u32 low, u32 high per slot) |
7. Authoritative Kernel Status Codes (u32)
Status codes are partitioned into non-overlapping hex ranges (0x0000–0x06FF). Every code maps 1:1 across Pulse, Custard F#, Custard C11, leana-verify exit diagnostics, and leana-lsp error reporting.
0x0000 — Success
| Code | Symbolic Name | Meaning |
|---|---|---|
| 0x0000 | OK_VERIFIED | All enabled stages passed; certificate and target artifact are mathematically verified |
0x0100–0x01FF — Framing, Header & Cryptographic Integrity
| Code | Symbolic Name | Trigger Condition |
|---|---|---|
| 0x0101 | ERR_HDR_TRUNCATED | Input buffer is shorter than 64 bytes |
| 0x0102 | ERR_HDR_BAD_MAGIC | Bytes 0x00..0x03 do not equal "LNAC" |
| 0x0103 | ERR_HDR_UNSUPPORTED_VERSION | major_version is not 1 |
| 0x0104 | ERR_HDR_RESERVED_BITS | Any reserved bit in feature_flags or reserved header field is non-zero |
| 0x0105 | ERR_HDR_LENGTH_MISMATCH | Actual file byte length does not equal the exact sum of header plus declared sections |
| 0x0106 | ERR_HDR_CAPACITY_EXCEEDED | Any section count exceeds its hard ceiling (node_count, aux_pool, lrat, or sbpf) |
| 0x0107 | ERR_HDR_FLAG_SECTION_CONFLICT | Section is non-empty when its feature flag is 0, or empty/undersized when its flag is 1 |
| 0x0108 | ERR_HDR_SHA256_MISMATCH | Computed SHA-256 over bytes 0x40..EOF does not match payload_sha256 |
0x0200–0x02FF — Arena & Aux Pool Structural Integrity
| Code | Symbolic Name | Trigger Condition |
|---|---|---|
| 0x0201 | ERR_ARENA_EMPTY_OR_BAD_ROOT | node_count == 0 or root_theorem_id is greater than or equal to node_count |
| 0x0202 | ERR_ARENA_UNKNOWN_TAG | node_tag is outside 0x01..0x0D |
| 0x0203 | ERR_ARENA_RESERVED_NODE_BITS | Reserved multiplicity value (3..7) or reserved flag bit (13–15) is non-zero |
| 0x0204 | ERR_ARENA_ACYCLICITY_VIOLATION | Any child term_id is greater than or equal to its parent node index i |
| 0x0205 | ERR_ARENA_HASH32_MISMATCH | Stored Word 3 digest does not equal FNV-1a of (Word 0, Word 1, Word 2) |
| 0x0206 | ERR_AUX_MALFORMED_RECORD | Unknown record_kind, length overrun, or leftover words at end of Section 2 |
| 0x0207 | ERR_AUX_BAD_OFFSET | Arena node points to an out-of-bounds or mismatched-kind offset in Section 2 |
| 0x0208 | ERR_AUX_NONCANONICAL_LITERAL | BV64_LIT contains non-zero bits above the referencing node's declared bitwidth |
0x0300–0x03FF — Core Typechecker, QTT Linearity & NbE
| Code | Symbolic Name | Trigger Condition |
|---|---|---|
| 0x0301 | ERR_TC_UNBOUND_VAR | De Bruijn index exceeds current binder context depth |
| 0x0302 | ERR_TC_UNIVERSE_VIOLATION | Universe level exceeds maximum (64) or violates predicativity rule |
| 0x0303 | ERR_TC_TYPE_MISMATCH | Inferred argument/body type is not definitionally equal to expected type under NbE |
| 0x0304 | ERR_TC_NOT_A_FUNCTION | Application head does not reduce to a Pi type |
| 0x0305 | ERR_TC_BITVEC_WIDTH_MISMATCH | Bitvector operation operands have mismatched or invalid widths |
| 0x0306 | ERR_QTT_LINEAR_DROPPED | A @1 linear variable or buffer was never consumed on a control path |
| 0x0307 | ERR_QTT_LINEAR_DUPLICATED | A @1 linear variable or buffer was consumed more than once |
| 0x0308 | ERR_QTT_ERASED_IN_RUNTIME | An @0 erased proof term was referenced in a runtime (@1 or @ω) position |
| 0x0309 | ERR_NBE_STEP_LIMIT | Definitional equality reduction exhausted deterministic kernel step ceiling |
0x0400–0x04FF — Binary LRAT Certificate Verification
| Code | Symbolic Name | Trigger Condition |
|---|---|---|
| 0x0401 | ERR_LRAT_TRUNCATED_STREAM | Obligation or step record extends past lrat_word_count |
| 0x0402 | ERR_LRAT_BAD_OBLIGATION_ID | Referenced obligation_id does not exist or IDs are non-sequential |
| 0x0403 | ERR_LRAT_BAD_OP_OR_VAR | Step opcode is not 1 (Add) or 2 (Delete), or literal exceeds max_var_id |
| 0x0404 | ERR_LRAT_CLAUSE_ID_ORDER | Added clause_id is not strictly greater than prior ID, or references inactive clause |
| 0x0405 | ERR_LRAT_RUP_FAILED | Unit propagation over supplied hints did not derive a conflict |
| 0x0406 | ERR_LRAT_RAT_FAILED | Resolution Asymmetric Tautology witness check failed on pivot literal |
| 0x0407 | ERR_LRAT_NO_EMPTY_CLAUSE | Obligation stream ended without deriving the empty clause (lit_count == 0) |
| 0x0408 | ERR_LRAT_GOAL_CNF_MISMATCH | Initial clauses do not match the kernel's deterministic bit-blasting of the 0x0C Arena goal |
0x0500–0x05FF — sBPF v3 Sandbox, CU & Lowering Verification
| Code | Symbolic Name | Trigger Condition |
|---|---|---|
| 0x0501 | ERR_SBPF_BAD_SUBHEADER | sbpf_version is not 3, odd word count, or insn_count mismatch |
| 0x0502 | ERR_SBPF_ILLEGAL_OPCODE | Disallowed, deprecated, or unknown sBPF v3 instruction encoding |
| 0x0503 | ERR_SBPF_JUMP_OUT_OF_BOUNDS | Static branch/call target lands outside 0..insn_count - 1 or splits a 128-bit lddw |
| 0x0504 | ERR_SBPF_STACK_FRAME_BREACH | Frame size exceeds sBPF v3 limit, misaligns stack pointer r10, or writes out-of-frame |
| 0x0505 | ERR_SBPF_MEMORY_SANDBOX | Load/store cannot be proven within declared SBPF_REGION bounds or violates W^X permissions |
| 0x0506 | ERR_SBPF_CU_BOUND_EXCEEDED | Static/loop-proven worst-case CU exceeds max_cu_budget or contains unproved backward edge |
| 0x0507 | ERR_SBPF_FORBIDDEN_SYSCALL | External call invokes a syscall hash outside the allowed bitmask |
| 0x0508 | ERR_SBPF_LOWERING_MISMATCH | Verified Arena anchor (0x0D) does not refine the emitted sBPF v3 instruction stream |
0x0600–0x06FF — Host Firewall Only (Never Emitted Inside Pulse)
| Code | Symbolic Name | Trigger Condition |
|---|---|---|
| 0x0601 | ERR_HOST_NULL_OR_MISALIGNED | F# KernelBridge received a null array or mismatched declared slice length before calling Pulse |
| 0x0602 | ERR_HOST_PARITY_DIVERGENCE | CI/debug dual-check detected different status codes between Custard F# and Custard C11 |
8. Deterministic Fail-Fast Precedence Order
For 100% status-code parity between Custard F# and Custard C11 on deliberately malformed or adversarial .kcert payloads, both backends must execute verification in this exact sequential order and return the first non-zero error code encountered:
 * Stage 1 — Framing & Digest (0x0101 → 0x0108): Length, magic, version, flags, ceilings, exact size, SHA-256.
 * Stage 2 — Aux Pool Walk (0x0206 → 0x0208): Linear scan validating every Section 2 record boundary before the Arena indexes into it.
 * Stage 3 — Arena Structural Pass (0x0201 → 0x0205): Root bounds, tags, reserved bits, DAG acyclicity (child strictly less than i), and hash32 digests.
 * Stage 4 — LRAT Certificate Verification (0x0401 → 0x0407): Validate all Section 3 obligations independently before checking goal bindings.
 * Stage 5 — Typecheck, QTT Linearity & Goal Binding (0x0301 → 0x0309, 0x0408): Check typing derivations, linear resource accounting, NbE conversion, and 0x0C LRAT goal-to-CNF matching.
 * Stage 6 — sBPF v3 Sandbox & Lowering (0x0501 → 0x0508): Only reached when HAS_SBPF_V3 is set and Stages 1–5 succeeded.
(Note: leana-verify maps 0x0000 to OS exit code 0, and any non-zero status code 0x0XYY to a non-zero OS exit code (X) while printing the exact hex code and symbolic name to stderr.)
