namespace Leana.DiffFuzz

/// Process exit codes of `leana-diff`.
module ExitCode =

    [<Literal>]
    let Success = 0

    /// The two targets disagree, or a program used more compute units than claimed.
    [<Literal>]
    let Diverged = 1

    [<Literal>]
    let Usage = 2

    /// The comparison could not be made, so there is no result.
    [<Literal>]
    let NoResult = 3
