module Leana.Evidence.Git

open System
open System.Text
open System.Threading

[<Literal>]
let private CommitLength = 40

let private git (root: string) (arguments: string list) (cancel: CancellationToken) : TaskResult<byte[]> =
    ChildProcess.output
        { Executable = "git"
          Arguments = arguments
          Directory = root
          Environment = [] }
        cancel

let private text (bytes: byte[]) : string = Encoding.UTF8.GetString(bytes).TrimEnd('\n')

let private records (separator: char) (bytes: byte[]) : string list =
    Encoding.UTF8.GetString(bytes).Split(separator, StringSplitOptions.RemoveEmptyEntries)
    |> List.ofArray

let root (directory: string) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! bytes = git directory [ "rev-parse"; "--show-toplevel" ] cancel
        return text bytes
    }

/// Only a full commit SHA names one commit forever; branches and short forms are refused.
let requireCommitId (commit: string) : Result<unit, EvidenceError> =
    Check.require
        (commit.Length = CommitLength && Seq.forall Char.IsAsciiHexDigitLower commit)
        (InvalidArgument $"'{commit}' is not a full lowercase commit SHA")

let head (root: string) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! bytes = git root [ "rev-parse"; "HEAD" ] cancel
        return text bytes
    }

let requireClean (root: string) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let! bytes = git root [ "status"; "--porcelain"; "--untracked-files=all" ] cancel
        let changes = records '\n' bytes
        do! Check.require changes.IsEmpty (DirtyTree changes)
    }

/// Requires a clean tree with exactly this commit checked out.
let requireAt (root: string) (commit: string) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        do! requireCommitId commit
        let! actual = head root cancel
        do! Check.require (actual = commit) (HeadMismatch(commit, actual))
        do! requireClean root cancel
    }

/// Tracked files under a path, relative to the root.
let trackedUnder (root: string) (path: string) (cancel: CancellationToken) : TaskResult<string list> =
    taskResult {
        let! bytes = git root [ "ls-files"; "-z"; "--"; path ] cancel
        return records '\000' bytes
    }

let fileAt (root: string) (commit: string) (path: string) (cancel: CancellationToken) : TaskResult<byte[]> =
    git root [ "show"; $"{commit}:{path}" ] cancel

let objectId (root: string) (expression: string) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! bytes = git root [ "rev-parse"; "--verify"; expression ] cancel
        return text bytes
    }
