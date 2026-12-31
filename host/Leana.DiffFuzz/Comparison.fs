namespace Leana.DiffFuzz

open System

/// One way in which the two builds of a program, or a run and its claims, disagree.
type Divergence =
    | EnginesDiffer of interpreter: SvmReply * jit: SvmReply
    | OutcomeDiffers of svm: SvmReply * native: NativeReply
    /// The account data differs, first at this offset.
    | OutputDiffers of offset: int * svm: byte * native: byte
    /// The native program changed input bytes outside the account data.
    | InputCorrupted of offset: int
    /// The entry returned a region other than the one it was given.
    | RegionMoved of by: int64
    | CuAboveClaim of actual: uint64 * claimed: uint64

module Comparison =

    let cuOf (reply: SvmReply) : uint64 =
        match reply with
        | SvmReturnedZero(cu, _)
        | SvmReturnedCode(cu, _)
        | SvmAborted cu
        | SvmFaulted(cu, _) -> cu

    /// The position of the first difference. Requires equal lengths.
    let private firstDifference (left: byte array) (right: byte array) : int voption =
        match left.AsSpan().CommonPrefixLength(ReadOnlySpan right) with
        | same when same = left.Length -> ValueNone
        | same -> ValueSome same

    /// The account data of an input buffer, and the buffer with that data blanked.
    let private separate (dataLength: int) (input: byte array) : byte array * byte array =
        let data = Array.sub input SealevelInput.DataOffset dataLength
        let rest = Array.copy input
        Array.Clear(rest, SealevelInput.DataOffset, dataLength)
        data, rest

    let private compareBuffers (before: byte array) (svmData: byte array) (nativeInput: byte array) : Divergence list =
        let nativeData, rest = separate svmData.Length nativeInput
        let _, restBefore = separate svmData.Length before

        [ match firstDifference svmData nativeData with
          | ValueSome offset -> OutputDiffers(offset, svmData[offset], nativeData[offset])
          | ValueNone -> ()
          match firstDifference restBefore rest with
          | ValueSome offset -> InputCorrupted offset
          | ValueNone -> () ]

    let private compareOutcomes (before: byte array) (svm: SvmReply) (native: NativeReply) : Divergence list =
        match svm, native with
        | SvmReturnedZero(_, data), NativeReturned(0UL, moved, input) ->
            compareBuffers before data input @ (if moved = 0L then [] else [ RegionMoved moved ])
        // Agave discards the changes of a program that returns an error, so there is no output.
        | SvmReturnedCode(_, code), NativeReturned(status, moved, _) when code = status ->
            if moved = 0L then [] else [ RegionMoved moved ]
        | SvmAborted _, NativeTrapped -> []
        | (SvmReturnedZero _ | SvmReturnedCode _ | SvmAborted _ | SvmFaulted _), _ -> [ OutcomeDiffers(svm, native) ]

    let private compareReply claimedCu before (native: NativeReply) (svm: SvmReply) : Divergence list =
        let actual = cuOf svm

        compareOutcomes before svm native
        @ (if actual <= claimedCu then [] else [ CuAboveClaim(actual, claimedCu) ])

    /// Everything that differs between the runs over the input buffer `before`. The two engines must
    /// agree in every detail, the compute units included.
    let compare (claimedCu: uint64) (before: byte array) (svm: SvmRun) (native: NativeReply) : Divergence list =
        if svm.Interpreter = svm.Jit then
            compareReply claimedCu before native svm.Jit
        else
            EnginesDiffer(svm.Interpreter, svm.Jit)
            :: List.collect (compareReply claimedCu before native) [ svm.Interpreter; svm.Jit ]
