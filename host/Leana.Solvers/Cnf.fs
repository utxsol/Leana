namespace Leana.Solvers

open System.Text

[<RequireQualifiedAccess>]
type Polarity =
    | Positive
    | Negative

/// Why a formula was refused before any solver saw it.
[<RequireQualifiedAccess>]
type CnfError =
    /// A variable is outside `1..262144`, or above the formula's own variable count.
    | VariableOutOfRange of variable: int
    /// The clauses alone would not fit in Section 3.
    | FormulaTooLarge of words: int64

/// A literal in its `.kcert` word encoding: `2 * var_id`, plus 1 if negated.
[<Struct>]
type Literal = private Literal of word: uint32

module Literal =

    let private wordsPerVariable = 2u

    /// Makes a literal of a 1-based variable.
    let create (variable: int) (polarity: Polarity) : Result<Literal, CnfError> =
        if variable < 1 || variable > KcertLrat.MaxVariableId then
            Error(CnfError.VariableOutOfRange variable)
        else
            match polarity with
            | Polarity.Positive -> Ok(Literal(wordsPerVariable * uint32 variable))
            | Polarity.Negative -> Ok(Literal(wordsPerVariable * uint32 variable + 1u))

    let toWord (Literal word) : uint32 = word
    let variable (Literal word) : int = int (word / wordsPerVariable)

    let polarity (Literal word) : Polarity =
        if word % wordsPerVariable = 0u then Polarity.Positive else Polarity.Negative

/// A formula whose variables are all in range. Clause `n` of the list has LRAT clause ID `n`, starting at 1.
type Cnf =
    private
        { Variables: int
          ClauseList: Literal list list }

module Cnf =

    /// Checks the variable count, every literal and the total size.
    let create (variableCount: int) (clauses: Literal list list) : Result<Cnf, CnfError> =
        let highest = clauses |> Seq.collect (Seq.map Literal.variable) |> Seq.fold max 0
        let words = clauses |> Seq.sumBy (fun clause -> 1L + int64 clause.Length)

        if variableCount < 0 || variableCount > KcertLrat.MaxVariableId then
            Error(CnfError.VariableOutOfRange variableCount)
        elif highest > variableCount then
            Error(CnfError.VariableOutOfRange highest)
        elif words > int64 KcertLrat.MaxSectionWords then
            Error(CnfError.FormulaTooLarge words)
        else
            Ok
                { Variables = variableCount
                  ClauseList = clauses }

    let variableCount (formula: Cnf) : int = formula.Variables
    let clauses (formula: Cnf) : Literal list list = formula.ClauseList

    /// Writes the formula in DIMACS format, keeping the clause order that fixes the clause IDs.
    let toDimacs (formula: Cnf) : string =
        let text = StringBuilder()
        text.Append($"p cnf {formula.Variables} {formula.ClauseList.Length}\n") |> ignore

        for clause in formula.ClauseList do
            for literal in clause do
                match Literal.polarity literal with
                | Polarity.Positive -> ()
                | Polarity.Negative -> text.Append '-' |> ignore

                text.Append(Literal.variable literal).Append(' ') |> ignore

            text.Append("0\n") |> ignore

        text.ToString()
