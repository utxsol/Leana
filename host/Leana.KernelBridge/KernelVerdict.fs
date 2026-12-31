namespace Leana.KernelBridge

open Leana.Wire

/// Faults found by the host. The kernel never returns these codes.
type HostFault =
    /// 0x0601
    | NullOrMisaligned of SliceFault
    /// 0x0602
    | ParityDivergence of inProcess: KernelStatus * native: KernelStatus

type KernelVerdict =
    /// The kernel returned 0x0000. The Phase 1 kernel runs Stages 1 to 4 only: typechecking,
    /// linearity, goal binding and the sBPF sandbox have not been checked.
    | PassedStages1To4
    /// The kernel returned this word. It is passed on unchanged even if the registry lacks it.
    | RejectedByKernel of KernelStatus
    | RejectedByHost of HostFault

module KernelVerdict =

    let internal ofStatus (status: KernelStatus) : KernelVerdict =
        if status = KernelStatus.ofCode StatusCode.OK_VERIFIED then
            PassedStages1To4
        else
            RejectedByKernel status

    /// The 32-bit status word of a verdict.
    let status (verdict: KernelVerdict) : KernelStatus =
        match verdict with
        | PassedStages1To4 -> KernelStatus.ofCode StatusCode.OK_VERIFIED
        | RejectedByKernel status -> status
        | RejectedByHost(NullOrMisaligned _) -> KernelStatus.ofCode StatusCode.ERR_HOST_NULL_OR_MISALIGNED
        | RejectedByHost(ParityDivergence _) -> KernelStatus.ofCode StatusCode.ERR_HOST_PARITY_DIVERGENCE
