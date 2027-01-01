namespace Leana.DiffFuzz

open System
open System.IO
open System.Runtime.InteropServices

/// What every program under test exports.
module EntryPoint =

    [<Literal>]
    let Symbol = "leana_entry"

/// The register pair rax:rdx an entry returns: its status and the region it was given.
[<Struct; StructLayout(LayoutKind.Sequential)>]
type EntryResult = { Status: uint64; Region: nativeint }

/// Why a shared library cannot be run as a program under test.
type NativeEntryError =
    | ProgramPathNotAbsolute of path: string
    | ProgramNotLoaded of path: string
    | EntryExportMissing of symbol: string

[<UnmanagedFunctionPointer(CallingConvention.Cdecl)>]
type internal LeanaEntry = delegate of input: nativeint -> EntryResult

type internal ProgramHandle(library: nativeint) as this =
    inherit SafeHandle(0n, true)

    do this.SetHandle library

    override this.IsInvalid: bool = this.handle = 0n

    override this.ReleaseHandle() : bool =
        NativeLibrary.Free this.handle
        true

/// One program under test, bound to its entry.
///
/// F# cannot use `[<LibraryImport>]`: its source generator emits only C#. This does by hand what the
/// generator would emit: a Cdecl call with a blittable argument and result, and no marshalling.
type NativeEntry internal (library: ProgramHandle, entry: LeanaEntry) =

    /// Calls the entry on the buffer at `input`, which the caller keeps pinned. The library stays
    /// loaded until the call returns, even if another thread disposes it.
    member internal _.Invoke(input: nativeint) : EntryResult =
        let mutable isHeld = false

        try
            library.DangerousAddRef &isHeld
            entry.Invoke input
        finally
            if isHeld then
                library.DangerousRelease()

    interface IDisposable with
        member _.Dispose() = library.Dispose()

module NativeEntry =

    let private bind (library: nativeint) : Result<NativeEntry, NativeEntryError> =
        let handle = new ProgramHandle(library)

        match NativeLibrary.TryGetExport(library, EntryPoint.Symbol) with
        | true, address -> Ok(new NativeEntry(handle, Marshal.GetDelegateForFunctionPointer<LeanaEntry> address))
        | false, _ ->
            handle.Dispose()
            Error(EntryExportMissing EntryPoint.Symbol)

    /// Loads the program from this exact file: the path must be fully qualified, because the system
    /// loader would search for a bare name. The caller disposes the result.
    let load (path: string) : Result<NativeEntry, NativeEntryError> =
        if not (Path.IsPathFullyQualified path) then
            Error(ProgramPathNotAbsolute path)
        else
            match NativeLibrary.TryLoad path with
            | true, library -> bind library
            | false, _ -> Error(ProgramNotLoaded path)
