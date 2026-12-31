namespace Leana.LLIR

/// Hard ceilings both targets share.
module Limits =
    [<Literal>]
    let MaxFrameBytes = 4096u

    [<Literal>]
    let FrameAlign = 16u

    [<Literal>]
    let MaxCu = 1_400_000UL

    /// Frames on the stack at once, counting the entrypoint's own.
    [<Literal>]
    let MaxCallDepth = 64u

    [<Literal>]
    let MaxCumulativeStack = 262_144u

    /// Read-only data, the null guard included.
    [<Literal>]
    let MaxRodataBytes = 1_048_576u

    // The next four bound how deep any pass over untrusted LLIR can recurse.

    [<Literal>]
    let MaxFunctions = 256

    /// Per function.
    [<Literal>]
    let MaxBlocks = 1024

    /// Per function.
    [<Literal>]
    let MaxInstructions = 4096

    /// Block parameters and instruction results, per function.
    [<Literal>]
    let MaxValues = 8192

    /// How many definitions a range query follows before it gives up on a bound.
    [<Literal>]
    let MaxRangeDepth = 64
