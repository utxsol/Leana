namespace Leana.Frontend

/// Ceilings on source text. `Leana.LLIR.Limits` bounds the code that comes out of it.
module SourceLimits =

    /// UTF-16 units. Bounds every list the frontend builds, and keeps the passes behind it, some of
    /// which are quadratic in a function's size, to seconds on the worst source.
    [<Literal>]
    let MaxSourceLength = 65_536

    /// Parentheses, prefix operators and `if` arms inside each other. Bounds the host's stack use.
    [<Literal>]
    let MaxNesting = 64
