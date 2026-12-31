namespace Leana.TacticSandbox

open System
open Leana.TacticContracts

/// Why a tactic program was refused before any CIL was emitted.
[<RequireQualifiedAccess>]
type ProgramError =
    | DuplicateMacro of MacroName
    | UnknownMacro of MacroName
    | NestingTooDeep of limit: int
    | ProgramTooLarge of limit: int
    | InvalidText of length: int
    | InvalidIndex of index: int
    | InvalidCount of count: int
    | InvalidEnum of value: int

module ProgramValidation =

    /// A program whose size, names, counts and macro calls are all known to be legal.
    type ValidatedProgram = private Validated of TacticProgram

    let internal contents (Validated program) : TacticProgram = program

    [<RequireQualifiedAccess>]
    type private Node =
        | Tactic of Tactic
        | Expression of ExprRef
        | Hypothesis of HypothesisRef

    let private stepChildren (step: Step) : Node list =
        match step with
        | Step.Exact e
        | Step.Apply e
        | Step.Cases e
        | Step.Unfold e
        | Step.Change e -> [ Node.Expression e ]
        | Step.Destruct h
        | Step.Induction h -> [ Node.Hypothesis h ]
        | Step.SplitRegion(h, e) -> [ Node.Hypothesis h; Node.Expression e ]
        | Step.Intro _
        | Step.Rewrite _
        | Step.Simp _
        | Step.Split
        | Step.Assumption
        | Step.Contradiction
        | Step.Refl
        | Step.FrameLinear
        | Step.ProveBounds
        | Step.ProveCu
        | Step.BvDecide
        | Step.SmtHint -> []

    let private children (node: Node) : Node list =
        match node with
        | Node.Tactic(Tactic.Step step) -> stepChildren step
        | Node.Tactic(Tactic.Sequence tactics) -> tactics |> List.map Node.Tactic
        | Node.Tactic(Tactic.OrElse(a, b))
        | Node.Tactic(Tactic.WhenTarget(_, a, b)) -> [ Node.Tactic a; Node.Tactic b ]
        | Node.Tactic(Tactic.Repeat(_, body)) -> [ Node.Tactic body ]
        | Node.Tactic(Tactic.Call _ | Tactic.Trace _ | Tactic.FailWith _) -> []
        | Node.Expression(ExprRef.TypeOf hypothesis) -> [ Node.Hypothesis hypothesis ]
        | Node.Expression(ExprRef.Child(parent, _)) -> [ Node.Expression parent ]
        | Node.Expression(ExprRef.Argument _ | ExprRef.Target) -> []
        | Node.Hypothesis _ -> []

    let private checkText (limits: SandboxLimits) (text: string) : Result<unit, ProgramError> =
        if text.Length >= 1 && text.Length <= limits.MaxTextLength then
            Ok()
        else
            Error(ProgramError.InvalidText text.Length)

    let private checkIndex (index: int) : Result<unit, ProgramError> =
        if index >= 0 then Ok() else Error(ProgramError.InvalidIndex index)

    let private checkCount (count: int) : Result<unit, ProgramError> =
        if count >= 1 then Ok() else Error(ProgramError.InvalidCount count)

    let private checkEnum (value: 'E) : Result<unit, ProgramError> when 'E: enum<int> and 'E: struct and 'E :> Enum and 'E: (new: unit -> 'E) =
        if Enum.IsDefined value then Ok() else Error(ProgramError.InvalidEnum(LanguagePrimitives.EnumToValue value))

    let private checkStep (limits: SandboxLimits) (step: Step) : Result<unit, ProgramError> =
        match step with
        | Step.Intro name -> checkText limits name
        | Step.Rewrite(RuleArgument index, direction) ->
            checkIndex index |> Result.bind (fun () -> checkEnum direction)
        | Step.Simp(RuleSetArgument index, maxSteps) ->
            checkIndex index |> Result.bind (fun () -> checkCount maxSteps)
        | Step.Exact _
        | Step.Apply _
        | Step.Split
        | Step.Destruct _
        | Step.Cases _
        | Step.Induction _
        | Step.Assumption
        | Step.Contradiction
        | Step.Refl
        | Step.Unfold _
        | Step.Change _
        | Step.SplitRegion _
        | Step.FrameLinear
        | Step.ProveBounds
        | Step.ProveCu
        | Step.BvDecide
        | Step.SmtHint -> Ok()

    let private checkNode (limits: SandboxLimits) (macros: Set<MacroName>) (node: Node) : Result<unit, ProgramError> =
        match node with
        | Node.Tactic(Tactic.Step step) -> checkStep limits step
        | Node.Tactic(Tactic.Repeat(maxTrips, _)) -> checkCount maxTrips
        | Node.Tactic(Tactic.WhenTarget(shape, _, _)) -> checkEnum shape
        | Node.Tactic(Tactic.Trace message | Tactic.FailWith message) -> checkText limits message
        | Node.Tactic(Tactic.Call macro) ->
            if macros.Contains macro then Ok() else Error(ProgramError.UnknownMacro macro)
        | Node.Tactic(Tactic.Sequence _ | Tactic.OrElse _) -> Ok()
        | Node.Expression(ExprRef.Argument index | ExprRef.Child(_, index)) -> checkIndex index
        | Node.Expression(ExprRef.Target | ExprRef.TypeOf _) -> Ok()
        | Node.Hypothesis(HypothesisRef.Named name) -> checkText limits name
        | Node.Hypothesis(HypothesisRef.At index) -> checkIndex index

    /// Walks the program with an explicit work list, so a hostile nesting depth cannot overflow the host's stack.
    let rec private walk limits macros (visited: int) (pending: struct (int * Node) list) : Result<unit, ProgramError> =
        match pending with
        | [] -> Ok()
        | _ when visited >= limits.MaxProgramNodes -> Error(ProgramError.ProgramTooLarge limits.MaxProgramNodes)
        | struct (depth, _) :: _ when depth > limits.MaxNestingDepth ->
            Error(ProgramError.NestingTooDeep limits.MaxNestingDepth)
        | struct (depth, node) :: rest ->
            match checkNode limits macros node with
            | Error error -> Error error
            | Ok() ->
                let next = children node |> List.map (fun child -> struct (depth + 1, child))
                walk limits macros (visited + 1) (next @ rest)

    /// Checks a program against the limits and resolves every macro call.
    let validate (limits: SandboxLimits) (program: TacticProgram) : Result<ValidatedProgram, ProgramError> =
        let names = program.Macros |> List.map fst

        match names |> List.countBy id |> List.tryFind (fun (_, count) -> count > 1) with
        | Some(name, _) -> Error(ProgramError.DuplicateMacro name)
        | None ->
            program.Entry :: List.map snd program.Macros
            |> List.map (fun tactic -> struct (1, Node.Tactic tactic))
            |> walk limits (Set.ofList names) 0
            |> Result.map (fun () -> Validated program)
