namespace Leana.Corpus

open Leana.Wire

/// Certificates that Stages 1 to 4 must accept.
module ValidFixtures =

    let private rup (id: uint32) : Hint = Rup(ClauseId id)

    let private marker (id: uint32) : Hint = RatMarker(ClauseId id)

    let private add (id: uint32) (literals: Literal list) (hints: Hint list) : DerivationStep =
        Add
            { ClauseId = ClauseId id
              Literals = Array.ofList literals
              Hints = Array.ofList hints }

    let private x1 = VarId 1u
    let private x2 = VarId 2u
    let private x3 = VarId 3u

    /// All four sign combinations of two variables.
    let private square: Literal[] list =
        [ [| Positive x1; Positive x2 |]
          [| Positive x1; Negative x2 |]
          [| Negative x1; Positive x2 |]
          [| Negative x1; Negative x2 |] ]

    let private obligation
        (maxVarId: uint32)
        (initial: Literal[] list)
        (steps: DerivationStep list)
        : Obligation =
        { MaxVarId = maxVarId
          InitialClauses = Array.ofList initial
          Steps = Array.ofList steps }

    let private single (value: Obligation) : Recipe =
        Valid(Baselines.proofWith [| value |])

    let private twoStep: Obligation =
        obligation 2u square [ add 5u [ Positive x1 ] [ rup 1u; rup 2u ]; add 6u [] [ rup 5u; rup 3u; rup 4u ] ]

    let private withDelete: Obligation =
        obligation
            2u
            square
            [ add 5u [ Positive x1 ] [ rup 1u; rup 2u ]
              Delete [| ClauseId 1u; ClauseId 2u |]
              add 6u [] [ rup 5u; rup 3u; rup 4u ] ]

    /// Clause IDs may skip values, up to the last one below 2^31.
    let private sparseIds: Obligation =
        obligation
            2u
            square
            [ add 1000u [ Positive x1 ] [ rup 1u; rup 2u ]
              add 0x7FFFFFFFu [] [ rup 1000u; rup 3u; rup 4u ] ]

    let private largestVariable: Obligation =
        let last = VarId Layout.MaxLratVarId

        obligation
            Layout.MaxLratVarId
            [ [| Positive last |]; [| Negative last |] ]
            [ add 3u [] [ rup 1u; rup 2u ] ]

    /// Clause 7 = (x3 or x2) is added by RAT on x3. Clauses 5 and 6 both contain (not x3).
    let private ratStep: Obligation =
        obligation
            3u
            (square
             @ [ [| Negative x3; Positive x1 |]; [| Negative x3; Negative x1; Positive x2 |] ])
            [ add 7u [ Positive x3; Positive x2 ] [ marker 5u; rup 1u; marker 6u; rup 3u ]
              add 8u [ Positive x1 ] [ rup 1u; rup 2u ]
              add 9u [] [ rup 8u; rup 3u; rup 4u ] ]

    let private literals: (string * Recipe) list =
        [ "valid-literal-width-1", Valid(Baselines.literal 1us 1UL)
          "valid-literal-width-32", Valid(Baselines.literal 32us 0xFFFFFFFFUL)
          "valid-literal-width-33", Valid(Baselines.literal 33us 0x1_FFFFFFFFUL)
          "valid-literal-width-63", Valid(Baselines.literal 63us 0x7FFFFFFF_FFFFFFFFUL)
          "valid-literal-width-64", Valid(Baselines.literal 64us 0xFFFFFFFF_FFFFFFFFUL) ]

    let private lrat: (string * Recipe) list =
        [ "valid-lrat-one-step", Valid Baselines.proof
          "valid-lrat-two-steps", single twoStep
          "valid-lrat-delete", single withDelete
          "valid-lrat-sparse-clause-ids", single sparseIds
          "valid-lrat-largest-variable", single largestVariable
          "valid-lrat-rat-step", single ratStep
          "valid-lrat-two-obligations", Valid(Baselines.proofWith [| twoStep; Baselines.contradictionObligation |]) ]

    let private paddingEdges: (string * Recipe) list =
        [ 52, 6; 56, 7; 60, 8; 64, 9 ]
        |> List.map (fun (payloadBytes, armCount) ->
            $"valid-sha256-payload-{payloadBytes}", Valid(Baselines.paddingEdge armCount))

    let all: (string * Recipe) list =
        [ "valid-minimal", Valid Baselines.minimal
          "valid-minor-version-1", Valid(Draft.ofCertificate { Baselines.minimalCertificate with MinorVersion = 1us })
          "valid-minor-version-ffff",
          Valid(Draft.ofCertificate { Baselines.minimalCertificate with MinorVersion = 0xFFFFus })
          "valid-sbpf-records-without-flag", Valid Baselines.unflaggedSbpfRecords
          "valid-every-unflagged-tag", Valid Baselines.terms
          "valid-sbpf-program", Valid Baselines.program
          "valid-x64-metadata", Valid Baselines.x64
          "valid-everything", Valid(Draft.ofCertificate Baselines.everythingCertificate) ]
        @ literals
        @ lrat
        @ paddingEdges
