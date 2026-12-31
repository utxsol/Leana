/// Where bundles are kept. The stores and their locations come from a configuration file.
module Leana.Evidence.Stores

open System
open System.IO
open System.Text
open System.Threading
open System.Threading.Tasks

type FilesystemSettings = { Name: string; Directory: string }

type GitHubSettings =
    { Name: string
      Repository: string
      Executable: string }

type StoreSettings =
    { SchemaVersion: int
      Filesystem: FilesystemSettings list
      GithubRelease: GitHubSettings list }

/// Names one bundle in every store.
type BundleKey =
    { Gate: string
      Commit: string
      File: string }

type IEvidenceStore =
    abstract Name: string
    abstract Location: string
    /// Stores a bundle that the store does not hold yet; an existing one is never replaced.
    abstract Publish: key: BundleKey * source: string * cancel: CancellationToken -> TaskResult<unit>
    abstract Fetch: key: BundleKey * destination: string * cancel: CancellationToken -> TaskResult<unit>

let keyOf (reference: ArchiveReference) : Result<BundleKey, EvidenceError> =
    let isValid =
        [ reference.Gate; reference.Commit ] |> List.forall Files.isName
        && Files.isSafeRelativePath reference.Bundle.Path
        && not (reference.Bundle.Path.Contains '/')

    Check.require isValid (InvalidDocument("the archive reference", "it has an unsafe gate, commit or bundle name"))
    |> Result.map (fun () ->
        { Gate = reference.Gate
          Commit = reference.Commit
          File = reference.Bundle.Path })

type FilesystemStore(settings: FilesystemSettings) =

    let pathOf (key: BundleKey) : string =
        Path.Combine(settings.Directory, key.Gate, key.Commit, key.File)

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
            use input = File.OpenRead source
            use output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write)
            do! input.CopyToAsync(output, cancel)
            output.Flush true
        }

    /// Copies under a temporary name first, so an interrupted publish never looks complete.
    let publish (source: string) (destination: string) (cancel: CancellationToken) : Task<unit> =
        task {
            let partial = $"{destination}.{Guid.NewGuid():N}.partial"

            try
                Directory.CreateDirectory(Path.Combine(destination, "..") |> Path.GetFullPath) |> ignore
                do! copy source partial cancel
                File.Move(partial, destination, false)
            finally
                File.Delete partial
        }

    interface IEvidenceStore with
        member _.Name = settings.Name
        member _.Location = settings.Directory

        member _.Publish(key, source, cancel) =
            let destination = pathOf key

            if not (Directory.Exists settings.Directory) then
                Task.FromResult(Error(StoreUnavailable(settings.Name, $"{settings.Directory} does not exist")))
            elif File.Exists destination then
                Task.FromResult(Error(AlreadyExists destination))
            else
                guarded (fun () -> publish source destination cancel)

        member _.Fetch(key, destination, cancel) =
            guarded (fun () -> copy (pathOf key) destination cancel)

/// Keeps each bundle as the asset of its own release in a private repository, through `gh`.
type GitHubReleaseStore(settings: GitHubSettings) =

    let unavailable (reason: string) : EvidenceError = StoreUnavailable(settings.Name, reason)

    let tagOf (key: BundleKey) : string = $"evidence-{key.Gate}-{key.Commit}"

    let gh (arguments: string list) (cancel: CancellationToken) : TaskResult<ChildProcess.Captured> =
        ChildProcess.capture
            { Executable = settings.Executable
              Arguments = arguments @ [ "--repo"; settings.Repository ]
              Directory = Path.GetTempPath()
              Environment = [ "GH_PROMPT_DISABLED", "1" ] }
            cancel

    let requireSuccess (result: ChildProcess.Captured) : Result<unit, EvidenceError> =
        Check.require (result.ExitCode = 0) (unavailable result.Stderr)

    /// Evidence may hold details that do not belong in public, so only a private repository will do.
    let requirePrivate (cancel: CancellationToken) : TaskResult<unit> =
        taskResult {
            let! result =
                ChildProcess.capture
                    { Executable = settings.Executable
                      Arguments = [ "repo"; "view"; settings.Repository; "--json"; "visibility"; "--jq"; ".visibility" ]
                      Directory = Path.GetTempPath()
                      Environment = [ "GH_PROMPT_DISABLED", "1" ] }
                    cancel

            do! requireSuccess result
            let visibility = Encoding.UTF8.GetString(result.Stdout).Trim()
            do! Check.require (visibility = "PRIVATE") (unavailable $"the repository is {visibility}, not PRIVATE")
        }

    let requireAbsent (tag: string) (cancel: CancellationToken) : TaskResult<unit> =
        taskResult {
            let! result = gh [ "release"; "view"; tag ] cancel
            do! Check.require (result.ExitCode <> 0) (AlreadyExists $"release {tag} in {settings.Repository}")
            let isAbsent = result.Stderr.Contains("release not found", StringComparison.OrdinalIgnoreCase)
            do! Check.require isAbsent (unavailable result.Stderr)
        }

    interface IEvidenceStore with
        member _.Name = settings.Name
        member _.Location = $"github.com/{settings.Repository}"

        member _.Publish(key, source, cancel) =
            taskResult {
                let tag = tagOf key
                do! requirePrivate cancel
                do! requireAbsent tag cancel
                let notes = $"Evidence bundle for gate {key.Gate} at commit {key.Commit}."
                let! result = gh [ "release"; "create"; tag; source; "--title"; tag; "--notes"; notes ] cancel
                do! requireSuccess result
            }

        member _.Fetch(key, destination, cancel) =
            taskResult {
                let! result =
                    gh [ "release"; "download"; tagOf key; "--pattern"; key.File; "--output"; destination ] cancel

                do! requireSuccess result
                do! Check.require (File.Exists destination) (unavailable $"the release has no asset {key.File}")
            }

let private resolveDirectory (directory: string) : string =
    let resolved =
        if Directory.Exists directory then
            Directory.ResolveLinkTarget(directory, true) |> Option.ofObj |> Option.map _.FullName
        else
            None

    Path.TrimEndingDirectorySeparator(Path.GetFullPath(defaultArg resolved directory))

let private overlaps (left: string) (right: string) : bool =
    (left + "/").StartsWith(right + "/", StringComparison.Ordinal)
    || (right + "/").StartsWith(left + "/", StringComparison.Ordinal)

/// Two copies in one place are one copy: no shared or nested directory, no repeated repository.
let private sharedLocations (settings: StoreSettings) : string list =
    let directories = settings.Filesystem |> List.map (fun store -> resolveDirectory store.Directory)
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
      for location in sharedLocations settings do
          $"'{location}' is used by more than one store" ]

let load (path: string) (cancel: CancellationToken) : TaskResult<IEvidenceStore list> =
    taskResult {
        let! settings = Json.read<StoreSettings> path cancel
        do! Schema.requireVersion path settings.SchemaVersion
        let reasons = faults settings
        do! Check.require reasons.IsEmpty (InvalidDocument(path, String.Join("; ", reasons)))

        return
            (settings.Filesystem |> List.map (fun store -> FilesystemStore store :> IEvidenceStore))
            @ (settings.GithubRelease |> List.map (fun store -> GitHubReleaseStore store :> IEvidenceStore))
    }

let select (name: string) (stores: IEvidenceStore list) : Result<IEvidenceStore, EvidenceError> =
    match stores |> List.tryFind (fun store -> store.Name = name) with
    | Some store -> Ok store
    | None -> Error(InvalidArgument $"there is no store named '{name}'")
