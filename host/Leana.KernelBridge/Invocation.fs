namespace Leana.KernelBridge

open System
open System.Buffers.Binary
open Leana.Wire

/// One kernel call and the scratch buffer that belongs to it.
module internal Invocation =

    let private headerCount (image: byte[]) (index: int) : uint32 =
        if image.Length < Layout.HeaderBytes then
            0u
        else
            BinaryPrimitives.ReadUInt32LittleEndian(ReadOnlySpan(image, index * Layout.WordBytes, Layout.WordBytes))

    /// Asks the kernel how much scratch these bytes need. The size is never computed here.
    let requiredScratchWords (kernel: IKernel) (image: byte[]) : int =
        let count = headerCount image

        let required =
            kernel.RequiredScratchWords(
                count HeaderIndex.NodeCount,
                count HeaderIndex.AuxPoolWords,
                count HeaderIndex.LratWordCount,
                count HeaderIndex.SbpfWordCount
            )

        if required > KernelContract.MaxScratchWords then
            raise (InvalidOperationException $"the kernel asked for {required} scratch words")

        int required

    /// Runs the kernel with a given scratch buffer. Only tests call this directly.
    let runWithScratch (kernel: IKernel) (image: byte[]) (scratch: uint32[]) : KernelStatus =
        kernel.VerifyKcertBuffer(image, unativeint image.Length, scratch, unativeint scratch.Length)
        |> KernelStatus

    /// Runs the kernel with scratch of exactly the size it asks for. The buffer is created for this
    /// call and never leaves it, so no two calls can share one. Its contents are unspecified.
    let run (kernel: IKernel) (image: byte[]) : KernelStatus =
        requiredScratchWords kernel image
        |> GC.AllocateUninitializedArray<uint32>
        |> runWithScratch kernel image
