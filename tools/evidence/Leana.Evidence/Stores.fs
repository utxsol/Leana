/// Where bundles are kept. The stores and their locations come from a configuration file, so
/// another store needs one more implementation of `IEvidenceStore` and a name in the policy.
module Leana.Evidence.Stores

open System
open System.IO
open System.Text
open System.Threading
open System.Threading.Tasks

/// `lock` makes the file named after it immutable; `inspect` prints its attributes like `lsattr`.
type FilesystemSettings =
    { Name: string
      Directory: string
      Lock: string list
      Inspect: string list }

/// `lockDirectory` holds the upload locks. Every shell of the machine must see the same one, which
/// rules out the temporary directory: a development shell has its own.
type GitHubSettings =
    { Name: string
      Repository: string
      Executable: string
      LockDirectory: string }

/// Stores for accepted gates refuse rehearsals; only a configuration for tests may take them.
type StoreSettings =
    { SchemaVersion: int
      AcceptsRehearsals: bool
      Filesystem: FilesystemSettings list
      GithubRelease: GitHubSettings list }

/// Names one bundle in every store.
type BundleKey = { Identity: string; File: string }

/// An uploaded bundle is a candidate. Publishing makes it accepted and immutable for good.
/// `Unlocked` is an accepted bundle that is not immutable, which counts as a failure.
type BundleState =
    | Absent
    | Candidate
    | Unlocked
    | Accepted

/// The two copies of a gate must be of different kinds, so that they fail for different reasons.
type StoreKind =
    | FilesystemCopy
    | GitHubReleaseCopy

type IEvidenceStore =
    abstract Name: string
    abstract Kind: StoreKind
    /// How records name the store's place. It is committed publicly, so it is never a local path.
    abstract Location: string
    abstract State: key: BundleKey * cancel: CancellationToken -> TaskResult<BundleState>
    /// Stores a new candidate; an identity that the store knows in any state is refused.
    abstract Upload: key: BundleKey * source: string * cancel: CancellationToken -> TaskResult<unit>
    /// Copies a bundle out of the store, whether candidate or accepted.
    abstract Fetch: key: BundleKey * destination: string * cancel: CancellationToken -> TaskResult<unit>
    /// Turns the candidate into an accepted, immutable bundle.
    abstract Publish: key: BundleKey * cancel: CancellationToken -> TaskResult<unit>

type Configuration =
    { AcceptsRehearsals: bool
      Stores: IEvidenceStore list }

let keyOf (reference: ArchiveReference) : Result<BundleKey, EvidenceError> =
    let identity = Schema.identity reference.Gate reference.Commit reference.Revision

    let isValid =
        Files.isName reference.Gate
        && Result.isOk (Git.requireCommitId reference.Commit)
        && reference.Revision >= Schema.FirstRevision
        && reference.Bundle.Path = $"{identity}.tar.gz"

    Check.require isValid (InvalidDocument("the archive reference", "its gate, commit, revision or bundle name is wrong"))
    |> Result.map (fun () ->
        { Identity = identity
          File = reference.Bundle.Path })

let private requireAbsent (store: IEvidenceStore) (key: BundleKey) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let! state = store.State(key, cancel)
        do! Check.require (state = Absent) (AlreadyExists $"{key.Identity} in store '{store.Name}'")
    }

/// Whether the store holds this identity, as a candidate or accepted, with exactly this digest.
let holds (key: BundleKey) (sha256: string) (cancel: CancellationToken) (store: IEvidenceStore) : TaskResult<bool> =
    taskResult {
        match! store.State(key, cancel) with
        | Absent -> return false
        | Candidate
        | Accepted
        | Unlocked ->
            return!
                Files.withTemporaryDirectory (fun directory ->
                    taskResult {
                        let path = Path.Combine(directory, key.File)
                        do! store.Fetch(key, path, cancel)
                        let! digest = TaskResult.ofTask (Files.digestAs key.File path cancel)
                        return digest.Sha256 = sha256
                    })
    }

let private requireLocked (store: IEvidenceStore) (key: BundleKey) (cancel: CancellationToken) : TaskResult<unit> =
    taskResult {
        let! state = store.State(key, cancel)
        do! Check.require (state = Accepted) (WrongBundleState(store.Name, $"{key.Identity} is not immutable"))
    }

let private refusePublish (store: IEvidenceStore) (key: BundleKey) (state: BundleState) : EvidenceError =
    match state with
    | Accepted -> AlreadyExists $"accepted {key.Identity} in store '{store.Name}'"
    | Absent -> WrongBundleState(store.Name, $"there is no candidate {key.Identity}")
    | Unlocked -> WrongBundleState(store.Name, $"{key.Identity} was published but is not immutable")
    | Candidate -> WrongBundleState(store.Name, $"{key.Identity} is still a candidate")

