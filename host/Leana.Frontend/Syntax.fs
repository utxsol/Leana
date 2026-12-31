namespace Leana.Frontend

open Leana.LLIR

/// Where something starts in the source. Both parts count from 1.
[<Struct>]
type Position = { Line: int; Column: int }

type Named = { Name: string; Position: Position }

/// The multiplicity written in front of a binder.
type Grade =
    | Erased
    | Linear
    | Unrestricted

type Expression =
    { Position: Position
      Kind: ExpressionKind }

and ExpressionKind =
    | Number of uint64
    | Reference of string
    /// `(e : T)`
    | Annotated of Expression * ValueType
    | Operate of BinaryOp * Expression * Expression
    | Invert of UnaryOp * Expression
    /// A built-in or a function of this module, with all its arguments.
    | Apply of string * Expression list
    | Tuple of Expression * Expression
    /// One or two names on the left.
    | Let of Named list * Expression * body: Expression
    | Conditional of ConditionSyntax * whenTrue: Expression * whenFalse: Expression

and ConditionSyntax =
    { Position: Position
      Comparison: Comparison
      Left: Expression
      Right: Expression }

type Binder =
    { Name: Named
      Grade: Grade
      Type: ValueType }

type Definition =
    { Name: Named
      Visibility: Visibility
      Binders: Binder list
      Returns: ReturnType
      Body: Expression }
