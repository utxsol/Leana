/// Emitted and damaged .so files in Agave's loader and in leana-verify
/// (docs/LSEC-QA.md sections 2 and 4).
module Leana.DiffFuzz.Tests.ElfTests

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Xunit

[<Literal>]
let private BindingFailed = 7

let private entryOffset, flagsOffset, countOffset = 0x18, 0x30, 0x38
let private headerBytes, programHeaderBytes = 64, 56

/// Offsets inside a program header.
let private flagsField, offsetField, sizeField, memoryField = 0x04, 0x08, 0x20, 0x28

let private loadDynamic = 2u

let private patch (offset: int) (bytes: byte array) (file: byte array) : byte array =
    let changed = Array.copy file
    Array.blit bytes 0 changed offset bytes.Length
    changed

let private readWord (file: byte array) (offset: int) : uint64 = System.BitConverter.ToUInt64(file, offset)
let private segmentCount (file: byte array) : int = int file[countOffset]
let private header (index: int) : int = headerBytes + index * programHeaderBytes

/// A PT_DYNAMIC program header that covers the start of the text.
let private dynamicHeader (file: byte array) : byte array =
    let text = header (segmentCount file - 1)
    patch 0 (LittleEndian.bytes32 loadDynamic) file[text .. text + programHeaderBytes - 1]

/// Adds a program header after the others without moving what the others point at.
let private appendDynamic (file: byte array) : byte array =
    let tableEnd = header (segmentCount file)
    let count = LittleEndian.bytes16 (uint16 (segmentCount file + 1))
    Array.concat [ file[.. tableEnd - 1]; dynamicHeader file; file[tableEnd..] ] |> patch countOffset count

/// The same, with every offset adjusted, so that only the extra header is wrong.
let private appendDynamicConsistently (file: byte array) : byte array =
    [ 0 .. segmentCount file ]
    |> List.fold
        (fun changed index ->
            let field = header index + offsetField
            patch field (LittleEndian.bytes64 (readWord changed field + uint64 programHeaderBytes)) changed)
        (appendDynamic file)

/// Damage that both Agave and leana-verify must refuse.
let private rejectedByBoth: (string * (byte array -> byte array)) list =
    [ "e_flags 0", patch flagsOffset [| 0uy |]
      "e_flags 2", patch flagsOffset [| 2uy |]
      "e_flags 4", patch flagsOffset [| 4uy |]
      "e_flags with a high bit", patch (flagsOffset + 3) [| 0x80uy |]
      "e_entry misaligned by 1", (fun file -> patch entryOffset (LittleEndian.bytes64 (readWord file entryOffset + 1UL)) file)
      "e_entry misaligned by 4", (fun file -> patch entryOffset (LittleEndian.bytes64 (readWord file entryOffset + 4UL)) file)
      "e_entry past the text", patch entryOffset (LittleEndian.bytes64 0x1_0010_0000UL)
      "e_entry in .rodata", patch entryOffset (LittleEndian.bytes64 8UL)
      "PT_DYNAMIC in place of the first segment", patch (header 0) (LittleEndian.bytes32 loadDynamic)
      "PT_DYNAMIC in place of the text", (fun file -> patch (header (segmentCount file - 1)) (LittleEndian.bytes32 loadDynamic) file)
      "PT_DYNAMIC as an extra header", appendDynamic
      "writable text", (fun file -> patch (header (segmentCount file - 1) + flagsField) [| 3uy |] file)
      "e_machine x86-64", patch 0x12 [| 62uy |]
      "cut inside the text", (fun file -> file[.. file.Length - 9])
      "cut inside the headers", (fun file -> file[..99]) ]

/// Damage that leaves a loadable program, but not the one in the certificate.
let private rejectedByVerifier: (string * (byte array -> byte array)) list =
    [ "e_entry one instruction later",
      (fun file -> patch entryOffset (LittleEndian.bytes64 (readWord file entryOffset + 8UL)) file)
      "last byte of the text", (fun file -> patch (file.Length - 1) [| file[file.Length - 1] ^^^ 1uy |] file)
      "first byte of the text",
      (fun file ->
          let start = int (readWord file (header (segmentCount file - 1) + offsetField))
          patch start [| file[start] ^^^ 1uy |] file)
      "one byte appended", (fun file -> Array.append file [| 0uy |])
      "PT_DYNAMIC as an extra header with adjusted offsets", appendDynamicConsistently ]

