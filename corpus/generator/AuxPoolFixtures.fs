namespace Leana.Corpus

open Leana.Wire

/// Stage 2 faults (0x0206) and the Arena-to-aux faults of Stage 3 (0x0207, 0x0208).
module AuxPoolFixtures =

    let private header (kind: uint16) (length: uint32) : uint32 = uint32 kind ||| (length <<< 16)

    let private append (baseline: Draft) (words: uint32 list) : Recipe =
        SingleFault(baseline, Edit.appendAux words)

    let private record (kind: uint16) (length: int) : uint32 list =
        header kind (uint32 length) :: List.replicate length 0u

    let private unknownKinds: (string * Recipe) list =
        [ "0206-kind-0", append Baselines.minimal (record 0us 0)
          "0206-kind-9", append Baselines.bareProgram (record 9us 4)
          "0206-kind-ffff", append Baselines.minimal (record 0xFFFFus 1) ]

    let private wrongLengths: (string * Recipe) list =
        [ "0206-literal-one-word", append Baselines.minimal (record AuxKind.Bv64Literal 1)
          "0206-literal-three-words", append Baselines.minimal (record AuxKind.Bv64Literal 3)
          "0206-descriptor-empty", append Baselines.minimal (record AuxKind.InductiveDescriptor 0)
          "0206-descriptor-without-arm-count", append Baselines.minimal (record AuxKind.InductiveDescriptor 1)
          "0206-descriptor-too-few-arms",
          append Baselines.minimal [ header AuxKind.InductiveDescriptor 3u; 0u; 2u; 0u ]
          "0206-descriptor-too-many-arms",
          append Baselines.minimal [ header AuxKind.InductiveDescriptor 3u; 0u; 0u; 0u ]
          "0206-descriptor-arm-count-wraps",
          append Baselines.minimal [ header AuxKind.InductiveDescriptor 2u; 0u; 0xFFFFFFFFu ]
          "0206-region-three-words", append Baselines.bareProgram (record AuxKind.SbpfRegion 3)
          "0206-lower-map-five-words", append Baselines.bareProgram (record AuxKind.SbpfLowerMap 5)
          "0206-x64-map-three-words", append Baselines.x64 (record AuxKind.X64LowerMap 3)
          "0206-loop-bound-three-words", append Baselines.bareProgram (record AuxKind.LoopBound 3)
          "0206-loop-bound-five-words", append Baselines.bareProgram (record AuxKind.LoopBound 5)
          "0206-rodata-empty", append Baselines.bareProgram (record AuxKind.RodataData 0)
          "0206-lockstep-witness-empty", append Baselines.bareProgram (record AuxKind.LockstepWitness 0) ]

    let private missingFlags: (string * Recipe) list =
        [ "0206-x64-map-without-flag", append Baselines.minimal (record AuxKind.X64LowerMap 4)
          "0206-loop-bound-without-flag", append Baselines.minimal (record AuxKind.LoopBound 4)
          "0206-rodata-without-flag", append Baselines.minimal (record AuxKind.RodataData 1)
          "0206-lockstep-witness-without-flag", append Baselines.minimal (record AuxKind.LockstepWitness 1) ]

    let private packing: (string * Recipe) list =
        [ "0206-payload-overruns-pool", append Baselines.minimal [ header AuxKind.Bv64Literal 2u; 0u ]
          "0206-largest-length-overruns-pool", append Baselines.bareProgram [ header AuxKind.RodataData 0xFFFFu; 0u ]
          "0206-one-leftover-word", append Baselines.spareLiteral [ header AuxKind.Bv64Literal 2u ] ]

    let private onTerms (node: int) (word: int) (value: uint32) : Recipe =
        SingleFault(Baselines.terms, Edit.nodeWord node word (fun _ -> value))

    let private auxLength (draft: Draft) : uint32 = uint32 draft.Sections.AuxPool.Length

    /// A descriptor whose payload looks exactly like a BV64_LIT record holding 1.
    let private decoy: Edit =
        Structure(fun draft ->
            let words =
                [| header AuxKind.InductiveDescriptor 3u
                   header AuxKind.Bv64Literal 2u
                   1u
                   0u |]

            { draft with
                Sections =
                    { draft.Sections with
                        AuxPool = Array.append draft.Sections.AuxPool words
                        Arena = Array.updateAt 1 (auxLength draft + 1u) draft.Sections.Arena } })

    let private emptyPool: Edit =
        Edit.sections (fun sections -> { sections with AuxPool = [||] })

    let private badOffsets: (string * Recipe) list =
        let literal = Baselines.Term.literal

        [ "0207-literal-mid-record", onTerms literal 1 (Baselines.TermAux.literal + 1u)
          "0207-literal-at-region",
          SingleFault(Baselines.programWithLiteral, Edit.nodeWord 2 1 (fun _ -> uint32 Baselines.ProgramAux.region))
          "0207-literal-at-descriptor", onTerms literal 1 Baselines.TermAux.descriptor
          "0207-literal-at-pool-end", onTerms literal 1 (auxLength Baselines.terms)
          "0207-literal-ffffffff", onTerms literal 1 0xFFFFFFFFu
          "0207-literal-with-empty-pool", SingleFault(Baselines.literal 8us 1UL, emptyPool)
          "0207-literal-at-decoy-inside-record", SingleFault(Baselines.literal 8us 1UL, decoy)
          "0207-descriptor-mid-record", onTerms Baselines.Term.inductive 2 (Baselines.TermAux.descriptor + 1u)
          "0207-descriptor-at-literal", onTerms Baselines.Term.inductive 2 Baselines.TermAux.literal
          "0207-anchor-at-region",
          SingleFault(Baselines.program, Edit.nodeWord 1 2 (fun _ -> uint32 Baselines.ProgramAux.region)) ]

    /// Replaces the 64-bit value of the only aux record.
    let private value (width: uint16) (original: uint64) (faulty: uint64) : Recipe =
        let edit =
            Edit.sections (fun sections ->
                { sections with
                    AuxPool = [| sections.AuxPool[0]; uint32 faulty; uint32 (faulty >>> 32) |] })

        SingleFault(Baselines.literal width original, edit)

    let private noncanonical: (string * Recipe) list =
        [ "0208-width-8-bit-8", value 8us 0UL 0x100UL
          "0208-width-32-high-word", value 32us 0UL 0x1_00000000UL
          "0208-width-1-value-2", value 1us 0UL 2UL
          "0208-width-33-bit-33", value 33us 0UL 0x2_00000000UL
          "0208-width-63-bit-63", value 63us 0UL 0x80000000_00000000UL ]

    let all: (string * Recipe) list =
        unknownKinds @ wrongLengths @ missingFlags @ packing @ badOffsets @ noncanonical
