namespace Leana.KernelBridge

open System
open System.IO
open System.Runtime.InteropServices

/// Why a shared library cannot serve as a kernel.
type NativeKernelError =
    | LibraryPathNotAbsolute of path: string
    | LibraryNotLoaded of path: string
    | EntryPointMissing of symbol: string

[<UnmanagedFunctionPointer(CallingConvention.Cdecl)>]
type internal RequiredScratchWordsEntry =
    delegate of nodeCount: uint32 * auxPoolWords: uint32 * lratWordCount: uint32 * sbpfWordCount: uint32 -> uint32

[<UnmanagedFunctionPointer(CallingConvention.Cdecl)>]
type internal VerifyKcertBufferEntry =
    delegate of input: nativeint * inputLength: unativeint * scratch: nativeint * scratchLength: unativeint -> uint32

type internal LibraryHandle(library: nativeint) as this =
    inherit SafeHandle(0n, true)

    do this.SetHandle library

    override this.IsInvalid: bool = this.handle = 0n

    override this.ReleaseHandle() : bool =
        NativeLibrary.Free this.handle
        true

/// Bridge to the C11 kernel.
///
/// F# cannot use `[<LibraryImport>]`: its source generator emits only C#, and an F# `extern` with
/// that attribute throws at run time. This does by hand what the generator would emit for the same
/// signature: blittable arguments, pinned arrays and explicit lengths, with no marshalling.
type NativeKernel
    internal (library: LibraryHandle, requiredScratchWords: RequiredScratchWordsEntry, verify: VerifyKcertBufferEntry) =

    /// Keeps the library loaded until the call returns, even if another thread disposes it.
    let whileLoaded (call: unit -> uint32) : uint32 =
        let mutable isHeld = false

        try
            library.DangerousAddRef &isHeld
            call ()
        finally
            if isHeld then
                library.DangerousRelease()

    let withPinned (array: 'a[]) (call: nativeint -> uint32) : uint32 =
        let mutable pin = GCHandle.Alloc(array, GCHandleType.Pinned)

        try
            call (pin.AddrOfPinnedObject())
        finally
            pin.Free()

    let requireWithin (length: unativeint) (array: 'a[]) (name: string) : unit =
        if length > unativeint array.Length then
            raise (ArgumentOutOfRangeException(name, "the length is larger than the array"))

    interface IKernel with
        member _.RequiredScratchWords(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount) =
            whileLoaded (fun () ->
                requiredScratchWords.Invoke(nodeCount, auxPoolWords, lratWordCount, sbpfWordCount))

        member _.VerifyKcertBuffer(input, inputLength, scratch, scratchLength) =
            requireWithin inputLength input (nameof inputLength)
            requireWithin scratchLength scratch (nameof scratchLength)

            whileLoaded (fun () ->
                withPinned input (fun inputAddress ->
                    withPinned scratch (fun scratchAddress ->
                        verify.Invoke(inputAddress, inputLength, scratchAddress, scratchLength))))

    interface IDisposable with
        member _.Dispose() = library.Dispose()

module NativeKernel =

    [<Literal>]
    let private RequiredScratchWordsSymbol = "Leana_Entry_Pulse_required_scratch_words"

    [<Literal>]
    let private VerifyKcertBufferSymbol = "Leana_Entry_Pulse_verify_kcert_buffer"

    let private tryExport<'entry when 'entry :> Delegate> (library: nativeint) (symbol: string) =
        match NativeLibrary.TryGetExport(library, symbol) with
        | true, address -> Ok(Marshal.GetDelegateForFunctionPointer<'entry> address)
        | false, _ -> Error(EntryPointMissing symbol)

    let private bind (library: nativeint) : Result<NativeKernel, NativeKernelError> =
        let handle = new LibraryHandle(library)

        let entries =
            tryExport<RequiredScratchWordsEntry> library RequiredScratchWordsSymbol
            |> Result.bind (fun required ->
                tryExport<VerifyKcertBufferEntry> library VerifyKcertBufferSymbol
                |> Result.map (fun verify -> required, verify))

        match entries with
        | Ok(required, verify) -> Ok(new NativeKernel(handle, required, verify))
        | Error error ->
            handle.Dispose()
            Error error

    /// Loads the kernel from this exact file: the path must be fully qualified, because the system
    /// loader would search for a bare name. The caller disposes the result.
    let load (path: string) : Result<NativeKernel, NativeKernelError> =
        if not (Path.IsPathFullyQualified path) then
            Error(LibraryPathNotAbsolute path)
        else
            match NativeLibrary.TryLoad path with
            | true, library -> bind library
            | false, _ -> Error(LibraryNotLoaded path)
