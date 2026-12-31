namespace Leana.TacticSandbox

/// Every bound the sandbox enforces.
type SandboxLimits =
    {
        /// Deepest nesting of tactics and expressions in one program.
        MaxNestingDepth: int
        /// Most tactics, steps and expressions in one program, macros included.
        MaxProgramNodes: int
        /// Longest binder name or message, in UTF-16 units.
        MaxTextLength: int
        /// Largest compiled tactic assembly.
        MaxAssemblyBytes: int
        /// Most methods in one tactic assembly.
        MaxMethods: int
        /// Largest CIL body of one method. This also bounds the size of its stack frame.
        MaxMethodIlBytes: int
        /// Most local variables in one method.
        MaxLocals: int
        /// Deepest evaluation stack of one method.
        MaxStackSlots: int
        /// Fuel for one run. Every loop trip, call and host reduction step costs at least 1.
        Fuel: int64
        /// Deepest nesting of tactic calls in one run.
        MaxCallDepth: int
        /// Stack size of the thread that runs a tactic.
        ThreadStackBytes: int
    }

module SandboxLimits =

    /// Sized so that `MaxCallDepth` frames of the largest admitted method fit in `ThreadStackBytes`.
    let defaults: SandboxLimits =
        { MaxNestingDepth = 200
          MaxProgramNodes = 20_000
          MaxTextLength = 4_096
          MaxAssemblyBytes = 1_048_576
          MaxMethods = 1_024
          MaxMethodIlBytes = 16_384
          MaxLocals = 512
          MaxStackSlots = 16
          Fuel = 1_000_000L
          MaxCallDepth = 256
          ThreadStackBytes = 33_554_432 }
