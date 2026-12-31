# Leana

<!-- blueprint-sync:start (generated from docs/blueprint.html; do not edit) -->

<p align="center">
  <a href="https://utxsol.github.io/Leana/">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="docs/assets/blueprint-dark.svg">
      <source media="(prefers-color-scheme: light)" srcset="docs/assets/blueprint-light.svg">
      <img alt="Kestrel Hybrid Prover &amp; sBPF v3 Compiler Architecture" src="docs/assets/blueprint-light.svg">
    </picture>
  </a>
</p>
<p align="center">
  <a href="https://utxsol.github.io/Leana/"><strong>Open the interactive blueprint</strong></a> to filter paths and click any component for its contract.
</p>

### Architecture views

<details>
<summary><strong>Full Pipeline</strong> (17 components, 23 connections)</summary>

Full Pipeline: all 17 components across 5 architectural tiers.

```mermaid
flowchart TB
  subgraph tier_0["Tier 0: Step 0 Foundation"]
    step0_env(["Pinned Toolchain (Nix / Container)<br/>F* · Z3 · .NET 10 · Clang sbpfv3"]):::zone_0
  end
  subgraph tier_1["Tier 1: Verified F* + Pulse Core"]
    fstar_spec(["Kestrel.Spec (Erased Math)<br/>Ghost specs #38; soundness"]):::zone_1
    pulse_kernel(["Kestrel.Pulse Kernel Leaf<br/>Flat U32/U64 arena checker"]):::zone_1
    zero_admit_gate(["0-Admit Verification Gate<br/>admit_smt_queries=false"]):::zone_1
  end
  subgraph tier_2["Tier 2: Dual-Extraction and Firewall"]
    custard_fs(["Custard FSharp Backend<br/>.NET 10 F#35; assembly"]):::zone_2
    kcert_wire([".kcert Binary Firewall<br/>Pointer-free SHA-256 wire"]):::zone_3
    custard_c11(["Custard C11 Backend<br/>Zero-CLR libkestrel_kernel"]):::zone_1
  end
  subgraph tier_3["Tier 3: Untrusted F#35; Host and JIT Sandbox"]
    frontend_elab(["F#35; Frontend #38; Elaborator<br/>Opaque GoalId/ExprId"]):::zone_2
    tactic_cil(["Tactic DSL to Safe CIL<br/>In-memory ECMA-335 PE"]):::zone_2
    sandbox_gate(["Pre-JIT ILVerify Gate<br/>TypeRef/MemberRef allowlist"]):::zone_3
    tactic_alc(["Collectible ALC #38; Host<br/>Capability ITacticHost"]):::zone_2
    solver_oracles(["External Oracles<br/>CaDiCaL / cvc5 LRAT"]):::zone_2
  end
  subgraph tier_4["Tier 4: Endpoints and Verification Gates"]
    endpoint_lsp(["kestrel-lsp (IDE Server)<br/>stdio JSON-RPC live goals"]):::zone_2
    endpoint_cli(["kestrelc (Compiler CLI)<br/>Emits .kcert #38; binaries"]):::zone_2
    codegen_targets(["sBPF v3 #38; x86-64 Codegen<br/>Zero-GC linear IR (.so)"]):::zone_2
    endpoint_verify(["kestrel-verify (TCB CLI)<br/>Standalone C11 certifier"]):::zone_1
    ci_parity(["Parity #38; Agave Diff Gates<br/>F#35;/C11 #38; LiteSVM diff"]):::zone_3
  end
  step0_env --> zero_admit_gate
  step0_env --> frontend_elab
  fstar_spec --> pulse_kernel
  pulse_kernel --> zero_admit_gate
  zero_admit_gate -->|"--custard_backend FSharp"| custard_fs
  zero_admit_gate -->|"--custard_backend C"| custard_c11
  frontend_elab --> tactic_cil
  tactic_cil --> sandbox_gate
  sandbox_gate -->|"Audited PE stream"| tactic_alc
  tactic_alc --> frontend_elab
  tactic_alc --> solver_oracles
  solver_oracles --> kcert_wire
  frontend_elab -->|"Frozen flat arena"| kcert_wire
  kcert_wire --> custard_fs
  kcert_wire --> endpoint_verify
  custard_c11 --> endpoint_verify
  custard_c11 --> ci_parity
  custard_fs --> endpoint_lsp
  custard_fs -->|"In-process F#35; check"| endpoint_cli
  custard_fs --> ci_parity
  endpoint_cli --> codegen_targets
  codegen_targets --> endpoint_verify
  codegen_targets --> ci_parity
  classDef zone_0 fill:#f2f0f0,stroke:#e3e3e3,color:#000000
  classDef zone_1 fill:#dcf1ff,stroke:#3186ff,color:#000000
  classDef zone_2 fill:#ffffff,stroke:#727676,color:#000000
  classDef zone_3 fill:#f2f0f0,stroke:#000000,color:#000000,stroke-dasharray:4 3
```