[<Literal>]
let private ImmutableAttribute = 'i'

/// Keeps candidates and accepted bundles in separate directories. An accepted file is read-only and
/// has the filesystem's immutable attribute.
type FilesystemStore(settings: FilesystemSettings) =

    let candidatePath (key: BundleKey) : string =
        Path.Combine(settings.Directory, "candidates", key.Identity, key.File)

    let acceptedPath (key: BundleKey) : string =
        Path.Combine(settings.Directory, "accepted", key.Identity, key.File)

    let guarded (work: unit -> Task<unit>) : TaskResult<unit> =
        task {
            try
                do! work ()
                return Ok()
            with
            | :? IOException
            | :? UnauthorizedAccessException as error -> return Error(StoreUnavailable(settings.Name, error.Message))
        }

    let copy (source: string) (destination: string) (cancel: CancellationToken) : Task<unit> =
        task {
            let access =
                FileStreamOptions(
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    UnixCreateMode = (UnixFileMode.UserRead ||| UnixFileMode.UserWrite)
                )

            use input = File.OpenRead source
            use output = new FileStream(destination, access)
            do! input.CopyToAsync(output, cancel)
            output.Flush true
        }

    /// Copies under a temporary name first, so an interrupted upload never looks complete.
    let upload (source: string) (destination: string) (cancel: CancellationToken) : Task<unit> =
        task {
            let partial = $"{destination}.{Guid.NewGuid():N}.partial"

            try
                Directory.CreateDirectory(Path.Combine(destination, "..") |> Path.GetFullPath) |> ignore
                do! copy source partial cancel
                File.Move(partial, destination, false)
            finally
                File.Delete partial
        }

    let attributes (command: string list) (path: string) (cancel: CancellationToken) : TaskResult<string> =
        taskResult {
            match command with
            | [] -> return! Error(StoreUnavailable(settings.Name, "a lock or inspect command is empty"))
            | executable :: arguments ->
                let! output =
                    ChildProcess.output
                        { Executable = executable
                          Arguments = arguments @ [ path ]
                          Directory = settings.Directory
                          Environment = [] }
                        cancel

                return Encoding.UTF8.GetString output
        }

    let isLocked (path: string) (cancel: CancellationToken) : TaskResult<bool> =
        taskResult {
            let! output = attributes settings.Inspect path cancel
            let flags = output.Split ' ' |> Array.head
            return flags.Contains ImmutableAttribute
        }

    let state (key: BundleKey) (cancel: CancellationToken) : TaskResult<BundleState> =
        taskResult {
            if not (Directory.Exists settings.Directory) then
                return! Error(StoreUnavailable(settings.Name, $"{settings.Directory} does not exist"))
            elif File.Exists(acceptedPath key) then
                let! locked = isLocked (acceptedPath key) cancel
                return if locked then Accepted else Unlocked
            elif File.Exists(candidatePath key) then
                return Candidate
            else
                return Absent
        }

    let moveToAccepted (key: BundleKey) : Task<unit> =
        task {
            let accepted = acceptedPath key
            Directory.CreateDirectory(Path.Combine(accepted, "..") |> Path.GetFullPath) |> ignore
            File.Move(candidatePath key, accepted, false)
            File.SetUnixFileMode(accepted, UnixFileMode.UserRead)
        }

    let lock (store: IEvidenceStore) (key: BundleKey) (cancel: CancellationToken) : TaskResult<unit> =
        taskResult {
            let! _ = attributes settings.Lock (acceptedPath key) cancel
            do! requireLocked store key cancel
        }

    interface IEvidenceStore with
        member _.Name = settings.Name
        member _.Kind = FilesystemCopy
        // The directory itself stays out of records; the tracked configuration says where it is.
        member _.Location = $"directory-sha256:{Files.digestText settings.Directory}"
        member _.State(key, cancel) = state key cancel

        member this.Upload(key, source, cancel) =
            taskResult {
                do! requireAbsent this key cancel
                do! guarded (fun () -> upload source (candidatePath key) cancel)
            }

        member _.Fetch(key, destination, cancel) =
            taskResult {
                let! found = state key cancel

                match found with
                | Absent -> return! Error(StoreUnavailable(settings.Name, $"it has no bundle {key.Identity}"))
                | Candidate -> return! guarded (fun () -> copy (candidatePath key) destination cancel)
                | Unlocked
                | Accepted -> return! guarded (fun () -> copy (acceptedPath key) destination cancel)
            }

        /// An interrupted publish leaves an unlocked bundle; publishing again completes it.
        member this.Publish(key, cancel) =
            taskResult {
                let! found = state key cancel

                match found with
                | Candidate ->
                    do! guarded (fun () -> moveToAccepted key)
                    return! lock this key cancel
                | Unlocked -> return! lock this key cancel
                | Absent
                | Accepted -> return! Error(refusePublish this key found)
            }

