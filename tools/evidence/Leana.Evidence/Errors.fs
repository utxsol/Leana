namespace Leana.Evidence

open System.Threading.Tasks

/// Why a bundle is not the one its tracked manifest and archive reference describe.
type BundleFault =
    | ReferenceMismatch of reason: string
    | BundleSizeMismatch of expected: int64 * actual: int64
    | BundleDigestMismatch of expected: string * actual: string
    | CorruptArchive of reason: string
    | TooManyEntries of limit: int
    | ExpandedTooLarge of limit: int64
    | UnsafePath of path: string
    | NotRegularFile of path: string
    | DuplicateEntry of path: string
    | OversizedEntry of path: string * limit: int64
    | MissingEntry of path: string
    | ExtraEntry of path: string
    | EntryMismatch of path: string
    | MissingClass of evidenceClass: string
    | UnexpectedClass of evidenceClass: string
    | FailedResult of evidenceClass: string
    | ForeignCommit of evidenceClass: string * commit: string

/// Where a scan rule matched. It never carries the matched text.
type SensitiveFinding = { File: string; Line: int; Rule: string }

type EvidenceError =
    | InvalidArgument of reason: string
    | InvalidDocument of name: string * reason: string
    | DirtyTree of changes: string list
    | HeadMismatch of expected: string * actual: string
    | CommandFailed of command: string * exitCode: int * detail: string
    | CommandUnavailable of command: string * reason: string
    | MissingEvidence of findings: string list
    | RejectedBundle of source: string * BundleFault
    | SensitiveData of findings: SensitiveFinding list
    | AlreadyExists of location: string
    | StoreUnavailable of store: string * reason: string
    | WrongBundleState of store: string * reason: string
    | GateNotApprovable of gate: string
    | Untrusted of reason: string

module EvidenceError =

    let private describeFault (fault: BundleFault) : string =
        match fault with
        | ReferenceMismatch reason -> reason
        | BundleSizeMismatch(expected, actual) -> $"the bundle has {actual} bytes instead of {expected}"
        | BundleDigestMismatch(expected, actual) -> $"the bundle digest is {actual} instead of {expected}"
        | CorruptArchive reason -> $"the archive is corrupt: {reason}"
        | TooManyEntries limit -> $"the archive has more than {limit} entries"
        | ExpandedTooLarge limit -> $"the archive expands to more than {limit} bytes"
        | UnsafePath path -> $"unsafe entry path '{path}'"
        | NotRegularFile path -> $"entry '{path}' is not a regular file"
        | DuplicateEntry path -> $"duplicate entry '{path}'"
        | OversizedEntry(path, limit) -> $"entry '{path}' is larger than {limit} bytes"
        | MissingEntry path -> $"missing entry '{path}'"
        | ExtraEntry path -> $"entry '{path}' is not in the manifest"
        | EntryMismatch path -> $"entry '{path}' does not match its recorded size and digest"
        | MissingClass name -> $"no result for required evidence class '{name}'"
        | UnexpectedClass name -> $"unexpected or repeated result for evidence class '{name}'"
        | FailedResult name -> $"evidence class '{name}' records a failure"
        | ForeignCommit(name, commit) -> $"evidence class '{name}' was recorded at commit {commit}"

    let private bullets (lines: string list) : string =
        lines |> List.map (fun line -> $"\n  - {line}") |> String.concat ""

    let describe (error: EvidenceError) : string =
        match error with
        | InvalidArgument reason -> reason
        | InvalidDocument(name, reason) -> $"{name} is invalid: {reason}"
        | DirtyTree changes -> $"the working tree is not clean:{bullets changes}"
        | HeadMismatch(expected, actual) -> $"HEAD is {actual}, not {expected}"
        | CommandFailed(command, exitCode, detail) -> $"'{command}' exited with {exitCode}: {detail}"
        | CommandUnavailable(command, reason) -> $"'{command}' could not be started: {reason}"
        | MissingEvidence findings -> $"the evidence is incomplete:{bullets findings}"
        | RejectedBundle(source, fault) -> $"bundle from {source} rejected: {describeFault fault}"
        | SensitiveData findings ->
            let lines = findings |> List.map (fun item -> $"{item.File}:{item.Line}: {item.Rule}")
            $"the evidence holds sensitive data:{bullets lines}"
        | AlreadyExists location -> $"refusing to overwrite {location}"
        | StoreUnavailable(store, reason) -> $"store '{store}' failed: {reason}"
        | WrongBundleState(store, reason) -> $"store '{store}': {reason}"
        | GateNotApprovable gate -> $"gate '{gate}' is a rehearsal and can never be approved"
        | Untrusted reason -> $"not trusted: {reason}"

type TaskResult<'T> = Task<Result<'T, EvidenceError>>

/// Sequences steps that can fail, stopping at the first error.
type TaskResultBuilder() =
    member _.Return(value: 'T) : TaskResult<'T> = Task.FromResult(Ok value)
    member _.ReturnFrom(step: TaskResult<'T>) : TaskResult<'T> = step
    member _.ReturnFrom(step: Result<'T, EvidenceError>) : TaskResult<'T> = Task.FromResult step
    member _.Zero() : TaskResult<unit> = Task.FromResult(Ok())
    member _.Delay(body: unit -> TaskResult<'T>) : unit -> TaskResult<'T> = body
    member _.Run(body: unit -> TaskResult<'T>) : TaskResult<'T> = body ()

    member _.Bind(step: TaskResult<'T>, next: 'T -> TaskResult<'U>) : TaskResult<'U> =
        task {
            match! step with
            | Ok value -> return! next value
            | Error error -> return Error error
        }

    member _.Bind(step: Result<'T, EvidenceError>, next: 'T -> TaskResult<'U>) : TaskResult<'U> =
        match step with
        | Ok value -> next value
        | Error error -> Task.FromResult(Error error)

    member _.Using(resource: 'R, body: 'R -> TaskResult<'T>) : TaskResult<'T> when 'R :> System.IDisposable =
        task {
            use _ = resource
            return! body resource
        }

    member this.For(items: 'T list, body: 'T -> TaskResult<unit>) : TaskResult<unit> =
        match items with
        | [] -> this.Zero()
        | item :: rest -> this.Bind(body item, (fun () -> this.For(rest, body)))

    member this.Combine(first: TaskResult<unit>, second: unit -> TaskResult<'T>) : TaskResult<'T> =
        this.Bind(first, second)

[<AutoOpen>]
module TaskResultSyntax =
    let taskResult: TaskResultBuilder = TaskResultBuilder()

module TaskResult =

    let ofTask (work: Task<'T>) : TaskResult<'T> =
        task {
            let! value = work
            return Ok value
        }

    /// Applies a step to each item in order, stopping at the first error.
    let traverse (step: 'T -> TaskResult<'U>) (items: 'T list) : TaskResult<'U list> =
        task {
            let results = ResizeArray<'U>()
            let mutable failure = ValueNone
            let mutable rest = items

            while failure.IsNone && not rest.IsEmpty do
                match! step rest.Head with
                | Ok value ->
                    results.Add value
                    rest <- rest.Tail
                | Error error -> failure <- ValueSome error

            return
                match failure with
                | ValueSome error -> Error error
                | ValueNone -> Ok(List.ofSeq results)
        }

module Check =

    let require (condition: bool) (error: EvidenceError) : Result<unit, EvidenceError> =
        if condition then Ok() else Error error
