module Leana.Solvers.Tests.CnfTests

open Leana.Solvers
open Leana.Solvers.Tests.Formulas
open Xunit

let private literal (variable: int) (polarity: Polarity) : Literal =
    match Literal.create variable polarity with
    | Ok literal -> literal
    | Error error -> failwith $"%A{error}"

[<Fact>]
let ``literals use the kcert word encoding with 1-based variables`` () =
    Assert.Equal(2u, Literal.toWord (literal 1 Polarity.Positive))
    Assert.Equal(3u, Literal.toWord (literal 1 Polarity.Negative))
    Assert.Equal(524_289u, Literal.toWord (literal 262_144 Polarity.Negative))

[<Theory>]
[<InlineData(0)>]
[<InlineData(-1)>]
[<InlineData(262_145)>]
let ``variables outside 1 to 262144 are refused`` (variable: int) =
    match Literal.create variable Polarity.Positive with
    | Error(CnfError.VariableOutOfRange refused) -> Assert.Equal(variable, refused)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``a clause may not use a variable above the formula's count`` () =
    match Cnf.create 2 [ [ literal 3 Polarity.Positive ] ] with
    | Error(CnfError.VariableOutOfRange refused) -> Assert.Equal(3, refused)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``a formula whose clauses alone overflow Section 3 is refused`` () =
    let clause = [ literal 1 Polarity.Positive ]

    match Cnf.create 1 (List.replicate 2_097_153 clause) with
    | Error(CnfError.FormulaTooLarge words) -> Assert.Equal(4_194_306L, words)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``DIMACS output keeps clause order and signs`` () =
    Assert.Equal("p cnf 3 3\n1 -2 0\n0\n3 0\n", Cnf.toDimacs (ofDimacs 3 [ [ 1; -2 ]; []; [ 3 ] ]))
