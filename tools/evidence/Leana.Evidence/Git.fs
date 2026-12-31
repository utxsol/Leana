module Leana.Evidence.Git

open System
open System.Globalization
open System.Text
open System.Threading

[<Literal>]
let private CommitLength = 40

/// `git ls-files -v` marks a path that git was told not to compare: in lower case when it is
/// assumed unchanged, with this tag when its working copy is skipped.
[<Literal>]
let private SkippedTag = 'S'

let private command (root: string) (arguments: string list) : ChildProcess.Command =
    { Executable = "git"
      // Replacement refs would let a clone show other content under the same object name.
      Arguments = "--no-replace-objects" :: arguments
      Directory = root
      Environment = [] }

let private git (root: string) (arguments: string list) (cancel: CancellationToken) : TaskResult<byte[]> =
    ChildProcess.output (command root arguments) cancel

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

let private hiddenPaths (root: string) (cancel: CancellationToken) : TaskResult<string list> =
    taskResult {
        let! bytes = git root [ "ls-files"; "-v"; "-z" ] cancel

        return
            records '\000' bytes
            |> List.filter (fun entry -> Char.IsLower entry[0] || entry[0] = SkippedTag)
            |> List.map (fun entry -> $"'{entry[2..]}' is hidden from git status (assume-unchanged or skip-worktree)")
    }

let requireClean (root: string) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let! bytes = git root [ "status"; "--porcelain"; "--untracked-files=all" ] cancel
        let! hidden = hiddenPaths root cancel
        let changes = records '\n' bytes @ hidden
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

/// One file of a commit.
type Blob =
    { Path: string
      Mode: string
      Id: string }

let private parseBlob (record: string) : Blob =
    let tab = record.IndexOf '\t'
    let fields = record[.. tab - 1].Split ' '

    { Path = record[tab + 1 ..]
      Mode = fields[0]
      Id = fields[2] }

/// The files of a commit at or below a path.
let blobsUnder (root: string) (commit: string) (path: string) (cancel: CancellationToken) : TaskResult<Blob list> =
    taskResult {
        let! bytes = git root [ "ls-tree"; "-r"; "-z"; "--full-tree"; commit; "--"; path ] cancel
        return records '\000' bytes |> List.map parseBlob
    }

let blobContent (root: string) (id: string) (cancel: CancellationToken) : TaskResult<byte[]> =
    git root [ "cat-file"; "blob"; id ] cancel

let fileAt (root: string) (commit: string) (path: string) (cancel: CancellationToken) : TaskResult<byte[]> =
    git root [ "cat-file"; "blob"; $"{commit}:{path}" ] cancel

let objectId (root: string) (expression: string) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let! bytes = git root [ "rev-parse"; "--verify"; expression ] cancel
        return text bytes
    }

let commitTime (root: string) (commit: string) (cancel: CancellationToken) : TaskResult<DateTimeOffset> =
    taskResult {
        let! bytes = git root [ "show"; "--no-patch"; "--format=%cI"; commit ] cancel
        return DateTimeOffset.Parse(text bytes, CultureInfo.InvariantCulture)
    }

let isAncestor
    (root: string)
    (ancestor: string)
    (descendant: string)
    (cancel: CancellationToken)
    : TaskResult<bool> =
    taskResult {
        let merge = command root [ "merge-base"; "--is-ancestor"; ancestor; descendant ]
        let! result = ChildProcess.capture merge cancel
        let failure = CommandFailed(ChildProcess.display merge, result.ExitCode, result.Stderr)
        do! Check.require (result.ExitCode = 0 || result.ExitCode = 1) failure
        return result.ExitCode = 0
    }

/// Fetches one ref of a remote into a ref of this tool's own, and returns the object it names.
let fetchRef
    (root: string)
    (remote: string)
    (source: string)
    (target: string)
    (cancel: CancellationToken)
    : TaskResult<string> =
    taskResult {
        let! _ = git root [ "fetch"; "--quiet"; "--no-tags"; remote; $"+{source}:{target}" ] cancel
        return! objectId root target cancel
    }
