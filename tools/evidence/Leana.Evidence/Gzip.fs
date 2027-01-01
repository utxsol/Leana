/// Reads the one gzip framing this tool writes: a single member without optional fields, its
/// trailer, and nothing else. `GZipStream` ignores bytes after a member and joins further members,
/// so a bundle could carry content that no check ever sees.
module Leana.Evidence.Gzip

open System
open System.Buffers.Binary
open System.IO
open System.IO.Compression
open System.Threading
open System.Threading.Tasks

[<Literal>]
let private HeaderLength = 10

[<Literal>]
let private TrailerLength = 8

/// Magic number, deflate, no flags and a zero modification time.
let private headerStart: byte[] =
    [| 0x1Fuy; 0x8Buy; 0x08uy; 0x00uy; 0x00uy; 0x00uy; 0x00uy; 0x00uy |]

/// The compression hints that deflate writers put in the header, and the code for Unix.
let private levelHints: byte list = [ 0uy; 2uy; 4uy ]

[<Literal>]
let private UnixSystem = 3uy

[<Literal>]
let private CrcPolynomial = 0xEDB88320u

let private crcTable: uint32[] =
    let step (value: uint32) =
        if value &&& 1u = 1u then CrcPolynomial ^^^ (value >>> 1) else value >>> 1

    Array.init 256 (fun index -> Seq.fold (fun value _ -> step value) (uint32 index) (seq { 1 .. 8 }))

let private updateCrc (crc: uint32) (bytes: ReadOnlySpan<byte>) : uint32 =
    let mutable value = crc

    for item in bytes do
        value <- crcTable[int ((value ^^^ uint32 item) &&& 0xFFu)] ^^^ (value >>> 8)

    value

/// The compressed data alone. Its last byte is only served on its own, so a decompressor that
/// finishes before the end leaves something unread.
type private Region(source: Stream, length: int64) =
    inherit Stream()

    let mutable remaining = length

    let allowance (requested: int) : int =
        int (min (int64 requested) (if remaining > 1L then remaining - 1L else remaining))

    member _.Remaining: int64 = remaining

    override _.Read(buffer: byte[], offset: int, count: int) : int =
        let read = source.Read(buffer, offset, allowance count)
        remaining <- remaining - int64 read
        read

    override _.ReadAsync(buffer: Memory<byte>, cancel: CancellationToken) : ValueTask<int> =
        ValueTask<int>(
            task {
                let! read = source.ReadAsync(buffer.Slice(0, allowance buffer.Length), cancel)
                remaining <- remaining - int64 read
                return read
            }
        )

    override _.CanRead = true
    override _.CanSeek = false
    override _.CanWrite = false
    override _.Length = length
    override _.Position
        with get () = length - remaining
        and set _ = raise (NotSupportedException())
    override _.Flush() = ()
    override _.Seek(_: int64, _: SeekOrigin) : int64 = raise (NotSupportedException())
    override _.SetLength(_: int64) = raise (NotSupportedException())
    override _.Write(_: byte[], _: int, _: int) = raise (NotSupportedException())

let private corrupt (reason: string) : Result<'T, BundleFault> = Error(CorruptArchive reason)

let private checkHeader (source: Stream) (cancel: CancellationToken) : Task<bool> =
    task {
        let header = Array.zeroCreate<byte> HeaderLength
        do! source.ReadExactlyAsync(header.AsMemory(), cancel)

        return
            header[.. headerStart.Length - 1] = headerStart
            && List.contains header[headerStart.Length] levelHints
            && header[HeaderLength - 1] = UnixSystem
    }

type private Written = { Length: int64; Crc: uint32 }

/// Copies the decompressed data while it stays within the ceiling.
let private copy
    (maxBytes: int64)
    (inflater: Stream)
    (destination: Stream)
    (cancel: CancellationToken)
    : Task<Result<Written, BundleFault>> =
    task {
        let buffer = Array.zeroCreate<byte> Environment.SystemPageSize
        let mutable written = { Length = 0L; Crc = UInt32.MaxValue }
        let! first = inflater.ReadAsync(buffer.AsMemory(), cancel)
        let mutable count = first

        while count > 0 && written.Length + int64 count <= maxBytes do
            do! destination.WriteAsync(buffer.AsMemory(0, count), cancel)

            written <-
                { Length = written.Length + int64 count
                  Crc = updateCrc written.Crc (ReadOnlySpan(buffer, 0, count)) }

            let! next = inflater.ReadAsync(buffer.AsMemory(), cancel)
            count <- next

        return
            if count > 0 then
                Error(ExpandedTooLarge maxBytes)
            else
                Ok { written with Crc = ~~~written.Crc }
    }

let private checkTrailer
    (source: Stream)
    (written: Written)
    (cancel: CancellationToken)
    : Task<Result<unit, BundleFault>> =
    task {
        let trailer = Array.zeroCreate<byte> TrailerLength
        do! source.ReadExactlyAsync(trailer.AsMemory(), cancel)
        let crc = BinaryPrimitives.ReadUInt32LittleEndian(ReadOnlySpan(trailer, 0, 4))
        let size = BinaryPrimitives.ReadUInt32LittleEndian(ReadOnlySpan(trailer, 4, 4))

        return
            if crc = written.Crc && size = uint32 written.Length then
                Ok()
            else
                corrupt "the gzip trailer does not match the data"
    }

let private expandData
    (maxBytes: int64)
    (source: Stream)
    (destination: Stream)
    (cancel: CancellationToken)
    : Task<Result<unit, BundleFault>> =
    task {
        use region = new Region(source, source.Length - int64 (HeaderLength + TrailerLength))
        use inflater = new DeflateStream(region, CompressionMode.Decompress, true)

        match! copy maxBytes inflater destination cancel with
        | Error fault -> return Error fault
        | Ok _ when region.Remaining > 0L -> return corrupt "bytes follow the compressed data"
        | Ok written -> return! checkTrailer source written cancel
    }

/// Decompresses a whole seekable source; every one of its bytes must belong to the one member.
let expand
    (maxBytes: int64)
    (source: Stream)
    (destination: Stream)
    (cancel: CancellationToken)
    : Task<Result<unit, BundleFault>> =
    task {
        if source.Length < int64 (HeaderLength + TrailerLength) then
            return corrupt "too short for a gzip file"
        else
            match! checkHeader source cancel with
            | false -> return corrupt "not the gzip header this tool writes"
            | true -> return! expandData maxBytes source destination cancel
    }
