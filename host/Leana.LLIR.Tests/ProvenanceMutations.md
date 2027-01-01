# Deliberate faults the provenance tests must notice (W4 safeguard 8)

Reproduce with `bash host/Leana.LLIR.Tests/provenance-mutations.sh RECORD PROJECT...` inside
`nix develop`. Each fault is one literal replacement in a throwaway clone of the head named below.
A number after a test name is how many of its cases failed.

## Validator and frontend tests
Head: `9b052745eeb2f510693785fd9e8afa2fb808b4ab`

## M0 unmutated
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 180, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## S1 result offset wrong by 8
In `host/Leana.LLIR/Provenance.fs`, replace
`Some(value, advance origin offset)`
with
`Some(value, advance origin (offset + 8L))`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 35, Passed: 145, Skipped: 0
  Failing: a callee may come before or after its caller; a helper cannot keep part of its input; a helper that downgrades leaves the place alone; a helper that trades its arguments trades their places too; a helper whose paths return different regions says nothing; a region a callee brings along is no part of its argument; both halves rejoin after separate calls, twice over (7); call results and block parameters keep a pointer of their own; halves a loop preserves rejoin after it; halves a loop swaps do not rejoin, after it or inside it; no accepted join is wrong for any input; paths that agree after a call on one of them rejoin; places are added up through two levels of calls; results that point into the middle of an argument rejoin in order; the high half rejoins after a call (7); the low half rejoins after a call (7); the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 40, Passed: 170, Skipped: 0
  Failing: a helper that trades its regions trades their places too; calls that do not keep the parts in place prevent a join; halves passed through calls can be joined again (31); pieces that every path leaves in place can be used together (4); pieces that some path leaves apart cannot be joined (2); random programs are accepted or refused as the ownership model says.

## S2 summary always means argument 0
In `host/Leana.LLIR/Provenance.fs`, replace
`originOf call.Arguments[index] with`
with
`originOf call.Arguments[index * 0] with`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 3, Passed: 177, Skipped: 0
  Failing: a helper that trades its arguments trades their places too; a helper whose paths return different regions says nothing; no accepted join is wrong for any input.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 209, Skipped: 0
  Failing: a helper that trades its regions trades their places too.

## S3 first return decides the summary
In `host/Leana.LLIR/Provenance.fs`, replace
`returned |> List.map (List.item index) |> List.distinct with`
with
`returned |> List.map (List.item index) |> List.truncate 1 with`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 2, Passed: 178, Skipped: 0
  Failing: a helper whose paths return different regions says nothing; no accepted join is wrong for any input.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## S4 disagreeing returns reported as argument 0
In `host/Leana.LLIR/Provenance.fs`, replace
`| _ -> UnknownOrigin)`
with
`| _ -> InsideArgument(0, 0L))`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 5, Passed: 175, Skipped: 0
  Failing: a callee that never returns says nothing about its result; a callee that shows no place for its result loses it; a helper whose paths return different regions says nothing; a place lost in a call is blamed there, not where paths meet later; no accepted join is wrong for any input.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## S5 offsets left out of summaries
In `host/Leana.LLIR/Provenance.fs`, replace
`| Some index -> InsideArgument(index, offset)`
with
`| Some index -> InsideArgument(index, offset * 0L)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 5, Passed: 175, Skipped: 0
  Failing: a helper cannot keep part of its input; no accepted join is wrong for any input; places are added up through two levels of calls; results that point into the middle of an argument rejoin in order; the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## S6 summaries ignored
In `host/Leana.LLIR/Provenance.fs`, replace
`| ValueSome origin -> Some(value, advance origin offset)`
with
```
| ValueSome origin when offset > 4000000000000L -> Some(value, advance origin offset)
                | ValueSome _ -> None
