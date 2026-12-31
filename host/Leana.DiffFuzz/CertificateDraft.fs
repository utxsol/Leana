namespace Leana.DiffFuzz

open System
open Leana.LLIR
open Leana.Codegen.SBPF
open Leana.Codegen.X64
open Leana.Wire

type DraftError =
    /// A LOOP_BOUND record must name an Arena node that proves the bound, and nothing produces such
    /// proofs before Stage 5 exists.
    | LoopWitnessUnavailable of loops: int
    | EncodingFailed of EncodeError

/// Wraps a compiled program in a `.kcert` that Stages 1 to 4 can check.
///
/// Sections 2 and 4 state facts the compilers really produced. The Arena holds one `BitVec 64` type
/// and makes no claim about the program: no anchor binds a proved term to the code, because no
/// proof exists. Such a certificate can never pass as a full one.
module CertificateDraft =

    [<Literal>]
    let private EntryStatusWidth = 64us

    /// The most words one record can hold.
    [<Literal>]
    let private MaxRecordWords = 65_535

    [<Literal>]
    let private PermissionRead = 1u

    let private arena: ArenaNode array =
        [| { Multiplicity = Erased
             Flags = NodeFlags.None
             Body = BitVecType EntryStatusWidth } |]

    let private rodataRecords (rodata: byte array) : AuxRecord array =
        rodata
        |> Array.chunkBySize sizeof<uint32>
        |> Array.map BitConverter.ToUInt32
        |> Array.chunkBySize MaxRecordWords
        |> Array.map RodataData

    let private regionOf (symbol: RodataSymbol) : AuxRecord =
        AuxRecord.Region
            { BaseVaddr = uint64 symbol.Offset
              ByteLength = uint32 symbol.Bytes.Length
              Permissions = PermissionRead }

    let private x64Records (program: X64Program) : AuxRecord list =
        program.Functions
        |> List.filter (fun info -> info.Visibility = ExportedEntrypoint)
        |> List.map (fun info ->
            X64Lowering
                { TextOffset = uint32 info.TextOffset
                  TextLength = uint32 info.TextLength
                  FrameBytes = info.FrameBytes
                  AbiFlags = info.AbiFlags })

    let private section4 (program: SbpfProgram) : SbpfBlock =
        { EntrypointPc = uint32 program.EntryPc
          // The validator caps every claim far below 2^32.
          MaxCuBudget = uint32 program.WorstCaseCu
          StackFrameBytes = program.StackFrameBytes
          RodataByteLength = uint32 program.Rodata.Length
          SyscallMask = program.SyscallMask
          Instructions = program.Text |> Array.chunkBySize Isa.SlotBytes |> Array.map BitConverter.ToUInt64 }

    let encode (constants: RodataSymbol list) (sbpf: SbpfProgram) (x64: X64Program) : Result<byte array, DraftError> =
        let aux =
            Array.concat
                [ constants |> List.map regionOf |> Array.ofList
                  rodataRecords sbpf.Rodata
                  Array.ofList (x64Records x64) ]

        if not sbpf.Loops.IsEmpty then
            Error(LoopWitnessUnavailable sbpf.Loops.Length)
        else
            { MinorVersion = 0us
              QttMode = LinearStrict
              X64Metadata = Declared
              RootTheorem = TermId 0u
              Nodes = arena
              AuxPool = aux
              Obligations = [||]
              Sbpf = ValueSome(section4 sbpf) }
            |> CertificateCodec.encode
            |> Result.mapError EncodingFailed
