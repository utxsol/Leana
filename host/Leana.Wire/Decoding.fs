namespace Leana.Wire

type WireSection =
    | HeaderSection
    | ArenaSection
    | AuxPoolSection
    | LratSection
    | SbpfSection

/// Why bytes have no typed form. `Status` is the registry entry for the broken wire rule; it is a
/// decoder diagnostic and never a kernel verdict.
type DecodeError =
    { Status: StatusCode
      Section: WireSection
      WordOffset: int }

type internal ResultBuilder() =
    member _.Bind(result: Result<'a, 'e>, next: 'a -> Result<'b, 'e>) : Result<'b, 'e> = Result.bind next result
    member _.Return(value: 'a) : Result<'a, 'e> = Ok value
    member _.ReturnFrom(result: Result<'a, 'e>) : Result<'a, 'e> = result

[<AutoOpen>]
module internal ResultSyntax =

    let result = ResultBuilder()

    let require (condition: bool) (error: 'e) : Result<unit, 'e> =
        if condition then Ok() else Error error

/// Reads a section front to back. No read can pass the end of the section.
type internal WordCursor(words: uint32[], section: WireSection) =

    let mutable position = 0

    member _.AtEnd: bool = position = words.Length

    member _.Fault(status: StatusCode) : DecodeError =
        { Status = status
          Section = section
          WordOffset = position }

    /// Takes `count` words, or fails with `overrun` when fewer remain.
    member this.Take(count: uint32, overrun: StatusCode) : Result<uint32[], DecodeError> =
        if uint64 count > uint64 (words.Length - position) then
            Error(this.Fault overrun)
        else
            let taken = Array.sub words position (int count)
            position <- position + int count
            Ok taken

    member this.TakeWord(overrun: StatusCode) : Result<uint32, DecodeError> =
        this.Take(1u, overrun) |> Result.map Array.head

module internal Decoding =

    let private readWhile (hasMore: int -> bool) (read: int -> Result<'a, 'e>) : Result<'a[], 'e> =
        let items = ResizeArray()

        let rec loop () =
            if not (hasMore items.Count) then
                Ok(items.ToArray())
            else
                match read items.Count with
                | Ok item ->
                    items.Add item
                    loop ()
                | Error error -> Error error

        loop ()

    /// Reads a declared number of items. Nothing is reserved up front, so a hostile count costs
    /// nothing beyond the words that are really there.
    let readCount (count: uint32) (read: int -> Result<'a, 'e>) : Result<'a[], 'e> =
        readWhile (fun taken -> uint32 taken < count) read

    let readToEnd (cursor: WordCursor) (read: int -> Result<'a, 'e>) : Result<'a[], 'e> =
        readWhile (fun _ -> not cursor.AtEnd) read
