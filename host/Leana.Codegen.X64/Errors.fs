namespace Leana.Codegen.X64

open Leana.LLIR

type X64Error =
    /// docs/LLIR.md section 5 lowers syscalls to a host shim. None exists before G2, so they are refused.
    | SyscallWithoutHostShim of FunctionId * Syscall
    | FrameBudgetExceeded of FunctionId * needed: uint32 * available: uint32
    /// The linker gives this name a meaning of its own.
    | ReservedSymbolName of string
