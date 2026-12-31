namespace Leana.TacticSandbox.Tests

open System
open Leana.TacticContracts

/// Writes down the calls it receives and gives fixed answers. Lookups return recognisable handles.
type ScriptedHost(answer: string -> TacticStatus) =
    /// Endless tactics must not fill the memory of the test process.
    let maxRecordedCalls = 1_000
    let calls = ResizeArray<string>()

    let record (call: string) : unit =
        if calls.Count < maxRecordedCalls then
            calls.Add call

    let step (call: string) : TacticStatus =
        record call
        answer call

    let look (call: string) (result: 'T) : 'T =
        record call
        result

    new() = ScriptedHost(fun _ -> TacticStatus.Succeeded)

    member _.Calls: string list = List.ofSeq calls

    interface ITacticHost with
        member _.GoalCount() = look "GoalCount" 1
        member _.GoalAt index = GoalId(uint32 index + 100u)
        member _.Target(GoalId goal) = look $"Target {goal}" (ExprId 200u)
        member _.HypothesisCount(GoalId goal) = look $"HypothesisCount {goal}" 1
        member _.HypothesisAt(GoalId goal, index) = look $"HypothesisAt {goal} {index}" (HypId 300u)
        member _.FindHypothesis(GoalId goal, name) = look $"FindHypothesis {goal} {name}" (HypId 301u)
        member _.TypeOf(HypId hypothesis) = look $"TypeOf {hypothesis}" (ExprId 201u)
        member _.ShapeOf(ExprId expression) = look $"ShapeOf {expression}" ExprShape.Pi
        member _.ChildCount(ExprId expression) = look $"ChildCount {expression}" 2
        member _.ChildAt(ExprId expression, index) = look $"ChildAt {expression} {index}" (ExprId 202u)
        member _.ExprArgument index = look $"ExprArgument {index}" (ExprId 203u)
        member _.RuleArgument index = look $"RuleArgument {index}" (RuleId 400)
        member _.RuleSetArgument index = look $"RuleSetArgument {index}" (RuleSetId 500)
        member _.Intro(GoalId goal, name) = step $"Intro {goal} {name}"
        member _.Exact(GoalId goal, ExprId proof) = step $"Exact {goal} {proof}"
        member _.Apply(GoalId goal, ExprId func) = step $"Apply {goal} {func}"
        member _.Split(GoalId goal) = step $"Split {goal}"
        member _.Destruct(GoalId goal, HypId hypothesis) = step $"Destruct {goal} {hypothesis}"
        member _.Cases(GoalId goal, ExprId scrutinee) = step $"Cases {goal} {scrutinee}"
        member _.Induction(GoalId goal, HypId hypothesis) = step $"Induction {goal} {hypothesis}"
        member _.Assumption(GoalId goal) = step $"Assumption {goal}"
        member _.Contradiction(GoalId goal) = step $"Contradiction {goal}"
        member _.Refl(GoalId goal) = step $"Refl {goal}"
        member _.Rewrite(GoalId goal, RuleId rule, direction) = step $"Rewrite {goal} {rule} {direction}"
        member _.Simp(GoalId goal, RuleSetId rules, maxSteps) = step $"Simp {goal} {rules} {maxSteps}"
        member _.Unfold(GoalId goal, ExprId definition) = step $"Unfold {goal} {definition}"
        member _.Change(GoalId goal, ExprId newTarget) = step $"Change {goal} {newTarget}"

        member _.SplitRegion(GoalId goal, HypId region, ExprId offset) =
            step $"SplitRegion {goal} {region} {offset}"

        member _.FrameLinear(GoalId goal) = step $"FrameLinear {goal}"
        member _.ProveBounds(GoalId goal) = step $"ProveBounds {goal}"
        member _.ProveCu(GoalId goal) = step $"ProveCu {goal}"
        member _.BvDecide(GoalId goal) = step $"BvDecide {goal}"
        member _.SmtHint(GoalId goal) = step $"SmtHint {goal}"
        member _.Checkpoint() = look "Checkpoint" (CheckpointId 600u)
        member _.Rollback(CheckpointId checkpoint) = look $"Rollback {checkpoint}" TacticStatus.Succeeded
        member _.Trace message = record $"Trace {message}"

        member _.FailWith message =
            record $"FailWith {message}"
            TacticStatus.Failed(TacticFailure.Raised message)

/// A meter with no limits, for running code outside the sandbox.
type UnlimitedMeter() =
    interface ITacticMeter with
        member _.ConsumeFuel amount = ArgumentOutOfRangeException.ThrowIfLessThan(amount, 1)
        member _.EnterCall() = ()
        member _.LeaveCall() = ()
