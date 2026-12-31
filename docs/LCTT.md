Leana Core Type Theory (LCTT v1.0) is a dependently typed, quantitative systems calculus designed to satisfy two goals simultaneously: a minimal, decidable kernel checkable inside a flat u32 DAG arena (.kcert v1.0), and direct zero-allocation lowering to Solana sBPF v3 and x86-64 without a garbage collector or hidden reference counting.
1. Architectural Separation: Surface Language vs. Core Calculus
Leana strictly separates human-facing ergonomics (untrusted F# frontend and elaborator) from the verified mathematical kernel (F* + Pulse dual-extracted to F# and C11).
 * Surface Language (Untrusted): Supports ML/F#-inspired syntax, named binders, implicit arguments, typeclass/trait resolution, pattern matching, dependent records, and interactive tactic blocks. The elaborator resolves all implicits, inserts coercions, desugars pattern matches into canonical eliminators, and lowers everything into explicit 0-based de Bruijn indices.
 * Core Calculus (Verified Kernel): A compact, fully explicit Quantitative Dependent Type Theory with fixed-width bitvectors (BitVec 1 through BitVec 64), linear memory regions, inductive eliminators, and LRAT proof-discharge nodes (node_tag 0x01–0x0D).
 * Definitional Equality & Conversion (NbE): Conversion checking uses a deterministic Normalization-by-Evaluation (NbE) engine operating over hash-consed arena indices:
   * Supported Reductions: \beta-reduction (function application), \zeta-reduction (let unfolding), \iota-reduction (inductive eliminator on a canonical constructor), and constant folding on BitVec literals.
   * \eta-Equality: Enabled strictly for dependent functions (Pi/Lambda) and proof-irrelevant propositions; disabled for general inductives to keep NbE fast and predictable.
   * Decidability & Step Bound: Structural termination is enforced on all inductive recursion (strict positivity + decreasing structural argument). As an extra defense-in-depth guard inside the extracted Pulse kernel, conversion checking enforces a deterministic step ceiling; exceeding it halts with ERR_NBE_STEP_LIMIT (0x0309).
2. Quantitative Type Theory (QTT) & Multiplicity Rules
Every binder in Leana carries an explicit usage grade \rho \in \{0, 1, \omega\} (encoded in Arena Word 0, bits 8..10), governing both runtime erasure and resource ownership.
The Multiplicity Semiring (M, +, \cdot, 0, 1)
Context accounting is governed by the three-element zero-one-many semiring:
| Operation | 0 (@0 Erased) | 1 (@1 Linear) | ω (@ω Unrestricted) |
|---|---|---|---|
| Addition (\rho_1 + \rho_2) | 0 + x = x | 1 + 1 = ω, 1 + ω = ω | ω + x = ω |
| Multiplication (\rho_1 \cdot \rho_2) | 0 · x = 0 | 1 · x = x | ω · 1 = ω, ω · ω = ω |
| Sub-usage Ordering (\le) | 0 is only ≤ 0 (exact) | 1 ≤ 1 and 1 ≤ ω (wait: strict linearity forbids weakening 1 to 0) | ω permits 0, 1, or many uses |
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
 * Strict Systems Mode (LINEAR_QTT_STRICT): Required whenever .kcert flag HAS_SBPF_V3 is set. Enforces that no @0 term leaks into runtime (ERR_QTT_ERASED_IN_RUNTIME, 0x0308), no heap-allocated or non-copyable type receives grade @ω, and every mutable memory capability enters and exits the entrypoint linearly.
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
 * No Implicit Cumulativity in the Kernel: To keep the Pulse kernel minimal and deterministic, the core arena does not perform implicit universe subsumption. The untrusted F# elaborator inserts explicit universe-lift markers where needed; the kernel checks exact level equality.
4. Linear Buffers & Memory Safety for Solana sBPF v3
To eliminate garbage collection and dynamic heap allocation while proving strict memory sandboxing against Solana's Sealevel runtime, Leana makes linear memory regions a first-class core construct (node_tag = 0x0A, paired with SBPF_REGION records in Section 2).
The LinearRegion Type & Capability Model
A linear memory region is parameterized by four compile-time (@0) indices and carries mandatory runtime multiplicity @1:
 * Region Parameters: LinearRegion (base : @0 BitVec 64) (len : @0 BitVec 32) (align : @0 BitVec 32) (perm : @0 PermMask)
   * PermMask: Bitmask of R (1), W (2), X (4).
   * Strict W^X Invariant: Setting both W and X simultaneously is illegal at both the type level and Section 2 validation (ERR_SBPF_MEMORY_SANDBOX, 0x0505).
 * Zero-Cost Runtime Representation: At runtime in sBPF v3, a LinearRegion erases down to a single 64-bit register holding the base pointer (or is completely eliminated for statically known stack slots relative to r10). Length, alignment, and permission invariants exist solely at @0.
Primitive Memory Operations & Proof Obligations
Every memory access lowers to a single unchecked sBPF load/store instruction only because the kernel enforces these static proof requirements first:
| Operation | Linear Resource Flow (@1) | Required @0 Proof Obligations | sBPF v3 Lowering |
|---|---|---|---|
| load_u8 / u16 / u32 / u64 | Consumes LinearRegion, returns (value : @ω BitVec k, region : @1 LinearRegion) | R ∈ perm, offset + width ≤ len, and alignment divisibility (if strict alignment required) | Single ldxb / ldxh / ldxw / ldxdw instruction |
| store_u8 / u16 / u32 / u64 | Consumes LinearRegion, returns updated @1 LinearRegion | W ∈ perm, offset + width ≤ len | Single stxb / stxh / stxw / stxdw instruction |
| split_at | Consumes one @1 LinearRegion(base, len), returns two disjoint @1 sub-regions | k ≤ len (proves non-overlapping partition) | Zero instructions (compile-time pointer arithmetic only) |
| join | Consumes two adjacent @1 sub-regions, restores original @1 LinearRegion | base_2 == base_1 + len_1 and matching perm | Zero instructions |
| downgrade_ro | Consumes @1 RW region, yields scoped read-only view | Preserves base and len; clears W bit | Zero instructions |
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
