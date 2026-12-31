namespace Leana.KernelBridge

open System
open Kernel

/// The Custard F# extraction of the verified kernel, compiled into this assembly as the read-only
/// artifact `artifacts/kernel/fsharp/kernel.fs`. Nothing else may open `Kernel`: this facade is the only
/// route from this assembly to the extraction, and turns its two exported entry points into
/// `IKernel` members.
///
/// The entry points are total for all non-null inputs, with one erased refinement: F* proves
/// `verify_kcert_buffer` for `input_len` and `scratch_len` equal to the lengths of the arrays they
/// name, and the extraction drops that refinement. The facade checks it before every call, so an
/// illegal length is an argument error rather than an out-of-range array access.
type ExtractedKernel() =

    static member private requireLength(array: 'item[], length: unativeint, name: string) : unit =
        if length > unativeint array.Length then
            raise (ArgumentOutOfRangeException(name, "the length is larger than the array"))

    interface IKernel with

        /// `Leana.Entry.Pulse.required_scratch_words`. Total for any four values.
        member _.RequiredScratchWords(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount) =
            leana_Entry_Pulse_required_scratch_words nodeCount auxPoolWords lratWordCount sbpfWordCount

        /// `Leana.Entry.Pulse.verify_kcert_buffer`: the status word of the first Stage 1 to 4 check
        /// that fails, or 0. The input is only read; scratch is overwritten; both keep their length.
        member _.VerifyKcertBuffer(input, inputLength, scratch, scratchLength) =
            ExtractedKernel.requireLength (input, inputLength, nameof inputLength)
            ExtractedKernel.requireLength (scratch, scratchLength, nameof scratchLength)

            leana_Entry_Pulse_verify_kcert_buffer input (uint64 inputLength) scratch (uint64 scratchLength)