```
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 36, Passed: 144, Skipped: 0
  Failing: a callee may come before or after its caller; a helper cannot keep part of its input; a helper that downgrades leaves the place alone; a helper that trades its arguments trades their places too; a helper whose paths return different regions says nothing; a region a callee brings along is no part of its argument; both halves rejoin after separate calls, twice over (7); call results and block parameters keep a pointer of their own; halves a loop preserves rejoin after it; halves a loop swaps do not rejoin, after it or inside it; no accepted join is wrong for any input; paths that agree after a call on one of them rejoin; places are added up through two levels of calls; regions from two parameters do not join, even through calls; results that point into the middle of an argument rejoin in order; the high half rejoins after a call (7); the low half rejoins after a call (7); the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 46, Passed: 164, Skipped: 0
  Failing: a helper that trades its regions trades their places too; calls that do not keep the parts in place prevent a join; halves passed through calls can be joined again (36); pieces that every path leaves in place can be used together (4); pieces that some path leaves apart cannot be joined (2); random programs are accepted or refused as the ownership model says; regions from two parameters do not join, with or without calls.

## C1 first forward edge decides a parameter
In `host/Leana.LLIR/Provenance.fs`, replace
`if agreed = given then agreed else ValueNone`
with
`if agreed = given then agreed else agreed`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 7, Passed: 173, Skipped: 0
  Failing: a place lost in a call is blamed there, not where paths meet later; halves of different regions are refused where paths meet; no accepted join is wrong for any input; paths that bring different places lose them; paths that swap the halves do not rejoin; pieces joined and split again on one of two later paths are refused; the second part can be the lost one.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 7, Passed: 203, Skipped: 0
  Failing: a region a helper lost track of is blamed on the helper, not on a later if; calls that do not keep the parts in place prevent a join; halves that an arm may have swapped cannot be joined; pieces that some path leaves apart cannot be joined (2); random programs are accepted or refused as the ownership model says; the high part can be the one that an arm lost.

## C2 backward edges believed
In `host/Leana.LLIR/Provenance.fs`, replace
`originOf argument <> ValueSome claimed)`
with
`originOf argument <> originOf argument && claimed <> claimed)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 5, Passed: 175, Skipped: 0
  Failing: a correction that uncovers another is not taken on trust; a loop that does not keep a place loses it; loops whose changes uncover each other are settled soundly and in bounded time; no accepted join is wrong for any input; what holds on the first pass only is not believed.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## C3 last correction returns an unchecked state
In `host/Leana.LLIR/Typing.fs`, replace
`return! settle corrections { context with Varying = all }`
with
`return (ignore all; final)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 2, Passed: 178, Skipped: 0
  Failing: a correction that uncovers another is not taken on trust; loops whose changes uncover each other are settled soundly and in bounded time.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## a1 neighbour equality weakened, gap accepted
In `host/Leana.LLIR/Typing.fs`, replace
`| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()`
with
`| ValueSome(struct (first, second)) when second >= first + int64 lowLength -> Ok()`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 176, Skipped: 0
  Failing: no accepted join is wrong for any input; parts with a gap between them; places are added up through two levels of calls; the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 4, Passed: 206, Skipped: 0
  Failing: calls that do not keep the parts in place prevent a join; pieces that some path leaves apart cannot be joined (2); pieces with a gap between them do not join.

## a2 neighbour equality weakened, wrong order accepted
In `host/Leana.LLIR/Typing.fs`, replace
`| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()`
with
`| ValueSome(struct (first, second)) when second <= first + int64 lowLength -> Ok()`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 10, Passed: 170, Skipped: 0
  Failing: a helper that trades its arguments trades their places too; a helper whose paths return different regions says nothing; a part that starts inside the other; halves a loop swaps do not rejoin, after it or inside it; no accepted join is wrong for any input; only adjacent regions join; parts in the wrong order; paths that swap the halves do not rejoin; the longer of two parts at one place cannot come first; the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 9, Passed: 201, Skipped: 0
  Failing: a helper that trades its regions trades their places too; an operand that no name stands for is told apart by its place; a part that starts inside the other is an overlap; calls that do not keep the parts in place prevent a join; only neighbours can be joined; pieces that some path leaves apart cannot be joined (3); random programs are accepted or refused as the ownership model says.

## c length ignored for parts that start together
In `host/Leana.LLIR/Typing.fs`, replace
`| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()`
with
`| ValueSome(struct (first, second)) when second = first + int64 lowLength || second = first -> Ok()`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 2, Passed: 178, Skipped: 0
  Failing: no accepted join is wrong for any input; the longer of two parts at one place cannot come first.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 209, Skipped: 0
  Failing: pieces that some path leaves apart cannot be joined.

## d joined region placed at the high part
In `host/Leana.LLIR/Typing.fs`, replace
`return defineRegion context join.Joined joined lowAddress consumed`
with
`return (ignore lowAddress; defineRegion context join.Joined joined state.Addresses[join.High] consumed)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 12, Passed: 168, Skipped: 0
  Failing: a part that starts inside the other; both halves rejoin after separate calls, twice over; call results and block parameters keep a pointer of their own; halves a loop preserves rejoin after it; halves a loop swaps do not rejoin, after it or inside it; no accepted join is wrong for any input; places are added up through two levels of calls; results that point into the middle of an argument rejoin in order; the high half rejoins after a call; the low half rejoins after a call; the wrong order, a gap and an overlap do not join after a call; what holds on the first pass only is not believed.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 12, Passed: 198, Skipped: 0
  Failing: a part that starts inside the other is an overlap; halves of a region can still be joined after a branch; halves passed through calls can be joined again (5); pieces that every path leaves in place can be used together (4); random programs are accepted or refused as the ownership model says.

