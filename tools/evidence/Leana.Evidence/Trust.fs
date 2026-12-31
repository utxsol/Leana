/// What an approval requires. It comes from the trusted branch and never from the commit under
/// test, so a side commit cannot set its own requirements, stores or scan allowances.
module Leana.Evidence.Trust

open System.Threading
open Leana.Evidence.Stores

/// The anchor of trust is the `main` branch of the `origin` remote of the clone that runs the tool.
[<Literal>]
let private Remote = "origin"

[<Literal>]
let private Branch = "refs/heads/main"

[<Literal>]
let private LocalRefs = "refs/leana-evidence"

[<Literal>]
let private StoreSettingsPath = "tools/evidence/stores.json"

/// The requirements as one commit of the trusted branch states them.
type Requirements =
    { Commit: string
      Policy: Policy
      AcceptsRehearsals: bool
      /// The stores the policy requires, as the tracked configuration places them.
      Stores: IEvidenceStore list }

/// Fetches the trusted branch and returns its newest commit.
let tip (root: string) (cancel: CancellationToken) : TaskResult<string> =
    Git.fetchRef root Remote Branch $"{LocalRefs}/main" cancel

/// Fetches the spec tag of the trusted remote, so that a local tag cannot stand in for it.
let fetchSpecTag (root: string) (tag: string) (cancel: CancellationToken) : TaskResult<string> =
    taskResult {
        let target = $"{LocalRefs}/tags/{tag}"
        let! _ = Git.fetchRef root Remote $"refs/tags/{tag}" target cancel
        return target
    }

let requireOnTrusted
    (root: string)
    (commit: string)
    (trusted: string)
    (subject: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        do! Git.requireCommitId commit
        let! shallow = Git.isShallow root cancel
        do! Check.require (not shallow) (Untrusted "a shallow clone cannot show the history of the trusted branch")
        let! contained = Git.isOnFirstParentLine root commit trusted cancel
        let reason = $"{subject} {commit} is not on the first-parent history of the trusted branch of '{Remote}'"
        do! Check.require contained (Untrusted reason)
    }

let private requireKinds (stores: IEvidenceStore list) : Result<unit, EvidenceError> =
    let kinds = stores |> List.map _.Kind

    Check.require
        (List.contains FilesystemCopy kinds && List.contains GitHubReleaseCopy kinds)
        (Untrusted "the required stores must hold one filesystem copy and one GitHub release copy")

let private requiredStores (policy: Policy) (stores: IEvidenceStore list) : Result<IEvidenceStore list, EvidenceError> =
    let found = policy.RequiredStores |> List.map (select stores)

    match found |> List.tryPick (function Error error -> Some error | Ok _ -> None) with
    | Some error -> Error error
    | None -> Ok(found |> List.choose Result.toOption)

/// The requirements of one commit, which must be on the trusted branch.
let at (root: string) (commit: string) (cancel: CancellationToken) : TaskResult<Requirements> =
    taskResult {
        let! newest = tip root cancel
        do! requireOnTrusted root commit newest "the policy commit" cancel
        let! policyBytes = Git.fileAt root commit Policy.RelativePath cancel
        let! policy = Policy.parse policyBytes
        let! settings = Git.fileAt root commit StoreSettingsPath cancel
        let! configuration = Stores.parse $"{StoreSettingsPath} at {commit}" settings
        let! stores = requiredStores policy configuration.Stores
        do! requireKinds stores

        return
            { Commit = commit
              Policy = policy
              AcceptsRehearsals = configuration.AcceptsRehearsals
              Stores = stores }
    }
