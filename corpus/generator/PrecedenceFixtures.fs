namespace Leana.Corpus

open Leana.Wire
open Leana.Corpus.Baselines
open Leana.Corpus.LratStream

/// Two independent faults in one file. The check that runs first must win.
module PrecedenceFixtures =

    let private truncate: Edit = FileBytes(Array.truncate (Layout.HeaderBytes - 1))

    let private badMagic: Edit = HeaderWord(HeaderIndex.Magic, 0u)

    let private badVersion: Edit = HeaderWord(HeaderIndex.Version, 2u)

    let private reservedFlag: Edit = Edit.flags (fun flags -> flags ||| 0x10u)

    let private overCeiling: Edit =
        HeaderWord(HeaderIndex.AuxPoolWords, uint32 Layout.MaxAuxPoolWords + 1u)

    let private trailingWord: Edit =
        FileBytes(fun bytes -> Array.append bytes (Array.zeroCreate Layout.WordBytes))

    let private lratFlagOnly: Edit =
        Edit.flags (fun flags -> flags ||| FeatureFlag.HasLrat)

    let private badDigest: Edit = HeaderWord(HeaderIndex.PayloadSha256, 0u)

    let private unknownRecord: Edit = Edit.appendAux [ 0u ]

    let private badRoot: Edit = HeaderWord(HeaderIndex.RootTheoremId, 0xFFFFFFFFu)

    let private unknownTag (node: int) : Edit =
        Edit.nodeWord node 0 (fun word -> word ||| 0xFFu)

    let private selfReference (node: int) : Edit =
        Edit.nodeWord node 1 (fun _ -> uint32 node)

    let private badMultiplicity (node: int) : Edit =
        Edit.nodeWord node 0 (fun word -> word ||| 0x700u)

    let private staleHash (node: int) : Edit =
        let index = node * Layout.NodeWords + 3
        AfterHashing(fun arena -> Array.updateAt index (arena[index] ^^^ 1u) arena)

    let private badLiteralOffset: Edit = Edit.nodeWord Term.literal 1 (fun _ -> TermAux.descriptor)

    let private wideLiteral: Edit = Edit.auxWord (int TermAux.literal + 1) 0x100u

    let private framing: (string * Recipe) list =
        [ "order-0101-over-0102", Precedence(minimal, truncate, badMagic)
          "order-0102-over-0103", Precedence(minimal, badMagic, badVersion)
          "order-0103-over-0104", Precedence(minimal, badVersion, reservedFlag)
          "order-0104-over-0106", Precedence(minimal, reservedFlag, overCeiling)
          "order-0106-over-0105", Precedence(minimal, overCeiling, trailingWord)
          "order-0105-over-0107", Precedence(minimal, trailingWord, lratFlagOnly)
          "order-0107-over-0108", Precedence(minimal, lratFlagOnly, badDigest) ]

    let private structure: (string * Recipe) list =
        [ "order-0108-over-0204", Precedence(terms, badDigest, selfReference Term.pi)
          "order-0108-over-0206", Precedence(minimal, badDigest, unknownRecord)
          "order-0206-over-0201", Precedence(minimal, unknownRecord, badRoot)
          "order-0206-over-0202", Precedence(minimal, unknownRecord, unknownTag 0)
          "order-0201-over-0202", Precedence(minimal, badRoot, unknownTag 0)
          "order-0202-over-0203", Precedence(minimal, unknownTag 0, badMultiplicity 0)
          "order-0203-over-0204", Precedence(terms, badMultiplicity Term.pi, selfReference Term.pi)
          "order-0204-over-0205", Precedence(terms, selfReference Term.pi, staleHash Term.pi)
          "order-0205-over-0207", Precedence(terms, staleHash Term.literal, badLiteralOffset)
          "order-node-2-0208-over-node-5-0202", Precedence(terms, wideLiteral, unknownTag Term.pi)
          "order-node-2-0207-over-node-3-0204", Precedence(terms, badLiteralOffset, selfReference Term.op) ]

    let private proofLength: int = proof.Sections.Lrat.Length

    /// Word positions in the last step of `contradiction`: op, clause_id, lit_count, hint_count, hints.
    let private lastStep: int = proofLength - 6

    /// Word positions in the first step of `soundSquare`, after a 4-word header and 12 clause words.
    let private firstStep = 16

    /// The final step of `soundSquare` starts after the 7 words of the first.
    let private finalHints = firstStep + 7 + 4

    let private squareDraft: Draft = baseline soundSquare

    let private missingHint: Edit = Edit.lrat (squareWith [ add 5u [ pos 1u ] [ 1u ]; refuteSquare ])

    let private lratOrder: (string * Recipe) list =
        [ "order-0204-over-0405", Precedence(squareDraft, selfReference 1, missingHint)
          "order-0403-op-over-0401", Precedence(proof, Edit.lratWord lastStep 3u, Edit.lratWord (lastStep + 3) 9u)
          "order-0401-over-0404", Precedence(proof, Edit.lratWord (lastStep + 3) 9u, Edit.lratWord (lastStep + 1) 1u)
          "order-0404-id-over-0403",
          Precedence(squareDraft, Edit.lratWord (firstStep + 1) 4u, Edit.lratWord (firstStep + 4) 0u)
          "order-0403-over-0404-hint",
          Precedence(squareDraft, Edit.lratWord (firstStep + 4) 0u, Edit.lratWord (firstStep + 5) 9u)
          "order-0404-hint-over-0405",
          Precedence(squareDraft, Edit.lratWord (finalHints + 2) 9u, Edit.lratWord finalHints 3u)
          "order-0405-over-0402-discharge",
          Precedence(squareDraft, missingHint, Edit.nodeWord 1 2 (fun _ -> 7u)) ]

    let private pair: Draft = baseline (contradiction 0u @ contradiction 1u)

    /// The second obligation starts after the first one's words.
    let private second = proofLength

    let private streamOrder: (string * Recipe) list =
        [ "order-obligation-0-0405-over-obligation-1-0403",
          Precedence(pair, Edit.lratWord (lastStep + 4) 2u, Edit.lratWord (second + lastStep) 3u)
          "order-obligation-0-0405-over-obligation-1-0402",
          Precedence(pair, Edit.lratWord (lastStep + 4) 2u, Edit.lratWord second 5u) ]

    let private cutSecondHeader: Edit =
        Edit.sections (fun sections ->
            { sections with
                Lrat = Array.truncate (second + 3) sections.Lrat })

    let private headerOrder: (string * Recipe) list =
        [ "order-0401-header-over-0402", Precedence(pair, cutSecondHeader, Edit.lratWord second 5u)
          "order-0402-over-0403-max-var",
          Precedence(pair, Edit.lratWord second 5u, Edit.lratWord (second + 1) 0u) ]

    let all: (string * Recipe) list = framing @ structure @ lratOrder @ streamOrder @ headerOrder
