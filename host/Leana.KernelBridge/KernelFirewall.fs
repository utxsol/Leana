namespace Leana.KernelBridge

open Leana.Wire

/// The only way for host code to reach a kernel. Every call copies the caller's data once, checks
/// it, and gives each kernel its own input copy and its own scratch buffer. All functions may be
/// called from many threads at once.
module KernelFirewall =

    let private onSnapshot (input: CallerInput) (verify: byte[] -> KernelVerdict) : KernelVerdict =
        match Snapshot.take input with
        | Ok image -> verify image
        | Error fault -> RejectedByHost(NullOrMisaligned fault)

    let private verifyWith (kernel: IKernel) (input: CallerInput) : KernelVerdict =
        onSnapshot input (Invocation.run kernel >> KernelVerdict.ofStatus)

    let verifyInProcess (kernels: KernelPair) (input: CallerInput) : KernelVerdict = verifyWith kernels.InProcess input

    let verifyNative (kernels: KernelPair) (input: CallerInput) : KernelVerdict = verifyWith kernels.Native input

    /// Runs both kernels on the same snapshot. Any difference between the two words is 0x0602, even
    /// when both reject.
    let verifyBoth (kernels: KernelPair) (input: CallerInput) : KernelVerdict =
        onSnapshot input (fun image ->
            // A copy each, so that a kernel that wrongly writes to its input cannot affect the other.
            let nativeImage = Array.copy image
            let inProcess = Invocation.run kernels.InProcess image
            let native = Invocation.run kernels.Native nativeImage

            if inProcess = native then
                KernelVerdict.ofStatus inProcess
            else
                RejectedByHost(ParityDivergence(inProcess, native)))
