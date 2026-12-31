namespace Leana.Corpus

open Leana.Wire
open Leana.Corpus.Baselines

/// Stage 3 faults inside the Arena itself, 0x0201 to 0x0205.
module ArenaFixtures =

    let private onTerms (fault: Edit) : Recipe = SingleFault(Baselines.terms, fault)

    let private onMinimal (fault: Edit) : Recipe = SingleFault(Baselines.minimal, fault)

    let private roots: (string * Recipe) list =
        [ "0201-no-nodes", onMinimal (Edit.sections (fun sections -> { sections with Arena = [||] }))
          "0201-root-equals-count", onMinimal (HeaderWord(HeaderIndex.RootTheoremId, 1u))
          "0201-root-ffffffff", onMinimal (HeaderWord(HeaderIndex.RootTheoremId, 0xFFFFFFFFu)) ]

    let private withTag (tag: byte) : Edit =
        Edit.nodeWord 0 0 (fun word -> (word &&& 0xFFFFFF00u) ||| uint32 tag)

    let private appendNode (words: uint32 list) : Edit =
        Edit.sections (fun sections ->
            { sections with
                Arena = Array.append sections.Arena (Array.ofList (words @ [ 0u ])) })

    let private tags: (string * Recipe) list =
        [ "0202-tag-00", onMinimal (withTag 0x00uy)
          "0202-tag-0e", onMinimal (withTag 0x0Euy)
          "0202-tag-ff", onMinimal (withTag 0xFFuy)
          "0202-discharge-without-lrat", onMinimal (appendNode [ uint32 NodeTag.LratDischarge; 0u; 0u ])
          "0202-anchor-without-sbpf",
          SingleFault(Baselines.spareLiteral, appendNode [ uint32 NodeTag.SbpfAnchor; 0u; 0u ]) ]

    let private setBits (node: int) (bits: uint32) : Edit =
        Edit.nodeWord node 0 (fun word -> word ||| bits)

    let private multiplicity (value: uint32) : uint32 = value <<< 8

    let private aux16One = 1u <<< 16

    let private reserved: (string * Recipe) list =
        [ "0203-multiplicity-3", onTerms (setBits Term.var (multiplicity 3u))
          "0203-multiplicity-4", onTerms (setBits Term.var (multiplicity 4u))
          "0203-multiplicity-7", onTerms (setBits Term.var (multiplicity 7u))
          "0203-flag-bit-13", onTerms (setBits Term.var (1u <<< 13))
          "0203-flag-bit-14", onTerms (setBits Term.var (1u <<< 14))
          "0203-flag-bit-15", onTerms (setBits Term.var (1u <<< 15))
          "0203-universe-multiplicity-1", onMinimal (setBits 0 (multiplicity 1u))
          "0203-universe-multiplicity-2", onMinimal (setBits 0 (multiplicity 2u)) ]

    let private set (node: int) (word: int) (value: uint32) : Edit = Edit.nodeWord node word (fun _ -> value)

    /// Every field the node-tag table fixes at 0, one fixture each.
    let private fixedZero: (string * Recipe) list =
        [ "0203-universe-aux16", onTerms (setBits Term.universe aux16One)
          "0203-universe-payload-b", onTerms (set Term.universe 2 1u)
          "0203-var-aux16", onTerms (setBits Term.var aux16One)
          "0203-var-payload-b", onTerms (set Term.var 2 1u)
          "0203-pi-aux16", onTerms (setBits Term.pi aux16One)
          "0203-lambda-aux16", onTerms (setBits Term.lambda aux16One)
          "0203-app-aux16", onTerms (setBits Term.app aux16One)
          "0203-let-aux16", onTerms (setBits Term.let' aux16One)
          "0203-bitvec-type-payload-a", onTerms (set Term.bitVecType 1 1u)
          "0203-bitvec-type-payload-b", onTerms (set Term.bitVecType 2 1u)
          "0203-literal-payload-b", onTerms (set Term.literal 2 1u)
          "0203-discharge-aux16", SingleFault(Baselines.proof, setBits 1 aux16One)
          "0203-anchor-aux16", SingleFault(Baselines.program, setBits 1 aux16One) ]

    let private selfLoop (node: int) (word: int) : Recipe = onTerms (set node word (uint32 node))

    /// Every child field, pointing at its own node: the smallest value that is out of order.
    let private selfLoops: (string * Recipe) list =
        [ "0204-pi-payload-a-self", selfLoop Term.pi 1
          "0204-pi-payload-b-self", selfLoop Term.pi 2
          "0204-lambda-payload-a-self", selfLoop Term.lambda 1
          "0204-lambda-payload-b-self", selfLoop Term.lambda 2
          "0204-app-payload-a-self", selfLoop Term.app 1
          "0204-app-payload-b-self", selfLoop Term.app 2
          "0204-let-payload-a-self", selfLoop Term.let' 1
          "0204-let-payload-b-self", selfLoop Term.let' 2
          "0204-op-payload-a-self", selfLoop Term.op 1
          "0204-op-payload-b-self", selfLoop Term.op 2
          "0204-region-payload-b-self", selfLoop Term.region 2
          "0204-inductive-payload-a-self", selfLoop Term.inductive 1
          "0204-discharge-payload-a-self", SingleFault(Baselines.proof, set 1 1 1u)
          "0204-anchor-payload-a-self", SingleFault(Baselines.program, set 1 1 1u)
          "0204-descriptor-arm-self", onTerms (Edit.auxWord (int TermAux.descriptor + 3) (uint32 Term.inductive)) ]

    /// Points Pi at App and App at Pi. The first of the two is the forward reference.
    let private mutualCycle: Edit =
        Edit.sections (fun sections ->
            { sections with
                Arena =
                    sections.Arena
                    |> Array.updateAt (Term.pi * Layout.NodeWords + 2) (uint32 Term.app)
                    |> Array.updateAt (Term.app * Layout.NodeWords + 1) (uint32 Term.pi) })

    let private order: (string * Recipe) list =
        [ "0204-forward-reference", onTerms (set Term.pi 2 (uint32 Term.pi + 1u))
          "0204-mutual-cycle", onTerms mutualCycle
          "0204-child-ffffffff", onTerms (set Term.app 2 0xFFFFFFFFu)
          "0204-first-node-has-children", onMinimal (withTag NodeTag.Pi) ]

    let private hashes: (string * Recipe) list =
        [ "0205-bit-flip-in-hash", onMinimal (AfterHashing(fun arena -> Array.updateAt 3 (arena[3] ^^^ 1u) arena))
          "0205-stale-hash", onMinimal (AfterHashing(Array.updateAt 1 1u)) ]

    let all: (string * Recipe) list =
        roots @ tags @ reserved @ fixedZero @ selfLoops @ order @ hashes
