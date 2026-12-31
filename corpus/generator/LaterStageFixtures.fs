namespace Leana.Corpus

open Leana.Wire

/// Faults that belong to Stage 5 or 6. A kernel that runs Stages 1 to 4 must return 0x0000 for each,
/// and must not reject them early. Their expected codes change when Stages 5 and 6 arrive.
module LaterStageFixtures =

    let private onProgram (fault: Edit) : Recipe = SingleFault(Baselines.program, fault)

    let private onBareProgram (change: uint32[] -> uint32[]) : Recipe =
        SingleFault(Baselines.bareProgram, Edit.sbpf change)

    let private loopBounds: (string * Recipe) list =
        [ "later-loop-bound-zero-trips", onProgram (Edit.auxWord Baselines.ProgramAux.maxTrips 0u)
          "later-loop-bound-witness-out-of-range", onProgram (Edit.auxWord Baselines.ProgramAux.witness 2u) ]

    let private sandbox: (string * Recipe) list =
        [ "later-sbpf-version-2", onBareProgram (Array.updateAt 0 2u)
          "later-sbpf-odd-word-count", onBareProgram (fun words -> Array.append words [| 0u |])
          "later-sbpf-no-instructions", onBareProgram (Array.truncate Layout.SbpfSubheaderWords)
          "later-sbpf-instruction-count", onBareProgram (Array.updateAt 1 3u)
          "later-rodata-length", onBareProgram (Array.updateAt 5 8u)
          "later-region-write-and-execute", onProgram (Edit.auxWord Baselines.ProgramAux.regionPermissions 6u)
          "later-lockstep-witness", onProgram (Edit.appendAux [ uint32 AuxKind.LockstepWitness ||| (2u <<< 16); 1u; 0u ]) ]

    let private setWidth (width: uint16) (word: uint32) : uint32 =
        (word &&& 0xFFFFu) ||| (uint32 width <<< 16)

    /// The literal has bits set that no width of 1 to 64 below 64 allows, so a kernel that applies the
    /// canonicality check to an illegal width is caught.
    let private literalWidth (width: uint16) : Recipe =
        SingleFault(Baselines.literal 64us 0xFFFFFFFF_FFFFFFFFUL, Edit.nodeWord 0 0 (setWidth width))

    let private typing: (string * Recipe) list =
        [ "later-universe-65", SingleFault(Baselines.minimal, Edit.nodeWord 0 1 (fun _ -> 65u))
          "later-unbound-variable",
          SingleFault(Baselines.terms, Edit.nodeWord Baselines.Term.var 1 (fun _ -> 0xFFFFFFFFu))
          "later-bitvec-type-width-0",
          SingleFault(Baselines.terms, Edit.nodeWord Baselines.Term.bitVecType 0 (setWidth 0us))
          "later-bitvec-type-width-65",
          SingleFault(Baselines.terms, Edit.nodeWord Baselines.Term.bitVecType 0 (setWidth 65us))
          "later-literal-width-0", literalWidth 0us
          "later-literal-width-65", literalWidth 65us ]

    let all: (string * Recipe) list = loopBounds @ sandbox @ typing
