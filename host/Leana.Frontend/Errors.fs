namespace Leana.Frontend

open Leana.LLIR

/// What the source calls one part of a `join`.
type PartName =
    | Variable of string
    /// The result of a call or of a built-in operation.
    | ResultOf of string
    | Unnamed

type JoinPart = { Name: PartName; Position: Position }

/// Where the place of a part was lost, in the source's terms.
type LossSite =
    /// The paths that meet after the `if` here bring regions from different places.
    | AfterConditional of Position
    | AroundLoop of Position
    /// The function does not return the region from one place within an argument on every path.
    | InCallTo of string

/// Why two parts cannot be joined.
type PartsApart =
    /// Nothing relates the older regions the two parts come from.
    | SeparateOrigins
    | WrongLayout of Misplacement * low: Extent * high: Extent
    | LostTrack of JoinSide * LossSite
    /// Both places were lost, at these two points. Only parts lost at one point are followed.
    | LostAtTwoPlaces of Position * Position
    /// Some path to here does not pass the two as neighbours in this order.
    | NotOnAllPaths of Position
    /// Showing it takes more work than one function is given.
    | AnalysisTooLarge of limit: int

type FrontendFault =
    // Lexing and parsing
    | SourceTooLong of limit: int * actual: int
    | UnexpectedCharacter of char
    | NumberTooLarge
    | Expected of wanted: string * found: string
    | UnsupportedWidth of uint64
    | NestingTooDeep of limit: int
    // Names and types
    | UnknownName of string
    /// `slt`, `sle`, `sgt` and `sge` only compare in the condition of an `if`.
    | ComparisonOutsideCondition of string
    | DuplicateName of string
    /// A built-in operation's name cannot be given to anything else.
    | ReservedName of string
    | NotAFunction of string
    | WrongArgumentCount of name: string * expected: int * actual: int
    | WrongType of expected: ValueType * actual: ValueType
    /// The expression has a different number of parts than its context binds, takes or returns.
    | WrongShape of expected: int * actual: int
    | NumberNeedsType
    | NumberTooWide of uint64 * ScalarWidth
    | NumberIsNot of expected: ValueType
    | NotAScalar of ValueType
    | NotARegion of ValueType
    /// Arithmetic and comparisons exist at 32 and 64 bits only.
    | NoArithmeticAt of ScalarWidth
    | CannotWiden of ScalarWidth
    | MustBeLiteral
    // Grades
    | RegionMustBeLinear
    | ScalarMustBeUnrestricted
    | ErasedBinderUnsupported
    | LinearValueUsedTwice of string
    | LinearValueUnused of string
    /// One arm of an `if` uses up a linear value that the other leaves alone.
    | ArmsDisagreeOnLinearValue of string
    /// The two parts of a `join` are not shown to be neighbours, in this order.
    | PartsNotAdjacent of low: JoinPart * high: JoinPart * PartsApart
    /// An LLIR rule refuses the code, for example an offset it cannot show to be in bounds.
    | Refused of Violation

type FrontendError =
    { Position: Position
      Fault: FrontendFault }

module internal Fault =
    let at (position: Position) (fault: FrontendFault) : FrontendError = { Position = position; Fault = fault }
    let fail (position: Position) (fault: FrontendFault) : Result<'T, FrontendError> = Error(at position fault)
