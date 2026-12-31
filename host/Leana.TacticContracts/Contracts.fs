namespace Leana.TacticContracts

/// Names one open goal. Opaque to tactics: the gate allows no way to build or read the number.
[<Struct>]
type GoalId =
    | GoalId of value: uint32

    /// The handle returned when a lookup finds nothing. Every operation given it fails.
    static member Missing = GoalId System.UInt32.MaxValue

/// Names one unverified expression in the host's proof-state arena.
[<Struct>]
type ExprId =
    | ExprId of value: uint32

    /// The handle returned when a lookup finds nothing. Every operation given it fails.
    static member Missing = ExprId System.UInt32.MaxValue

/// Names one hypothesis of one goal's local context.
[<Struct>]
type HypId =
    | HypId of value: uint32

    /// The handle returned when a lookup finds nothing. Every operation given it fails.
    static member Missing = HypId System.UInt32.MaxValue

/// Names one rewrite rule. Negative values are never valid.
[<Struct>]
type RuleId =
    | RuleId of value: int32

    /// The handle returned when a lookup finds nothing. Every operation given it fails.
    static member Missing = RuleId -1

/// Names one bounded set of rewrite rules. Negative values are never valid.
[<Struct>]
type RuleSetId =
    | RuleSetId of value: int32

    /// The handle returned when a lookup finds nothing. Every operation given it fails.
    static member Missing = RuleSetId -1

/// Names one saved proof state for scoped backtracking.
[<Struct>]
type CheckpointId = CheckpointId of value: uint32

/// The head constructor of an expression. Values 1 to 13 are the `.kcert` v1.0 node tags.
/// An enum, not a union, because emitted CIL compares it as an integer.
type ExprShape =
    | Unknown = 0
    | Universe = 1
    | Variable = 2
    | Pi = 3
    | Lambda = 4
    | Application = 5
    | Let = 6
    | BitVecType = 7
    | BitVecLiteral = 8
    | BitVecOperation = 9
    | LinearRegion = 10
    | Inductive = 11
    | LratDischarge = 12
    | SbpfAnchor = 13

/// Which way an equation is used. An enum because emitted CIL passes it as an integer.
type RewriteDirection =
    | LeftToRight = 0
    | RightToLeft = 1

/// The kind of handle that a host rejected.
[<RequireQualifiedAccess>]
type HandleKind =
    | Goal
    | Expression
    | Hypothesis
    | Rule
    | RuleSet
    | Checkpoint

/// Why a tactic step failed.
[<RequireQualifiedAccess>]
type TacticFailure =
    /// The handle is missing, stale or was never issued by this host.
    | InvalidHandle of kind: HandleKind
    /// A name or message is empty or longer than the host allows.
    | InvalidText of reason: string
    /// A count, index or enum argument is outside its legal range.
    | InvalidNumber of value: int32
    /// The step does not fit the goal it was applied to.
    | NotApplicable of reason: string
    /// The step hit a bound of its own, such as the simp step limit.
    | LimitReached of reason: string
    /// An external solver gave no usable answer.
    | OracleFailed of reason: string
    /// The tactic called `FailWith`.
    | Raised of message: string

/// The result of one proof-state step. A failed step leaves the proof state unchanged.
[<Struct; RequireQualifiedAccess>]
type TacticStatus =
    | Succeeded
    | Failed of failure: TacticFailure

    /// Lets emitted CIL branch on a status without taking its address.
    static member HasSucceeded(status: TacticStatus) : bool =
        match status with
        | Succeeded -> true
        | Failed _ -> false

/// Fuel and call-depth accounting. The sandbox implements it; hosts only call `ConsumeFuel`.
type ITacticMeter =
    /// Spends fuel and polls for cancellation; aborts the tactic if fuel runs out, `amount` is below 1, or the run is cancelled.
    abstract ConsumeFuel: amount: int32 -> unit

    /// Enters a tactic method; aborts the tactic if the call depth or the thread's stack is exhausted.
    abstract EnterCall: unit -> unit

    /// Leaves a tactic method; aborts the tactic if no call is open.
    abstract LeaveCall: unit -> unit

