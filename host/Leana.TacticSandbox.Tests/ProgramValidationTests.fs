module Leana.TacticSandbox.Tests.ProgramValidationTests

open Leana.TacticContracts
open Leana.TacticSandbox
open Leana.TacticSandbox.Tests.Programs
open Xunit

let private assertInvalid (expected: ProgramError) (source: TacticProgram) : unit =
    match TacticEngine.compile limits source with
    | Error(CompileError.InvalidProgram error) -> Assert.Equal(expected, error)
    | Error(CompileError.RejectedByGate rejection) -> Assert.Fail $"reached the gate: %A{rejection}"
    | Ok _ -> Assert.Fail "compiled"

let private step (step: Step) : TacticProgram = program (Tactic.Step step)

[<Fact>]
let ``a call to an undefined macro is refused`` () =
    assertInvalid (ProgramError.UnknownMacro(MacroName "missing")) (program (call "missing"))

[<Fact>]
let ``two macros with one name are refused`` () =
    let macros = [ MacroName "m", harmless; MacroName "m", harmless ]
    assertInvalid (ProgramError.DuplicateMacro(MacroName "m")) { Entry = harmless; Macros = macros }

[<Fact>]
let ``a million nested tactics are refused without overflowing the host stack`` () =
    let nested = Seq.fold (fun inner _ -> Tactic.Repeat(1, inner)) harmless (seq { 1..1_000_000 })
    assertInvalid (ProgramError.NestingTooDeep limits.MaxNestingDepth) (program nested)

[<Fact>]
let ``a million nested expressions are refused without overflowing the host stack`` () =
    let nested = Seq.fold (fun inner _ -> ExprRef.Child(inner, 0)) ExprRef.Target (seq { 1..1_000_000 })
    assertInvalid (ProgramError.NestingTooDeep limits.MaxNestingDepth) (step (Step.Exact nested))

[<Fact>]
let ``a small shared graph that unfolds to a huge tree is refused`` () =
    let doubled = Seq.fold (fun inner _ -> Tactic.Sequence [ inner; inner ]) harmless (seq { 1..60 })
    assertInvalid (ProgramError.ProgramTooLarge limits.MaxProgramNodes) (program doubled)

[<Theory>]
[<InlineData(0)>]
[<InlineData(-1)>]
let ``a loop needs at least one trip`` (trips: int) =
    assertInvalid (ProgramError.InvalidCount trips) (program (Tactic.Repeat(trips, harmless)))

[<Fact>]
let ``simp needs at least one step`` () =
    assertInvalid (ProgramError.InvalidCount 0) (step (Step.Simp(RuleSetArgument 0, 0)))

[<Fact>]
let ``negative argument positions are refused`` () =
    assertInvalid (ProgramError.InvalidIndex -1) (step (Step.Exact(ExprRef.Argument -1)))
    assertInvalid (ProgramError.InvalidIndex -2) (step (Step.Rewrite(RuleArgument -2, RewriteDirection.LeftToRight)))
    assertInvalid (ProgramError.InvalidIndex -3) (step (Step.Destruct(HypothesisRef.At -3)))

[<Fact>]
let ``empty and oversized names are refused`` () =
    let tooLong = limits.MaxTextLength + 1
    assertInvalid (ProgramError.InvalidText 0) (step (Step.Intro ""))
    assertInvalid (ProgramError.InvalidText tooLong) (step (Step.Intro(String.replicate tooLong "x")))

[<Fact>]
let ``enum values outside the contract are refused`` () =
    assertInvalid (ProgramError.InvalidEnum 99) (program (Tactic.WhenTarget(enum 99, harmless, harmless)))
    assertInvalid (ProgramError.InvalidEnum 7) (step (Step.Rewrite(RuleArgument 0, enum 7)))
