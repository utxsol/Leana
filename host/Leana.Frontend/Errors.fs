namespace Leana.Frontend

open Leana.LLIR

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
    /// The arms hand on the parts of one split region in different orders, or one arm got a part back
    /// from a call, after which LLIR no longer knows it as a neighbour of the others.
    | ArmsDisagreeOnLayout
    /// An LLIR rule refuses the code, for example an offset it cannot show to be in bounds.
    | Refused of Violation

type FrontendError =
    { Position: Position
      Fault: FrontendFault }

module internal Fault =
    let at (position: Position) (fault: FrontendFault) : FrontendError = { Position = position; Fault = fault }
    let fail (position: Position) (fault: FrontendFault) : Result<'T, FrontendError> = Error(at position fault)