</details>

<details>
<summary><strong>Authoritative TCB</strong> (8 components, 7 connections)</summary>

Authoritative TCB Path: minimal trusted core from F\* + Pulse through standalone C11 kestrel-verify.

```mermaid
flowchart TB
  subgraph tier_0["Tier 0: Step 0 Foundation"]
    step0_env(["Pinned Toolchain (Nix / Container)<br/>F* · Z3 · .NET 10 · Clang sbpfv3"]):::zone_0
  end
  subgraph tier_1["Tier 1: Verified F* + Pulse Core"]
    fstar_spec(["Kestrel.Spec (Erased Math)<br/>Ghost specs #38; soundness"]):::zone_1
    pulse_kernel(["Kestrel.Pulse Kernel Leaf<br/>Flat U32/U64 arena checker"]):::zone_1
    zero_admit_gate(["0-Admit Verification Gate<br/>admit_smt_queries=false"]):::zone_1
  end
  subgraph tier_2["Tier 2: Dual-Extraction and Firewall"]
    kcert_wire([".kcert Binary Firewall<br/>Pointer-free SHA-256 wire"]):::zone_3
    custard_c11(["Custard C11 Backend<br/>Zero-CLR libkestrel_kernel"]):::zone_1
  end
  subgraph tier_3["Tier 4: Endpoints and Verification Gates"]
    codegen_targets(["sBPF v3 #38; x86-64 Codegen<br/>Zero-GC linear IR (.so)"]):::zone_2
    endpoint_verify(["kestrel-verify (TCB CLI)<br/>Standalone C11 certifier"]):::zone_1
  end
  step0_env --> zero_admit_gate
  fstar_spec --> pulse_kernel
  pulse_kernel --> zero_admit_gate
  zero_admit_gate -->|"--custard_backend C"| custard_c11
  kcert_wire --> endpoint_verify
  custard_c11 --> endpoint_verify
  codegen_targets --> endpoint_verify
  classDef zone_0 fill:#f2f0f0,stroke:#e3e3e3,color:#000000
  classDef zone_1 fill:#dcf1ff,stroke:#3186ff,color:#000000
  classDef zone_2 fill:#ffffff,stroke:#727676,color:#000000
  classDef zone_3 fill:#f2f0f0,stroke:#000000,color:#000000,stroke-dasharray:4 3
```

</details>

<details>
<summary><strong>Dual-Extraction</strong> (11 components, 12 connections)</summary>

Dual-Extraction Flow: single Pulse leaf extracted to both F# (.NET 10) and C11, reconverging at parity.

