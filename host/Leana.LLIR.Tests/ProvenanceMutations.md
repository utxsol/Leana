# Deliberate faults the provenance tests must notice (W4 safeguard 8)

Reproduce with `bash host/Leana.LLIR.Tests/provenance-mutations.sh RECORD PROJECT...` inside
`nix develop`. Each fault is one literal replacement in a throwaway clone of the head named below.
A number after a test name is how many of its cases failed. D5 was run at `fd88ffa`, which differs
from the head below only in that script.

## Review fixes

Head: `82e246e00eb49e195489623ec09792f64fffeb79`

## M0 unmutated

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 178, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## S1 result offset wrong by 8

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
Some(value, advance origin offset)
```

with

```fsharp
Some(value, advance origin (offset + 8L))
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 35, Passed: 143, Skipped: 0
    - a callee may come before or after its caller (1)
    - a helper cannot keep part of its input (1)
    - a helper that downgrades leaves the place alone (1)
    - a helper that trades its arguments trades their places too (1)
    - a helper whose paths return different regions says nothing (1)
    - a region a callee brings along is no part of its argument (1)
    - both halves rejoin after separate calls, twice over (7)
    - call results and block parameters keep a pointer of their own (1)
    - halves a loop preserves rejoin after it (1)
    - halves a loop swaps do not rejoin, after it or inside it (1)
    - no accepted join is wrong for any input (1)
    - paths that agree after a call on one of them rejoin (1)
    - places are added up through two levels of calls (1)
    - results that point into the middle of an argument rejoin in order (1)
    - the high half rejoins after a call (7)
    - the low half rejoins after a call (7)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 40, Passed: 168, Skipped: 0
    - a helper that trades its regions trades their places too (1)
    - calls that do not keep the parts in place prevent a join (1)
    - halves passed through calls can be joined again (31)
    - pieces that every path leaves in place can be used together (4)
    - pieces that some path leaves apart cannot be joined (2)
    - random programs are accepted or refused as the ownership model says (1)

