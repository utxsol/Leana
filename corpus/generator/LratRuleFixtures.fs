namespace Leana.Corpus

open Leana.Corpus.LratStream

/// One accepting and, where it exists, one rejecting stream for each RUP and RAT checking rule of
/// `.kcert.md` section 5. Each is built so that a checker without the rule gives another code.
module LratRuleFixtures =

    let private accepted (words: uint32 list) : Recipe = Valid(baseline words)

    let private rejected (sound: uint32 list) (faulty: uint32 list) : Recipe =
        SingleFault(baseline sound, Edit.lrat faulty)

    let private acceptedSquare (steps: uint32 list list) : Recipe = accepted (squareWith steps)

    let private rejectedSquare (steps: uint32 list list) : Recipe = rejected soundSquare (squareWith steps)

    /// Clause 7 = (x3 or not x1). Its resolvent with clause 5 = (not x3 or x1) is a tautology.
    let private tautologicalResolvent (hints: uint32 list) : uint32 list =
        ratWith (add 7u [ pos 3u; neg 1u ] ([ marker 5u ] @ hints @ [ marker 6u; 3u ]))

    let private tautologies: (string * Recipe) list =
        [ "valid-lrat-tautological-resolvent-refuted", accepted (tautologicalResolvent [ 3u; 4u ])
          "0406-tautological-resolvent-without-hints",
          rejected (tautologicalResolvent [ 3u; 4u ]) (tautologicalResolvent []) ]

    let private satisfiedHints: (string * Recipe) list =
        [ // Hint 3 makes x2 true. Its second use finds (not x1) false and x2 already true.
          "valid-lrat-satisfied-unit-hint", acceptedSquare [ deriveUnit; add 6u [] [ 5u; 3u; 3u; 4u ] ]
          // Clause 1 = (x1 or x2) with x1 true and x2 open: two literals are not false.
          "0405-satisfied-hint-with-open-literal", rejectedSquare [ deriveUnit; add 6u [] [ 5u; 1u; 3u; 4u ] ] ]

    let private hintsAfterConflict: (string * Recipe) list =
        [ // Clause 1 would fail if it were applied: both of its literals are true by then.
          "valid-lrat-hint-after-conflict", acceptedSquare [ deriveUnit; add 6u [] [ 5u; 3u; 4u; 1u ] ]
          "0404-hint-after-conflict-names-missing-clause",
          rejectedSquare [ deriveUnit; add 6u [] [ 5u; 3u; 4u; 99u ] ] ]

    /// Clause 7 = (x3 or x2), added by RAT on x3 against clauses 5 and 6.
    let private ratStep (hints: uint32 list) : uint32 list =
        ratWith (add 7u [ pos 3u; pos 2u ] hints)

    let private rejectedRat (hints: uint32 list) : Recipe = rejected soundRat (ratStep hints)

    let private markerSteps: (string * Recipe) list =
        [ // Clause 1 has no (not x3) and clauses 5 and 6 are not named; the prefix makes that moot.
          "valid-lrat-conflict-before-marker", accepted (ratStep [ 1u; 3u; marker 1u ])
          "0406-hint-before-marker-fails", rejectedRat [ 6u; marker 5u; 1u; marker 6u; 3u ]
          "0406-hint-after-marker-fails", rejectedRat [ marker 5u; 1u; marker 6u; 2u ]
          "0406-hints-after-marker-end-open", rejectedRat [ marker 5u; 1u; marker 6u; 6u ]
          "0406-marker-names-clause-without-negated-pivot",
          rejectedRat [ marker 5u; 1u; marker 6u; 3u; marker 1u; 1u ]
          "0406-marker-in-empty-clause-step", rejectedSquare [ deriveUnit; add 6u [] [ 5u; marker 3u; 4u ] ] ]

    let private afterEmptyClause: (string * Recipe) list =
        let deriveUnitAgain = add 7u [ pos 1u ] [ 1u; 2u ]

        [ "0407-non-empty-add-after-empty-clause", rejectedSquare [ deriveUnit; refuteSquare; deriveUnitAgain ]
          "valid-lrat-second-empty-clause",
          acceptedSquare [ deriveUnit; refuteSquare; deriveUnitAgain; add 8u [] [ 6u ] ]
          "valid-lrat-delete-after-empty-clause", acceptedSquare [ deriveUnit; refuteSquare; delete [ 6u ] ]
          "valid-lrat-delete-count-0", acceptedSquare [ deriveUnit; delete []; refuteSquare ] ]

    /// Clause 5 = (x1 or not x1), then the usual refutation.
    let private oppositeLiterals (hints: uint32 list) : uint32 list =
        squareWith [ add 5u [ pos 1u; neg 1u ] hints; add 6u [ pos 1u ] [ 1u; 2u ]; add 7u [] [ 6u; 3u; 4u ] ]

    let private clauseShapes: (string * Recipe) list =
        [ "valid-lrat-repeated-literal", acceptedSquare [ add 5u [ pos 1u; pos 1u ] [ 1u; 2u ]; refuteSquare ]
          "valid-lrat-opposite-literals", accepted (oppositeLiterals [ 3u; 4u ])
          "0405-opposite-literals-without-conflict",
          rejected (oppositeLiterals [ 3u; 4u ]) (oppositeLiterals [ 3u ]) ]

    let all: (string * Recipe) list =
        tautologies
        @ satisfiedHints
        @ hintsAfterConflict
        @ markerSteps
        @ afterEmptyClause
        @ clauseShapes