```mermaid
flowchart TB
  subgraph tier_0["Tier 1: Verified F* + Pulse Core"]
    fstar_spec(["Kestrel.Spec (Erased Math)<br/>Ghost specs #38; soundness"]):::zone_1
    pulse_kernel(["Kestrel.Pulse Kernel Leaf<br/>Flat U32/U64 arena checker"]):::zone_1
    zero_admit_gate(["0-Admit Verification Gate<br/>admit_smt_queries=false"]):::zone_1
  end
  subgraph tier_1["Tier 2: Dual-Extraction and Firewall"]
    custard_fs(["Custard FSharp Backend<br/>.NET 10 F#35; assembly"]):::zone_2
    kcert_wire([".kcert Binary Firewall<br/>Pointer-free SHA-256 wire"]):::zone_3
    custard_c11(["Custard C11 Backend<br/>Zero-CLR libkestrel_kernel"]):::zone_1
  end
  subgraph tier_2["Tier 3: Untrusted F#35; Host and JIT Sandbox"]
    frontend_elab(["F#35; Frontend #38; Elaborator<br/>Opaque GoalId/ExprId"]):::zone_2
  end
  subgraph tier_3["Tier 4: Endpoints and Verification Gates"]
    endpoint_lsp(["kestrel-lsp (IDE Server)<br/>stdio JSON-RPC live goals"]):::zone_2
    endpoint_cli(["kestrelc (Compiler CLI)<br/>Emits .kcert #38; binaries"]):::zone_2
    endpoint_verify(["kestrel-verify (TCB CLI)<br/>Standalone C11 certifier"]):::zone_1
    ci_parity(["Parity #38; Agave Diff Gates<br/>F#35;/C11 #38; LiteSVM diff"]):::zone_3
  end
  fstar_spec --> pulse_kernel
  pulse_kernel --> zero_admit_gate
  zero_admit_gate -->|"--custard_backend FSharp"| custard_fs
  zero_admit_gate -->|"--custard_backend C"| custard_c11
  frontend_elab -->|"Frozen flat arena"| kcert_wire
  kcert_wire --> custard_fs
  kcert_wire --> endpoint_verify
  custard_c11 --> endpoint_verify
  custard_c11 --> ci_parity
  custard_fs --> endpoint_lsp
  custard_fs -->|"In-process F#35; check"| endpoint_cli
  custard_fs --> ci_parity
  classDef zone_1 fill:#dcf1ff,stroke:#3186ff,color:#000000
  classDef zone_2 fill:#ffffff,stroke:#727676,color:#000000
  classDef zone_3 fill:#f2f0f0,stroke:#000000,color:#000000,stroke-dasharray:4 3
```

</details>

<details>
<summary><strong>JIT Sandbox Firewall</strong> (6 components, 7 connections)</summary>

JIT Sandbox Firewall: 4-layer isolation from Tactic IR through ILVerify and collectible ALC to .kcert.

```mermaid
flowchart TB
  subgraph tier_0["Tier 2: Dual-Extraction and Firewall"]
    kcert_wire([".kcert Binary Firewall<br/>Pointer-free SHA-256 wire"]):::zone_3
  end
  subgraph tier_1["Tier 3: Untrusted F#35; Host and JIT Sandbox"]
    frontend_elab(["F#35; Frontend #38; Elaborator<br/>Opaque GoalId/ExprId"]):::zone_2
    tactic_cil(["Tactic DSL to Safe CIL<br/>In-memory ECMA-335 PE"]):::zone_2
    sandbox_gate(["Pre-JIT ILVerify Gate<br/>TypeRef/MemberRef allowlist"]):::zone_3
    tactic_alc(["Collectible ALC #38; Host<br/>Capability ITacticHost"]):::zone_2
    solver_oracles(["External Oracles<br/>CaDiCaL / cvc5 LRAT"]):::zone_2
  end
  frontend_elab --> tactic_cil
  tactic_cil --> sandbox_gate
  sandbox_gate -->|"Audited PE stream"| tactic_alc
  tactic_alc --> frontend_elab
  tactic_alc --> solver_oracles
  solver_oracles --> kcert_wire
  frontend_elab -->|"Frozen flat arena"| kcert_wire
  classDef zone_2 fill:#ffffff,stroke:#727676,color:#000000
  classDef zone_3 fill:#f2f0f0,stroke:#000000,color:#000000,stroke-dasharray:4 3
```

</details>

### Component contracts by trust zone

<details>
<summary><strong>Build Foundation</strong> (1 contract)</summary>

