namespace Leana.LLIR

/// Orders moves that must behave as if they all happened at once.
module ParallelMove =

    /// `moves` are (destination, source) pairs with distinct destinations. Each result step is one
    /// plain copy. A cycle is broken by first saving one destination in `temporary`, which must not
    /// appear in `moves`.
    let sequence (temporary: 'Place) (moves: ('Place * 'Place) list) : ('Place * 'Place) list =
        let rec next pending =
            match pending with
            | [] -> []
            | (firstDestination, _) :: _ ->
                let sources = pending |> List.map snd |> Set.ofList
                let ready, blocked = pending |> List.partition (fun (dst, _) -> not (sources.Contains dst))

                match ready with
                | [] ->
                    // Every destination is still needed as a source, so this is a cycle.
                    let redirect (dst, src) = dst, (if src = firstDestination then temporary else src)
                    (temporary, firstDestination) :: next (List.map redirect pending)
                | _ -> ready @ next blocked

        moves |> List.filter (fun (destination, source) -> destination <> source) |> next
