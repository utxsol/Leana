/// One rejecting case per structure, SSA, type and loop rule.
module Leana.LLIR.Tests.ValueRuleTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

let private identity: Function = straight [ bv64 ] (Single bv64) [] (ret [ use' 0 ])

// ---- Structure ----

[<Fact>]
let ``duplicate function ids and names are rejected`` () =
    rejects (DuplicateFunction(FunctionId 0)) (moduleOf [ identity; identity ])
    let twin = { identity with Id = FunctionId 1 }
    rejects (DuplicateFunctionName "f0") (moduleOf [ identity; twin ])

[<Theory>]
[<InlineData("")>]
[<InlineData("1f")>]
[<InlineData("f-1")>]
let ``a function name must be a symbol name`` (name: string) =
    rejectsFunction (InvalidFunctionName name) { identity with Name = name }

[<Fact>]
let ``a function needs a block`` () =
    rejectsFunction FunctionWithoutBlocks { identity with Blocks = [] }

[<Fact>]
let ``duplicate blocks and values are rejected`` () =
    let entry = identity.Blocks.Head
    rejectsFunction DuplicateBlock { identity with Blocks = [ entry; entry ] }

    straight [ bv64 ] (Single bv64) [ Binary(v 0, Alu64, Add, use' 0, lit 1UL) ] (ret [ use' 0 ])
    |> rejectsFunction DuplicateValue

[<Fact>]
let ``edges must target known blocks and every block must be reachable`` () =
    straight [] (Single bv64) [] (Branch(goto 7 [ use' Cu ]))
    |> rejectsFunction (UnknownBlock(bb 7))

    let island = block 1 [ param 5 CuToken ] [] (Return([ lit 0UL ], v 5))
    rejectsFunction UnreachableBlock { identity with Blocks = identity.Blocks @ [ island ] }

[<Fact>]
let ``the entry block takes the parameters and nothing jumps to it`` () =
    rejectsFunction EntryParametersMismatch { identity with Parameters = [ bv32 ] }

    straight [ bv64 ] (Single bv64) [] (Branch(goto 0 [ use' 0; use' Cu ]))
    |> rejectsFunction EntryBlockHasPredecessor

[<Fact>]
let ``a compute-unit token cannot be returned`` () =
    rejectsFunction (NotASignatureType CuToken) { identity with Returns = Single CuToken }

// ---- SSA dominance and types ----

[<Fact>]
let ``an undefined value is rejected`` () =
    straight [] (Single bv64) [] (ret [ use' 42 ]) |> rejectsFunction UndefinedValue

[<Fact>]
let ``a use before its definition is rejected`` () =
    straight
        [ bv64 ]
        (Single bv64)
        [ Binary(v 1, Alu64, Add, use' 2, lit 1UL); Binary(v 2, Alu64, Add, use' 0, lit 1UL) ]
        (ret [ use' 1 ])
    |> rejectsFunction DefinitionDoesNotDominateUse

[<Fact>]
let ``a value from one arm cannot be used after the merge`` () =
    func
        0
        [ bv64 ]
        (Single bv64)
        [ block
              0
              [ param 0 bv64; param 1 CuToken ]
              []
              (BranchIf(when64 Eq (use' 0) (lit 0UL), goto 1 [ use' 1 ], goto 2 [ use' 1 ]))
          block 1 [ param 2 CuToken ] [ Binary(v 3, Alu64, Add, use' 0, lit 1UL) ] (Branch(goto 2 [ use' 2 ]))
          block 2 [ param 4 CuToken ] [] (Return([ use' 3 ], v 4)) ]
    |> rejectsFunction DefinitionDoesNotDominateUse

[<Fact>]
let ``operand types must match`` () =
    straight [ bv32 ] (Single bv64) [ Binary(v 1, Alu64, Add, use' 0, lit 1UL) ] (ret [ use' 1 ])
    |> rejectsFunction (TypeMismatch(bv64, bv32))

[<Fact>]
let ``a region is needed where a region is read`` () =
    straight [ bv64 ] (Single bv64) [ load64 1 2 0 (lit 0UL) ] (ret [ use' 1 ])
    |> rejectsFunction (ExpectedRegion bv64)

[<Fact>]
let ``a literal must fit its width and cannot be a region`` () =
    straight [ bv32 ] (Single bv32) [ Binary(v 1, Alu32, Add, use' 0, lit 0x1_0000_0000UL) ] (ret [ use' 1 ])
    |> rejectsFunction (LiteralTooWide(0x1_0000_0000UL, Bits32))

    straight [] (Single rw64) [] (ret [ lit 0UL ])
    |> rejectsFunction (NotALiteralType rw64)

[<Fact>]
let ``zext must widen and trunc must narrow`` () =
    straight [ bv64 ] (Single bv64) [ ZeroExtend(v 1, v 0) ] (ret [ use' 1 ])
    |> rejectsFunction NotAWideningOrNarrowing

    straight [ bv32 ] (Single bv32) [ Truncate(v 1, Bits32, v 0) ] (ret [ use' 1 ])
    |> rejectsFunction NotAWideningOrNarrowing

    straight [ rw64 ] (Single bv64) [ ZeroExtend(v 1, v 0) ] (ret [ use' 1 ])
    |> rejectsFunction (ExpectedScalar rw64)

[<Fact>]
let ``edge arguments, call arguments and results are counted`` () =
    func
        0
        []
        (Single bv64)
        [ block 0 [ param 0 CuToken ] [] (Branch(goto 1 [ use' 0; lit 1UL ]))
          block 1 [ param 1 CuToken ] [] (Return([ lit 0UL ], v 1)) ]
    |> rejectsFunction (EdgeArgumentCount(1, 2))

    let caller arguments results =
        let call =
            CallDirect
                { Results = results
                  Callee = FunctionId 0
                  Arguments = arguments
                  Cu = cuFrom Cu 91 }

        { straight [ bv64 ] (Single bv64) [ call ] (Return([ use' 0 ], v 91)) with
            Id = FunctionId 1
            Name = "caller" }

    rejects (ArgumentCount(1, 0)) (moduleOf [ identity; caller [] [ v 5 ] ])
    rejects (ResultCount(1, 2)) (moduleOf [ identity; caller [ use' 0 ] [ v 5; v 6 ] ])
    rejects (UnknownFunction(FunctionId 0)) (moduleOf [ caller [ use' 0 ] [ v 5 ] ])

[<Fact>]
let ``an unproven divisor is rejected`` () =
    for operator in [ UDivNz; URemNz ] do
        for divisor in [ use' 1; lit 0UL ] do
            straight [ bv64; bv64 ] (Single bv64) [ Binary(v 2, Alu64, operator, use' 0, divisor) ] (ret [ use' 2 ])
            |> rejectsFunction DivisorMayBeZero

[<Fact>]
let ``a guard on the wrong arm does not prove a divisor`` () =
    func
        0
        [ bv64 ]
        (Single bv64)
        [ block
              0
              [ param 0 bv64; param 1 CuToken ]
              []
              (BranchIf(when64 Eq (use' 0) (lit 0UL), goto 1 [ use' 1 ], goto 2 [ use' 1 ]))
          block 1 [ param 2 CuToken ] [ Binary(v 3, Alu64, UDivNz, lit 1UL, use' 0) ] (Return([ use' 3 ], v 2))
          block 2 [ param 4 CuToken ] [] (Return([ lit 0UL ], v 4)) ]
    |> rejectsFunction DivisorMayBeZero

/// Divides by value 0 where `0 cmp 1` is known to hold.
let private dividingUnder (comparison: Comparison) (left: Operand) (right: Operand) : Function =
    func
        0
        [ bv64 ]
        (Single bv64)
        [ block
              0
              [ param 0 bv64; param 1 CuToken ]
              []
              (BranchIf(when64 comparison left right, goto 1 [ use' 1 ], goto 2 [ use' 1 ]))
          block 1 [ param 2 CuToken ] [ Binary(v 3, Alu64, UDivNz, lit 1UL, use' 0) ] (Return([ use' 3 ], v 2))
          block 2 [ param 4 CuToken ] [] (Return([ lit 0UL ], v 4)) ]

/// Every way a comparison with a literal shows that a value is not zero, in either order.
[<Fact>]
let ``a guard proves a divisor in each form that implies it`` () =
    let value, zero, five = use' 0, lit 0UL, lit 5UL

    for comparison, left, right in
        [ Ne, value, zero
          Ne, zero, value
          UGt, value, zero
          ULt, zero, value
          UGe, value, five
          Eq, value, five ] do
        acceptsFunction (dividingUnder comparison left right)

    for comparison, left, right in
        [ Ne, value, five
          UGt, zero, value
          ULt, value, five
          UGe, value, zero
          UGe, five, value
          Eq, value, zero
          Eq, five, value
          ULe, value, five
          SGt, value, five ] do
        rejectsFunction DivisorMayBeZero (dividingUnder comparison left right)

// ---- Loops ----

[<Fact>]
let ``a backward branch must be br_loop_back`` () =
    func
        0
        []
        (Single bv64)
        [ block 0 [ param 0 CuToken ] [] (Branch(goto 1 [ use' 0 ]))
          block 1 [ param 1 CuToken ] [] (Branch(goto 2 [ use' 1 ]))
          block
              2
              [ param 2 CuToken ]
              []
              (BranchIf(when64 Eq (lit 0UL) (lit 0UL), goto 1 [ use' 2 ], goto 3 [ use' 2 ]))
          block 3 [ param 3 CuToken ] [] (Return([ lit 0UL ], v 3)) ]
    |> rejectsFunction (UnannotatedBackEdge(bb 1))

let private rewriteLatch (change: LoopBack -> LoopBack) (loop: Function) : Function =
    let rewrite (item: Block) =
        match item.Terminator with
        | BranchLoopBack latch ->
            { item with
                Terminator = BranchLoopBack(change latch) }
        | Branch _
        | BranchIf _
        | Return _
        | TrapAbort _ -> item

    { loop with
        Blocks = loop.Blocks |> List.map rewrite }

[<Fact>]
let ``a loop header must strictly dominate its latch`` () =
    countedLoop 10u 0UL 1UL 10UL
    |> rewriteLatch (fun latch ->
        { latch with
            Header = goto 2 [ use' 5 ] })
    |> rejectsFunction (LoopHeaderDoesNotDominate(bb 2))

[<Fact>]
let ``a loop may not claim zero or too few trips`` () =
    rejectsFunction LoopTripsZero (countedLoop 0u 0UL 1UL 10UL)
    rejectsFunction (LoopBoundUnderstated(9u, 10UL)) (countedLoop 9u 0UL 1UL 10UL)
    rejectsFunction (LoopBoundUnderstated(3u, 4UL)) (countedLoop 3u 0UL 3UL 10UL)

[<Fact>]
let ``a loop whose trip count cannot be derived is rejected`` () =
    rejectsFunction LoopBoundNotJustified (countedLoop 10u 0UL 0UL 10UL)
    // The counter would wrap past the limit and never stop.
    rejectsFunction LoopBoundNotJustified (countedLoop 10u 0UL 2UL System.UInt64.MaxValue)

    countedLoop 10u 0UL 1UL 10UL
    |> rewriteLatch (fun latch ->
        { latch with
            Condition = when64 Ne (use' 3) (lit 10UL) })
    |> rejectsFunction LoopBoundNotJustified
