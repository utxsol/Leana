#!/usr/bin/env bash
# Shows that the provenance tests notice deliberate faults. Each fault is one literal replacement
# that must match exactly once, made in a throwaway clone of HEAD.
#
# usage: provenance-mutations.sh RECORD PROJECT...     (from anywhere in the repository)
# ONLY=<regex> picks faults by name. Leana.DiffFuzz.Tests runs its provenance, region-pair and
# ownership tests only, and needs the LEANA_LITESVM_RUNNER that gate.sh builds.
set -uo pipefail
source_tree=$(git rev-parse --show-toplevel)
record=$(realpath -m "$1")
shift
projects=("$@")
scratch=$(mktemp -d)
trap 'rm -rf "$scratch"' EXIT
git clone -q "$source_tree" "$scratch/tree"
cd "$scratch/tree"
provenance=host/Leana.LLIR/Provenance.fs
typing=host/Leana.LLIR/Typing.fs
elaborator=host/Leana.Frontend/Elaborator.fs
compiler=host/Leana.Frontend/Compiler.fs
printf 'Head: `%s`\n' "$(git rev-parse HEAD)" > "$record"

# fails PROJECT: builds and tests it, and records the exit code, counts and failing tests.
fails() {
    local project=$1 filter=()
    if [[ $project == Leana.DiffFuzz.Tests ]]; then
        filter=(--filter 'FullyQualifiedName~ProvenanceTests|FullyQualifiedName~RegionPairTests|FullyQualifiedName~OwnershipTests')
    fi
    printf -- '- `dotnet test host/%s -c Release%s`: ' "$project" "${filter:+ --filter '${filter[1]}'}" >> "$record"
    if ! dotnet build "host/$project" -c Release -m:2 --nologo > "$scratch/build.log" 2>&1; then
        echo 'BUILD FAILED' >> "$record"
        grep -m3 ': error' "$scratch/build.log" | cut -c1-300 >> "$record"
        return
    fi
    dotnet test "host/$project" -c Release --no-build --nologo "${filter[@]}" > "$scratch/test.log" 2>&1
    echo "exit $?, $(grep -oE 'Failed: +[0-9]+, Passed: +[0-9]+, Skipped: +[0-9]+' "$scratch/test.log" | tr -s ' ')" >> "$record"
    grep -E '^  Failed ' "$scratch/test.log" \
        | sed -E 's/^  Failed Leana\.[A-Za-z.]*Tests\.//; s/\(.*//; s/ \[[0-9<].*//' \
        | sort | uniq -c | sed -E 's/^ *([0-9]+) (.*)/    - \2 (\1)/' >> "$record"
}

# fault NAME FILE OLD NEW
fault() {
    [[ -n ${ONLY:-} && ! $1 =~ $ONLY ]] && return
    git checkout -q -- host
    printf '\n## %s\n\n' "$1" >> "$record"
    if [[ -n $2 ]]; then
        if ! OLD=$3 NEW=$4 perl -e '
            local $/; my $file = shift; open my $in, "<", $file or die; my $text = <$in>;
            my ($old, $new) = @ENV{"OLD", "NEW"}; my $at = index($text, $old);
            die "not exactly one match\n" if $at < 0 || index($text, $old, $at + 1) >= 0;
            substr($text, $at, length($old)) = $new; open my $out, ">", $file or die; print $out $text;
        ' "$2"; then
            echo "SUBSTITUTION FAILED for $1" | tee -a "$record"
            return
        fi
        printf 'In `%s`, replace\n\n```fsharp\n%s\n```\n\nwith\n\n```fsharp\n%s\n```\n\n' "$2" "$3" "$4" >> "$record"
    fi
    for project in "${projects[@]}"; do fails "$project"; done
    echo "$1 done"
}

fault "M0 unmutated" "" "" ""

# Wrong summaries
fault "S1 result offset wrong by 8" $provenance 'Some(value, advance origin offset)' 'Some(value, advance origin (offset + 8L))'
fault "S2 summary always means argument 0" $provenance 'originOf call.Arguments[index] with' 'originOf call.Arguments[index * 0] with'
fault "S3 first return decides the summary" $provenance \
    'returned |> List.map (List.item index) |> List.distinct with' 'returned |> List.map (List.item index) |> List.truncate 1 with'
fault "S4 disagreeing returns reported as argument 0" $provenance '| _ -> UnknownOrigin)' '| _ -> InsideArgument(0, 0L))'
fault "S5 offsets left out of summaries" $provenance \
    '| Some index -> InsideArgument(index, offset)' '| Some index -> InsideArgument(index, offset * 0L)'
