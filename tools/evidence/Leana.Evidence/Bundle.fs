/// The archive format: a gzip-compressed ustar file whose bytes depend only on its entries.
module Leana.Evidence.Bundle

open System
open System.Collections.Generic
open System.Formats.Tar
open System.IO
open System.IO.Compression
open System.Threading
open System.Threading.Tasks

/// Ceilings for an archive that may come from an untrusted store.
type Limits =
    { MaxEntries: int
      MaxEntryBytes: int64
      MaxExpandedBytes: int64 }

let standardLimits: Limits =
    { MaxEntries = 20_000
      MaxEntryBytes = 256L * 1024L * 1024L
      MaxExpandedBytes = 2L * 1024L * 1024L * 1024L }

type Content =
    | FromFile of path: string
    | FromBytes of bytes: byte[]

type Entry = { Path: string; Content: Content }

let private openContent (content: Content) : Stream =
    match content with
    | FromFile path -> File.OpenRead path
    | FromBytes bytes -> new MemoryStream(bytes, false)

let digestEntry (cancel: CancellationToken) (entry: Entry) : Task<FileDigest> =
    task {
        use stream = openContent entry.Content
        return! Files.digestStream entry.Path stream cancel
    }

let private entryMode: UnixFileMode =
    UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.GroupRead ||| UnixFileMode.OtherRead

let private writeEntry (writer: TarWriter) (cancel: CancellationToken) (entry: Entry) : Task =
    task {
        use content = openContent entry.Content

        let header =
            UstarTarEntry(
                TarEntryType.RegularFile,
                entry.Path,
                Mode = entryMode,
                ModificationTime = DateTimeOffset.UnixEpoch,
                DataStream = content
            )

        do! writer.WriteEntryAsync(header, cancel)
    }

/// Writes the entries in ordinal path order, whatever order they are given in.
let write (destination: Stream) (entries: Entry list) (cancel: CancellationToken) : Task =
    task {
        use compressed = new GZipStream(destination, CompressionLevel.SmallestSize, true)
        use writer = new TarWriter(compressed, TarEntryFormat.Ustar, true)

        for entry in entries |> List.sortWith (fun left right -> String.CompareOrdinal(left.Path, right.Path)) do
            do! writeEntry writer cancel entry
    }

let private expand
    (limits: Limits)
    (source: Stream)
    (destination: Stream)
    (cancel: CancellationToken)
    : Task<Result<unit, BundleFault>> =
    task {
        use expanded = new GZipStream(source, CompressionMode.Decompress, true)
        let buffer = Array.zeroCreate<byte> Environment.SystemPageSize
        let! first = expanded.ReadAsync(buffer.AsMemory(), cancel)
        let mutable count = first

        while count > 0 && destination.Length + int64 count <= limits.MaxExpandedBytes do
            do! destination.WriteAsync(buffer.AsMemory(0, count), cancel)
            let! next = expanded.ReadAsync(buffer.AsMemory(), cancel)
            count <- next

        destination.Position <- 0L
        return if count > 0 then Error(ExpandedTooLarge limits.MaxExpandedBytes) else Ok()
    }

let private entryFault (limits: Limits) (seen: IReadOnlySet<string>) (entry: TarEntry) =
    if entry.Format <> TarEntryFormat.Ustar then Some(CorruptArchive $"entry '{entry.Name}' is not ustar")
    elif not (Files.isSafeRelativePath entry.Name) then Some(UnsafePath entry.Name)
    elif entry.EntryType <> TarEntryType.RegularFile then Some(NotRegularFile entry.Name)
    elif seen.Contains entry.Name then Some(DuplicateEntry entry.Name)
    elif entry.Length > limits.MaxEntryBytes then Some(OversizedEntry(entry.Name, limits.MaxEntryBytes))
    elif seen.Count >= limits.MaxEntries then Some(TooManyEntries limits.MaxEntries)
    else None

let private visitEntry (visitor: string -> Stream -> Task<'T>) (entry: TarEntry) : Task<'T> =
    task {
        match entry.DataStream |> Option.ofObj with
        | Some data -> return! visitor entry.Name data
        | None ->
            use empty = new MemoryStream()
            return! visitor entry.Name empty
    }

let private visitEntries
    (limits: Limits)
    (archive: Stream)
    (visitor: string -> Stream -> Task<'T>)
    (cancel: CancellationToken)
    : Task<Result<'T list, BundleFault>> =
    task {
        use reader = new TarReader(archive, true)
        let seen = HashSet<string>(StringComparer.Ordinal)
        let results = ResizeArray<'T>()
        let! first = reader.GetNextEntryAsync(false, cancel)
        let mutable current = Option.ofObj first
        let mutable fault = None

        while current.IsSome && fault.IsNone do
            match current |> Option.bind (entryFault limits seen), current with
            | None, Some entry ->
                let! result = visitEntry visitor entry
                results.Add result
                seen.Add entry.Name |> ignore
                let! next = reader.GetNextEntryAsync(false, cancel)
                current <- Option.ofObj next
            | found, _ -> fault <- found

        return
            match fault with
            | Some reason -> Error reason
            | None -> Ok(List.ofSeq results)
    }

let private visitStream
    (limits: Limits)
    (source: Stream)
    (visitor: string -> Stream -> Task<'T>)
    (cancel: CancellationToken)
    : Task<Result<'T list, BundleFault>> =
    Files.withTemporaryDirectory (fun directory ->
        task {
            use expanded = File.Create(Path.Combine(directory, "expanded.tar"))

            match! expand limits source expanded cancel with
            | Error fault -> return Error fault
            | Ok() -> return! visitEntries limits expanded visitor cancel
        })

/// Gives each entry's path and content to the visitor, in archive order, without extracting any.
/// Any archive this tool would not write is a fault.
let visit
    (limits: Limits)
    (source: Stream)
    (visitor: string -> Stream -> Task<'T>)
    (cancel: CancellationToken)
    : Task<Result<'T list, BundleFault>> =
    task {
        try
            return! visitStream limits source visitor cancel
        with
        | :? InvalidDataException
        | :? EndOfStreamException
        | :? FormatException
        | :? ArgumentException as error -> return Error(CorruptArchive error.Message)
    }

let inspect (limits: Limits) (source: Stream) (cancel: CancellationToken) : Task<Result<FileDigest list, BundleFault>> =
    visit limits source (fun path content -> Files.digestStream path content cancel) cancel
