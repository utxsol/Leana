namespace Leana.KernelBridge

open System
open Leana.Wire

/// Takes the one private copy of the caller's data. Each array is read exactly once, so a caller
/// that keeps writing cannot make a check and the kernel see different values.
module internal Snapshot =

    /// No kernel needs more bytes than this. A longer file is a Stage 1 rejection, and with the same
    /// code as its prefix: the checks before the exact-size check read only the header, and after the
    /// ceiling checks no header declares more than `MaxCertificateBytes`. leana-verify reads files up
    /// to the same limit.
    [<Literal>]
    let private MaxImageBytes = Layout.MaxCertificateBytes + Layout.WordBytes

    let private copyFile (bytes: byte[]) : byte[] =
        ReadOnlySpan(bytes, 0, min bytes.Length MaxImageBytes).ToArray()

    let private concatenate (slices: uint32[] list) : byte[] =
        let total =
            slices |> List.sumBy (fun words -> int64 words.Length * int64 Layout.WordBytes)

        let image = Array.zeroCreate (int (min total (int64 MaxImageBytes)))

        let copy (offset: int) (words: uint32[]) : int =
            Words.copyTo words (image.AsSpan offset)
            int (min (int64 image.Length) (int64 offset + int64 words.Length * int64 Layout.WordBytes))

        slices |> List.fold copy 0 |> ignore
        image

    let private present (section: WireSection) (slice: uint32[] | null) : Result<uint32[], SliceFault> =
        match Option.ofObj slice with
        | Some words -> Ok words
        | None -> Error(MissingSlice section)

    let private checkLength
        (header: uint32[])
        (section: WireSection, countIndex: int, wordsPerItem: int, slice: uint32[] | null)
        : Result<uint32[], SliceFault> =
        present section slice
        |> Result.bind (fun words ->
            let declared = uint64 header[countIndex] * uint64 wordsPerItem

            if declared = uint64 words.Length then
                Ok words
            else
                Error(LengthDisagreesWithHeader(section, declared, words.Length)))

    let private copyHeader (slices: CertificateSlices) : Result<uint32[], SliceFault> =
        present HeaderSection slices.HeaderWords
        |> Result.bind (fun words ->
            if words.Length = Layout.HeaderWords then
                Ok(Array.copy words)
            else
                Error(WrongHeaderLength words.Length))

    let private copySlices (slices: CertificateSlices) : Result<byte[], SliceFault> =
        copyHeader slices
        |> Result.bind (fun header ->
            let checks =
                [ ArenaSection, HeaderIndex.NodeCount, Layout.NodeWords, slices.ArenaWords
                  AuxPoolSection, HeaderIndex.AuxPoolWords, 1, slices.AuxPoolWords
                  LratSection, HeaderIndex.LratWordCount, 1, slices.LratWords
                  SbpfSection, HeaderIndex.SbpfWordCount, 1, slices.SbpfWords ]

            let append collected check =
                collected
                |> Result.bind (fun words -> checkLength header check |> Result.map (fun next -> next :: words))

            checks |> List.fold append (Ok [ header ]) |> Result.map (List.rev >> concatenate))

    /// The bytes the kernel will see, or the reason the caller's arrays cannot be framed.
    let take (input: CallerInput) : Result<byte[], SliceFault> =
        match input with
        | Slices slices -> copySlices slices
        | FileBytes file ->
            match Option.ofObj file with
            | Some bytes -> Ok(copyFile bytes)
            | None -> Error MissingFile
