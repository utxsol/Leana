namespace Leana.TacticSandbox.Tests

open Leana.TacticContracts

/// Formulas of a small propositional logic.
type Formula =
    | Atom of string
    | Implies of Formula * Formula
    | And of Formula * Formula

type Hypothesis = { Id: HypId; Name: string; Type: Formula }

type Goal =
    { Id: GoalId
      Hypotheses: Hypothesis list
      Target: Formula }

/// A real, if small, proof-state host: tactics that run against it have to prove something.
/// It covers the propositional steps and a `Simp` whose rewriting doubles the term on every pass.
type PropositionalHost(meter: ITacticMeter, theorem: Formula, arguments: Formula list) =
    let expressions = ResizeArray<Formula>()
    let checkpoints = ResizeArray<Goal list>()
    let messages = ResizeArray<string>()
    let mutable nextId = 0u

    let freshId () : uint32 =
        nextId <- nextId + 1u
        nextId

    let mutable goals: Goal list =
        [ { Id = GoalId(freshId ())
            Hypotheses = []
            Target = theorem } ]

    let intern (formula: Formula) : ExprId =
        expressions.Add formula
        ExprId(uint32 (expressions.Count - 1))

    let formulaOf (ExprId id) : Formula option =
        if int64 id < int64 expressions.Count then Some expressions[int id] else None

    let findGoal (id: GoalId) : Goal option = goals |> List.tryFind (fun goal -> goal.Id = id)

    let findHypothesis (id: HypId) : Hypothesis option =
        goals |> List.collect _.Hypotheses |> List.tryFind (fun hypothesis -> hypothesis.Id = id)

    let failed (failure: TacticFailure) : TacticStatus = TacticStatus.Failed failure
    let inapplicable (reason: string) : TacticStatus = failed (TacticFailure.NotApplicable reason)

    let replace (goal: Goal) (subgoals: Goal list) : TacticStatus =
        goals <- goals |> List.collect (fun g -> if g.Id = goal.Id then subgoals else [ g ])
        TacticStatus.Succeeded

    let onGoal (id: GoalId) (step: Goal -> TacticStatus) : TacticStatus =
        match findGoal id with
        | Some goal -> step goal
        | None -> failed (TacticFailure.InvalidHandle HandleKind.Goal)

    let hypothesis (name: string) (formula: Formula) : Hypothesis =
        { Id = HypId(freshId ())
          Name = name
          Type = formula }

    let withTarget (goal: Goal) (target: Formula) : Goal =
        { goal with
            Id = GoalId(freshId ())
            Target = target }

    /// Rewrites `x` to `x and x` everywhere, so pass `n` costs `2^n` steps.
    let rec doubleEverywhere (stepsLeft: int64) (termSize: int64) : TacticStatus =
        if termSize > stepsLeft then
            failed (TacticFailure.LimitReached "simp step limit")
        else
            for _ in 1L .. termSize do
                meter.ConsumeFuel 1

            doubleEverywhere (stepsLeft - termSize) (termSize * 2L)

    let unsupported (goal: GoalId) : TacticStatus =
        onGoal goal (fun _ -> inapplicable "not part of propositional logic")

    member _.OpenGoals: Formula list = goals |> List.map _.Target
    member _.Messages: string list = List.ofSeq messages

    interface ITacticHost with
        member _.GoalCount() = goals.Length

        member _.GoalAt index =
            goals |> List.tryItem index |> Option.map _.Id |> Option.defaultValue GoalId.Missing

        member _.Target goal =
            findGoal goal |> Option.map (fun g -> intern g.Target) |> Option.defaultValue ExprId.Missing

        member _.HypothesisCount goal =
            findGoal goal |> Option.map _.Hypotheses.Length |> Option.defaultValue 0

        member _.HypothesisAt(goal, index) =
            findGoal goal
            |> Option.bind (fun g -> List.tryItem index g.Hypotheses)
            |> Option.map _.Id
            |> Option.defaultValue HypId.Missing

        member _.FindHypothesis(goal, name) =
            findGoal goal
            |> Option.bind (fun g -> List.tryFindBack (fun h -> h.Name = name) g.Hypotheses)
            |> Option.map _.Id
            |> Option.defaultValue HypId.Missing

        member _.TypeOf hypothesis =
            findHypothesis hypothesis |> Option.map (fun h -> intern h.Type) |> Option.defaultValue ExprId.Missing

        member _.ShapeOf expression =
            match formulaOf expression with
            | Some(Atom _) -> ExprShape.Variable
            | Some(Implies _) -> ExprShape.Pi
            | Some(And _) -> ExprShape.Inductive
            | None -> ExprShape.Unknown

        member _.ChildCount expression =
            match formulaOf expression with
            | Some(Implies _ | And _) -> 2
            | Some(Atom _)
            | None -> 0

        member _.ChildAt(expression, index) =
            match formulaOf expression, index with
            | Some(Implies(left, _) | And(left, _)), 0 -> intern left
            | Some(Implies(_, right) | And(_, right)), 1 -> intern right
            | (Some _ | None), _ -> ExprId.Missing

        member _.ExprArgument index =
            arguments |> List.tryItem index |> Option.map intern |> Option.defaultValue ExprId.Missing

        member _.RuleArgument _ = RuleId.Missing
        member _.RuleSetArgument index = if index = 0 then RuleSetId 0 else RuleSetId.Missing

        member _.Intro(goal, binderName) =
            onGoal goal (fun g ->
                match g.Target with
                | Implies(premise, conclusion) ->
                    let next = withTarget g conclusion
                    replace g [ { next with Hypotheses = g.Hypotheses @ [ hypothesis binderName premise ] } ]
                | Atom _
                | And _ -> inapplicable "the target is not an implication")

        member _.Assumption goal =
            onGoal goal (fun g ->
                if g.Hypotheses |> List.exists (fun h -> h.Type = g.Target) then
                    replace g []
                else
                    inapplicable "no hypothesis matches")

        member _.Split goal =
            onGoal goal (fun g ->
                match g.Target with
                | And(left, right) -> replace g [ withTarget g left; withTarget g right ]
                | Atom _
                | Implies _ -> inapplicable "the target is not a conjunction")

        member _.Destruct(goal, id) =
            onGoal goal (fun g ->
                match g.Hypotheses |> List.tryFind (fun h -> h.Id = id) with
                | Some { Name = name; Type = And(left, right) } ->
                    let fields = [ hypothesis $"{name}.1" left; hypothesis $"{name}.2" right ]
                    let others = g.Hypotheses |> List.filter (fun h -> h.Id <> id)
                    replace g [ { withTarget g g.Target with Hypotheses = others @ fields } ]
                | Some _ -> inapplicable "the hypothesis is not a conjunction"
                | None -> failed (TacticFailure.InvalidHandle HandleKind.Hypothesis))

        member _.Change(goal, newTarget) =
            onGoal goal (fun g ->
                match formulaOf newTarget with
                | Some formula when formula = g.Target -> TacticStatus.Succeeded
                | Some _ -> inapplicable "the targets differ"
                | None -> failed (TacticFailure.InvalidHandle HandleKind.Expression))

        member _.Simp(goal, rules, maxSteps) =
            onGoal goal (fun _ ->
                if rules = RuleSetId 0 then
                    doubleEverywhere (int64 maxSteps) 1L
                else
                    failed (TacticFailure.InvalidHandle HandleKind.RuleSet))

        member _.Exact(goal, _) = unsupported goal
        member _.Apply(goal, _) = unsupported goal
        member _.Cases(goal, _) = unsupported goal
        member _.Induction(goal, _) = unsupported goal
        member _.Contradiction goal = unsupported goal
        member _.Refl goal = unsupported goal
        member _.Rewrite(goal, _, _) = unsupported goal
        member _.Unfold(goal, _) = unsupported goal
        member _.SplitRegion(goal, _, _) = unsupported goal
        member _.FrameLinear goal = unsupported goal
        member _.ProveBounds goal = unsupported goal
        member _.ProveCu goal = unsupported goal
        member _.BvDecide goal = unsupported goal
        member _.SmtHint goal = unsupported goal

        member _.Checkpoint() =
            checkpoints.Add goals
            CheckpointId(uint32 (checkpoints.Count - 1))

        member _.Rollback(CheckpointId id) =
            if int64 id < int64 checkpoints.Count then
                goals <- checkpoints[int id]
                checkpoints.RemoveRange(int id + 1, checkpoints.Count - int id - 1)
                TacticStatus.Succeeded
            else
                failed (TacticFailure.InvalidHandle HandleKind.Checkpoint)

        member _.Trace message = messages.Add message
        member _.FailWith message = failed (TacticFailure.Raised message)
