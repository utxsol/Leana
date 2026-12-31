namespace Leana.KernelBridge

/// One extraction of the verified kernel. The two members are its exported entry points, with the
/// same arguments in the same order, and they return exactly what the kernel returned.
///
/// Host code does not call this directly. `KernelFirewall` owns the input copy and the scratch
/// buffer that a call needs.
type IKernel =

    /// `Leana.Entry.Pulse.required_scratch_words`. Total for any four values.
    abstract RequiredScratchWords:
        nodeCount: uint32 * auxPoolWords: uint32 * lratWordCount: uint32 * sbpfWordCount: uint32 -> uint32

    /// `Leana.Entry.Pulse.verify_kcert_buffer`.
    abstract VerifyKcertBuffer:
        input: byte[] * inputLength: unativeint * scratch: uint32[] * scratchLength: unativeint -> uint32

/// The two extractions that must always agree.
type KernelPair =
    {
        /// The Custard F# extraction.
        InProcess: IKernel
        /// The Custard C11 extraction, `libleana_kernel.so`.
        Native: IKernel
    }

module KernelContract =

    /// No kernel may ask for more scratch than this (64 MiB).
    [<Literal>]
    let MaxScratchWords = 16_777_216u