/// Everything a tactic can do. Handles go in and out; nothing here grants a `System` capability.
///
/// Rules for every implementation:
/// - No member throws for bad arguments, except that `ITacticMeter.ConsumeFuel` may abort the run.
/// - Lookups return the `Missing` handle (or 0, or `ExprShape.Unknown`) when there is no answer.
/// - Steps return `TacticStatus.Failed` and leave the proof state unchanged.
/// - A step that succeeds replaces its goal, in place, with the goals that remain to be proved.
/// - Work that can grow, such as `Simp`, calls `ITacticMeter.ConsumeFuel` once per reduction step.
type ITacticHost =

    // Goal inspection

    /// Counts the open goals; never fails.
    abstract GoalCount: unit -> int32

    /// Gets the open goal at a 0-based position; `GoalId.Missing` if out of range.
    abstract GoalAt: index: int32 -> GoalId

    /// Gets the proposition a goal asks for; `ExprId.Missing` for an invalid goal.
    abstract Target: goal: GoalId -> ExprId

    /// Counts a goal's hypotheses; 0 for an invalid goal.
    abstract HypothesisCount: goal: GoalId -> int32

    /// Gets a hypothesis by 0-based position, oldest first; `HypId.Missing` if out of range or the goal is invalid.
    abstract HypothesisAt: goal: GoalId * index: int32 -> HypId

    /// Gets the newest hypothesis with a name; `HypId.Missing` if there is none or the goal is invalid.
    abstract FindHypothesis: goal: GoalId * name: string -> HypId

    /// Gets a hypothesis's type; `ExprId.Missing` for an invalid hypothesis.
    abstract TypeOf: hypothesis: HypId -> ExprId

    /// Gets an expression's head constructor; `ExprShape.Unknown` for an invalid expression.
    abstract ShapeOf: expression: ExprId -> ExprShape

    /// Counts an expression's direct children; 0 for an invalid expression.
    abstract ChildCount: expression: ExprId -> int32

    /// Gets a direct child by 0-based position; `ExprId.Missing` if out of range or the expression is invalid.
    abstract ChildAt: expression: ExprId * index: int32 -> ExprId

    // Script arguments, elaborated by the host before the tactic starts

    /// Gets an expression written in the script; `ExprId.Missing` if out of range.
    abstract ExprArgument: index: int32 -> ExprId

    /// Gets a rewrite rule named in the script; `RuleId.Missing` if out of range.
    abstract RuleArgument: index: int32 -> RuleId

    /// Gets a rewrite set named in the script; `RuleSetId.Missing` if out of range.
    abstract RuleSetArgument: index: int32 -> RuleSetId

    // Structural tactics

    /// Moves the target's leading binder into the context; fails if there is none or the name is invalid.
    abstract Intro: goal: GoalId * binderName: string -> TacticStatus

    /// Closes the goal with a proof term; fails if its type is not the target.
    abstract Exact: goal: GoalId * proof: ExprId -> TacticStatus

    /// Reduces the goal to a function's premises; fails if its conclusion does not match the target.
    abstract Apply: goal: GoalId * func: ExprId -> TacticStatus

    /// Splits a one-constructor target into its fields; fails if the target has no such constructor.
    abstract Split: goal: GoalId -> TacticStatus

    /// Replaces a one-constructor hypothesis with its fields; fails if it has no such constructor.
    abstract Destruct: goal: GoalId * hypothesis: HypId -> TacticStatus

    /// Makes one goal per constructor of an inductive value; fails if the value is not inductive.
    abstract Cases: goal: GoalId * scrutinee: ExprId -> TacticStatus

    /// Like `Cases`, with induction hypotheses; fails if the hypothesis is not of a recursive inductive type.
    abstract Induction: goal: GoalId * hypothesis: HypId -> TacticStatus

    /// Closes the goal with a matching hypothesis; fails if none matches.
    abstract Assumption: goal: GoalId -> TacticStatus

    /// Closes the goal from contradictory hypotheses; fails if none contradict.
    abstract Contradiction: goal: GoalId -> TacticStatus

    // Equational and normalizing tactics

    /// Closes an equality whose sides are definitionally equal; fails otherwise.
    abstract Refl: goal: GoalId -> TacticStatus

    /// Rewrites the target once with a rule; fails if the rule matches nothing.
    abstract Rewrite: goal: GoalId * rule: RuleId * direction: RewriteDirection -> TacticStatus

    /// Rewrites with a rule set until nothing changes; fails if nothing changed or `maxSteps` (at least 1) is reached.
    abstract Simp: goal: GoalId * rules: RuleSetId * maxSteps: int32 -> TacticStatus

    /// Unfolds a definition in the target; fails if the target does not mention it.
    abstract Unfold: goal: GoalId * definition: ExprId -> TacticStatus

    /// Replaces the target with a definitionally equal one; fails if they are not equal.
    abstract Change: goal: GoalId * newTarget: ExprId -> TacticStatus

    // Linear and bounds automation

    /// Splits a linear region hypothesis at an offset and adds the bounds goal; fails if it is not a linear region.
    abstract SplitRegion: goal: GoalId * region: HypId * offset: ExprId -> TacticStatus

    /// Matches the linear regions of context and target, leaving disjointness goals; fails if they do not line up.
    abstract FrameLinear: goal: GoalId -> TacticStatus

    /// Proves a memory-bounds goal; fails if the goal is not one or cannot be proved.
    abstract ProveBounds: goal: GoalId -> TacticStatus

    /// Proves a compute-unit bound goal; fails if the goal is not one or cannot be proved.
    abstract ProveCu: goal: GoalId -> TacticStatus

    // Untrusted solver oracles

    /// Closes a bitvector goal with a SAT solver's LRAT proof; fails if the solver finds no proof.
    abstract BvDecide: goal: GoalId -> TacticStatus

    /// Closes a goal with an SMT solver's proof; fails if the solver finds no proof.
    abstract SmtHint: goal: GoalId -> TacticStatus

    // Structured control flow

    /// Saves the proof state for a later `Rollback`; never fails.
    abstract Checkpoint: unit -> CheckpointId

    /// Restores a saved proof state and drops newer checkpoints; fails if the checkpoint is invalid.
    abstract Rollback: checkpoint: CheckpointId -> TacticStatus

    // Diagnostics

    /// Shows a message in the IDE; the host shortens a message that is too long.
    abstract Trace: message: string -> unit

    /// Always fails, with this message; the host shortens a message that is too long.
    abstract FailWith: message: string -> TacticStatus