| Component | Inputs | Outputs | Invariants | Verification Gate |
| --- | --- | --- | --- | --- |
| **Pinned Toolchain (Nix / Container)**<br>Tier 0: Step 0 Foundation | Pinned F\* (Custard+Pulse), Z3, .NET 10 SDK, Clang sbpfv3, sbpf-linker, CaDiCaL | Deterministic build and proof-replay environment | Zero floating tool versions; reproducible Z3 .hints replay | Toolchain hash lock check |

</details>

<details>
<summary><strong>Authoritative TCB</strong> (5 contracts)</summary>

| Component | Inputs | Outputs | Invariants | Verification Gate |
| --- | --- | --- | --- | --- |
| **Kestrel.Spec (Erased Math)**<br>Tier 1: Verified F\* + Pulse Core | Dependent/quantitative typing rules, DAG acyclicity, LRAT entailment, sBPF v3 ISA spec | Ghost specifications and soundness theorems | Pure erased logic; zero lines execute at runtime | Zero-admit proof check |
| **Kestrel.Pulse Kernel Leaf**<br>Tier 1: Verified F\* + Pulse Core | Untrusted flat U32/U64 arena, LRAT buffer, sBPF bytecode buffer<br><br><em>Upstream:</em> Kestrel.Spec (Erased Math) | Flat status code (0 = Verified, non-zero = Rejected) | Flat U32 arrays only; no stdlib option/tuple exports; no recursive heap ASTs | Bounded z3rlimit, fuel 0, ifuel 0 |
| **0-Admit Verification Gate**<br>Tier 1: Verified F\* + Pulse Core | Kestrel.Spec and Kestrel.Pulse modules<br><br><em>Upstream:</em> Pinned Toolchain (Nix / Container), Kestrel.Pulse Kernel Leaf | Verified .checked artifacts | Strict admit\_smt\_queries=false across entire kernel | Blocks all extraction on any admit or timeout |
| **Custard C11 Backend**<br>Tier 2: Dual-Extraction and Firewall | Verified Kestrel.Entry.Pulse and CLI wrapper<br><br><em>Upstream:</em> 0-Admit Verification Gate | Freestanding libkestrel\_kernel.so and zero-CLR kestrel-verify binary | Zero GC, zero CLR dependency, strict C11 warning-free compilation | Clang -Wall -Wextra -Werror compile gate |
| **kestrel-verify (Final TCB CLI)**<br>Tier 4: Endpoints and Verification Gates | .kcert proof bundle and emitted .so binary<br><br><em>Upstream:</em> .kcert Binary Firewall, Custard C11 Backend, sBPF v3 \& x86-64 Codegen | Authoritative exit code 0 (Proven) or non-zero error code | Runs entirely in standalone C11 outside .NET CLR, tactics, and solvers | Mandatory final release and CI certification gate |

</details>

<details>
<summary><strong>Untrusted Host</strong> (8 contracts)</summary>

