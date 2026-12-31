namespace Leana.Frontend

/// Ceilings on source text. `Leana.LLIR.Limits` bounds the code that comes out of it.
module SourceLimits =

    /// UTF-16 units. Bounds every list the frontend builds.
    [<Literal>]
    let MaxSourceLength = 262_144

    /// Parentheses, prefix operators and `if` arms inside each other. Bounds the host's stack use.
    [<Literal>]
    let MaxNesting = 64
