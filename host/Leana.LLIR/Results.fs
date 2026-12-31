namespace Leana.LLIR

/// A `result { }` block, so checks read top to bottom and stop at the first failure.
type ResultBuilder() =
    member _.Return(value: 'T) : Result<'T, 'E> = Ok value
    member _.ReturnFrom(result: Result<'T, 'E>) : Result<'T, 'E> = result
    member _.Bind(result: Result<'T, 'E>, next: 'T -> Result<'U, 'E>) : Result<'U, 'E> = Result.bind next result
    member _.Zero() : Result<unit, 'E> = Ok()
    member _.Delay(body: unit -> Result<'T, 'E>) : unit -> Result<'T, 'E> = body
    member _.Run(body: unit -> Result<'T, 'E>) : Result<'T, 'E> = body ()

    member _.Combine(first: Result<unit, 'E>, second: unit -> Result<'T, 'E>) : Result<'T, 'E> =
        Result.bind second first

[<AutoOpen>]
module ResultSyntax =
    let result: ResultBuilder = ResultBuilder()

module Results =
    /// Fails with `error` unless `condition` holds.
    let require (condition: bool) (error: 'E) : Result<unit, 'E> = if condition then Ok() else Error error

    /// Threads a state through the items and stops at the first failure.
    let rec fold (step: 'S -> 'T -> Result<'S, 'E>) (state: 'S) (items: 'T list) : Result<'S, 'E> =
        match items with
        | [] -> Ok state
        | item :: rest ->
            match step state item with
            | Ok next -> fold step next rest
            | Error error -> Error error

    let iter (check: 'T -> Result<unit, 'E>) (items: 'T list) : Result<unit, 'E> =
        fold (fun () item -> check item) () items

    /// Fails on the first item whose key an earlier item already had.
    let unique (key: 'T -> 'K) (error: 'K -> 'E) (items: 'T list) : Result<unit, 'E> =
        let record (seen: Set<'K>) (item: 'T) =
            let found = key item
            if seen.Contains found then Error(error found) else Ok(seen.Add found)

        items |> fold record Set.empty |> Result.map ignore

    let map (convert: 'T -> Result<'U, 'E>) (items: 'T list) : Result<'U list, 'E> =
        items
        |> fold (fun converted item -> convert item |> Result.map (fun value -> value :: converted)) []
        |> Result.map List.rev
