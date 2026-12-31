namespace Leana.Frontend

open Leana.LLIR

/// Where something starts in the source. Both parts count from 1, columns in UTF-16 units.
[<Struct>]
type Position = { Line: int; Column: int }

type internal Named = { Name: string; Position: Position }

/// The multiplicity written in front of a binder.
type internal Grade =
    | Erased
    | Linear
    | Unrestricted

type internal Expression =
    { Position: Position
      Kind: ExpressionKind }

and internal ExpressionKind =
    | Number of uint64
    | Reference of string
    /// `(e : T)`
    | Annotated of Expression * ValueType
    /// Chains lean left, so a long one is a long left spine.
    | Operate of BinaryOp * Expression * Expression
    | Invert of UnaryOp * Expression
    /// A built-in or a function of this module, with all its arguments.
    | Apply of string * Expression list
    | Tuple of Expression * Expression
    /// One or more `let`s, kept flat so that a long chain does not nest.
    | Block of LetBinding list * body: Expression
    | Conditional of ConditionSyntax * whenTrue: Expression * whenFalse: Expression

and internal LetBinding =
    { /// One or two names.
      Names: Named list
      Value: Expression }

and internal ConditionSyntax =
    { Comparison: Comparison
      Left: Expression
      Right: Expression }

type internal Binder =
    { Name: Named
      Grade: Grade
      Type: ValueType }

type internal Definition =
    { Name: Named
      Visibility: Visibility
      Binders: Binder list
      Returns: ReturnType
      Body: Expression }

module internal RegionTypes =

    /// Source text says nothing about alignment, and every address is a multiple of 1.
    [<Literal>]
    let UnknownAlign = 1u

    let isRegion (valueType: ValueType) : bool =
        match valueType with
        | Region _ -> true
        | Scalar _
        | StackToken _
        | CuToken -> false