## e second arm not checked against the first
In `host/Leana.Frontend/Elaborator.fs`, replace
`arm scope (expectTypes types) falseBlock`
with
`arm scope expected falseBlock`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 180, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 209, Skipped: 0
  Failing: the second arm must have the types of the first.

## F1 numbers take widths from the first arm only
In `host/Leana.Frontend/Elaborator.fs`, replace
`| Conditional(_, whenTrue, whenFalse) -> complete (hintOf whenTrue) (hintOf whenFalse)`
with
`| Conditional(_, whenTrue, _) -> hintOf whenTrue`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 180, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 14, Passed: 196, Skipped: 0
  Failing: a number gets its width from the other arm, whichever comes first (8); a number in a nested let gets its width too; a number takes its width from what stands next to it; each number of a pair gets its width from where that is known; many branches compile up to the block limit; many live regions across many branches are refused; the largest sources finish in time.

## F2 signed comparison reported as unknown name
In `host/Leana.Frontend/Elaborator.fs`, replace
`failAt position (ComparisonOutsideCondition name)`
with
`failAt position (UnknownName name)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 180, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 4, Passed: 206, Skipped: 0
  Failing: a signed comparison outside a condition is named as such (4).

## P1 origin leaks into the address of a call result
In `host/Leana.LLIR/Typing.fs`, replace
`return placeResults context state call defined`
with
```
let summary = context.Summaries[call.Callee]
                let known = Provenance.returning (operandOrigin state) summary call

                let place (found: Map<ValueId, Address>) (value, origin) =
                    match origin with
                    | Within(root, offset) -> found.Add(value, Based(root, uint32 offset))
                    | InSlot(slot, start) -> found.Add(value, OnStack { Slot = slot; Start = uint32 start })

                let placed = placeResults context state call defined
                return { placed with Addresses = List.fold place placed.Addresses known }
