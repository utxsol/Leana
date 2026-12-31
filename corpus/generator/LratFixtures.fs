namespace Leana.Corpus

open Leana.Wire
open Leana.Corpus.LratStream

/// Stage 4 faults, 0x0401 to 0x0407.
module LratFixtures =

    let private onContradiction (words: uint32 list) : Recipe =
        SingleFault(Baselines.proof, Edit.lrat words)

    let private onSquare (steps: uint32 list list) : Recipe =
        SingleFault(baseline soundSquare, Edit.lrat (squareWith steps))

    let private truncated: (string * Recipe) list =
        [ "0401-header-cut-after-three-words", onContradiction (contradiction 0u @ [ 1u; 1u; 2u ])
          "0401-one-leftover-word", onContradiction (contradiction 0u @ [ 1u ])
          "0401-add-overruns-stream", onContradiction (header 0u 1u 2u 1u @ units @ [ 1u; 3u; 0u; 3u; 1u; 2u ])
          "0401-add-counts-wrap",
          onContradiction (header 0u 1u 2u 1u @ units @ [ 1u; 3u; 0x80000000u; 0x80000002u; 1u; 2u ])
          "0401-add-counts-wrap-in-bytes",
          onContradiction (header 0u 1u 2u 1u @ units @ [ 1u; 3u; 0x40000000u; 2u; 1u; 2u ])
          "0401-add-cut-after-clause-id", onContradiction (header 0u 1u 2u 2u @ units @ refuteUnits @ [ 1u; 4u ])
          "0401-delete-overruns-stream",
          onContradiction (header 0u 1u 2u 2u @ units @ refuteUnits @ [ 2u; 3u; 1u; 2u ])
          "0401-delete-cut-after-op", onContradiction (header 0u 1u 2u 2u @ units @ refuteUnits @ [ 2u ])
          "0401-step-missing", onContradiction (header 0u 1u 2u 2u @ units @ refuteUnits)
          "0401-initial-literals-overrun", onContradiction (header 0u 1u 1u 0u @ [ 5u; pos 1u ])
          "0401-initial-clause-missing", onContradiction (header 0u 1u 3u 0u @ units) ]

    let private obligationIds: (string * Recipe) list =
        [ "0402-first-id-1", onContradiction (contradiction 1u)
          "0402-skipped-id", onContradiction (contradiction 0u @ contradiction 2u)
          "0402-repeated-id", onContradiction (contradiction 0u @ contradiction 0u)
          "0402-discharge-names-next-id", SingleFault(Baselines.proof, Edit.nodeWord 1 2 (fun _ -> 1u))
          "0402-discharge-names-ffffffff", SingleFault(Baselines.proof, Edit.nodeWord 1 2 (fun _ -> 0xFFFFFFFFu)) ]

    let private withOp (op: uint32) : Recipe =
        onContradiction (header 0u 1u 2u 1u @ units @ [ op; 3u; 0u; 2u; 1u; 2u ])

    let private withUnitLiteral (literal: uint32) : Recipe =
        onSquare [ add 5u [ literal ] [ 1u; 2u ]; refuteSquare ]

    let private withInitialLiteral (literal: uint32) : Recipe =
        onContradiction (header 0u 1u 2u 1u @ initial [ literal ] @ initial [ neg 1u ] @ refuteUnits)

    let private opsAndVariables: (string * Recipe) list =
        [ "0403-op-0", withOp 0u
          "0403-op-3", withOp 3u
          "0403-add-with-high-bits", withOp 0x00010001u
          "0403-delete-with-high-bits",
          onSquare [ deriveUnit; [ 0x00010002u; 1u; 1u ]; refuteSquare ]
          "0403-max-var-0", onContradiction (header 0u 0u 2u 1u @ units @ refuteUnits)
          "0403-max-var-262145", onContradiction (header 0u (Layout.MaxLratVarId + 1u) 2u 1u @ units @ refuteUnits)
          "0403-positive-literal-above-max-var", withUnitLiteral (pos 3u)
          "0403-negative-literal-above-max-var", withUnitLiteral (neg 3u)
          "0403-literal-word-0", withUnitLiteral 0u
          "0403-literal-word-1", withUnitLiteral 1u
          "0403-initial-literal-above-max-var", withInitialLiteral (pos 2u)
          "0403-initial-literal-word-0", withInitialLiteral 0u
          "0403-initial-literal-word-1", withInitialLiteral 1u ]

    let private clauseIds: (string * Recipe) list =
        [ "0404-repeated-clause-id", onSquare [ deriveUnit; add 5u [] [ 5u; 3u; 4u ] ]
          "0404-decreasing-clause-id", onSquare [ add 6u [ pos 1u ] [ 1u; 2u ]; add 5u [] [ 6u; 3u; 4u ] ]
          "0404-first-id-equals-initial-count", onSquare [ add 4u [ pos 1u ] [ 1u; 2u ]; refuteSquare ]
          "0404-clause-id-2-to-the-31", onSquare [ deriveUnit; add 0x80000000u [] [ 5u; 3u; 4u ] ]
          "0404-hint-names-deleted-clause", onSquare [ deriveUnit; delete [ 3u ]; refuteSquare ]
          "0404-hint-names-future-clause", onSquare [ add 5u [ pos 1u ] [ 1u; 6u ]; refuteSquare ]
          "0404-hint-names-own-clause", onSquare [ add 5u [ pos 1u ] [ 1u; 5u ]; refuteSquare ]
          "0404-hint-0", onSquare [ add 5u [ pos 1u ] [ 1u; 0u ]; refuteSquare ]
          "0404-rat-marker-names-missing-clause",
          onSquare [ add 5u [ pos 1u ] [ LratOp.RatMarkerBit ||| 99u; 1u ]; refuteSquare ]
          "0404-delete-names-missing-clause", onSquare [ deriveUnit; delete [ 99u ]; refuteSquare ]
          "0404-delete-names-clause-twice", onSquare [ deriveUnit; delete [ 1u; 1u ]; refuteSquare ]
          "0404-delete-repeats-earlier-delete",
          onSquare [ deriveUnit; delete [ 1u ]; delete [ 1u ]; refuteSquare ] ]

    let private unitPropagation: (string * Recipe) list =
        [ "0405-missing-hint", onSquare [ add 5u [ pos 1u ] [ 1u ]; refuteSquare ]
          "0405-chain-ends-without-conflict", onSquare [ deriveUnit; add 6u [] [ 5u; 3u ] ]
          "0405-hint-is-not-unit", onSquare [ deriveUnit; add 6u [] [ 3u; 5u; 4u ] ]
          "0405-no-hints", onSquare [ deriveUnit; add 6u [] [] ] ]

    let private onRat (step: uint32 list) : Recipe =
        SingleFault(baseline soundRat, Edit.lrat (ratWith step))

    let private resolution: (string * Recipe) list =
        [ "0406-missing-resolution-partner", onRat (add 7u [ pos 3u; pos 2u ] [ marker 5u; 1u ])
          "0406-wrong-pivot", onRat (add 7u [ pos 2u; pos 3u ] [ marker 5u; 1u; marker 6u; 3u ]) ]

    let private emptyClause: (string * Recipe) list =
        [ "0407-stops-at-unit-clause", onSquare [ deriveUnit ]
          "0407-no-steps", onContradiction (header 0u 1u 2u 0u @ units)
          "0407-only-a-delete-step", onContradiction (header 0u 1u 2u 1u @ units @ delete [ 1u ])
          "0407-second-obligation", onContradiction (contradiction 0u @ header 1u 1u 2u 0u @ units) ]

    let all: (string * Recipe) list =
        truncated
        @ obligationIds
        @ opsAndVariables
        @ clauseIds
        @ unitPropagation
        @ resolution
        @ emptyClause
