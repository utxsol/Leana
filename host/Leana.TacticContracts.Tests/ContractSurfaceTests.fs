module Leana.TacticContracts.Tests.ContractSurfaceTests

open System
open System.Reflection
open Leana.TacticContracts
open Xunit

let private render (method: MethodInfo) : string =
    let parameters =
        method.GetParameters() |> Array.map (fun p -> p.ParameterType.Name) |> String.concat ", "

    $"{method.Name}({parameters}): {method.ReturnType.Name}"

let private surfaceOf (contract: Type) : string list =
    contract.GetMethods() |> Array.map render |> Array.sort |> Array.toList

/// The `ITacticHost` surface that freezes at Gate G1. Changing it is a contract change.
let private frozenHostSurface =
    [ "Apply(GoalId, ExprId): TacticStatus"
      "Assumption(GoalId): TacticStatus"
      "BvDecide(GoalId): TacticStatus"
      "Cases(GoalId, ExprId): TacticStatus"
      "Change(GoalId, ExprId): TacticStatus"
      "Checkpoint(): CheckpointId"
      "ChildAt(ExprId, Int32): ExprId"
      "ChildCount(ExprId): Int32"
      "Contradiction(GoalId): TacticStatus"
      "Destruct(GoalId, HypId): TacticStatus"
      "Exact(GoalId, ExprId): TacticStatus"
      "ExprArgument(Int32): ExprId"
      "FailWith(String): TacticStatus"
      "FindHypothesis(GoalId, String): HypId"
      "FrameLinear(GoalId): TacticStatus"
      "GoalAt(Int32): GoalId"
      "GoalCount(): Int32"
      "HypothesisAt(GoalId, Int32): HypId"
      "HypothesisCount(GoalId): Int32"
      "Induction(GoalId, HypId): TacticStatus"
      "Intro(GoalId, String): TacticStatus"
      "ProveBounds(GoalId): TacticStatus"
      "ProveCu(GoalId): TacticStatus"
      "Refl(GoalId): TacticStatus"
      "Rewrite(GoalId, RuleId, RewriteDirection): TacticStatus"
      "Rollback(CheckpointId): TacticStatus"
      "RuleArgument(Int32): RuleId"
      "RuleSetArgument(Int32): RuleSetId"
      "ShapeOf(ExprId): ExprShape"
      "Simp(GoalId, RuleSetId, Int32): TacticStatus"
      "SmtHint(GoalId): TacticStatus"
      "Split(GoalId): TacticStatus"
      "SplitRegion(GoalId, HypId, ExprId): TacticStatus"
      "Target(GoalId): ExprId"
      "Trace(String): Void"
      "TypeOf(HypId): ExprId"
      "Unfold(GoalId, ExprId): TacticStatus" ]

let private frozenMeterSurface =
    [ "ConsumeFuel(Int32): Void"; "EnterCall(): Void"; "LeaveCall(): Void" ]

[<Fact>]
let ``ITacticHost has exactly the frozen members`` () =
    Assert.Equal<string list>(frozenHostSurface, surfaceOf typeof<ITacticHost>)

[<Fact>]
let ``ITacticMeter has exactly the frozen members`` () =
    Assert.Equal<string list>(frozenMeterSurface, surfaceOf typeof<ITacticMeter>)

[<Fact>]
let ``contract signatures use only plain primitives and contract value types`` () =
    let primitives = [ typeof<Void>; typeof<int32>; typeof<string> ]

    let isAllowed (candidate: Type) =
        List.contains candidate primitives
        || (candidate.Assembly = typeof<ITacticHost>.Assembly && candidate.IsValueType)

    let used =
        [ typeof<ITacticHost>; typeof<ITacticMeter> ]
        |> List.collect (fun contract -> contract.GetMethods() |> Array.toList)
        |> List.collect (fun m ->
            m.ReturnType :: [ for p in m.GetParameters() -> p.ParameterType ])

    Assert.Empty(used |> List.filter (isAllowed >> not))

[<Fact>]
let ``only a succeeded status reports success`` () =
    Assert.True(TacticStatus.HasSucceeded TacticStatus.Succeeded)
    Assert.False(TacticStatus.HasSucceeded(TacticStatus.Failed(TacticFailure.Raised "no")))

[<Fact>]
let ``expression shapes carry the kcert node tag numbers`` () =
    let tags = Enum.GetValues<ExprShape>() |> Array.map int |> Array.toList
    Assert.Equal<int list>([ 0..13 ], tags)
    Assert.Equal(0x0A, int ExprShape.LinearRegion)
    Assert.Equal(0x0D, int ExprShape.SbpfAnchor)