| Component | Inputs | Outputs | Invariants | Verification Gate |
| --- | --- | --- | --- | --- |
| **Custard FSharp Backend**<br>Tier 2: Dual-Extraction and Firewall | Verified Kestrel.Entry.Pulse leaf<br><br><em>Upstream:</em> 0-Admit Verification Gate, .kcert Binary Firewall | Kestrel.Kernel.Extracted .NET 10 F# assembly | Extracted from exact same Pulse source as C11 target | Clean .NET 10 build with warnings as errors |
| **F# Frontend and Elaborator**<br>Tier 3: Untrusted F# Host and JIT Sandbox | .kst source files and incremental editor deltas<br><br><em>Upstream:</em> Pinned Toolchain (Nix / Container), Collectible ALC \& Host | Unverified goal states, opaque GoalId/ExprId tables, candidate arenas | Never mints verified theorems directly; treats kernel as sole authority | Incremental elaboration determinism tests |
| **Tactic DSL to Safe CIL Emitter**<br>Tier 3: Untrusted F# Host and JIT Sandbox | Restricted Kestrel Tactic IR<br><br><em>Upstream:</em> F# Frontend \& Elaborator | Raw ECMA-335 PE bytes in memory via PersistedAssemblyBuilder | Cannot emit unsafe pointers, P/Invoke, or Reflection; injects loop fuel on every back-edge | Emitter opcode restriction unit tests |
| **Collectible ALC and ITacticHost**<br>Tier 3: Untrusted F# Host and JIT Sandbox | Audited PE stream and capability-only ITacticHost handle<br><br><em>Upstream:</em> Pre-JIT ILVerify Gate | Native .NET JIT tactic execution mutating only unverified goal states | Isolated collectible AssemblyLoadContext; cooperative fuel/cancellation; unloads on edit | WeakReference unload verification and infinite-loop timeout test |
| **External Oracles (CaDiCaL / cvc5)**<br>Tier 3: Untrusted F# Host and JIT Sandbox | Bitvector and arithmetic proof obligations from tactics<br><br><em>Upstream:</em> Collectible ALC \& Host | Untrusted binary LRAT / SMT proof certificates | Completely outside the TCB; solver bugs can only cause kernel rejection | Certificate replay validation inside Pulse kernel |
| **kestrel-lsp (IDE Server)**<br>Tier 4: Endpoints and Verification Gates | Live .kst edits over stdio JSON-RPC<br><br><em>Upstream:</em> Custard FSharp Backend | Live goal panels, hover types, fast diagnostics | Uses in-process Custard F# kernel and collectible JIT tactics for low latency | Responsive incremental edit and ALC memory-leak checks |
| **kestrelc (Compiler CLI)**<br>Tier 4: Endpoints and Verification Gates | .kst project workspace<br><br><em>Upstream:</em> Custard FSharp Backend | .kcert proof bundle plus target native/sBPF binaries | Runs fast in-process Custard F# check before emitting target artifacts | End-to-end deterministic build verification |
| **sBPF v3 and x86-64 Codegen**<br>Tier 4: Endpoints and Verification Gates | Verified linear/quantitative IR (@0 erased proofs, @1 linear buffers)<br><br><em>Upstream:</em> kestrelc (Compiler CLI) | Solana sBPF v3 ELF (.so) and System V AMD64 x86-64 binaries | Zero-GC output; fixed register allocation; explicit sBPF CU accounting | Kestrel.SBPF.Pulse sandbox and CU verification |

</details>

<details>
<summary><strong>Serialized Boundary</strong> (3 contracts)</summary>

| Component | Inputs | Outputs | Invariants | Verification Gate |
| --- | --- | --- | --- | --- |
| **.kcert Binary Firewall**<br>Tier 2: Dual-Extraction and Firewall | Frozen host term arena, CaDiCaL LRAT stream, sBPF v3 bytecode<br><br><em>Upstream:</em> External Oracles, F# Frontend \& Elaborator | Fixed-endian, pointer-free .kcert bundle with 32-byte header and SHA-256 prefix | Defensive array copy on entry; no shared mutable state or object handles | Schema integrity and bounds rejection check |
| **Pre-JIT ILVerify and Token Gate**<br>Tier 3: Untrusted F# Host and JIT Sandbox | Candidate tactic PE byte stream<br><br><em>Upstream:</em> Tactic DSL to Safe CIL | Approved PE stream or immediate rejection error | Full ILVerify type-safety pass plus strict TypeRef/MemberRef whitelist | Adversarial penetration test suite (IO, Unsafe, Reflection blocked) |
| **Parity and Agave Diff Gates**<br>Tier 4: Endpoints and Verification Gates | Golden and fuzzed .kcert + sBPF corpus, libkestrel\_kernel.so, LiteSVM / Agave<br><br><em>Upstream:</em> Custard C11 Backend, Custard FSharp Backend, sBPF v3 \& x86-64 Codegen | Dual-extraction parity report and Agave consensus parity report | Custard F# verdict equals Custard C11 verdict 100%; bit-exact sBPF state and CU match | Zero-divergence CI gate on valid and corrupted fixtures |

</details>

<!-- blueprint-sync:end -->
