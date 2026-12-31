namespace Leana.Reference

open System.Collections.Generic

/// Stage 4. Where the spec allows two readings, the comment names the one taken here; no corpus
/// fixture depends on such a choice.
module internal ReferenceLrat =

    type private Propagation =
        | Conflict
        | Open
        /// A hint was neither falsified nor unit.
        | BadHint

    type private Reader(words: uint32[]) =
        let mutable position = 0
        member _.AtEnd = position >= words.Length

        member _.Take(count: uint64) : Result<uint32[], uint32> =
            if count > uint64 (words.Length - position) then
                Error 0x0401u
            else
                let taken = words[position .. position + int count - 1]
                position <- position + int count
                Ok taken

    type private Active = Dictionary<uint32, uint32[]>

    let private negate (literal: uint32) : uint32 = literal ^^^ 1u

    let private checkLiterals (maxVar: uint32) (literals: uint32[]) : Result<unit, uint32> =
        literals
        |> forEach (fun literal -> failUnless (literal / 2u >= 1u && literal / 2u <= maxVar) 0x0403u)

    /// Reading taken: a hint clause that is already satisfied counts as a bad hint, and hints after
    /// the conflict are not needed.
    let private propagate (truths: HashSet<uint32>) (clauses: uint32[] list) : Propagation =
        let rec step remaining =
            match remaining with
            | [] -> Open
            | clause :: rest ->
                match clause |> Array.distinct |> Array.filter (fun lit -> not (truths.Contains(negate lit))) with
                | [||] -> Conflict
                | [| unit' |] when truths.Add unit' -> step rest
                | _ -> BadHint

        step clauses

    let private isMarker (hint: uint32) : bool = hint >= 0x80000000u

    let private idOf (hint: uint32) : uint32 = hint &&& 0x7FFFFFFFu

    /// Splits hints into the ones before the first marker and one group per marker.
    let private groupHints (hints: uint32[]) : uint32 list * (uint32 * uint32 list) list =
        let folder hint (plain, groups) =
            if isMarker hint then
                [], (idOf hint, plain) :: groups
            else
                hint :: plain, groups

        Array.foldBack folder hints ([], [])

    let private refutes (active: Active) (truths: HashSet<uint32>) (pivot: uint32) (id: uint32, hints: uint32 list) =
        let others = active[id] |> Array.filter (fun lit -> lit <> negate pivot)

        if others |> Array.exists truths.Contains then
            // Reading taken: a tautological resolvent needs no hints.
            true
        else
            let local = HashSet truths
            local.UnionWith(Array.map negate others)
            propagate local (hints |> List.map (fun hint -> active[hint])) = Conflict

    /// Reading taken: every fault in a step that has a marker is 0x0406, and a conflict found by the
    /// hints before the first marker already proves the clause.
    let private checkRat (active: Active) (literals: uint32[]) (plain: uint32 list) groups : Result<unit, uint32> =
        let truths = HashSet(Array.map negate literals)

        match propagate truths (plain |> List.map (fun hint -> active[hint])) with
        | Conflict -> Ok()
        | BadHint -> Error 0x0406u
        | Open when Array.isEmpty literals -> Error 0x0406u
        | Open ->
            let pivot = literals[0]

            let candidates =
                active
                |> Seq.filter (fun entry -> Array.contains (negate pivot) entry.Value)
                |> Seq.map _.Key
                |> Set.ofSeq

            let named = groups |> List.map fst |> Set.ofList
            failUnless (named = candidates && List.forall (refutes active truths pivot) groups) 0x0406u

    let private checkClause (active: Active) (literals: uint32[]) (hints: uint32[]) : Result<unit, uint32> =
        match groupHints hints with
        | plain, [] ->
            let truths = HashSet(Array.map negate literals)
            failUnless (propagate truths (plain |> List.map (fun hint -> active[hint])) = Conflict) 0x0405u
        | plain, groups -> checkRat active literals plain groups

    /// Checks one Add step and returns its clause_id and whether it added the empty clause.
    let private add (reader: Reader) (active: Active) (maxVar: uint32) (lastId: uint32) =
        check {
            let! fields = reader.Take 3UL
            let! literals = reader.Take(uint64 fields[1])
            let! hints = reader.Take(uint64 fields[2])
            let id = fields[0]
            do! failUnless (id > lastId && id < 0x80000000u) 0x0404u
            do! checkLiterals maxVar literals
            do! hints |> forEach (fun hint -> failUnless (active.ContainsKey(idOf hint)) 0x0404u)
            do! checkClause active literals hints
            active.Add(id, literals)
            return id, Array.isEmpty literals
        }

    let private delete (reader: Reader) (active: Active) : Result<unit, uint32> =
        check {
            let! count = reader.Take 1UL
            let! ids = reader.Take(uint64 count[0])
            return! ids |> forEach (fun id -> failUnless (active.Remove id) 0x0404u)
        }

    /// Reading taken: section 5 is literal, so a non-empty Add after the empty clause is 0x0407.
    let private steps (reader: Reader) (active: Active) (maxVar: uint32) (initial: uint32) (count: uint32) =
        let rec next (remaining: uint32) (lastId: uint32) (endsEmpty: bool) =
            if remaining = 0u then
                failUnless endsEmpty 0x0407u
            else
                match reader.Take 1UL with
                | Error code -> Error code
                | Ok [| 1u |] ->
                    match add reader active maxVar lastId with
                    | Ok(id, isEmpty) -> next (remaining - 1u) id isEmpty
                    | Error code -> Error code
                | Ok [| 2u |] ->
                    match delete reader active with
                    | Ok() -> next (remaining - 1u) lastId endsEmpty
                    | Error code -> Error code
                | Ok _ -> Error 0x0403u

        next count initial false

    let private initialClauses (reader: Reader) (active: Active) (maxVar: uint32) (count: uint32) =
        let rec next (id: uint32) =
            if id > count then
                Ok()
            else
                let clause =
                    check {
                        let! length = reader.Take 1UL
                        let! literals = reader.Take(uint64 length[0])
                        do! checkLiterals maxVar literals
                        return literals
                    }

                match clause with
                | Ok literals ->
                    active.Add(id, literals)
                    next (id + 1u)
                | Error code -> Error code

        if count = 0u then Ok() else next 1u

    let private obligation (reader: Reader) (expectedId: uint32) : Result<unit, uint32> =
        check {
            let! header = reader.Take 4UL
            do! failUnless (header[0] = expectedId) 0x0402u
            do! failUnless (header[1] >= 1u && header[1] <= 262144u) 0x0403u
            let active = Active()
            do! initialClauses reader active header[1] header[2]
            return! steps reader active header[1] header[2] header[3]
        }

    let private countObligations (words: uint32[]) : Result<uint32, uint32> =
        let reader = Reader words

        let rec next (id: uint32) =
            if reader.AtEnd then
                Ok id
            else
                match obligation reader id with
                | Ok() -> next (id + 1u)
                | Error code -> Error code

        next 0u

    let run (file: Framed) : Result<unit, uint32> =
        check {
            let! count = countObligations file.Lrat

            return!
                file.Nodes
                |> forEach (fun node -> failUnless (node[0] &&& 0xFFu <> 0x0Cu || node[2] < count) 0x0402u)
        }
