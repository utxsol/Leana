/// Random certificates that satisfy the wire rules, for round-trip tests.
module Leana.Wire.Tests.CertificateGenerator

open Leana.Corpus
open Leana.Wire

let private word (random: SplitMix64) : uint32 =
    match random.Below 4 with
    | 0 -> 0u
    | 1 -> 0xFFFFFFFFu
    | _ -> uint32 (random.Next())

let private many (random: SplitMix64) (bound: int) (item: unit -> 'a) : 'a[] =
    Array.init (random.Below bound) (fun _ -> item ())

let private body (random: SplitMix64) (hasLrat: bool) (hasSbpf: bool) : NodeBody =
    let a, b = word random, word random
    let aux16 = uint16 (word random)

    match random.Below 13 with
    | 0 -> Universe a
    | 1 -> Var a
    | 2 -> Pi(TermId a, TermId b)
    | 3 -> Lambda(TermId a, TermId b)
    | 4 -> App(TermId a, TermId b)
    | 5 -> Let(TermId a, TermId b)
    | 6 -> BitVecType aux16
    | 7 -> BitVecLiteral(aux16, AuxOffset a)
    | 8 -> BitVecOp(aux16, TermId a, TermId b)
    | 9 -> LinearRegion(aux16, a, b)
    | 10 when hasLrat -> LratDischarge(TermId a, ObligationId b)
    | 11 when hasSbpf -> SbpfAnchor(TermId a, AuxOffset b)
    | _ -> Inductive(aux16, TermId a, AuxOffset b)

let private node (random: SplitMix64) (hasLrat: bool) (hasSbpf: bool) : ArenaNode =
    let body = body random hasLrat hasSbpf

    { Multiplicity =
        if body.IsUniverse then
            Erased
        else
            random.Pick [| Erased; Linear; Unrestricted |]
      Flags =
        random.Pick
            [| NodeFlags.None
               NodeFlags.ProofIrrelevant
               NodeFlags.ImplicitBinder
               NodeFlags.ProofIrrelevant ||| NodeFlags.ImplicitBinder |]
      Body = body }

let private auxRecord (random: SplitMix64) (hasSbpf: bool) (x64: X64Metadata) : AuxRecord =
    let word () = word random

    match random.Below 8 with
    | 0 -> InductiveDescriptor(word (), many random 5 (word >> TermId))
    | 1 ->
        Region
            { BaseVaddr = random.Next()
              ByteLength = word ()
              Permissions = word () }
    | 2 ->
        SbpfLowering
            { EntrypointPc = word ()
              MaxCuClaim = word ()
              StackBytesClaim = word ()
              RegionTableOffset = word () }
    | 3 when x64.IsDeclared ->
        X64Lowering
            { TextOffset = word ()
              TextLength = word ()
              FrameBytes = word ()
              AbiFlags = word () }
    | 4 when hasSbpf ->
        BackEdgeBound
            { BackEdgePc = word ()
              HeaderPc = word ()
              MaxTrips = word ()
              Witness = TermId(word ()) }
    | 5 when hasSbpf -> RodataData(Array.append [| word () |] (many random 6 word))
    | 6 when hasSbpf -> LockstepWitness(Array.append [| word () |] (many random 6 word))
    | _ -> Bv64Literal(random.Next())

let private obligation (random: SplitMix64) : Obligation =
    let maxVarId = 1 + random.Below(int Layout.MaxLratVarId)

    let literal () =
        let id = VarId(uint32 (1 + random.Below maxVarId))
        if random.Below 2 = 0 then Positive id else Negative id

    let clauseId () =
        ClauseId(uint32 (random.Below System.Int32.MaxValue))

    let hint () =
        if random.Below 2 = 0 then
            Rup(clauseId ())
        else
            RatMarker(clauseId ())

    let step () =
        if random.Below 3 = 0 then
            Delete(many random 4 clauseId)
        else
            Add
                { ClauseId = clauseId ()
                  Literals = many random 4 literal
                  Hints = many random 4 hint }

    { MaxVarId = uint32 maxVarId
      InitialClauses = many random 5 (fun () -> many random 4 literal)
      Steps = many random 5 step }

let private sbpfBlock (random: SplitMix64) : SbpfBlock =
    let word () = word random

    { EntrypointPc = word ()
      MaxCuBudget = word ()
      StackFrameBytes = word ()
      RodataByteLength = word ()
      SyscallMask = random.Next()
      Instructions = Array.append [| random.Next() |] (many random 6 random.Next) }

let certificate (random: SplitMix64) : Certificate =
    let hasLrat = random.Below 2 = 0
    let hasSbpf = random.Below 2 = 0
    let x64 = random.Pick [| Absent; Declared |]
    let nodeCount = 1 + random.Below 8

    { MinorVersion = uint16 (random.Next())
      QttMode = if hasSbpf then LinearStrict else random.Pick [| Standard; LinearStrict |]
      X64Metadata = x64
      RootTheorem = TermId(uint32 (random.Below nodeCount))
      Nodes = Array.init nodeCount (fun _ -> node random hasLrat hasSbpf)
      AuxPool = many random 6 (fun () -> auxRecord random hasSbpf x64)
      Obligations =
        if hasLrat then
            Array.init (1 + random.Below 3) (fun _ -> obligation random)
        else
            [||]
      Sbpf = if hasSbpf then ValueSome(sbpfBlock random) else ValueNone }
