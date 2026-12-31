/// Positive controls: legitimate tactics compile, pass the gate and do what they say.
module Leana.TacticSandbox.Tests.TacticEngineTests

open System.Threading
open Leana.TacticContracts
open Leana.TacticSandbox
open Leana.TacticSandbox.Tests.Programs
open Xunit

let private a, b, c = Atom "a", Atom "b", Atom "c"

/// Proves a theorem and returns the outcome with whatever goals are left.
let private prove (theorem: Formula) (source: TacticProgram) =
    task {
        let mutable host = ValueNone

        let createHost (meter: ITacticMeter) : ITacticHost =
            let created = PropositionalHost(meter, theorem, [])
            host <- ValueSome created
            created

        let! run = runWith limits source createHost
        return run.Outcome, host.Value.OpenGoals
    }

let private succeeded = TacticOutcome.Finished TacticStatus.Succeeded
let private step (step: Step) : Tactic = Tactic.Step step

[<Fact>]
let ``a tactic proves that conjunction commutes`` () =
    task {
        let script =
            Tactic.Sequence
                [ step (Step.Intro "h")
                  step (Step.Destruct(HypothesisRef.Named "h"))
                  step Step.Split
                  Tactic.Repeat(2, step Step.Assumption) ]

        let! outcome, goals = prove (Implies(And(a, b), And(b, a))) (program script)
        Assert.Equal(succeeded, outcome)
        Assert.Empty goals
    }

[<Fact>]
let ``recursive macros and target inspection prove a nested theorem`` () =
    task {
        let auto =
            Tactic.WhenTarget(
                ExprShape.Pi,
                Tactic.Sequence [ step (Step.Intro "h"); call "auto" ],
                Tactic.WhenTarget(
                    ExprShape.Inductive,
                    Tactic.Sequence [ step Step.Split; call "auto"; call "auto" ],
                    step Step.Assumption
                )
            )

        let theorem = Implies(a, Implies(b, Implies(c, And(And(c, a), And(b, a)))))
        let! outcome, goals = prove theorem { Entry = call "auto"; Macros = [ MacroName "auto", auto ] }
        Assert.Equal(succeeded, outcome)
        Assert.Empty goals
    }

[<Fact>]
let ``a false theorem is not proved and the failure reason reaches the caller`` () =
    task {
        let script = Tactic.Sequence [ step (Step.Intro "h"); step Step.Assumption; harmless ]
        let! outcome, goals = prove (Implies(a, b)) (program script)
        let reason = TacticFailure.NotApplicable "no hypothesis matches"
        Assert.Equal(TacticOutcome.Finished(TacticStatus.Failed reason), outcome)
        Assert.Equal<Formula list>([ b ], goals)
    }

[<Fact>]
let ``orelse undoes the first branch before it runs the second`` () =
    task {
        let first = Tactic.Sequence [ step Step.Split; Tactic.FailWith "give up" ]
        let! outcome, goals = prove (And(a, b)) (program (Tactic.OrElse(first, harmless)))
        Assert.Equal(succeeded, outcome)
        Assert.Equal<Formula list>([ And(a, b) ], goals)
    }

[<Fact>]
let ``repeat undoes the trip that fails and then succeeds`` () =
    task {
        let trip = Tactic.Sequence [ step (Step.Intro "h"); step (Step.Intro "g") ]
        let! outcome, goals = prove (Implies(a, Implies(b, Implies(c, a)))) (program (Tactic.Repeat(10, trip)))
        Assert.Equal(succeeded, outcome)
        Assert.Equal<Formula list>([ Implies(c, a) ], goals)
    }

let private runScripted (tactic: Tactic) =
    task {
        let host = ScriptedHost()
        let! run = runWith limits (program tactic) (fun _ -> host)
        return run, host.Calls
    }

[<Fact>]
let ``repeat runs its body exactly as many times as asked`` () =
    task {
        let! run, calls = runScripted (Tactic.Repeat(7, harmless))
        Assert.Equal(succeeded, run.Outcome)
        Assert.Equal(7, calls |> List.filter ((=) "Trace step") |> List.length)
        Assert.Equal(1L + 7L, run.FuelUsed)
    }

/// Every step, with the host calls it must make on goal 100 (the scripted host's first goal).
let private stepCalls: (Step * string list) list =
    [ Step.Intro "x", [ "Intro 100 x" ]
      Step.Exact(ExprRef.Argument 4), [ "ExprArgument 4"; "Exact 100 203" ]
      Step.Apply ExprRef.Target, [ "Target 100"; "Apply 100 200" ]
      Step.Split, [ "Split 100" ]
      Step.Destruct(HypothesisRef.Named "h"), [ "FindHypothesis 100 h"; "Destruct 100 301" ]
      Step.Cases(ExprRef.TypeOf(HypothesisRef.At 2)), [ "HypothesisAt 100 2"; "TypeOf 300"; "Cases 100 201" ]
      Step.Induction(HypothesisRef.At 0), [ "HypothesisAt 100 0"; "Induction 100 300" ]
      Step.Assumption, [ "Assumption 100" ]
      Step.Contradiction, [ "Contradiction 100" ]
      Step.Refl, [ "Refl 100" ]
      Step.Rewrite(RuleArgument 3, RewriteDirection.RightToLeft), [ "RuleArgument 3"; "Rewrite 100 400 RightToLeft" ]
      Step.Simp(RuleSetArgument 1, 50), [ "RuleSetArgument 1"; "Simp 100 500 50" ]
      Step.Unfold(ExprRef.Child(ExprRef.Target, 1)), [ "Target 100"; "ChildAt 200 1"; "Unfold 100 202" ]
      Step.Change(ExprRef.Argument 0), [ "ExprArgument 0"; "Change 100 203" ]
      Step.SplitRegion(HypothesisRef.Named "r", ExprRef.Argument 1),
      [ "FindHypothesis 100 r"; "ExprArgument 1"; "SplitRegion 100 301 203" ]
      Step.FrameLinear, [ "FrameLinear 100" ]
      Step.ProveBounds, [ "ProveBounds 100" ]
      Step.ProveCu, [ "ProveCu 100" ]
      Step.BvDecide, [ "BvDecide 100" ]
      Step.SmtHint, [ "SmtHint 100" ] ]

[<Fact>]
let ``every step calls its host operation with the right arguments`` () =
    task {
        for source, expected in stepCalls do
            let! run, calls = runScripted (step source)
            Assert.Equal(succeeded, run.Outcome)
            Assert.Equal<string list>(expected, calls)
    }

[<Fact>]
let ``a host exception is reported as a fault and does not escape`` () =
    task {
        let createHost (_: ITacticMeter) : ITacticHost = ScriptedHost(fun _ -> failwith "host bug")
        let! run = runWith limits (program (step Step.Refl)) createHost
        Assert.Equal(TacticOutcome.Faulted("Exception", "host bug"), run.Outcome)
    }

[<Fact>]
let ``a run that is cancelled before it starts makes no host calls`` () =
    task {
        let host = ScriptedHost()
        let! run = TacticEngine.runAsync (fun _ -> host) (compileWith limits (program harmless)) (CancellationToken true)
        assertAborted TacticAbort.Cancelled run
        Assert.Empty host.Calls
    }

[<Fact>]
let ``a program whose code exceeds the size limit is rejected by the gate`` () =
    let large = Tactic.Sequence(List.replicate 5_000 harmless)

    match TacticEngine.compile limits (program large) with
    | Error(CompileError.RejectedByGate(GateRejection.MetadataScan [ GateViolation.ForbiddenMethod("Run", _) ])) -> ()
    | other -> Assert.Fail $"%A{other}"
