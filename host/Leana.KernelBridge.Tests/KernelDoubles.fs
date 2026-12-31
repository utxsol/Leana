/// Stand-ins for the two extracted kernels. Results obtained with them are never kernel evidence.
module Leana.KernelBridge.Tests.KernelDoubles

open System
open System.Collections.Generic
open System.Threading
open Leana.KernelBridge
open Leana.Reference

[<Literal>]
let private BaseScratchWords = 16u

/// Returned when a double catches the firewall breaking its side of the contract.
[<Literal>]
let ContractBroken = 0x0999u

/// An arbitrary formula. The firewall must not know it.
let private requiredWords (nodeCount, auxPoolWords, lratWordCount, sbpfWordCount) : uint32 =
    BaseScratchWords
    + min nodeCount 1_048_576u
    + min auxPoolWords 2_097_152u
    + min lratWordCount 4_194_304u
    + min sbpfWordCount 262_144u

let private kernel (verify: byte[] -> unativeint -> uint32[] -> unativeint -> uint32) : IKernel =
    { new IKernel with
        member _.RequiredScratchWords(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount) =
            requiredWords (nodeCount, auxPoolWords, lratWordCount, sbpfWordCount)

        member _.VerifyKcertBuffer(input, inputLength, scratch, scratchLength) =
            verify input inputLength scratch scratchLength }

let private headerCounts (input: byte[]) =
    let count offset =
        if input.Length < 64 then 0u else BitConverter.ToUInt32(input, offset)

    count 0x10, count 0x14, count 0x18, count 0x1C

/// Answers with the reference checker, and fills scratch with garbage as a kernel may.
let reference: IKernel =
    kernel (fun input inputLength scratch scratchLength ->
        let isShort = scratchLength < unativeint (requiredWords (headerCounts input))
        Array.Fill(scratch, 0xDEADBEEFu)

        if inputLength <> unativeint input.Length then
            ContractBroken
        else
            ReferenceChecker.verify (if isShort then OneWordShort else Sufficient) input)

let returning (status: uint32) : IKernel = kernel (fun _ _ _ _ -> status)

/// Fails the test if the firewall lets a call through.
let unreachable: IKernel =
    kernel (fun _ _ _ _ -> invalidOp "the firewall called the kernel")

/// Reads scratch before writing it, which the contract forbids.
let readsDirtyScratch: IKernel =
    kernel (fun _ _ scratch _ -> if scratch[0] = 0u then 0u else 0x0405u)

/// Overwrites its input, which the contract forbids, and then rejects.
let writesToInput: IKernel =
    kernel (fun input _ _ _ ->
        Array.Clear input
        0x0102u)

/// Runs `between` in the middle of the call and reports `ContractBroken` if the input changed.
let interruptedBy (between: unit -> unit) : IKernel =
    kernel (fun input _ _ _ ->
        let before = Array.copy input
        between ()

        if input = before then
            ReferenceChecker.verify Sufficient input
        else
            ContractBroken)

/// Marks its scratch buffer as its own, then checks that nobody else wrote to it or holds the same
/// array. While the window is held it runs `whileFresh`, or `whileContested` when the buffer was
/// already held. Those two callbacks are how a test puts a second call inside one window: yield to
/// other threads, or meet the second call at a barrier. Both report `ContractBroken`.
let guardingScratch (whileFresh: unit -> unit) (whileContested: unit -> unit) : IKernel =
    let inUse = HashSet<uint32[]>(HashIdentity.Reference)
    let lastOwner = ref 0

    kernel (fun input _ scratch _ ->
        let owner = uint32 (Interlocked.Increment lastOwner)
        let isNew = lock inUse (fun () -> inUse.Add scratch)
        Array.Fill(scratch, owner)
        if isNew then whileFresh () else whileContested ()
        let status = ReferenceChecker.verify Sufficient input
        let isIntact = scratch |> Array.forall (fun word -> word = owner)
        lock inUse (fun () -> inUse.Remove scratch) |> ignore
        if isNew && isIntact then status else ContractBroken)

let pair (inProcess: IKernel) (native: IKernel) : KernelPair =
    { InProcess = inProcess
      Native = native }