```
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 1, Passed: 179, Skipped: 0
  Failing: call results and block parameters keep a pointer of their own.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## D1 gap reported as overlap
In `host/Leana.LLIR/Typing.fs`, replace
`if high.Offset > lowEnd then Gap`
with
`if high.Offset > lowEnd then Overlap`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 3, Passed: 177, Skipped: 0
  Failing: parts with a gap between them; places are added up through two levels of calls; the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 4, Passed: 206, Skipped: 0
  Failing: calls that do not keep the parts in place prevent a join; pieces that some path leaves apart cannot be joined (2); pieces with a gap between them do not join.

## D2 wrong order reported as overlap
In `host/Leana.LLIR/Typing.fs`, replace
`then WrongOrder`
with
`then Overlap`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 9, Passed: 171, Skipped: 0
  Failing: a helper that trades its arguments trades their places too; a helper whose paths return different regions says nothing; halves a loop swaps do not rejoin, after it or inside it; loops whose changes uncover each other are settled soundly and in bounded time; only adjacent regions join; parts in the wrong order; paths that swap the halves do not rejoin; the longer of two parts at one place cannot come first; the wrong order, a gap and an overlap do not join after a call.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 6, Passed: 204, Skipped: 0
  Failing: a helper that trades its regions trades their places too; calls that do not keep the parts in place prevent a join; only neighbours can be joined; pieces that some path leaves apart cannot be joined (3).

## D3 loss at a merge not recorded
In `host/Leana.LLIR/Typing.fs`, replace
`| ValueNone -> blame (AtMerge block.Id)`
with
`| ValueNone -> placed`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 6, Passed: 174, Skipped: 0
  Failing: a place lost in a call is blamed there, not where paths meet later; halves of different regions are refused where paths meet; paths that bring different places lose them; paths that swap the halves do not rejoin; pieces joined and split again on one of two later paths are refused; the second part can be the lost one.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 6, Passed: 204, Skipped: 0
  Failing: a region a helper lost track of is blamed on the helper, not on a later if; calls that do not keep the parts in place prevent a join; halves that an arm may have swapped cannot be joined; pieces that some path leaves apart cannot be joined (2); the high part can be the one that an arm lost.

## D4 loss around a loop called a merge
In `host/Leana.LLIR/Typing.fs`, replace
`blame (AtLoop block.Id)`
with
`blame (AtMerge block.Id)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 176, Skipped: 0
  Failing: a correction that uncovers another is not taken on trust; a loop that does not keep a place loses it; loops whose changes uncover each other are settled soundly and in bounded time; what holds on the first pass only is not believed.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## D5 loss in a call not recorded
In `host/Leana.LLIR/Typing.fs`, replace
`lose (AtCall call.Callee) unplaced`
with
`lose (AtCall call.Callee) (List.truncate 0 unplaced)`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 4, Passed: 176, Skipped: 0
  Failing: a callee that never returns says nothing about its result; a callee that shows no place for its result loses it; a helper whose paths return different regions says nothing; a place lost in a call is blamed there, not where paths meet later.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 2, Passed: 208, Skipped: 0
  Failing: a region a helper lost track of is blamed on the helper, not on a later if; calls that do not keep the parts in place prevent a join.

## D6 loss of the high part overlooked
In `host/Leana.LLIR/Typing.fs`, replace
`| None, Some loss -> PlaceLost(HighPart, loss)`
with
`| None, Some _ -> Unrelated`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 1, Passed: 179, Skipped: 0
  Failing: the second part can be the lost one.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 209, Skipped: 0
  Failing: the high part can be the one that an arm lost.

## D8 an earlier loss gives way to the later one
In `host/Leana.LLIR/Typing.fs`, replace
`lose (Option.defaultValue here earlier)`
with
`lose (Option.defaultValue here (Option.filter (fun _ -> false) earlier))`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 1, Passed: 179, Skipped: 0
  Failing: a place lost in a call is blamed there, not where paths meet later.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 1, Passed: 209, Skipped: 0
  Failing: a region a helper lost track of is blamed on the helper, not on a later if.

## D9 a view of a constant reported as lost
In `host/Leana.LLIR/Provenance.fs`, replace
`| None -> ConstantView`
with
`| None -> UnknownOrigin`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 1, Failed: 1, Passed: 179, Skipped: 0
  Failing: a region a callee brings along is no part of its argument.
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 0, Failed: 0, Passed: 210, Skipped: 0

