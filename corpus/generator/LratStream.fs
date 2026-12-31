namespace Leana.Corpus

open Leana.Wire

/// Section 3 written out as raw words, so that LRAT fixtures do not depend on the Leana.Wire encoder.
module LratStream =

    /// obligation_id, max_var_id, initial_clause_count, step_count
    let header (id: uint32) (maxVar: uint32) (initial: uint32) (steps: uint32) : uint32 list =
        [ id; maxVar; initial; steps ]

    /// lit_count, literals
    let initial (literals: uint32 list) : uint32 list = uint32 literals.Length :: literals

    /// op_word, clause_id, lit_count, hint_count, literals, hints
    let add (id: uint32) (literals: uint32 list) (hints: uint32 list) : uint32 list =
        [ LratOp.AddClause; id; uint32 literals.Length; uint32 hints.Length ]
        @ literals
        @ hints

    /// op_word, del_count, clause_ids
    let delete (ids: uint32 list) : uint32 list =
        [ LratOp.DeleteClause; uint32 ids.Length ] @ ids

    let marker (id: uint32) : uint32 = LratOp.RatMarkerBit ||| id

    let pos (var: uint32) : uint32 = 2u * var

    let neg (var: uint32) : uint32 = 2u * var + 1u

    /// `(x1) and (not x1)`
    let units: uint32 list = initial [ pos 1u ] @ initial [ neg 1u ]

    let refuteUnits: uint32 list = add 3u [] [ 1u; 2u ]

    let contradiction (id: uint32) : uint32 list = header id 1u 2u 1u @ units @ refuteUnits

    /// All four sign combinations of two variables.
    let square: uint32 list =
        initial [ pos 1u; pos 2u ]
        @ initial [ pos 1u; neg 2u ]
        @ initial [ neg 1u; pos 2u ]
        @ initial [ neg 1u; neg 2u ]

    let squareWith (steps: uint32 list list) : uint32 list =
        header 0u 2u 4u (uint32 steps.Length) @ square @ List.concat steps

    let deriveUnit: uint32 list = add 5u [ pos 1u ] [ 1u; 2u ]

    let refuteSquare: uint32 list = add 6u [] [ 5u; 3u; 4u ]

    let soundSquare: uint32 list = squareWith [ deriveUnit; refuteSquare ]

    /// Clauses 5 and 6 both contain (not x3), so a RAT step on x3 needs a marker for each.
    let ratWith (step: uint32 list) : uint32 list =
        header 0u 3u 6u 3u
        @ square
        @ initial [ neg 3u; pos 1u ]
        @ initial [ neg 3u; neg 1u; pos 2u ]
        @ step
        @ add 8u [ pos 1u ] [ 1u; 2u ]
        @ add 9u [] [ 8u; 3u; 4u ]

    let soundRat: uint32 list =
        ratWith (add 7u [ pos 3u; pos 2u ] [ marker 5u; 1u; marker 6u; 3u ])

    /// The one-discharge certificate carrying this stream.
    let baseline (words: uint32 list) : Draft =
        { Baselines.proof with
            Draft.Sections.Lrat = Array.ofList words }