## S2 summary always means argument 0

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
originOf call.Arguments[index] with
```

with

```fsharp
originOf call.Arguments[index * 0] with
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 3, Passed: 175, Skipped: 0
    - a helper that trades its arguments trades their places too (1)
    - a helper whose paths return different regions says nothing (1)
    - no accepted join is wrong for any input (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 207, Skipped: 0
    - a helper that trades its regions trades their places too (1)

## S3 first return decides the summary

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
returned |> List.map (List.item index) |> List.distinct with
```

with

```fsharp
returned |> List.map (List.item index) |> List.truncate 1 with
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 2, Passed: 176, Skipped: 0
    - a helper whose paths return different regions says nothing (1)
    - no accepted join is wrong for any input (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## S4 disagreeing returns reported as argument 0

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
| _ -> UnknownOrigin)
```

with

```fsharp
| _ -> InsideArgument(0, 0L))
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 174, Skipped: 0
    - a callee that never returns says nothing about its result (1)
    - a callee that shows no place for its result loses it (1)
    - a helper whose paths return different regions says nothing (1)
    - no accepted join is wrong for any input (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## S5 offsets left out of summaries

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
Option.map (fun index -> InsideArgument(index, offset))
```

with

```fsharp
Option.map (fun index -> InsideArgument(index, offset * 0L))
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 5, Passed: 173, Skipped: 0
    - a helper cannot keep part of its input (1)
    - no accepted join is wrong for any input (1)
    - places are added up through two levels of calls (1)
    - results that point into the middle of an argument rejoin in order (1)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## S6 summaries ignored

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
| ValueSome origin -> Some(value, advance origin offset)
```

with

```fsharp
| ValueSome origin when offset > 4000000000000L -> Some(value, advance origin offset)
                | ValueSome _ -> None
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 36, Passed: 142, Skipped: 0
    - a callee may come before or after its caller (1)
    - a helper cannot keep part of its input (1)
    - a helper that downgrades leaves the place alone (1)
    - a helper that trades its arguments trades their places too (1)
    - a helper whose paths return different regions says nothing (1)
    - a region a callee brings along is no part of its argument (1)
    - both halves rejoin after separate calls, twice over (7)
    - call results and block parameters keep a pointer of their own (1)
    - halves a loop preserves rejoin after it (1)
    - halves a loop swaps do not rejoin, after it or inside it (1)
    - no accepted join is wrong for any input (1)
    - paths that agree after a call on one of them rejoin (1)
    - places are added up through two levels of calls (1)
    - regions from two parameters do not join, even through calls (1)
    - results that point into the middle of an argument rejoin in order (1)
    - the high half rejoins after a call (7)
    - the low half rejoins after a call (7)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 46, Passed: 162, Skipped: 0
    - a helper that trades its regions trades their places too (1)
    - calls that do not keep the parts in place prevent a join (1)
    - halves passed through calls can be joined again (36)
    - pieces that every path leaves in place can be used together (4)
    - pieces that some path leaves apart cannot be joined (2)
    - random programs are accepted or refused as the ownership model says (1)
    - regions from two parameters do not join, with or without calls (1)

## C1 first forward edge decides a parameter

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
if agreed = originOf argument then agreed else ValueNone
```

with

```fsharp
if agreed = originOf argument then agreed else agreed
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 5, Passed: 173, Skipped: 0
    - no accepted join is wrong for any input (1)
    - paths that bring different places lose them (1)
    - paths that swap the halves do not rejoin (1)
    - pieces joined and split again on one of two later paths are refused (1)
    - the second part can be the lost one (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 5, Passed: 203, Skipped: 0
    - calls that do not keep the parts in place prevent a join (1)
    - halves that an arm may have swapped cannot be joined (1)
    - pieces that some path leaves apart cannot be joined (2)
    - random programs are accepted or refused as the ownership model says (1)

## C2 backward edges believed

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
originOf argument <> ValueSome claimed)
```

with

```fsharp
originOf argument <> originOf argument && claimed <> claimed)
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 5, Passed: 173, Skipped: 0
    - a correction that uncovers another is not taken on trust (1)
    - a loop that does not keep a place loses it (1)
    - loops whose changes uncover each other are settled soundly and in bounded time (1)
    - no accepted join is wrong for any input (1)
    - what holds on the first pass only is not believed (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## C3 last correction returns an unchecked state

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
return! settle corrections { context with Varying = all }
```

with

```fsharp
return (ignore all; final)
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 2, Passed: 176, Skipped: 0
    - a correction that uncovers another is not taken on trust (1)
    - loops whose changes uncover each other are settled soundly and in bounded time (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## a1 neighbour equality weakened, gap accepted

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()
```

with

```fsharp
| ValueSome(struct (first, second)) when second >= first + int64 lowLength -> Ok()
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 174, Skipped: 0
    - no accepted join is wrong for any input (1)
    - parts with a gap between them (1)
    - places are added up through two levels of calls (1)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 4, Passed: 204, Skipped: 0
    - calls that do not keep the parts in place prevent a join (1)
    - pieces that some path leaves apart cannot be joined (2)
    - pieces with a gap between them do not join (1)

## a2 neighbour equality weakened, wrong order accepted

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()
```

with

```fsharp
| ValueSome(struct (first, second)) when second <= first + int64 lowLength -> Ok()
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 10, Passed: 168, Skipped: 0
    - a helper that trades its arguments trades their places too (1)
    - a helper whose paths return different regions says nothing (1)
    - a part that starts inside the other (1)
    - halves a loop swaps do not rejoin, after it or inside it (1)
    - no accepted join is wrong for any input (1)
    - only adjacent regions join (1)
    - parts in the wrong order (1)
    - paths that swap the halves do not rejoin (1)
    - the longer of two parts at one place cannot come first (1)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 9, Passed: 199, Skipped: 0
    - a helper that trades its regions trades their places too (1)
    - an operand that no name stands for is told apart by its place (1)
    - a part that starts inside the other is an overlap (1)
    - calls that do not keep the parts in place prevent a join (1)
    - only neighbours can be joined (1)
    - pieces that some path leaves apart cannot be joined (3)
    - random programs are accepted or refused as the ownership model says (1)

## c length ignored for parts that start together

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()
```

with

```fsharp
| ValueSome(struct (first, second)) when second = first + int64 lowLength || second = first -> Ok()
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 2, Passed: 176, Skipped: 0
    - no accepted join is wrong for any input (1)
    - the longer of two parts at one place cannot come first (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 207, Skipped: 0
    - pieces that some path leaves apart cannot be joined (1)

## d joined region placed at the high part

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
return defineRegion context join.Joined joined lowAddress consumed
```

with

```fsharp
return (ignore lowAddress; defineRegion context join.Joined joined state.Addresses[join.High] consumed)
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 12, Passed: 166, Skipped: 0
    - a part that starts inside the other (1)
    - both halves rejoin after separate calls, twice over (1)
    - call results and block parameters keep a pointer of their own (1)
    - halves a loop preserves rejoin after it (1)
    - halves a loop swaps do not rejoin, after it or inside it (1)
    - no accepted join is wrong for any input (1)
    - places are added up through two levels of calls (1)
    - results that point into the middle of an argument rejoin in order (1)
    - the high half rejoins after a call (1)
    - the low half rejoins after a call (1)
    - the wrong order, a gap and an overlap do not join after a call (1)
    - what holds on the first pass only is not believed (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 12, Passed: 196, Skipped: 0
    - a part that starts inside the other is an overlap (1)
    - halves of a region can still be joined after a branch (1)
    - halves passed through calls can be joined again (5)
    - pieces that every path leaves in place can be used together (4)
    - random programs are accepted or refused as the ownership model says (1)

## e second arm not checked against the first

In `host/Leana.Frontend/Elaborator.fs`, replace

```fsharp
arm scope (expectTypes types) falseBlock
```

with

```fsharp
arm scope expected falseBlock
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 178, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 207, Skipped: 0
    - the second arm must have the types of the first (1)

## F1 numbers take widths from the first arm only

In `host/Leana.Frontend/Elaborator.fs`, replace

```fsharp
| Conditional(_, whenTrue, whenFalse) -> complete (hintOf whenTrue) (hintOf whenFalse)
```

with

```fsharp
| Conditional(_, whenTrue, _) -> hintOf whenTrue
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 178, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 14, Passed: 194, Skipped: 0
    - a number gets its width from the other arm, whichever comes first (8)
    - a number in a nested let gets its width too (1)
    - a number takes its width from what stands next to it (1)
    - each number of a pair gets its width from where that is known (1)
    - many branches compile up to the block limit (1)
    - many live regions across many branches are refused (1)
    - the largest sources finish in time (1)

## F2 signed comparison reported as unknown name

In `host/Leana.Frontend/Elaborator.fs`, replace

```fsharp
failAt position (ComparisonOutsideCondition name)
```

with

```fsharp
failAt position (UnknownName name)
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 178, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 4, Passed: 204, Skipped: 0
    - a signed comparison outside a condition is named as such (4)

## P1 origin leaks into the address of a call result

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
return placeResults context state call defined
```

with

```fsharp
let summary = context.Summaries[call.Callee]
                let known = Provenance.returning (operandOrigin state) summary call

                let place (found: Map<ValueId, Address>) (value, origin) =
                    match origin with
                    | Within(root, offset) -> found.Add(value, Based(root, uint32 offset))
                    | InSlot(slot, start) -> found.Add(value, OnStack { Slot = slot; Start = uint32 start })

                let placed = placeResults context state call defined
                return { placed with Addresses = List.fold place placed.Addresses known }
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 1, Passed: 177, Skipped: 0
    - call results and block parameters keep a pointer of their own (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## D1 gap reported as overlap

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
if high.Offset > lowEnd then Gap
```

with

```fsharp
if high.Offset > lowEnd then Overlap
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 3, Passed: 175, Skipped: 0
    - parts with a gap between them (1)
    - places are added up through two levels of calls (1)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 4, Passed: 204, Skipped: 0
    - calls that do not keep the parts in place prevent a join (1)
    - pieces that some path leaves apart cannot be joined (2)
    - pieces with a gap between them do not join (1)

## D2 wrong order reported as overlap

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
then WrongOrder
```

with

```fsharp
then Overlap
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 9, Passed: 169, Skipped: 0
    - a helper that trades its arguments trades their places too (1)
    - a helper whose paths return different regions says nothing (1)
    - halves a loop swaps do not rejoin, after it or inside it (1)
    - loops whose changes uncover each other are settled soundly and in bounded time (1)
    - only adjacent regions join (1)
    - parts in the wrong order (1)
    - paths that swap the halves do not rejoin (1)
    - the longer of two parts at one place cannot come first (1)
    - the wrong order, a gap and an overlap do not join after a call (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 6, Passed: 202, Skipped: 0
    - a helper that trades its regions trades their places too (1)
    - calls that do not keep the parts in place prevent a join (1)
    - only neighbours can be joined (1)
    - pieces that some path leaves apart cannot be joined (3)

## D3 loss at a merge not recorded

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
| ValueNone -> lose (AtMerge block.Id) [ parameter ] placed
```

with

```fsharp
| ValueNone -> placed
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 174, Skipped: 0
    - paths that bring different places lose them (1)
    - paths that swap the halves do not rejoin (1)
    - pieces joined and split again on one of two later paths are refused (1)
    - the second part can be the lost one (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 3, Passed: 205, Skipped: 0
    - halves that an arm may have swapped cannot be joined (1)
    - pieces that some path leaves apart cannot be joined (2)

## D4 loss around a loop called a merge

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
lose (AtLoop block.Id)
```

with

```fsharp
lose (AtMerge block.Id)
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 174, Skipped: 0
    - a correction that uncovers another is not taken on trust (1)
    - a loop that does not keep a place loses it (1)
    - loops whose changes uncover each other are settled soundly and in bounded time (1)
    - what holds on the first pass only is not believed (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## D6 loss of the high part overlooked

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
| None, Some loss -> PlaceLost(HighPart, loss)
```

with

```fsharp
| None, Some _ -> Unrelated
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 1, Passed: 177, Skipped: 0
    - the second part can be the lost one (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 208, Skipped: 0

## D7 frontend names the parts the other way round

In `host/Leana.Frontend/Compiler.fs`, replace

```fsharp
PartsNotAdjacent(lowPart, highPart,
```

with

```fsharp
PartsNotAdjacent(highPart, lowPart,
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 178, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 10, Passed: 198, Skipped: 0
    - a function cannot join two of its parameters (1)
    - a helper that trades its regions trades their places too (1)
    - an operand that no name stands for is told apart by its place (1)
    - a part that starts inside the other is an overlap (1)
    - calls that do not keep the parts in place prevent a join (1)
    - halves that an arm may have swapped cannot be joined (1)
    - only neighbours can be joined (1)
    - pieces with a gap between them do not join (1)
    - regions from two parameters do not join, with or without calls (1)
    - two parameters are never taken to be neighbours (1)
## D5 loss in a call not recorded

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
lose (AtCall call.Callee) unplaced
```

with

```fsharp
lose (AtCall call.Callee) (List.truncate 0 unplaced)
```

- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 174, Skipped: 0
    - a callee that never returns says nothing about its result (1)
    - a callee that shows no place for its result loses it (1)
    - a helper whose paths return different regions says nothing (1)
    - a region a callee brings along is no part of its argument (1)
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 207, Skipped: 0
    - calls that do not keep the parts in place prevent a join (1)

## Execution on both targets (same head)

## M0 unmutated

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 0, Failed: 0, Passed: 13, Skipped: 0

## S1 result offset wrong by 8

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
Some(value, advance origin offset)
```

with

```fsharp
Some(value, advance origin (offset + 8L))
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 11, Passed: 2, Skipped: 0
    - accepted ownership programs do what the model says on both targets (1)
    - a half rejoins after a helper with a loop (2)
    - halves rejoin after going through a helper (5)
    - halves rejoin where paths with different calls meet (1)
    - pieces rejoin when they and their call results are spilled (1)
    - pieces returned as a pair and traded by a helper rejoin (1)

## S2 summary always means argument 0

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
originOf call.Arguments[index] with
```

with

```fsharp
originOf call.Arguments[index * 0] with
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 3, Passed: 10, Skipped: 0
    - pieces returned as a pair and traded by a helper rejoin (1)
    - two regions returned in reverse keep their places and their contents (1)
    - two returned regions keep their places and their contents (1)

## S6 summaries ignored

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
| ValueSome origin -> Some(value, advance origin offset)
```

with

```fsharp
| ValueSome origin when offset > 4000000000000L -> Some(value, advance origin offset)
                | ValueSome _ -> None
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 13, Passed: 0, Skipped: 0
    - accepted ownership programs do what the model says on both targets (1)
    - a half rejoins after a helper with a loop (2)
    - halves rejoin after going through a helper (5)
    - halves rejoin where paths with different calls meet (1)
    - pieces rejoin when they and their call results are spilled (1)
    - pieces returned as a pair and traded by a helper rejoin (1)
    - two regions returned in reverse keep their places and their contents (1)
    - two returned regions keep their places and their contents (1)

## C1 first forward edge decides a parameter

In `host/Leana.LLIR/Provenance.fs`, replace

```fsharp
if agreed = originOf argument then agreed else ValueNone
```

with

```fsharp
if agreed = originOf argument then agreed else agreed
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 0, Failed: 0, Passed: 13, Skipped: 0

## a2 neighbour equality weakened, wrong order accepted

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()
```

with

```fsharp
| ValueSome(struct (first, second)) when second <= first + int64 lowLength -> Ok()
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 0, Failed: 0, Passed: 13, Skipped: 0

## d joined region placed at the high part

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
return defineRegion context join.Joined joined lowAddress consumed
```

with

```fsharp
return (ignore lowAddress; defineRegion context join.Joined joined state.Addresses[join.High] consumed)
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 13, Passed: 0, Skipped: 0
    - accepted ownership programs do what the model says on both targets (1)
    - a half rejoins after a helper with a loop (2)
    - halves rejoin after going through a helper (5)
    - halves rejoin where paths with different calls meet (1)
    - pieces rejoin when they and their call results are spilled (1)
    - pieces returned as a pair and traded by a helper rejoin (1)
    - two regions returned in reverse keep their places and their contents (1)
    - two returned regions keep their places and their contents (1)

## P1 origin leaks into the address of a call result

In `host/Leana.LLIR/Typing.fs`, replace

```fsharp
return placeResults context state call defined
```

with

```fsharp
let summary = context.Summaries[call.Callee]
                let known = Provenance.returning (operandOrigin state) summary call

                let place (found: Map<ValueId, Address>) (value, origin) =
                    match origin with
                    | Within(root, offset) -> found.Add(value, Based(root, uint32 offset))
                    | InSlot(slot, start) -> found.Add(value, OnStack { Slot = slot; Start = uint32 start })

                let placed = placeResults context state call defined
                return { placed with Addresses = List.fold place placed.Addresses known }
```

- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 13, Passed: 0, Skipped: 0
    - accepted ownership programs do what the model says on both targets (1)
    - a half rejoins after a helper with a loop (2)
    - halves rejoin after going through a helper (5)
    - halves rejoin where paths with different calls meet (1)
    - pieces rejoin when they and their call results are spilled (1)
    - pieces returned as a pair and traded by a helper rejoin (1)
    - two regions returned in reverse keep their places and their contents (1)
    - two returned regions keep their places and their contents (1)