/// Damage to `.rodata`, which starts right after the headers of a two-segment file.
let private rejectedRodata: (string * (byte array -> byte array)) list =
    let start = header 2

    [ "null guard not zero", patch (start + 7) [| 1uy |]
      "constant changed", (fun file -> patch (start + 8) [| file[start + 8] ^^^ 0x80uy |] file)
      ".rodata of 8 bytes",
      (fun file ->
          let size = LittleEndian.bytes64 8UL
          Array.append file[.. start + 7] file[start + 16 ..]
          |> patch (header 0 + sizeField) size
          |> patch (header 0 + memoryField) size
          |> patch (header 1 + offsetField) (LittleEndian.bytes64 (uint64 start + 8UL))) ]

type private Pair =
    { Directory: string
      Certificate: string
      File: byte array }

let private withPair (source: Module) (body: Pair -> Task<unit>) : Task<unit> =
    withDirectory (fun directory ->
        task {
            let! built = build directory source
            let certificate = Path.Combine(directory, "program.kcert")
            let bytes = CertificateDraft.encode built |> orFail
            do! File.WriteAllBytesAsync(certificate, bytes)

            do!
                body
                    { Directory = directory
                      Certificate = certificate
                      File = built.Sbpf.Elf }
        })

/// The verifiers' exit codes, and Agave's session with no input.
let private judge (pair: Pair) (file: byte array) : Task<int list * SvmSession> =
    task {
        let path = Path.Combine(pair.Directory, "candidate.so")
        do! File.WriteAllBytesAsync(path, file)
        let! session = Runners.runSvm (config ()) path [] CancellationToken.None

        let verify tool =
            BoundedProcess.run (config ()).Limits tool [ pair.Certificate; path ] "" CancellationToken.None

        let! replies = verifiers () |> List.map verify |> Task.WhenAll
        return replies |> Array.map (fun reply -> (orFail reply).ExitCode) |> List.ofArray, orFail session
    }

let private isRejected (session: SvmSession) : bool =
    match session with
    | ProgramRejected _ -> true
    | ProgramRan _ -> false

let private oneSegment = FlowTests.returningStatus
let private twoSegments = RodataProgram.source

[<Fact>]
let ``one- and two-segment files load and bind`` () : Task =
    task {
        for source, segments in [ oneSegment, 1; twoSegments, 2 ] do
            do!
                withPair source (fun pair ->
                    task {
                        Assert.Equal(segments, segmentCount pair.File)
                        let! verdicts, session = judge pair pair.File
                        Assert.Equal<int list>([ 0; 0 ], verdicts)
                        Assert.Equal(ProgramRan [], session)
                    })
    }

[<Fact>]
let ``damaged headers are refused by Agave and by leana-verify`` () : Task =
    task {
        for source in [ oneSegment; twoSegments ] do
            do!
                withPair source (fun pair ->
                    task {
                        for name, damage in rejectedByBoth do
                            let! verdicts, session = judge pair (damage pair.File)
                            Assert.True((verdicts = [ BindingFailed; BindingFailed ]), $"{source.Name}, {name}: {verdicts}")
                            Assert.True(isRejected session, $"{source.Name}, {name}: Agave loaded it")
                    })
    }

[<Fact>]
let ``a program other than the certified bytes is refused by leana-verify`` () : Task =
    task {
        let cases = [ oneSegment, rejectedByVerifier; twoSegments, rejectedByVerifier @ rejectedRodata ]

        for source, damages in cases do
            do!
                withPair source (fun pair ->
                    task {
                        for name, damage in damages do
                            let! verdicts, _ = judge pair (damage pair.File)
                            Assert.True((verdicts = [ BindingFailed; BindingFailed ]), $"{source.Name}, {name}: {verdicts}")
                    })
    }

[<Fact>]
let ``Agave ignores program headers after the text, which only leana-verify refuses`` () : Task =
    task {
        do!
            withPair twoSegments (fun pair ->
                task {
                    let! verdicts, session = judge pair (appendDynamicConsistently pair.File)
                    Assert.Equal<int list>([ BindingFailed; BindingFailed ], verdicts)
                    Assert.Equal(ProgramRan [], session)
                })
    }
