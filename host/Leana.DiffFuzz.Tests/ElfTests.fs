/// Emitted and damaged .so files in Agave's two loading paths and in leana-verify
/// (docs/LSEC-QA.md sections 2 and 4). Each damaged file differs from an accepted one by exactly
/// the defect its case names, and each side must give its own reason for refusing it.
module Leana.DiffFuzz.Tests.ElfTests

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Xunit

[<Literal>]
let private BindingFailed = 7

let private entryOffset, flagsOffset, countOffset, machineOffset = 0x18, 0x30, 0x38, 0x12
let private headerBytes, programHeaderBytes, instructionBytes = 64, 56, 8

/// Offsets inside a program header.
let private flagsField, offsetField, sizeField, memoryField = 0x04, 0x08, 0x20, 0x28

let private segmentLoad, segmentDynamic = 1u, 2u
let private writableAndExecutable = 3uy
let private machineX64 = 62uy
let private textAddress = 0x1_0000_0000UL

// ---- Damage ----

let private patch (offset: int) (bytes: byte array) (file: byte array) : byte array =
    let changed = Array.copy file
    Array.blit bytes 0 changed offset bytes.Length
    changed

let private flip (offset: int) (file: byte array) : byte array = patch offset [| file[offset] ^^^ 1uy |] file

let private readWord (file: byte array) (offset: int) : uint64 = BitConverter.ToUInt64(file, offset)
let private segmentCount (file: byte array) : int = int file[countOffset]
let private header (index: int) : int = headerBytes + index * programHeaderBytes
let private textHeader (file: byte array) : int = header (segmentCount file - 1)
let private textStart (file: byte array) : int = int (readWord file (textHeader file + offsetField))

let private addToWord (offset: int) (amount: uint64) (file: byte array) : byte array =
    patch offset (LittleEndian.bytes64 (readWord file offset + amount)) file

let private entryAt (address: uint64) : byte array -> byte array =
    patch entryOffset (LittleEndian.bytes64 address)

let private entryLater (bytes: int) : byte array -> byte array = addToWord entryOffset (uint64 bytes)

/// Inserts a copy of the text's program header, of type `kind`, as number `index`, and moves every
/// segment's offset past it, so that the file stays consistent around the extra header.
let private withTextHeaderCopy (kind: uint32) (index: int) (file: byte array) : byte array =
    let text = textHeader file
    let copy = patch 0 (LittleEndian.bytes32 kind) file[text .. text + programHeaderBytes - 1]
    let count = segmentCount file + 1
    let inserted = Array.concat [ file[.. header index - 1]; copy; file[header index ..] ]

    [ 0 .. count - 1 ]
    |> List.fold
        (fun changed at -> addToWord (header at + offsetField) (uint64 programHeaderBytes) changed)
        (patch countOffset (LittleEndian.bytes16 (uint16 count)) inserted)

let private appendedDynamic (file: byte array) : byte array =
    withTextHeaderCopy segmentDynamic (segmentCount file) file

/// Directly before the text's own header, where a second PT_LOAD is harmless to Agave.
let private beforeText (kind: uint32) (file: byte array) : byte array =
    withTextHeaderCopy kind (segmentCount file - 1) file

// ---- Cases ----

/// What one of Agave's loading paths does with a file.
type private Agave =
    | Loads
    /// Refused, with a reason that contains this text.
    | Refuses of reason: string

[<NoEquality; NoComparison>]
type private Mutation =
    { Name: string
      Damage: byte array -> byte array
      /// Changes the certificate along with the file, where only then is the damage a single defect.
      Certify: DualBuild -> DualBuild
      /// leana-verify's reason.
      Verifier: string
      /// `add_program`, which loads without the deploy-time checks.
      Added: Agave
      /// Loader v3 deployment, which applies them.
      Deployed: Agave }

let private refusedByBoth name damage verifier agave : Mutation =
    { Name = name
      Damage = damage
      Certify = id
      Verifier = verifier
      Added = Refuses agave
      Deployed = Refuses agave }

/// Damage that leaves a loadable program, but not the one in the certificate.
let private refusedByVerifier name damage verifier : Mutation =
    { Name = name
      Damage = damage
      Certify = id
      Verifier = verifier
      Added = Loads
      Deployed = Loads }

let private NotSbpfV3 = "e_flags is not sBPF v3"
let private EntryMismatch = "e_entry does not match entrypoint_pc"
let private NotLoad = "a program header is not PT_LOAD"
let private ExtraHeader = "e_phnum does not match the certificate's segments"
let private WrongLength = "the file's length does not match the certificate's segments"
let private TooShort = "the file is too short for its headers"
let private TextDiffers = ".text differs from Section 4"