fault "S6 summaries ignored" $provenance '| ValueSome origin -> Some(value, advance origin offset)' \
    '| ValueSome origin when offset > 4000000000000L -> Some(value, advance origin offset)
                | ValueSome _ -> None'

# Control flow
fault "C1 first forward edge decides a parameter" $provenance \
    'if agreed = given then agreed else ValueNone' 'if agreed = given then agreed else agreed'
fault "C2 backward edges believed" $provenance \
    'originOf argument <> ValueSome claimed)' 'originOf argument <> originOf argument && claimed <> claimed)'
fault "C3 last correction returns an unchecked state" $typing \
    'return! settle corrections { context with Varying = all }' 'return (ignore all; final)'

# The join faults (a), (c) and (d) of the first review, restated: the code they were made in is gone.
neighbours='| ValueSome(struct (first, second)) when second = first + int64 lowLength -> Ok()'
fault "a1 neighbour equality weakened, gap accepted" $typing "$neighbours" \
    '| ValueSome(struct (first, second)) when second >= first + int64 lowLength -> Ok()'
fault "a2 neighbour equality weakened, wrong order accepted" $typing "$neighbours" \
    '| ValueSome(struct (first, second)) when second <= first + int64 lowLength -> Ok()'
fault "c length ignored for parts that start together" $typing "$neighbours" \
    '| ValueSome(struct (first, second)) when second = first + int64 lowLength || second = first -> Ok()'
fault "d joined region placed at the high part" $typing 'return defineRegion context join.Joined joined lowAddress consumed' \
    'return (ignore lowAddress; defineRegion context join.Joined joined state.Addresses[join.High] consumed)'

# (e) is the expected type handed to the second arm in Elaborator.conditional. That code still exists.
fault "e second arm not checked against the first" $elaborator \
    'arm scope (expectTypes types) falseBlock' 'arm scope expected falseBlock'

# The minor frontend findings of the first review
fault "F1 numbers take widths from the first arm only" $elaborator \
    '| Conditional(_, whenTrue, whenFalse) -> complete (hintOf whenTrue) (hintOf whenFalse)' \
    '| Conditional(_, whenTrue, _) -> hintOf whenTrue'
fault "F2 signed comparison reported as unknown name" $elaborator \
    'failAt position (ComparisonOutsideCondition name)' 'failAt position (UnknownName name)'

# Symbolic facts must stay out of the physical address
fault "P1 origin leaks into the address of a call result" $typing 'return placeResults context state call defined' \
    'let summary = context.Summaries[call.Callee]
                let known = Provenance.returning (operandOrigin state) summary call

                let place (found: Map<ValueId, Address>) (value, origin) =
                    match origin with
                    | Within(root, offset) -> found.Add(value, Based(root, uint32 offset))
                    | InSlot(slot, start) -> found.Add(value, OnStack { Slot = slot; Start = uint32 start })

                let placed = placeResults context state call defined
                return { placed with Addresses = List.fold place placed.Addresses known }'

# The cause a refused join is given
fault "D1 gap reported as overlap" $typing 'if high.Offset > lowEnd then Gap' 'if high.Offset > lowEnd then Overlap'
fault "D2 wrong order reported as overlap" $typing 'then WrongOrder' 'then Overlap'
fault "D3 loss at a merge not recorded" $typing '| ValueNone -> blame (AtMerge block.Id)' '| ValueNone -> placed'
fault "D4 loss around a loop called a merge" $typing 'blame (AtLoop block.Id)' 'blame (AtMerge block.Id)'
fault "D5 loss in a call not recorded" $typing 'lose (AtCall call.Callee) unplaced' 'lose (AtCall call.Callee) (List.truncate 0 unplaced)'
fault "D6 loss of the high part overlooked" $typing \
    '| None, Some loss -> PlaceLost(HighPart, loss)' '| None, Some _ -> Unrelated'
fault "D8 an earlier loss gives way to the later one" $typing 'lose (Option.defaultValue here earlier)' \
    'lose (Option.defaultValue here (Option.filter (fun _ -> false) earlier))'
fault "D9 a view of a constant reported as lost" $provenance '| None -> ConstantView' '| None -> UnknownOrigin'
fault "D7 frontend names the parts the other way round" $compiler \
    'PartsNotAdjacent(lowPart, highPart,' 'PartsNotAdjacent(highPart, lowPart,'
echo finished
