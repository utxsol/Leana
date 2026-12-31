# Host (F# on .NET 10, untrusted)

- Every project builds with warnings as errors, exact package versions and a committed `packages.lock.json` (`--locked-mode`).
- Dependencies point one way. `Leana.TacticSandbox` never references `Leana.KernelBridge`. Only `Leana.KernelBridge` touches the extracted kernel.
- `Leana.LLIR` validates; `Leana.Codegen.SBPF` and `Leana.Codegen.X64` accept only validated modules and check their own output again. A lowering change needs evidence from both targets.
- `host/Leana.TacticContracts/Contracts.fs` is the tactic capability contract. It freezes at G1; after that a change needs the contract-change process.
- Expected failures are `Result`; inputs from source text, solvers, runners and files are hostile and bounded. No `null`, no catch-all match that could hide a new case, `task {}` with a `CancellationToken` for I/O.
- Work on one project at a time: `dotnet test host/<Project>.Tests -c Release`. Run the full gates before reporting.
