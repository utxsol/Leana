/// Formulas with a known answer.
module Leana.Solvers.Tests.Formulas

open System
open Leana.Solvers

let private orFail (result: Result<'T, 'E>) : 'T =
    match result with
    | Ok value -> value
    | Error error -> failwith $"%A{error}"

/// Builds a formula from signed DIMACS numbers.
let ofDimacs (variableCount: int) (clauses: int list list) : Cnf =
    let literal (number: int) : Literal =
        Literal.create (abs number) (if number > 0 then Polarity.Positive else Polarity.Negative) |> orFail

    clauses |> List.map (List.map literal) |> Cnf.create variableCount |> orFail

/// `holes + 1` pigeons do not fit in `holes` holes.
let pigeonhole (holes: int) : Cnf =
    let sits (pigeon: int) (hole: int) : int = pigeon * holes + hole + 1
    let everyPigeonSits = [ for pigeon in 0..holes -> [ for hole in 0 .. holes - 1 -> sits pigeon hole ] ]

    let noSharing =
        [ for hole in 0 .. holes - 1 do
              for first in 0..holes do
                  for second in first + 1 .. holes do
                      [ -(sits first hole); -(sits second hole) ] ]

    ofDimacs ((holes + 1) * holes) (everyPigeonSits @ noSharing)

/// Hands out variables and collects the clauses of a Tseitin encoding.
type private Circuit(inputs: int) =
    let mutable variables = inputs
    let clauses = ResizeArray<int list>()

    member _.Variables: int = variables
    member _.Clauses: int list list = List.ofSeq clauses
    member _.Assert(clause: int list) : unit = clauses.Add clause

    member _.Fresh() : int =
        variables <- variables + 1
        variables

    member circuit.Xor(a: int, b: int) : int =
        let out = circuit.Fresh()
        clauses.AddRange [ [ -out; a; b ]; [ -out; -a; -b ]; [ out; -a; b ]; [ out; a; -b ] ]
        out

    member circuit.Majority(a: int, b: int, c: int) : int =
        let out = circuit.Fresh()
        clauses.AddRange [ [ out; -a; -b ]; [ out; -a; -c ]; [ out; -b; -c ] ]
        clauses.AddRange [ [ -out; a; b ]; [ -out; a; c ]; [ -out; b; c ] ]
        out

let private add (circuit: Circuit) (left: int list) (right: int list) : int list =
    let noCarry = circuit.Fresh()
    circuit.Assert [ -noCarry ]

    let addBit (carry: int) (a: int, b: int) : int * int =
        circuit.Xor(circuit.Xor(a, b), carry), circuit.Majority(a, b, carry)

    List.zip left right |> List.mapFold addBit noCarry |> fst

/// Claims that `(x + y) + z` and `x + (y + z)` differ at some bit, for `width`-bit numbers.
let additionIsNotAssociative (width: int) : Cnf =
    let circuit = Circuit(3 * width)
    let input (index: int) : int list = [ index * width + 1 .. (index + 1) * width ]
    let left = add circuit (add circuit (input 0) (input 1)) (input 2)
    let right = add circuit (input 0) (add circuit (input 1) (input 2))
    List.zip left right |> List.map circuit.Xor |> circuit.Assert
    ofDimacs circuit.Variables circuit.Clauses

/// Random clauses of three different variables.
let random3Sat (random: Random) (variableCount: int) (clauseCount: int) : Cnf =
    let clause () : int list =
        random.GetItems([| 1..variableCount |], variableCount)
        |> Seq.append [ 1..variableCount ]
        |> Seq.sortBy (fun _ -> random.Next())
        |> Seq.distinct
        |> Seq.truncate 3
        |> Seq.map (fun variable -> if random.Next 2 = 0 then variable else -variable)
        |> List.ofSeq

    ofDimacs variableCount [ for _ in 1..clauseCount -> clause () ]

/// Tries every assignment.
let isSatisfiable (formula: Cnf) : bool =
    let holds (assignment: int) (literal: Literal) : bool =
        let isTrue = (assignment >>> (Literal.variable literal - 1)) &&& 1 = 1
        isTrue = (Literal.polarity literal = Polarity.Positive)

    seq { 0 .. (1 <<< Cnf.variableCount formula) - 1 }
    |> Seq.exists (fun assignment -> Cnf.clauses formula |> List.forall (List.exists (holds assignment)))
