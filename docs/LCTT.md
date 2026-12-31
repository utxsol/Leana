Leana Core Type Theory (LCTT v1.0) is a dependently typed, quantitative systems calculus designed to satisfy two goals simultaneously: a minimal, decidable kernel checkable inside a flat u32 DAG arena (.kcert v1.0), and direct zero-allocation lowering to Solana sBPF v3 and x86-64 without a garbage collector or hidden reference counting.
1. Architectural Separation: Surface Language vs. Core Calculus
Leana strictly separates human-facing ergonomics (untrusted F# frontend and elaborator) from the verified mathematical kernel (F* + Pulse dual-extracted to F# and C11).
 * Surface Language (Untrusted): Supports ML/F#-inspired syntax, named binders, implicit arguments, typeclass/trait resolution, pattern matching, dependent records, and interactive tactic blocks. The elaborator resolves all implicits, inserts coercions, desugars pattern matches into canonical eliminators, and lowers everything into explicit 0-based de Bruijn indices.
 * Core Calculus (Verified Kernel): A compact, fully explicit Quantitative Dependent Type Theory with fixed-width bitvectors (BitVec 1 through BitVec 64), linear memory regions, inductive eliminators, and LRAT proof-discharge nodes (node_tag 0x01–0x0D).
 * Definitional Equality & Conversion (NbE): Conversion checking uses a deterministic Normalization-by-Evaluation (NbE) engine operating over hash-consed arena indices:
   * Supported Reductions: \beta-reduction (function application), \zeta-reduction (let unfolding), \iota-reduction (inductive eliminator on a canonical constructor), and constant folding on BitVec literals.
   * \eta-Equality: Enabled strictly for dependent functions (Pi/Lambda) and proof-irrelevant propositions; disabled for general inductives to keep NbE fast and predictable.
   * Decidability & Step Bound: Structural termination is enforced on all inductive recursion (strict positivity + decreasing structural argument). As an extra defense-in-depth guard inside the extracted Pulse kernel, conversion checking enforces a deterministic step ceiling of 4,194,304 steps (section 9); exceeding it halts with ERR_NBE_STEP_LIMIT (0x0309).
2. Quantitative Type Theory (QTT) & Multiplicity Rules
Every binder in Leana carries an explicit usage grade \rho \in \{0, 1, \omega\} (encoded in Arena Word 0, bits 8..10), governing both runtime erasure and resource ownership.
The Multiplicity Semiring (M, +, \cdot, 0, 1)
Context accounting is governed by the three-element zero-one-many semiring:
| Operation | 0 (@0 Erased) | 1 (@1 Linear) | ω (@ω Unrestricted) |
|---|---|---|---|
| Addition (\rho_1 + \rho_2) | 0 + x = x | 1 + 1 = ω, 1 + ω = ω | ω + x = ω |
| Multiplication (\rho_1 \cdot \rho_2) | 0 · x = 0 | 1 · x = x | ω · 1 = ω, ω · ω = ω |
| Sub-usage Ordering (\le) | 0 is only ≤ 0 (exact) | 1 ≤ 1 and 1 ≤ ω; 1 never weakens to 0 | ω permits 0, 1, or many uses |
 * Exact Semantics of Each Grade:
   * @0 (Erased / Compile-Time Only): Exists solely for types, dependent indices, bounds proofs, and ghost specifications. It can be referenced arbitrarily often inside other @0 positions (types and proof terms), zero times in runtime (@1 or @ω) positions, and is completely erased before sBPF v3 or x86-64 code generation.
   * @1 (Linear / Owned Exactly Once): Must be consumed exactly once along every reachable execution path. It cannot be silently dropped (preventing leaked accounts, unclosed frames, or lost memory tokens) and cannot be duplicated (preventing mutable aliasing).
   * @ω (Unrestricted / Copyable): May be used zero, one, or many times. Only plain value types (such as fixed-width BitVec, booleans, small immutable structs, and read-only handles) are eligible for @ω duplication.
Core Context & Typing Discipline
 * Type Formation at Grade 0: Every type judgment \Gamma \vdash A : \text{Type}_u is checked under the zeroed context 0\Gamma. Referencing a linear variable inside a dependent type (for example, naming a buffer's length inside a postcondition) consumes zero runtime uses.
 * Application Splitting: Checking an application f\ a under context \Gamma splits the context as \Gamma = \Gamma_1 + \rho \Gamma_2, where \Gamma_1 checks f : (\rho\ x : A) \to B and \Gamma_2 checks a : A:
   * If \rho = 0, then 0 \cdot \Gamma_2 = 0, so checking the argument consumes no linear resources—enabling proofs over linear buffers without consuming them.
   * If \rho = 1, \Gamma_1 and \Gamma_2 must partition linear bindings disjointly; sharing a @1 variable across both function and argument triggers ERR_QTT_LINEAR_DUPLICATED (0x0307).
 * Branching & Pattern Matching: In every match expression, all branches must consume the exact same set of @1 linear bindings from the outer context. Failing to consume a linear variable on any branch triggers ERR_QTT_LINEAR_DROPPED (0x0306).
 * Strict Systems Mode (LINEAR_QTT_STRICT): Required whenever .kcert flag HAS_SBPF_V3 is set. Enforces that no @0 term leaks into runtime (ERR_QTT_ERASED_IN_RUNTIME, 0x0308), no heap-allocated or non-copyable type receives grade @ω (section 7 gives the exact checks), and every mutable memory capability enters and exits the entrypoint linearly.
3. Universe Hierarchy & Proof Irrelevance
Leana balances strong mathematical expressiveness with a small, predicative kernel that avoids paradoxes and keeps typechecking fast.
Stratified Universe Levels
| Sort | Arena Representation | Predicativity | Runtime Representation | Purpose |
|---|---|---|---|---|
| Prop | Universe 0 with PROOF_IRRELEVANT flag | Impredicative | Always Erased (@0) | Logical propositions, equality, memory bounds, LRAT bitvector obligations |
| Type 0 (Set) | Universe 1 (level 1) | Predicative | Runtime data (registers, stack, regions) | Concrete data types (BitVec 64, LinearRegion, structs, enums) |
| Type u (1 ≤ u ≤ 63) | Universe (u + 1) | Predicative | Erased at runtime (@0) | Type constructors, polymorphic abstractions, dependent families |
Universe Rules & Constraints
 * Hard Ceiling: Universe level payload_a is capped at 64 (Prop at 0, Type 0 through Type 63 at 1..64). Any rule attempting to form Universe 65 fails immediately with ERR_TC_UNIVERSE_VIOLATION (0x0302).
 * Dependent Function (Pi) Rules:
   * If the codomain B lives in Prop, then (\rho\ x : A) \to B lives in Prop regardless of A's universe (impredicative propositions).
   * If A : \text{Type}_u and B : \text{Type}_v, then (\rho\ x : A) \to B : \text{Type}_{\max(u, v)}.
 * Strict Definitional Proof Irrelevance: For any proposition P : \text{Prop} and any two proofs p_1, p_2 : P, the NbE conversion checker treats p_1 \equiv p_2 automatically without normalizing either proof body. This keeps large LRAT-discharged proofs from slowing down dependent type equality.
 * Subsingleton Elimination Only: Eliminating a Prop into a computational Type u is forbidden in general (preventing proof-carrying values from leaking erased structure into sBPF machine code). Elimination into Type u is permitted only for empty propositions (False, enabling unreachable-branch pruning) and canonical equality (Eq, enabling zero-cost type casts that erase to the identity instruction).
 * No Implicit Cumulativity in the Kernel: To keep the Pulse kernel minimal and deterministic, the core arena does not perform implicit universe subsumption. The kernel checks exact level equality and has no lift marker. Where a lift is needed, the untrusted F# elaborator wraps the value in a one-constructor inductive declared at the higher level.
4. Linear Buffers & Memory Safety for Solana sBPF v3
To eliminate garbage collection and dynamic heap allocation while proving strict memory sandboxing against Solana's Sealevel runtime, Leana makes linear memory regions a first-class core construct (node_tag = 0x0A, paired with SBPF_REGION records in Section 2).
The LinearRegion Type & Capability Model
A linear memory region is parameterized by three compile-time (@0) indices and carries mandatory runtime multiplicity @1:
 * Region Parameters: LinearRegion (base : @0 BitVec 64) (len : constant u32) (perm : constant PermMask)
   * Alignment is not an index. It is a fact about base, stated when needed as the proposition urem base n = 0. The align field in LLIR is compiler metadata and proves nothing.
   * PermMask: Bitmask of R (1), W (2), X (4). A region type allows only R (1) or RW (3).
   * Strict W^X Invariant: Any other mask is rejected in a region type (0x0303), and W with X is rejected in an SBPF_REGION record (ERR_SBPF_MEMORY_SANDBOX, 0x0505).
 * Zero-Cost Runtime Representation: At runtime in sBPF v3, a LinearRegion erases down to a single 64-bit register holding the base pointer (or is completely eliminated for statically known stack slots relative to r10). Length, alignment, and permission invariants exist solely at @0.
Primitive Memory Operations & Proof Obligations
Every memory access lowers to a single unchecked sBPF load/store instruction only because the kernel enforces these static proof requirements first:
| Operation | Linear Resource Flow (@1) | Required @0 Proof Obligations | sBPF v3 Lowering |
|---|---|---|---|
| load_u8 / u16 / u32 / u64 | Consumes LinearRegion, returns (value : @ω BitVec k, region : @1 LinearRegion) | R ∈ perm, offset + width ≤ len | Single ldxb / ldxh / ldxw / ldxdw instruction |
| store_u8 / u16 / u32 / u64 | Consumes LinearRegion, returns updated @1 LinearRegion | W ∈ perm, offset + width ≤ len | Single stxb / stxh / stxw / stxdw instruction |
| split_at | Consumes one @1 LinearRegion(base, len), returns two disjoint @1 sub-regions | k ≤ len (proves non-overlapping partition) | Zero instructions (compile-time pointer arithmetic only) |
| join | Consumes two adjacent @1 sub-regions, restores original @1 LinearRegion | base_2 == base_1 + len_1 and matching perm | Zero instructions |
| downgrade_ro | Consumes @1 RW region, returns a read-only region (permanent) | Preserves base and len; clears W bit | Zero instructions |
| with_stack_frame | Allocates fixed-size @1 stack region relative to r10; must be returned at scope exit | Frame size multiple of 8 and within Solana sBPF v3 frame ceiling | Static r10-relative offset addressing (ERR_SBPF_STACK_FRAME_BREACH if exceeded) |
Solana Sealevel & Compute-Unit (CU) Modeling
 * Zero-Copy Entrypoint Contract: A verified Solana program entrypoint receives a linear input-buffer token representing the serialized Sealevel account layout (SBPF_REGION mapped to the VM input region) plus a linear @1 CU Budget Token indexed by remaining compute units.
 * Account Disjointness: Writable Solana accounts are exposed as disjoint @1 LinearRegion tokens partitioned from the input buffer; read-only accounts carry R-only permission masks, making accidental writes to read-only accounts a compile-time type error.
 * Static CU Accounting: Every basic block and whitelisted syscall (syscall_mask_lo/hi) deducts its exact sBPF v3 instruction/syscall cost from the @1 CU budget index. Backward edges (loops) require either a statically bounded trip count or an explicit decreasing variant proving total CU remains within max_cu_budget (ERR_SBPF_CU_BOUND_EXCEEDED, 0x0506).
 * Syscall Boundary: Invoking a Solana syscall (such as CPI, PDA derivation, or logging) passes @1 region tokens into a typed syscall signature that validates read/write permissions and returns the tokens intact after the call.
5. Sandboxed Tactic DSL Capabilities & Proof-Oracle Protocol
Leana's tactic language runs inside the untrusted F# host compiled via .NET 10 JIT (PersistedAssemblyBuilder + ILVerify + collectible AssemblyLoadContext). Because tactics are strictly outside the TCB, they cannot construct verified terms directly; they can only manipulate unverified goal graphs and supply proof witnesses that the Pulse kernel will later check.
Capability Matrix Exposed Through ITacticHost
| Capability Category | Permitted Tactic Operations | Operational Semantics & Safety Limit |
|---|---|---|
| Goal Inspection | Query current GoalId, inspect target ExprId shape, inspect local context hypotheses (read-only opaque handles) | Returns immutable value IDs only; exposes zero raw memory or mutable arrays |
| Structural Tactics | intro, exact, apply, split, destruct, cases, induction, assumption, contradiction | Mutates only the host's unverified proof-state arena; fails cleanly with structured error on mismatch |
| Equational & Normalizing | refl, rewrite, simp (bounded rewrite set), unfold, change | Every reduction step deducts cooperative fuel; cannot force kernel conversion directly |
| Linear & Bounds Automation | split_region, frame_linear, prove_bounds, prove_cu | Synthesizes @0 arithmetic/region-disjointness goals and dispatches them to bitvector/linear arithmetic tactics |
| Untrusted Solver Oracles | bv_decide (CaDiCaL SAT/LRAT), smt_hint (cvc5 proof-producing mode) | Bit-blasts fixed-width BitVec / bounds goals outside the kernel, attaches binary LRAT stream to Section 3, and emits a 0x0C (LRAT Discharge) node; invalid solver output is caught by ERR_LRAT_* |
| Structured Control Flow | Sequencing, branching (try/orelse), bounded loops (repeat N), scoped backtracking (checkpoint/rollback) | Every loop back-edge and recursive tactic call invokes ConsumeFuel and checks CancellationToken |
| Meta-Inspection | Emit structured diagnostics (trace, fail_with) for leana-lsp interactive goal views | Strictly string/span telemetry routed to IDE diagnostics; zero filesystem or network access |
Explicitly Forbidden Capabilities (Enforced by CIL Emitter & ILVerify Gate)
 * Zero Ambient Authority: No filesystem IO, networking, process spawning, environment variables, system clock, or randomness (ensuring tactic execution is 100% deterministic).
 * Zero Escape Hatches: No System.Reflection, Unsafe, raw pointers, P/Invoke, calli, dynamic assembly loading, or admit/sorry minting inside kernel-verified builds (an unfinished proof emits a host diagnostic and refuses to produce a valid .kcert).
 * Zero Direct Kernel Trust: Tactics never receive a reference to Leana.KernelBridge or a Verified token. Only after a tactic script closes all subgoals does the elaborator freeze the arena, compute hash32 and payload_sha256, and submit the serialized .kcert across the defensive firewall to the Custard kernel.
6. Spec-to-Wire Traceability Matrix (Builder-Agent Reference)
This mapping locks the language rules directly onto the .kcert v1.0 wire contract so the Kernel, Wire/Parity, Sandbox, and Frontend builder agents share one unambiguous truth:
| Language / Type-Theory Pillar | .kcert v1.0 Wire Artifact | Authoritative Kernel Enforcement Codes |
|---|---|---|
| Core Calculus & DAG Terms | Section 1 (node_tag 0x01–0x06, 0x0B), 0-based de Bruijn, FNV-1a hash32 | 0x0201–0x0205, 0x0301, 0x0303, 0x0304, 0x0309 |
| Quantitative Multiplicities (@0/@1/@ω) | Arena Word 0 bits 8..10, Header flag LINEAR_QTT_STRICT (0x0004) | 0x0203, 0x0306, 0x0307, 0x0308 |
| Universe Hierarchy & Proof Irrelevance | node_tag = 0x01 (0..64), Word 0 bit 11 (PROOF_IRRELEVANT) | 0x0302, 0x0303 |
| Bitvectors & LRAT Oracles | node_tag 0x07–0x09, 0x0C; Section 2 BV64_LIT; Section 3 Binary LRAT | 0x0208, 0x0305, 0x0401–0x0408 |
| Linear Buffers & Solana sBPF v3 | node_tag 0x0A, 0x0D; Section 2 SBPF_REGION/SBPF_LOWER_MAP; Section 4 | 0x0501–0x0508 |
| Sandboxed JIT Tactic Isolation | Host-only execution; defensive array clone before Pulse entry; leana-verify C11 re-check | 0x0601, 0x0602 (plus 0x0101–0x0108 framing rejections) |
7. Stage 5 Term Encoding & Typing Rules (added in v1.0.1)
This section fixes how every core term is encoded in the Arena and exactly when Stage 5 accepts it. It adds no node tag, record kind or Stage 1–4 check.
Judgment & Order of Checking
 * Two Modes: The kernel infers a type for every term, in runtime mode or erased mode. Types, motives, @0 arguments, @0 Let values and the erased operands listed under the forms table are inferred in erased mode. A term is not erased merely because its type is a proposition. Erased mode counts no usages and does no usage checks. Only runtime mode produces a usage (0, 1 or ω) for each variable in scope.
 * What Is Checked: First the term root_theorem_id, then every 0x0D node in ascending index. Each is inferred in the empty context. A 0x0D node has the type of its payload_a, which must be closed and is always inferred in runtime mode. In conversion it reduces to payload_a. The root is inferred in erased mode first; if LINEAR_QTT_STRICT is set and its type does not live in Universe 0, it is then inferred again in runtime mode. The certified statement is the inferred type of the root.
 * Entrypoint Types (for the Stage 6 addendum): Stage 6 must restrict the parameter types of a 0x0D function to an approved list of ABI types. Otherwise a top-level @ω parameter whose type is a wrapper inductive could hide a LinearRegion field: the @ω check below looks only at the type itself, and an entrypoint has no caller whose usage would be checked. The list must also exclude function types and propositions, because the VM supplies no proof: a parameter h : EQ ... would let the body assume a bounds check that nobody made. Each region parameter must be tied to an SBPF_REGION record.
 * Loop-Bound Witnesses (for the Stage 6 addendum): Nothing above infers a witness_term_id that neither the root nor an anchor reaches. Stage 6 must infer each one in the empty context, in erased mode, after its range check (0x0506), and the addendum must state the proposition it has to prove.
 * Order: Every node is checked in the steps below, and the first fault wins.
   * Shape, using only the node and its IND_DESC record: Universe level and flag (0x0302); Var in scope (0x0301); BitVec width (0x0305); op ID, payload_b of a unary op, and a result-width field that is non-zero where none is expected or outside 1..64 where one is (0x0305); Linear Region mask (0x0303), then multiplicity (0x0307); form, then index, then aux16, then number of terms (0x0303). CASE and REC need at least a motive here; their arms are counted against the constructors, and a CTOR's index is checked, once P is inferred.
   * Mode: a term that is erased only, or a variable bound at @0, in runtime mode (0x0308).
   * Children: payload_a, then payload_b, then the IND_DESC terms in order, each in the mode and context its rule gives. A child's type is checked against what the rule expects before the next child is inferred, and a binder's domain or a DECL's T must be a type before its scope is entered. For App: infer f, reduce its type to a Pi (0x0304), infer a in the mode given by ρ, then compare types (0x0303).
   * Exceptions to the three steps above:
     * DIVNZ: infer P, then t0, and only then compare the type of P, because it mentions the divisor inside t0.
     * CTOR: infer P, check that it is a DECL node (0x0303), check the index (0x0303), then apply the erased-only rule for Universe 0 (0x0308).
     * CASE and REC: once P is inferred in its final mode, check that its type reduces to a DECL applied to parameters (0x0303), then the runtime ban on eliminating Universe 0 (0x0308), then the number of arms (0x0303). The limit on t (0x0302) is checked with the motive.
     * DECL: after all terms are inferred, take the constructors in order and their fields in order, and for each field check positivity (0x0303) before its level (0x0302).
   * Everything else the rule requires. A binder's usage is checked when its body is done.
 * Closed: "Closed" means inferred in the empty context or, for a constructor type, in a context holding only self. A variable that escapes is therefore 0x0301.
 * Runtime Evaluation: Call-by-value, children in the order above. An elimination evaluates its scrutinee and then only the chosen arm. Codegen must preserve this.
 * Flags: PROOF_IRRELEVANT must be set on a Universe node exactly when its level is 0 (0x0302). On other nodes bits 11 and 12 are hints that the kernel ignores. Multiplicity is read only on Pi, Lambda, Let and Linear Region.
 * Unlisted Faults: Any violation of this section with no code of its own is 0x0303.
Core Rules
| Term | Type | Usage in runtime mode | Conditions |
|---|---|---|---|
| Universe n | Universe (n + 1) | Erased only | n <= 63 to have a type; Universe 64 has none (0x0302) |
| Var | Type of the binder | 1 for itself | In scope (0x0301); a variable bound at @0 is erased only (0x0308) |
| Pi (ρ x : A) B | Universe 0 if B is in Universe 0, else the larger of the two levels | Erased only | A and B are types |
| Lambda (ρ x : A) b | Pi (ρ x : A) B | Usage of b, less x | Usage of x fits ρ |
| App f a | B with x := a | f + ρ · a | f has type Pi (ρ x : A) B (0x0304); a has type A (0x0303) |
| Let (ρ x := v) b | Type of b with x := v | ρ · v + b | Usage of x in b fits ρ; x unfolds to v in conversion |
| BitVec w | Universe 1 | Erased only | 1 <= w <= 64 (0x0305) |
| BitVec Literal | BitVec w | 0 | 1 <= w <= 64 (0x0305) |
| Linear Region | Universe 1 | Erased only | Base is a BitVec 64; mask is 1 or 3; multiplicity is 1 in strict mode (0x0307) |
| LRAT Discharge | The goal, payload_a | Erased only | The goal is a proposition and matches its obligation (section 8, 0x0408) |
 * Usage Arithmetic: Sums and products use the semiring of section 2. "Erased only" terms in runtime mode are 0x0308.
 * Fit: @0 needs usage 0 (0x0308). @1 needs exactly 1: usage 0 is 0x0306 and usage ω is 0x0307. @ω fits any usage, but a runtime binder at @ω whose type reduces to a Linear Region is 0x0307.
 * Branch Join: Branches of one term are joined per variable. Equal usages stay. If they differ, a @1 variable unused in some branch is 0x0306; otherwise the result is ω. The join of no branches is 0 for every variable.
BitVec Operations (0x09)
All arithmetic is modulo 2^w, where w is the operand width. Both operands must have the same width. Every operation is total. An unknown op ID, a non-zero payload_b on a unary op, a bad or unexpected result width, or a wrong operand width is 0x0305.
| ID | Op | Result | Meaning |
|---|---|---|---|
| 0x01, 0x02, 0x03 | add, sub, mul | BitVec w | Wrapping |
| 0x04, 0x05 | udiv, urem | BitVec w | Unsigned; x udiv 0 = 2^w - 1 and x urem 0 = x |
| 0x06, 0x07, 0x08 | and, or, xor | BitVec w | Bitwise |
| 0x09, 0x0A, 0x0B | shl, lshr, ashr | BitVec w | Amount is the low L bits of the right operand, where L is the least number with 2^L >= w. An amount of w or more (possible only if w is not a power of 2) shifts every bit out |
| 0x0C, 0x0D | not, neg | BitVec w | Unary |
| 0x0E | bswap | BitVec w | Unary; reverses the order of the bytes; w must be 16, 32 or 64 |
| 0x10, 0x11, 0x12, 0x13, 0x14 | eq, ult, ule, slt, sle | BitVec 1 | 1 if true, 0 if false; slt and sle are signed two's complement |
| 0x20, 0x21 | zext, sext | BitVec w' | Unary; w <= w' <= 64 |
| 0x22 | trunc | BitVec w' | Unary; 1 <= w' <= w; keeps the low bits |
 * Usage is the sum of the operands' usages. An op whose operands are all literals reduces to a literal; no other algebraic law is definitional.
 * Trap-Free Division: In runtime mode udiv and urem need a right operand that reduces to a non-zero literal, or must sit directly inside a DIVNZ form. Otherwise 0x0303.
Forms of Tag 0x0B
IND_DESC.inductive_id holds the form in bits 24..31 and an index in bits 0..23. The index is 0 unless the table says otherwise. aux16 must equal arm_count. P is payload_a and t0, t1, ... are the IND_DESC terms.
| Form | Name | P | Terms | Type |
|---|---|---|---|---|
| 0x01 | DECL | Former type T | One type per constructor | T |
| 0x02 | CTOR (index = constructor number, from 0) | A DECL node | None | That constructor's type, with self := the DECL |
| 0x03 | CASE | Scrutinee | Motive, then one arm per constructor | Motive applied to the scrutinee |
| 0x04 | REC | Scrutinee | Motive, then one arm per constructor | Motive applied to the scrutinee |
| 0x05 | EQ | Type A | x, y | Universe 0 |
| 0x06 | REFL | Type A | x | EQ A x x |
| 0x07 | CAST | Proof of EQ A x y | Motive, b | Motive applied to y |
| 0x08 | IF | Condition c : BitVec 1 | Motive, arm for 0, arm for 1 | Motive applied to c |
| 0x09 | DIVNZ | Proof of EQ (BitVec 1) (eq d 0) 0 | One udiv or urem node with right operand d | Type of that node |
| 0x10 | LOAD (index = width in bytes: 1, 2, 4, 8) | Region | R, offset, bounds proof, continuation | R |
| 0x11 | STORE (index = width in bytes: 1, 2, 4, 8) | Region | Offset, bounds proof, value | The same region type |
| 0x12 | SPLIT | Region | R, k, continuation | R |
| 0x13 | JOIN | Low region | High region | The joined region type |
| 0x14 | DOWNGRADE | Region | None | The region type with mask 1 |
| 0x15 | STACK | Size literal | R, body | R |
Erased operands: P of CTOR, CAST and DIVNZ; every operand of DECL, EQ and REFL; every motive and every R; every bounds proof; k of SPLIT; the size of STACK; and P of CASE and REC when its type is False. Every other operand is inferred in the mode of the node itself.

DECL, EQ, REFL and any CTOR of a DECL in Universe 0 are erased only (0x0308). Any other CTOR has usage 0. An unknown form, a non-zero unused index or a wrong number of terms is 0x0303.
Inductive Types
 * Declaration: T is literally a chain of Pi nodes, all at @0, ending in a Universe s node. Its binders are the parameters. Each constructor type is a term in a context holding only self : T, and is literally a chain of Pi nodes: first the parameters, at @0 with types convertible to those of T, then the fields at any grade, ending in self applied to the parameters in order. A DECL and all its terms are closed.
 * Universes: If s >= 1, each field type must live at a level <= s (0x0302). If s = 0 there is no limit.
 * Positivity: A field is recursive if its type is literally self applied to the parameters in order. In every other field type self must not occur at all. Nested and function-valued recursion are not in v1.0. Self reached indirectly, through any subterm, counts as occurring.
 * Identity: Two DECL nodes are the same type only if they are the same Arena node.
 * No Indices: Indexed families are encoded with parameters plus EQ fields.
 * CASE: The scrutinee's type must reduce to a DECL applied to parameter values. The motive has type Pi (@0 x : that type) Universe t. The arm for constructor c has the type Pi over c's fields, at their declared grades, of the motive applied to c of the parameters and fields. Usage: scrutinee + join of the arms.
 * REC: As CASE, except that each recursive field of grade ρ is bound at @ω if ρ is ω and at @0 otherwise, and is followed directly by a binder at ρ for its induction hypothesis, the motive applied to that field. Usage: scrutinee + ω · join of the arms, because an arm may run many times.
 * There is no other recursion, so structural decrease holds by construction.
 * Reduction: CASE or REC on a CTOR applied to all its arguments reduces to the matching arm applied to the fields (and, for REC, the recursive results).
Elimination of Propositions
 * False is any DECL with T = Universe 0 and no constructors. Eliminating it into any universe is allowed. In runtime mode every CASE or REC infers its scrutinee in erased mode first; if the type reduces to False that result stands, otherwise the scrutinee is inferred again in runtime mode. When it is False, t1, t2, ... are not arms but terms to discharge. They are inferred in the mode of the CASE or REC itself: runtime mode when it is in runtime mode, where their usages are summed, and erased mode when it is in erased mode, where they have no usage. REC sums them exactly as CASE does, without scaling by ω. Conversion ignores them. This is how a dead branch gives up the linear variables it still holds.
 * Every other DECL in Universe 0 may be eliminated only in erased mode (0x0308) and only with t = 0 (0x0302).
 * CAST is the only elimination of equality. Its motive has type Pi (@0 y : A) Universe t for any t, and b has the motive applied to x. Usage: b. It reduces to b when x and y are convertible, whatever the proof is, and compiles to nothing.
 * IF has a motive of type Pi (@0 x : BitVec 1) Universe t. The arm for bit v has type Pi (@0 h : EQ (BitVec 1) c v) (motive applied to v). Usage: c + join of the arms. It reduces when c is a literal.
 * DIVNZ takes its usage from, and reduces to, the division node.
Memory Primitives
The region operand has type Region(b, len, perm). Region types convert when the bases convert and the constants are equal. All six forms are opaque: they never reduce.
 * Bounds Proof: For an access of n bytes at offset o : BitVec 32, the proof has type EQ (BitVec 1) (ule (add (zext64 o) n) len) 1, with n and len as BitVec 64 literals. The 64-bit sum cannot wrap.
 * LOAD: Continuation type Pi (@ω v : BitVec 8n) Pi (@1 r : Region(b, len, perm)) R. Little-endian. Usage: region + offset + continuation.
 * STORE: Needs perm = 3 and a value of type BitVec 8n. Usage: region + offset + value.
 * SPLIT: k : BitVec 32 must reduce to a literal <= len. Continuation type Pi (@1 r0 : Region(b, k, perm)) Pi (@1 r1 : Region(add b k, len - k, perm)) R, with k zero-extended to 64 bits in the new base. Usage: region + continuation.
 * JOIN: Low Region(b, l0, perm) and high Region(b1, l1, perm) with the same perm, b1 convertible to add b l0 (l0 as a BitVec 64 literal), and l0 + l1 < 2^32. The result is Region(b, l0 + l1, perm). If the bases are equal only by proof, CAST the high region first. Usage: low + high.
 * DOWNGRADE: Usage of the region.
 * STACK: The size must reduce to a BitVec 32 literal that is a multiple of 8 from 8 to 4,096. With R : Universe u, the body has type Pi (@0 Z : Universe u) Pi (@0 b : BitVec 64) Pi (@1 r : Region(b, size, 3)) Pi (@1 done : Pi (@1 r' : Region(b, size, 3)) Pi (@1 x : R) Z) Z. Z is a fresh variable, so only done can produce the result: the body must hand back the whole frame before STACK returns, and cannot return a closure that still holds r. Because b is fresh too, no other region can take the frame's place. A LOAD, SPLIT, IF or CASE inside the body uses Z as its result type. The value of STACK is x. Usage: body. The contents start unspecified, and Stage 6 rejects a read before a write.
 * In LOAD, SPLIT and STACK, R is a type that does not depend on the values bound by the continuation or body.
 * Why This Is Sound: Reading a region as a plain byte string gives every form an ordinary total function, so the primitives cannot prove False. No form makes a region out of nothing except STACK, whose fresh result type forces the frame back before STACK returns. Every other runtime region uses at least one @1 variable, and the semiring turns any attempt to copy it into 0x0307.
 * What Is Not Provable Yet: Because these forms never reduce, Stage 5 can prove that an access is in bounds but nothing about the value it reads, such as a load returning what was just stored. Laws about memory contents come in a later addendum.
8. Deterministic Bit-Blasting (added in v1.0.1)
This section fixes the exact initial clauses for a 0x0C node. The kernel generates them and compares them, in order and literal by literal, with the obligation's initial clauses. Any difference, including the count, is 0x0408. The obligation's max_var_id must be at least the number of variables used here; higher variables are free for the solver. A smaller max_var_id is also 0x0408; the count includes variable 1 and the variables of binders that no clause mentions.
Goal Form
 * The goal (payload_a) must be closed. Its type is inferred first, in the empty context, and must be Universe 0. It must then literally be a chain of zero or more Pi nodes, all at @0, ending in a conclusion. Any other shape is 0x0408.
 * Each binder type is either a BitVec node (a variable) or an EQ form whose type operand is literally a BitVec node (a hypothesis). The conclusion is such an EQ form, or False. A hypothesis creates no variables of its own but still takes a de Bruijn index.
 * Both sides of each EQ are built only from Var, BitVec Literal and BitVec Op nodes. The elaborator generalizes everything else to a variable and applies the proved goal to the real terms.
Literals & Gates
A literal is 2 * var_id, or 2 * var_id + 1 when negated. Variable 1 is the constant true, so T = 2 and F = 3. New variables are numbered in order of creation. Bits run from 0, the least significant. Each gate first tries its rules in the order listed; if none applies, it creates one variable g, emits its clauses and returns g.
| Gate | Rules | Clauses |
|---|---|---|
| AND(a, b) | a or b is F: F. a is T: b. b is T: a. a = b: a. a = ¬b: F | [¬g, a], [¬g, b], [g, ¬a, ¬b] |
| XOR(a, b) | a is F: b. b is F: a. a is T: ¬b. b is T: ¬a. a = b: F. a = ¬b: T | [¬g, a, b], [¬g, ¬a, ¬b], [g, ¬a, b], [g, a, ¬b] |
| OR(a, b) | ¬AND(¬a, ¬b) | None of its own |
| MUX(c, t, e) | p = AND(c, t); q = AND(¬c, e); result OR(p, q) | None of its own |
Gates are never shared, reordered or otherwise simplified.
Order of Emission
 * Create variable 1 and emit [T].
 * Walk the Pi chain from the outside in. A BitVec w binder creates w variables, bit 0 first. A hypothesis is blasted and asserted.
 * To blast an EQ, blast its left side, then its right side. A BitVec Literal gives T for each 1 bit and F for each 0 bit. A Var gives the variables of its binder. Within one EQ each Arena index is blasted once, at its first visit (left operand, right operand, then the node), and later visits reuse the result; equal terms at different indices are not shared. Nothing is reused between EQs. This matters for soundness: EQs sit at different binder depths, so the same node can mean different variables in each.
 * Assert a Hypothesis x = y: for each bit i in ascending order, e = XOR(x_i, y_i), then emit [¬e].
 * Negate the Conclusion x = y: start with acc = F; for each bit i in ascending order, d = XOR(x_i, y_i), then acc = OR(acc, d). Emit [acc]. For the conclusion False, emit nothing.
Circuits
Loops run over ascending bits unless stated otherwise. Inputs are a and b, of width w.
 * ADD(a, b, c): for each bit i: x = XOR(a_i, b_i); s_i = XOR(x, c); p = AND(a_i, b_i); q = AND(x, c); c = OR(p, q). Returns s and the final c. All gates are created at every bit, including the last carry.
 * CARRY(a, b, c): the same, without creating s_i.
 * add: s of ADD(a, b, F). sub: s of ADD(a, ¬b, T). neg: s of ADD(0, ¬a, T), where 0 is all F.
 * mul: acc = all F. For i from 0 to w - 1: for each j, row_j = F if j < i, else AND(a_(j-i), b_i); then acc = s of ADD(acc, row, F).
 * udiv, urem: R = w + 1 bits of F, and nb = ¬b extended with a top bit T. For i from w - 1 down to 0: S = [a_i, R_0, ..., R_(w-1)]; (D, q_i) = ADD(S, nb, T) over w + 1 bits; then for j from 0 to w, R_j = MUX(q_i, D_j, S_j). udiv returns q, urem returns the low w bits of R. Each udiv or urem node builds its own circuit.
 * and, or, xor: one gate per bit. not: ¬a_i. bswap, zext, sext, trunc: rewiring only; zext fills with F and sext with the top bit of a.
 * shl, lshr, ashr: x = a. For s from 0 to L - 1, with d = 2^s: for each bit i, y_i = MUX(b_s, m_i, x_i), where m_i is x_(i-d) for shl and x_(i+d) for lshr and ashr; then x = y. An out-of-range m_i is F or, for ashr, the top bit of the original input a (not of the current x).
 * eq: acc = F; for each bit i: d = XOR(a_i, b_i), then acc = OR(acc, d). Returns ¬acc.
 * ult: ¬CARRY(a, ¬b, T). ule: ¬ult(b, a). slt: ult with the top bit of both inputs negated first. sle: ¬slt(b, a).
A 64-bit mul uses about 12,000 variables and 40,000 clauses; a 64-bit udiv about 33,000 and 106,000. The 262,144-variable limit therefore allows only a few wide divisions per goal.
9. Conversion & Step Ceiling (added in v1.0.1)
 * Conversion is directed by type. At a Pi type, two terms are equal if they agree on a fresh variable. At a type in Universe 0, any two terms are equal. Otherwise both sides are reduced to weak head normal form and compared structurally: same node tag or form, same constants, and all operands convertible in order. Grades on Pi and Lambda must match.
   * A stuck CAST compares A, x and y from the type of its proof, then the motive and b. The proof itself is skipped.
   * A stuck CASE or REC compares the types of the scrutinees, then the scrutinees, the motive and the arms. Scrutinees in Universe 0 and discharge terms are skipped, but the scrutinee types are still compared, so eliminations of two different False declarations are not equal.
 * One Counter: Stage 5 has one step counter. It starts at 0 and is never reset. It rises by 1 for each of these events:
   * type inference visits a node;
   * the evaluator enters a node in an environment;
   * one reduction fires (β, ζ, ι, IF, CAST, DIVNZ, or one BitVec Op on literals);
   * conversion compares one pair of values.
 * The counter is what guarantees that Stage 5 stops. Reduction alone need not terminate, because Universe 0 is impredicative and CAST ignores its proof; a looping term proves nothing and ends in 0x0309. A termination proof of the kernel must therefore use the remaining step count.
 * Step 4,194,305 fails with 0x0309. Running out of scratch space during Stage 5 also fails with 0x0309. Bit-blasting adds no steps, because the obligation's own size bounds it.
 * The exact count for a given term is whatever the verified kernel computes. Both extractions agree because they come from the same code. Producers must treat the ceiling as a limit, not predict the count.
