# Leana

<!-- blueprint-sync:start -->

<!-- Generated from docs/blueprint.html and docs/Leana.html. Edits here are overwritten. -->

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
  <a href="https://utxsol.github.io/Leana/"><strong>Open the interactive blueprint</strong></a> to filter paths and click any component for its contract, or explore the interactive <a href="https://utxsol.github.io/Leana/Leana.html"><strong>Leana Architecture</strong></a>.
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

<details>
<summary><strong>Leana Architecture</strong> (9 components, 12 connections)</summary>

2 Dual-Extracted Kernel Libraries · 4 Shippable Executables · 3 Emitted Artifacts

```mermaid
flowchart TB
  subgraph tier_0["Column 1: Kernel Libraries"]
    kernel_dll(["Leana.Kernel.dll<br/>F#35; · Untrusted Host"]):::zone_0
    kernel_so(["libleana_kernel.so<br/>C11 · Auth. TCB"]):::zone_1
  end
  subgraph tier_1["Column 2: Shippable Executables"]
    leana_lsp(["leana-lsp<br/>LSP · Untrusted Host"]):::zone_0
    leanac(["leanac<br/>CLI · Untrusted Host"]):::zone_0
    leana_verify(["leana-verify<br/>C11 · Auth. TCB"]):::zone_1
    leana_diff(["leana-diff<br/>Parity Harness"]):::zone_2
  end
  subgraph tier_2["Column 3: Emitted Artifacts"]
    art_kcert(["*.kcert<br/>Serialized Boundary"]):::zone_3
    art_sbpf(["*.so (sBPF v3)<br/>Certified Output"]):::zone_4
    art_x64(["*.o / lib*.so<br/>x86-64 · Certified"]):::zone_4
  end
  kernel_dll -->|"Linked in-process"| leana_lsp
  kernel_dll -->|"Linked in-process"| leanac
  kernel_dll -->|"F#35; parity oracle"| leana_diff
  kernel_so -->|"C11 P/Invoke oracle"| leana_diff
  leanac -->|"Emits proof bundle"| art_kcert
  leanac -->|"Emits sBPF v3 ELF"| art_sbpf
  leanac -->|"Emits x86-64 ELF"| art_x64
  art_kcert -->|"Audits Stages 1–6"| leana_verify
  art_sbpf -->|"Audits SIMD-0189 + .text"| leana_verify
  art_kcert -->|"Corpus #38; fuzz input"| leana_diff
  art_sbpf -->|"Agave/LiteSVM diff"| leana_diff
  art_x64 -->|"Cross-target diff"| leana_diff
  classDef zone_0 fill:#f2f0f0,stroke:#e3e3e3,color:#000000
  classDef zone_1 fill:#dcf1ff,stroke:#3186ff,color:#000000
  classDef zone_2 fill:#f2f0f0,stroke:#727676,color:#000000
  classDef zone_3 fill:#ffffff,stroke:#727676,color:#000000,stroke-dasharray:4 3
  classDef zone_4 fill:#ffffff,stroke:#000000,color:#000000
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

### Leana Architecture contracts

<details>
<summary><strong>Leana Architecture</strong> (9 contracts)</summary>

| Component | Consumes | Produces | Contract |
| --- | --- | --- | --- |
| **Leana.Kernel.Extracted.dll**<br>Column 1: Kernel Libraries · .NET 10 F# Assembly (Custard FSharp)<br><em>Trust zone:</em> Untrusted Host | Defensively cloned flat u32 payload arrays from .kcert buffers<br><br><em>Direct artifact flows:</em><br>OUT leana-lsp · Linked in-process<br>OUT leanac · Linked in-process<br>OUT leana-diff · F# parity oracle | Flat u32 verification status code (0x0000 to 0x0508) | Fast in-process kernel extracted from the exact same verified Pulse leaf as C11; never trusted as final release authority |
| **leana-lsp**<br>Column 2: Shippable Executables · F# .NET 10 stdio JSON-RPC Server<br><em>Trust zone:</em> Untrusted Host | Live .kst editor edits; links Leana.Kernel.Extracted.dll in-process<br><br><em>Direct artifact flows:</em><br>IN Leana.Kernel.Extracted.dll · Linked in-process | Live interactive goal states, hover types, and fast IDE diagnostics | Runs sandboxed collectible-ALC JIT tactics and in-process F# kernel checking with zero ALC memory leaks |
| **leanac**<br>Column 2: Shippable Executables · F# .NET 10 Compiler CLI<br><em>Trust zone:</em> Untrusted Host | .kst project workspaces; links Leana.Kernel.Extracted.dll in-process<br><br><em>Direct artifact flows:</em><br>IN Leana.Kernel.Extracted.dll · Linked in-process<br>OUT \*.kcert · Emits proof bundle<br>OUT \*.so (Solana sBPF v3) · Emits sBPF v3 ELF<br>OUT \*.o / lib\*.so (x86-64) · Emits x86-64 ELF | .kcert binary certificates, Solana sBPF v3 .so binaries, and Linux x86-64 .o / .so binaries | Runs elaborator, sandboxed JIT tactics, CaDiCaL/cvc5 oracles, and LLIR v1.0 dual-target codegen |
| **libleana\_kernel.so**<br>Column 1: Kernel Libraries · Freestanding C11 Shared Library (Custard C11)<br><em>Trust zone:</em> Authoritative TCB | Flat u32 arena, LRAT, and sBPF buffers via C ABI<br><br><em>Direct artifact flows:</em><br>OUT leana-diff · C11 P/Invoke oracle | Flat uint32\_t verification status code (0x0000 to 0x0508) | Zero-CLR, zero-GC C11 shared library compiled with -Wall -Wextra -Werror for parity checking and external FFI |
| **leana-verify**<br>Column 2: Shippable Executables · Standalone Zero-CLR C11 Executable<br><em>Trust zone:</em> Authoritative TCB | .kcert proof bundle and deployable sBPF v3 .so binary<br><br><em>Direct artifact flows:</em><br>IN \*.kcert · Audits Stages 1–6<br>IN \*.so (Solana sBPF v3) · Audits SIMD-0189 + .text | Authoritative OS exit code 0 (Proven) or non-zero hex status diagnostic on stderr | Final standalone TCB binary outside .NET CLR, tactics, and solvers; validates Stages 1 through 6 and SIMD-0189 ELF byte-exact parity |
| **leana-diff**<br>Column 2: Shippable Executables · F# .NET 10 Differential Parity CLI<br><em>Trust zone:</em> Verification Harness | .kcert corpus, sBPF v3 .so, x86-64 .so; loads both Leana.Kernel.Extracted.dll and libleana\_kernel.so<br><br><em>Direct artifact flows:</em><br>IN Leana.Kernel.Extracted.dll · F# parity oracle<br>IN libleana\_kernel.so · C11 P/Invoke oracle<br>IN \*.kcert · Corpus \& fuzz input<br>IN \*.so (Solana sBPF v3) · Agave/LiteSVM diff<br>IN \*.o / lib\*.so (x86-64) · Cross-target diff | Dual-extraction parity report, Agave/LiteSVM CU soundness report, and cross-target parity report | Enforces zero 0x0602 F#-vs-C11 divergences, actual Agave CU at most proven max CU, and bit-exact sBPF-vs-x86-64 output parity |
| **\*.kcert**<br>Column 3: Emitted Artifacts · v1.0 Binary Proof Certificate<br><em>Trust zone:</em> Serialized Boundary | Produced by leanac from frozen host arenas, binary LRAT streams, and sBPF blocks<br><br><em>Direct artifact flows:</em><br>IN leanac · Emits proof bundle<br>OUT leana-verify · Audits Stages 1–6<br>OUT leana-diff · Corpus \& fuzz input | Audited by leana-verify and replayed by leana-diff | 64-byte header with SHA-256, 16-byte DAG-ordered arena nodes, Aux Pool, word-aligned binary LRAT, and sBPF v3 metadata |
| **\*.so (Solana sBPF v3)**<br>Column 3: Emitted Artifacts · Stripped SIMD-0189 ELF64 Binary<br><em>Trust zone:</em> Certified Output | Emitted by leanac from PORTABLE\_DUAL LLIR v1.0<br><br><em>Direct artifact flows:</em><br>IN leanac · Emits sBPF v3 ELF<br>OUT leana-verify · Audits SIMD-0189 + .text<br>OUT leana-diff · Agave/LiteSVM diff | Certified by leana-verify; executed on Solana Mainnet / Agave / LiteSVM | 1- or 2-segment ELF (e\_flags = 3, EM\_BPF), .rodata base at least 8 null-guard, SIMD-0178 static syscalls, zero-copy Sealevel ABI |
| **\*.o / lib\*.so (x86-64)**<br>Column 3: Emitted Artifacts · System V AMD64 PIC ELF64<br><em>Trust zone:</em> Certified Output | Emitted by leanac from PORTABLE\_DUAL or NATIVE\_X64\_EXT LLIR v1.0<br><br><em>Direct artifact flows:</em><br>IN leanac · Emits x86-64 ELF<br>OUT leana-diff · Cross-target diff | Cross-checked by leana-diff; linked into native apps or F# LibraryImport hosts | Baseline x86-64 integer ISA, PC32/PLT32 relocations only, 4,096-byte static frame, no red zone, non-executable GNU stack |

</details>

<!-- blueprint-sync:end -->
