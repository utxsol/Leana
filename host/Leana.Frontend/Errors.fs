namespace Leana.Frontend

open Leana.LLIR

type FrontendFault =
    // Lexing and parsing
    | UnexpectedCharacter of char
    | NumberTooLarge
    | Expected of wanted: string * found: string
    | UnsupportedWidth of uint64
    | NestingTooDeep
    // Names and types
    | UnknownName of string
    | DuplicateDefinition of string
    | WrongArgumentCount of name: string * expected: int * actual: int
    | WrongType of expected: ValueType * actual: ValueType
    /// The expression has a different number of parts than its context binds or returns.
    | WrongShape of expected: int * actual: int
    | NumberNeedsType
    | NumberTooWide of uint64 * ScalarWidth
    | NotAScalar of ValueType
    | NotARegion of ValueType
    | MustBeLiteral
    // Grades
    | RegionMustBeLinear
    | ScalarMustBeUnrestricted
    | ErasedBinderUnsupported
    | LinearValueUsedTwice
    | LinearValueUnused
    /// One arm of an `if` uses up a linear value that the other leaves alone.
    | ArmsDisagreeOnLinearValue
    /// The LLIR validator refused the elaborated code, for example an offset it cannot show to be
    /// in bounds.
    | Refused of Violation

type FrontendError =
    { Position: Position
      Fault: FrontendFault }

module internal Fault =
    let at (position: Position) (fault: FrontendFault) : FrontendError = { Position = position; Fault = fault }
    let fail (position: Position) (fault: FrontendFault) : Result<'T, FrontendError> = Error(at position fault)