/// What the pinned solana-sbpf says.
let private BadHeader = "Failed to parse ELF file: invalid file header"
let private BadProgramHeader = "Invalid ELF program header"
let private VersionNotEnabled = "Detected sbpf_version required by the executable which are not enabled"

/// Deployment also disables the older versions, so it names the version where `add_program` goes on to
/// parse the file as one of them and fails on its header.
let private olderVersion (name: string) (flags: byte) : Mutation =
    { refusedByBoth name (patch flagsOffset [| flags |]) NotSbpfV3 BadHeader with
        Deployed = Refuses VersionNotEnabled }

let private headerMutations: Mutation list =
    [ olderVersion "e_flags 0" 0uy
      olderVersion "e_flags 2" 2uy
      refusedByBoth "e_flags 4" (patch flagsOffset [| 4uy |]) NotSbpfV3 VersionNotEnabled
      refusedByBoth "e_flags with a high bit" (patch (flagsOffset + 3) [| 0x80uy |]) NotSbpfV3 VersionNotEnabled
      refusedByBoth "e_machine x86-64" (patch machineOffset [| machineX64 |]) "e_machine is not EM_BPF" BadHeader
      refusedByBoth "e_entry misaligned by 1" (entryLater 1) EntryMismatch BadHeader
      refusedByBoth "e_entry misaligned by 4" (entryLater 4) EntryMismatch BadHeader
      refusedByBoth "e_entry past the text" (entryAt (textAddress + 0x10_0000UL)) EntryMismatch BadHeader
      refusedByBoth "e_entry in .rodata" (entryAt (uint64 instructionBytes)) EntryMismatch BadHeader ]

let private segmentMutations: Mutation list =
    [ refusedByBoth
          "PT_DYNAMIC in place of the first segment"
          (patch (header 0) (LittleEndian.bytes32 segmentDynamic))
          NotLoad
          BadProgramHeader
      refusedByBoth
          "PT_DYNAMIC in place of the text"
          (fun file -> patch (textHeader file) (LittleEndian.bytes32 segmentDynamic) file)
          NotLoad
          BadProgramHeader
      refusedByBoth
          "writable text"
          (fun file -> patch (textHeader file + flagsField) [| writableAndExecutable |] file)
          "a segment has the wrong permissions or order"
          BadProgramHeader
      refusedByBoth
          "cut inside the text"
          (fun file -> file[.. file.Length - instructionBytes - 1])
          WrongLength
          BadProgramHeader
      refusedByBoth "cut inside the headers" (fun file -> file[.. header 1 - 21]) TooShort BadHeader ]

/// The second is the control for the first: what Agave refuses is the type of the extra header, not
/// its place.
let private headersBeforeText: Mutation list =
    [ refusedByBoth "PT_DYNAMIC inserted before the text" (beforeText segmentDynamic) ExtraHeader BadProgramHeader
      refusedByVerifier "PT_LOAD copy inserted before the text" (beforeText segmentLoad) ExtraHeader ]

let private unacceptedPrograms: Mutation list =
    [ refusedByVerifier "PT_DYNAMIC appended after the segments" appendedDynamic ExtraHeader
      refusedByVerifier "e_entry one instruction later" (entryLater instructionBytes) EntryMismatch
      refusedByVerifier "a byte of the first instruction" (fun file -> flip (textStart file + 4) file) TextDiffers
      refusedByVerifier "last byte of the text" (fun file -> flip (file.Length - 1) file) TextDiffers
      refusedByVerifier "one byte appended" (fun file -> Array.append file [| 0uy |]) WrongLength ]

/// `.rodata` starts right after the headers of a two-segment file.
let private rodataStart = header 2

let private withRodata (change: byte array -> byte array) (built: DualBuild) : DualBuild =
    { built with
        Sbpf =
            { built.Sbpf with
                Rodata = change built.Sbpf.Rodata } }

/// Eight bytes of `.rodata`, with every size and offset to match.
let private shortened (file: byte array) : byte array =
    let size = LittleEndian.bytes64 (uint64 instructionBytes)

    Array.append file[.. rodataStart + 7] file[rodataStart + 16 ..]
    |> patch (header 0 + sizeField) size
    |> patch (header 0 + memoryField) size
    |> patch (header 1 + offsetField) (LittleEndian.bytes64 (uint64 (rodataStart + instructionBytes)))

let private rodataMutations: Mutation list =
    let guardByte = 7

    [ { refusedByVerifier "null guard not zero" (flip (rodataStart + guardByte)) "the .rodata null guard is not zero" with
          Certify = withRodata (flip guardByte) }
      refusedByVerifier
          "constant changed"
          (flip (rodataStart + instructionBytes))
          ".rodata differs from the RODATA_DATA records"
      { refusedByVerifier ".rodata of 8 bytes" shortened ".rodata is shorter than 16 bytes or not a multiple of 8" with
          Certify =
            withRodata (Array.truncate instructionBytes)
            >> fun built -> { built with Constants = [] } } ]

