namespace Leana.LLIR

/// Where the validator lost track of where a region lies.
type PlaceLoss =
    /// The edges into this block pass regions from different places.
    | AtMerge of BlockId
    /// The loop headed by this block was not shown to hand the region back where it found it.
    | AtLoop of BlockId
    /// The function does not return the region from one place within an argument on every path.
    | AtCall of FunctionId

[<Struct>]
type JoinSide =
    | LowPart
    | HighPart

/// A region's bytes, counted from the start of an older region that both parts of a join lie in.
[<Struct>]
type Extent = { Offset: int64; Length: uint32 }

/// How two parts of one older region fail to be neighbours.
type Misplacement =
    /// The high part starts after the end of the low part.
    | Gap
    /// The high part starts inside the low part. Live regions share no bytes, so one of them is empty.
    | Overlap
    /// The high part ends at or before the start of the low part.
    | WrongOrder

/// Why two regions cannot be joined.
type JoinCause =
    /// Nothing relates the older regions the two parts come from.
    | Unrelated
    | Misplaced of Misplacement * low: Extent * high: Extent
    /// Where this part lies was lost, so nothing relates it to the other one.
    | PlaceLost of JoinSide * PlaceLoss
    /// Both parts were lost, at two different blocks. The validator only follows two parameters of
    /// one block.
    | LostAtTwoBlocks of BlockId * BlockId
    /// Some edge into this block does not pass the two as neighbours in this order.
    | NotOnEveryPath of BlockId
    /// Showing it takes more edge examinations than one function gets.
    | AnalysisBudgetExhausted of limit: int