/// The fields of `gh release view --json` that tell a candidate from an accepted bundle.
type ReleaseView = { IsDraft: bool; IsImmutable: bool }

/// Keeps each bundle as the asset of its own release in a private repository, through `gh`.
/// A candidate is a draft release; publishing it makes GitHub's immutable releases protect it.
type GitHubReleaseStore(settings: GitHubSettings) =

    let unavailable (reason: string) : EvidenceError = StoreUnavailable(settings.Name, reason)

    let gh (arguments: string list) (cancel: CancellationToken) : TaskResult<ChildProcess.Captured> =
        ChildProcess.capture
            { Executable = settings.Executable
              Arguments = arguments
              Directory = Path.GetTempPath()
              Environment = [ "GH_PROMPT_DISABLED", "1" ] }
            cancel

    let requireSuccess (result: ChildProcess.Captured) : Result<unit, EvidenceError> =
        Check.require (result.ExitCode = 0) (unavailable result.Stderr)

    let release (arguments: string list) (cancel: CancellationToken) : TaskResult<ChildProcess.Captured> =
        gh ("release" :: arguments @ [ "--repo"; settings.Repository ]) cancel

    let query (endpoint: string) (field: string) (cancel: CancellationToken) : TaskResult<string> =
        taskResult {
            let! result = gh [ "api"; endpoint; "--jq"; field ] cancel
            do! requireSuccess result
            return Encoding.UTF8.GetString(result.Stdout).Trim()
        }

    /// Only a private repository that makes its published releases immutable may hold evidence.
    let requireProtected (cancel: CancellationToken) : TaskResult<unit> =
        taskResult {
            let! visibility = query $"repos/{settings.Repository}" ".visibility" cancel
            do! Check.require (visibility = "private") (unavailable $"the repository is '{visibility}', not private")
            let! immutable = query $"repos/{settings.Repository}/immutable-releases" ".enabled" cancel
            do! Check.require (immutable = "true") (unavailable "the repository does not enforce immutable releases")
        }

    /// GitHub lets several drafts carry one tag, and `gh release view` shows only one of them.
    let releaseCount (identity: string) (cancel: CancellationToken) : TaskResult<int> =
        taskResult {
            let filter = $".[] | select(.tag_name == \"{identity}\") | .id"
            let endpoint = $"repos/{settings.Repository}/releases?per_page=100"
            let! result = gh [ "api"; endpoint; "--paginate"; "--jq"; filter ] cancel
            do! requireSuccess result
            let output = Encoding.UTF8.GetString result.Stdout
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length
        }

    let viewState (key: BundleKey) (cancel: CancellationToken) : TaskResult<BundleState> =
        taskResult {
            let! result = release [ "view"; key.Identity; "--json"; "isDraft,isImmutable" ] cancel

            if result.ExitCode = 0 then
                let! view = Json.parse<ReleaseView> $"the release {key.Identity}" result.Stdout

                return
                    match view with
                    | { IsDraft = true } -> Candidate
                    | { IsImmutable = true } -> Accepted
                    | { IsImmutable = false } -> Unlocked
            elif result.Stderr.Contains("release not found", StringComparison.OrdinalIgnoreCase) then
                return Absent
            else
                return! Error(unavailable result.Stderr)
        }

    let state (key: BundleKey) (cancel: CancellationToken) : TaskResult<BundleState> =
        taskResult {
            match! releaseCount key.Identity cancel with
            | 0 -> return Absent
            | 1 -> return! viewState key cancel
            | count ->
                let reason = $"{count} releases are named {key.Identity}; remove the extra drafts by hand"
                return! Error(WrongBundleState(settings.Name, reason))
        }

    /// Keeps uploads of one bundle from this machine apart, since `gh` checks and creates separately.
    let lockUpload (identity: string) : Result<FileStream, EvidenceError> =
        let repository = Files.digestText settings.Repository
        let path = Path.Combine(settings.LockDirectory, $"leana-evidence-{repository}-{identity}.lock")

        try
            Directory.CreateDirectory settings.LockDirectory |> ignore
            Ok(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        with
        | :? IOException
        | :? UnauthorizedAccessException ->
            Error(unavailable $"another upload of {identity} is running, or its lock file cannot be opened")

    interface IEvidenceStore with
        member _.Name = settings.Name
        member _.Kind = GitHubReleaseCopy
        member _.Location = $"github.com/{settings.Repository}"
        member _.State(key, cancel) = state key cancel

        member this.Upload(key, source, cancel) =
            taskResult {
                do! requireProtected cancel
                use! _lock = Task.FromResult(lockUpload key.Identity)
                do! requireAbsent this key cancel
                let notes = $"Leana gate evidence {key.Identity}. See audit/gates/ in the source repository."

                let! result =
                    release [ "create"; key.Identity; source; "--draft"; "--title"; key.Identity; "--notes"; notes ] cancel

                do! requireSuccess result
                // Another machine may have created a draft meanwhile; this refuses the pair.
                let! _ = state key cancel
                return ()
            }

        member _.Fetch(key, destination, cancel) =
            taskResult {
                // Refuses a tag that several releases carry, where `download` would pick one.
                let! _ = state key cancel

                let! result =
                    release [ "download"; key.Identity; "--pattern"; key.File; "--output"; destination ] cancel

                do! requireSuccess result
                do! Check.require (File.Exists destination) (unavailable $"the release has no asset {key.File}")
            }

        member this.Publish(key, cancel) =
            taskResult {
                do! requireProtected cancel
                let! found = state key cancel
                do! Check.require (found = Candidate) (refusePublish this key found)
                let! result = release [ "edit"; key.Identity; "--draft=false" ] cancel
                do! requireSuccess result
                do! requireLocked this key cancel
            }

let private overlaps (left: string) (right: string) : bool =
    (left + "/").StartsWith(right + "/", StringComparison.Ordinal)
    || (right + "/").StartsWith(left + "/", StringComparison.Ordinal)

/// Two copies in one place are one copy: no shared or nested directory, no repeated repository.
let private sharedLocations (settings: StoreSettings) : string list =
    let directories = settings.Filesystem |> List.map (fun store -> Files.canonicalPath store.Directory)
    let repositories = settings.GithubRelease |> List.map _.Repository.ToLowerInvariant()

    [ for index, directory in List.indexed directories do
          if directories |> List.skip (index + 1) |> List.exists (overlaps directory) then
              directory
      for repository, count in List.countBy id repositories do
          if count > 1 then
              repository ]

let private isRepository (repository: string) : bool =
    match repository.Split '/' with
    | [| owner; name |] -> Files.isName owner && Files.isName name
    | _ -> false

let private faults (settings: StoreSettings) : string list =
    let names = (settings.Filesystem |> List.map _.Name) @ (settings.GithubRelease |> List.map _.Name)

    [ for name in names do
          if not (Files.isName name) then
              $"'{name}' is not a valid store name"
      if (List.distinct names).Length <> names.Length then
          "two stores have the same name"
      for store in settings.Filesystem do
          if not (Path.IsPathFullyQualified store.Directory) then
              $"'{store.Directory}' is not an absolute path"
      for store in settings.GithubRelease do
          if not (isRepository store.Repository) then
              $"'{store.Repository}' is not an owner/name repository"

          if not (Path.IsPathFullyQualified store.LockDirectory) then
              $"'{store.LockDirectory}' is not an absolute path"
      for location in sharedLocations settings do
          $"'{location}' is used by more than one store" ]

/// Reads a store configuration; `name` says where the bytes came from in an error.
let parse (name: string) (bytes: byte[]) : Result<Configuration, EvidenceError> =
    let configure (settings: StoreSettings) : Result<Configuration, EvidenceError> =
        let reasons = faults settings

        Check.require reasons.IsEmpty (InvalidDocument(name, String.Join("; ", reasons)))
        |> Result.map (fun () ->
            { AcceptsRehearsals = settings.AcceptsRehearsals
              Stores =
                (settings.Filesystem |> List.map (fun store -> FilesystemStore store :> IEvidenceStore))
                @ (settings.GithubRelease |> List.map (fun store -> GitHubReleaseStore store :> IEvidenceStore)) })

    Json.parse<StoreSettings> name bytes
    |> Result.bind (fun settings ->
        Schema.requireVersion name settings.SchemaVersion
        |> Result.bind (fun () -> configure settings))

let load (path: string) (cancel: CancellationToken) : TaskResult<Configuration> =
    taskResult {
        do! Check.require (File.Exists path) (InvalidDocument(path, "the file does not exist"))
        let! bytes = TaskResult.ofTask (File.ReadAllBytesAsync(path, cancel))
        return! parse path bytes
    }

let select (stores: IEvidenceStore list) (name: string) : Result<IEvidenceStore, EvidenceError> =
    match stores |> List.tryFind (fun store -> store.Name = name) with
    | Some store -> Ok store
    | None -> Error(InvalidArgument $"there is no store named '{name}'")