// ---- Judging ----

type private Pair =
    { Directory: string
      Build: DualBuild }

let private withPair (source: Module) (body: Pair -> Task<unit>) : Task<unit> =
    withDirectory (fun directory ->
        task {
            let! built = build directory source
            do! body { Directory = directory; Build = built }
        })

let private reasonOf (reply: ProcessReply) : string =
    match reply.ExitCode, reply.Errors.TrimEnd().Split(": ") with
    | BindingFailed, parts -> Array.last parts
    | code, _ -> $"exit {code}: {reply.Errors}"

/// Each verifier's answer about a file, under a certificate for the given build.
let private verify (pair: Pair) (certified: DualBuild) (path: string) : Task<string list> =
    task {
        let certificate = Path.Combine(pair.Directory, "program.kcert")
        do! File.WriteAllBytesAsync(certificate, CertificateDraft.encode certified |> orFail)

        let ask tool =
            BoundedProcess.run (config ()).Limits tool [ certificate; path ] "" CancellationToken.None

        let! replies = verifiers () |> List.map ask |> Task.WhenAll
        return replies |> Array.map (orFail >> reasonOf) |> List.ofArray
    }

let private added (path: string) : Task<Result<string, unit>> =
    task {
        let! session = Runners.runSvm (config ()) path [] CancellationToken.None

        match orFail session with
        | ProgramRejected reason -> return Ok reason
        | ProgramRan _ -> return Error()
    }

let private deployed (path: string) : Task<Result<string, unit>> =
    task {
        let! deployment = Runners.deploySvm (config ()) path CancellationToken.None

        match orFail deployment with
        | DeploymentRefused logs -> return Ok logs
        | Deployed -> return Error()
    }

let private meets (expected: Agave) (actual: Result<string, unit>) : bool =
    match expected, actual with
    | Loads, Error() -> true
    | Refuses reason, Ok text -> text.Contains(reason, StringComparison.Ordinal)
    | (Loads | Refuses _), _ -> false

/// What differs from the case's expectation, one line each.
let private surprises (pair: Pair) (mutation: Mutation) : Task<string list> =
    task {
        let path = Path.Combine(pair.Directory, "candidate.so")
        do! File.WriteAllBytesAsync(path, mutation.Damage pair.Build.Sbpf.Elf)
        let! reasons = verify pair (mutation.Certify pair.Build) path
        let! add = added path
        let! deploy = deployed path

        return
            [ if reasons <> List.replicate reasons.Length mutation.Verifier then
                  $"{mutation.Name}: leana-verify said {reasons}"
              if not (meets mutation.Added add) then
                  sprintf "%s: add_program gave %A" mutation.Name add
              if not (meets mutation.Deployed deploy) then
                  sprintf "%s: deployment gave %A" mutation.Name deploy ]
    }

let private check (source: Module) (mutations: Mutation list) : Task<unit> =
    withPair source (fun pair ->
        task {
            let found = ResizeArray<string>()

            for mutation in mutations do
                let! lines = surprises pair mutation
                found.AddRange lines

            Assert.True((found.Count = 0), $"{source.Name}:\n" + String.concat "\n" found)
        })

let private oneSegment = FlowTests.returningStatus
let private twoSegments = RodataProgram.source

[<Fact>]
let ``one- and two-segment files load, deploy and bind`` () : Task =
    task {
        for source, segments in [ oneSegment, 1; twoSegments, 2 ] do
            do!
                withPair source (fun pair ->
                    task {
                        let path = Path.Combine(pair.Directory, "candidate.so")
                        do! File.WriteAllBytesAsync(path, pair.Build.Sbpf.Elf)
                        Assert.Equal(segments, segmentCount pair.Build.Sbpf.Elf)
                        let! verdicts = verify pair pair.Build path
                        Assert.All(verdicts, fun verdict -> Assert.StartsWith("exit 0:", verdict))
                        let! session = Runners.runSvm (config ()) path [] CancellationToken.None
                        Assert.Equal(Ok(ProgramRan []), session)
                        let! deployment = Runners.deploySvm (config ()) path CancellationToken.None
                        Assert.Equal(Ok Deployed, deployment)
                    })
    }

[<Fact>]
let ``damaged files are refused, each for its own reason`` () : Task =
    task {
        for source in [ oneSegment; twoSegments ] do
            do! check source (headerMutations @ segmentMutations @ headersBeforeText)
    }

[<Fact>]
let ``a program other than the certified one is refused by leana-verify`` () : Task =
    task {
        do! check oneSegment unacceptedPrograms
        do! check twoSegments (unacceptedPrograms @ rodataMutations)
    }
