namespace Leana.Solvers

/// The position of an obligation in Section 3, counting from 0.
[<Struct>]
type ObligationId = ObligationId of uint32

/// Writes one `.kcert` v1.0 Section 3 obligation block.
///
/// This checks only what the block format itself demands. Whether the proof is right, including
/// whether each hint names an active clause, is for the kernel to check.
module LratObligation =

    /// `obligation_id`, `max_var_id`, `initial_clause_count` and `step_count`.
    [<Literal>]
    let private HeaderWords = 4L

    /// Drops whatever follows the first empty clause, which must be the last addition.
    let rec private upToEmptyClause (steps: LratStep list) (kept: LratStep list) : Result<LratStep list, ProofError> =
        match steps with
        | [] -> Error ProofError.NoEmptyClause
        | (LratStep.AddClause(_, [], _) as last) :: _ -> Ok(List.rev (last :: kept))
        | step :: rest -> upToEmptyClause rest (step :: kept)

    let rec private checkSteps (previousId: uint32) (steps: LratStep list) : Result<unit, ProofError> =
        match steps with
        | [] -> Ok()
        | LratStep.AddClause(id, _, _) :: _ when id <= previousId -> Error(ProofError.ClauseIdNotIncreasing id)
        | LratStep.AddClause(id, _, []) :: _ -> Error(ProofError.HintlessStep id)
        | LratStep.AddClause(id, _, _) :: rest -> checkSteps id rest
        | LratStep.DeleteClauses _ :: rest -> checkSteps previousId rest

    let private hintClause (hint: LratHint) : uint32 =
        match hint with
        | LratHint.Rup id
        | LratHint.Rat id -> id

    let private namedIds (step: LratStep) : uint32 list =
        match step with
        | LratStep.AddClause(id, _, hints) -> id :: List.map hintClause hints
        | LratStep.DeleteClauses ids -> ids

    /// Bit 31 marks a RAT hint, so a larger ID would change meaning on the wire.
    let private checkRange (steps: LratStep list) : Result<unit, ProofError> =
        steps
        |> List.tryPick (namedIds >> List.tryFind (fun id -> id > uint32 KcertLrat.MaxClauseId))
        |> function
            | Some id -> Error(ProofError.ClauseIdOutOfRange(uint64 id))
            | None -> Ok()

    let private clauseWords (clause: Literal list) : uint32 list =
        uint32 clause.Length :: List.map Literal.toWord clause

    let private hintWord (hint: LratHint) : uint32 =
        match hint with
        | LratHint.Rup id -> id
        | LratHint.Rat id -> KcertLrat.RatMarker ||| id

    let private stepWords (step: LratStep) : uint32 list =
        match step with
        | LratStep.AddClause(id, literals, hints) ->
            [ KcertLrat.AddClauseOp; id; uint32 literals.Length; uint32 hints.Length ]
            @ List.map Literal.toWord literals
            @ List.map hintWord hints
        | LratStep.DeleteClauses ids -> KcertLrat.DeleteClauseOp :: uint32 ids.Length :: ids

    /// Proof steps may use variables that the formula does not have.
    let private highestVariable (step: LratStep) : int =
        match step with
        | LratStep.AddClause(_, literals, _) -> literals |> Seq.map Literal.variable |> Seq.fold max 0
        | LratStep.DeleteClauses _ -> 0

    let private encode (ObligationId obligation) (formula: Cnf) (steps: LratStep list) : uint32[] =
        let clauses = Cnf.clauses formula
        // The format requires at least 1, even for a formula without variables.
        let maxVariable = steps |> Seq.map highestVariable |> Seq.fold max (max 1 (Cnf.variableCount formula))

        [| obligation
           uint32 maxVariable
           uint32 clauses.Length
           uint32 steps.Length
           for clause in clauses do
               yield! clauseWords clause
           for step in steps do
               yield! stepWords step |]

    let private wordCount (formula: Cnf) (steps: LratStep list) : int64 =
        let sizeOf (step: LratStep) : int64 =
            match step with
            | LratStep.AddClause(_, literals, hints) -> 4L + int64 literals.Length + int64 hints.Length
            | LratStep.DeleteClauses ids -> 2L + int64 ids.Length

        let clauses = Cnf.clauses formula |> Seq.sumBy (fun clause -> 1L + int64 clause.Length)
        HeaderWords + clauses + Seq.sumBy sizeOf steps

    /// Builds the block for a formula and its proof of unsatisfiability.
    let create (obligation: ObligationId) (formula: Cnf) (proof: LratStep list) : Result<uint32[], ProofError> =
        upToEmptyClause proof []
        |> Result.bind (fun steps ->
            let words = wordCount formula steps

            if words > int64 KcertLrat.MaxSectionWords then
                Error(ProofError.ObligationTooLarge words)
            else
                checkRange steps
                |> Result.bind (fun () -> checkSteps (uint32 (Cnf.clauses formula).Length) steps)
                |> Result.map (fun () -> encode obligation formula steps))
