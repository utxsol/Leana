namespace Leana.TacticSandbox

open Leana.TacticContracts

/// Names one macro of a tactic program.
[<Struct>]
type MacroName = MacroName of string

/// 0-based position of a rewrite rule among the script's arguments.
[<Struct>]
type RuleArgument = RuleArgument of int

/// 0-based position of a rewrite set among the script's arguments.
[<Struct>]
type RuleSetArgument = RuleSetArgument of int

/// How a script refers to a hypothesis of the focused goal.
[<RequireQualifiedAccess>]
type HypothesisRef =
    | Named of name: string
    | At of index: int

/// How a script refers to an expression.
[<RequireQualifiedAccess>]
type ExprRef =
    /// An expression written in the script and elaborated by the host.
    | Argument of index: int
    /// The target of the focused goal.
    | Target
    | TypeOf of hypothesis: HypothesisRef
    | Child of parent: ExprRef * index: int

/// One `ITacticHost` operation on the focused goal, which is the first open one.
[<RequireQualifiedAccess>]
type Step =
    | Intro of binderName: string
    | Exact of proof: ExprRef
    | Apply of func: ExprRef
    | Split
    | Destruct of hypothesis: HypothesisRef
    | Cases of scrutinee: ExprRef
    | Induction of hypothesis: HypothesisRef
    | Assumption
    | Contradiction
    | Refl
    | Rewrite of rule: RuleArgument * direction: RewriteDirection
    | Simp of rules: RuleSetArgument * maxSteps: int
    | Unfold of definition: ExprRef
    | Change of newTarget: ExprRef
    | SplitRegion of region: HypothesisRef * offset: ExprRef
    | FrameLinear
    | ProveBounds
    | ProveCu
    | BvDecide
    | SmtHint

/// The restricted tactic language. It has no way to name a .NET type or member.
[<RequireQualifiedAccess>]
type Tactic =
    | Step of Step
    /// Runs tactics in order and stops at the first failure.
    | Sequence of Tactic list
    /// Runs the second tactic, from the original proof state, if the first fails.
    | OrElse of first: Tactic * second: Tactic
    /// Runs the body up to `maxTrips` times. A failed trip is undone and ends the loop with success.
    | Repeat of maxTrips: int * body: Tactic
    /// Branches on the shape of the focused goal's target.
    | WhenTarget of shape: ExprShape * matches: Tactic * otherwise: Tactic
    /// Calls a macro. Macros may call each other and themselves.
    | Call of macro: MacroName
    | Trace of message: string
    | FailWith of message: string

/// A tactic script: an entry tactic and the macros it may call.
type TacticProgram =
    { Entry: Tactic
      Macros: (MacroName * Tactic) list }