## D7 frontend names the parts the other way round
In `host/Leana.Frontend/Compiler.fs`, replace
`PartsNotAdjacent(lowPart, highPart,`
with
`PartsNotAdjacent(highPart, lowPart,`
- `dotnet test host/Leana.LLIR.Tests -c Release`: exit 0, Failed: 0, Passed: 180, Skipped: 0
- `dotnet test host/Leana.Frontend.Tests -c Release`: exit 1, Failed: 12, Passed: 198, Skipped: 0
  Failing: a function cannot join two of its parameters; a helper that trades its regions trades their places too; an operand that no name stands for is told apart by its place; a part that starts inside the other is an overlap; a region a helper lost track of is blamed on the helper, not on a later if; calls that do not keep the parts in place prevent a join; halves that an arm may have swapped cannot be joined; only neighbours can be joined; pieces with a gap between them do not join; regions from two parameters do not join, with or without calls; the high part can be the one that an arm lost; two parameters are never taken to be neighbours.

## Execution on both targets (same head)

## M0 unmutated
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 0, Failed: 0, Passed: 13, Skipped: 0

## S1 result offset wrong by 8
In `host/Leana.LLIR/Provenance.fs`, replace
`Some(value, advance origin offset)`
with
`Some(value, advance origin (offset + 8L))`
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 11, Passed: 2, Skipped: 0
  Failing: accepted ownership programs do what the model says on both targets; a half rejoins after a helper with a loop (2); halves rejoin after going through a helper (5); halves rejoin where paths with different calls meet; pieces rejoin when they and their call results are spilled; pieces returned as a pair and traded by a helper rejoin.

## S2 summary always means argument 0
In `host/Leana.LLIR/Provenance.fs`, replace
`originOf call.Arguments[index] with`
with
`originOf call.Arguments[index * 0] with`
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 3, Passed: 10, Skipped: 0
  Failing: pieces returned as a pair and traded by a helper rejoin; two regions returned in reverse keep their places and their contents; two returned regions keep their places and their contents.

## S6 summaries ignored
In `host/Leana.LLIR/Provenance.fs`, replace
`| ValueSome origin -> Some(value, advance origin offset)`
with
```
| ValueSome origin when offset > 4000000000000L -> Some(value, advance origin offset)
                | ValueSome _ -> None
```
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 13, Passed: 0, Skipped: 0
  Failing: accepted ownership programs do what the model says on both targets; a half rejoins after a helper with a loop (2); halves rejoin after going through a helper (5); halves rejoin where paths with different calls meet; pieces rejoin when they and their call results are spilled; pieces returned as a pair and traded by a helper rejoin; two regions returned in reverse keep their places and their contents; two returned regions keep their places and their contents.

## C1 first forward edge decides a parameter
In `host/Leana.LLIR/Provenance.fs`, replace
`if agreed = given then agreed else ValueNone`
with
`if agreed = given then agreed else agreed`
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 0, Failed: 0, Passed: 13, Skipped: 0

## a2 neighbour equality weakened, wrong order accepted
In `host/Leana.LLIR/Typing.fs`, replace
`| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()`
with
`| ValueSome(struct (first, second)) when second <= first + int64 lowLength -> Ok()`
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 0, Failed: 0, Passed: 13, Skipped: 0

## d joined region placed at the high part
In `host/Leana.LLIR/Typing.fs`, replace
`return defineRegion context join.Joined joined lowAddress consumed`
with
`return (ignore lowAddress; defineRegion context join.Joined joined state.Addresses[join.High] consumed)`
- `dotnet test host/Leana.DiffFuzz.Tests -c Release --filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests'`: exit 1, Failed: 13, Passed: 0, Skipped: 0
  Failing: accepted ownership programs do what the model says on both targets; a half rejoins after a helper with a loop (2); halves rejoin after going through a helper (5); halves rejoin where paths with different calls meet; pieces rejoin when they and their call results are spilled; pieces returned as a pair and traded by a helper rejoin; two regions returned in reverse keep their places and their contents; two returned regions keep their places and their contents.

## P1 origin leaks into the address of a call result
In `host/Leana.LLIR/Typing.fs`, replace
`return placeResults context state call defined`
with
```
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
  Failing: accepted ownership programs do what the model says on both targets; a half rejoins after a helper with a loop (2); halves rejoin after going through a helper (5); halves rejoin where paths with different calls meet; pieces rejoin when they and their call results are spilled; pieces returned as a pair and traded by a helper rejoin; two regions returned in reverse keep their places and their contents; two returned regions keep their places and their contents.
