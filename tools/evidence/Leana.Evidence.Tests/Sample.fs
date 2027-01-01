/// A small repository with its own policy, whose gate runs in milliseconds.
module Leana.Evidence.Tests.Sample

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.Evidence

let none: CancellationToken = CancellationToken.None

let policy: Policy =
    { SchemaVersion = Schema.Version
      RequiredStores = [ "primary"; "backup" ]
      ScanAllowances = []
      SpecTag = "frozen"
      Specs = [ "docs/spec.md" ]
      Pins = [ "pins/" ]
      Tools =
        [ { Name = "git"
            Executable = "git"
            VersionArguments = [ "--version" ] } ]
      CommandClasses =
        [ { Name = "proofs"
            Command = [ "bash"; "gate.sh"; "proofs" ]
            BundleRoot = "audit"
            RequiredOutputs = [ "proofs/result.log" ] }
          { Name = "fuzz"
            Command = [ "bash"; "gate.sh"; "fuzz" ]
            BundleRoot = "audit/qa-evidence"
            RequiredOutputs = [ "fuzz/" ] } ]
      AttestedClasses = [ { Name = "review" } ]
      TrackedFiles = [ { Source = "docs/readme.txt"; Suffix = ".txt"; Destination = "audit/" } ]
      Gates =
        [ { Name = "gate"
            Approvable = true
            Classes = [ "proofs"; "fuzz"; "review" ] }
          { Name = "rehearsal"
            Approvable = false
            Classes = [ "proofs" ] } ] }

/// Exits with the content of `exit-code`, and writes into the tree when `litter` exists.
let private gateScript: string =
    """set -eu
mkdir -p "$LEANA_EVIDENCE_DIR/$1"
echo "$1 passed" > "$LEANA_EVIDENCE_DIR/$1/result.log"
echo "note" > "$LEANA_EVIDENCE_DIR/note.txt"
echo "running $1"
echo "warning" >&2
if [ -f litter ]; then echo litter > stray.txt; fi
exit "$(cat exit-code)"
"""

type Repository =
    { Scratch: string
      Workspace: Runs.Workspace
      Commit: string }

    member this.Root: string = this.Workspace.Root

    interface IDisposable with
        member this.Dispose() = Directory.Delete(this.Scratch, true)

let git (root: string) (arguments: string list) : Task<unit> =
    task {
        let identity = [ "-c"; "user.name=Test"; "-c"; "user.email=test@example.invalid"; "-c"; "commit.gpgsign=false" ]

        let! _ =
            ChildProcess.output
                { Executable = "git"
                  Arguments = identity @ arguments
                  Directory = root
                  // The tests set their repositories up without the account's or the system's settings.
                  Environment = [ "GIT_CONFIG_GLOBAL", "/dev/null"; "GIT_CONFIG_NOSYSTEM", "1" ] }
                none
            |> Expect.ok

        return ()
    }

let writeFile (root: string) (path: string) (content: string) : unit =
    let file = FileInfo(Path.Combine(root, path))
    file.Directory |> Option.ofObj |> Option.iter _.Create()
    File.WriteAllText(file.FullName, content)

let private script (name: string) : string = Path.Combine(AppContext.BaseDirectory, name)

/// A filesystem store whose immutable attribute is simulated beside it, in `<name>-attributes`.
let filesystemSettings (scratch: string) (name: string) : Stores.FilesystemSettings =
    let attributes = Path.Combine(scratch, $"{name}-attributes")

    { Name = name
      Directory = Path.Combine(scratch, name)
      Lock = [ "bash"; script "fake-attributes.sh"; attributes; "lock" ]
      Inspect = [ "bash"; script "fake-attributes.sh"; attributes; "inspect" ] }

let filesystemStore (scratch: string) (name: string) : Stores.IEvidenceStore =
    let settings = filesystemSettings scratch name
    Directory.CreateDirectory settings.Directory |> ignore
    Directory.CreateDirectory(Path.Combine(scratch, $"{name}-attributes")) |> ignore
    Stores.FilesystemStore settings

/// The upload locks go beside the fake `gh`, and so vanish with the scratch directory.
let githubSettings (name: string) (executable: string) : Stores.GitHubSettings =
    let beside = Path.GetDirectoryName executable |> Option.ofObj |> Option.defaultValue executable

    { Name = name
      Repository = "someone/evidence"
      Executable = executable
      LockDirectory = Path.Combine(beside, "locks") }

/// Puts a private copy of fake-gh.sh, whose state lives beside it, into the directory.
let installGh (directory: string) : string =
    Directory.CreateDirectory directory |> ignore
    let executable = Path.Combine(directory, "gh")
    File.Copy(script "fake-gh.sh", executable)
    File.SetUnixFileMode(executable, UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute)
    File.WriteAllText(Path.Combine(directory, "visibility"), "private")
    File.WriteAllText(Path.Combine(directory, "immutable"), "true")
    executable

let githubStore (directory: string) : Stores.IEvidenceStore =
    Stores.GitHubReleaseStore(githubSettings "remote" (installGh directory))

/// The stores of the sample policy: `primary` is a GitHub release store, `backup` a filesystem.
let storeSettings (scratch: string) : Stores.StoreSettings =
    { SchemaVersion = Schema.Version
      AcceptsRehearsals = false
      Filesystem = [ filesystemSettings scratch "backup" ]
      GithubRelease = [ githubSettings "primary" (Path.Combine(scratch, "primary", "gh")) ] }

[<Literal>]
let private StoresPath = "tools/evidence/stores.json"

let writeStores (root: string) (settings: Stores.StoreSettings) : unit =
    writeFile root StoresPath (Text.Encoding.UTF8.GetString(Json.serialize settings))

let writePolicy (root: string) (policy: Policy) : unit =
    writeFile root Policy.RelativePath (Text.Encoding.UTF8.GetString(Json.serialize policy))

/// Moves the trusted branch to the checked out commit.
let publishMain (repository: Repository) : Task<unit> =
    git repository.Root [ "push"; "--quiet"; "--force"; "origin"; "HEAD:refs/heads/main" ]

let commitAll (repository: Repository) (message: string) : Task<Repository> =
    task {
        do! git repository.Root [ "add"; "--all" ]
        do! git repository.Root [ "commit"; "--quiet"; "--message"; message ]
        let! commit = Git.head repository.Root none |> Expect.ok
        return { repository with Commit = commit }
    }

let private writeTree (root: string) (scratch: string) : unit =
    writeFile root "docs/spec.md" "the spec\n"
    writeFile root "pins/lock" "pinned\n"
    writeFile root "gate.sh" gateScript
    writeFile root "exit-code" "0"
    writeFile root "docs/readme.txt" "An ordinary tracked file.\n"
    writePolicy root policy
    writeStores root (storeSettings scratch)

/// A repository whose first commit, with its spec tag, is on the trusted branch of its remote.
let create () : Task<Repository> =
    task {
        let scratch = Directory.CreateTempSubdirectory("leana-evidence-test-").FullName
        let root = Path.Combine(scratch, "tree")
        let origin = Path.Combine(scratch, "origin.git")
        do! git scratch [ "init"; "--quiet"; "--bare"; "--initial-branch=main"; origin ]
        do! git scratch [ "init"; "--quiet"; "--initial-branch=main"; root ]
        writeTree root scratch
        installGh (Path.Combine(scratch, "primary")) |> ignore
        filesystemStore scratch "backup" |> ignore

        let! repository =
            commitAll
                { Scratch = scratch
                  Workspace =
                    { Root = root
                      Evidence = Path.Combine(scratch, "evidence") }
                  Commit = "" }
                "Start"

        do! git root [ "tag"; "frozen" ]
        do! git root [ "remote"; "add"; "origin"; origin ]
        do! publishMain repository
        do! git root [ "push"; "--quiet"; "origin"; "frozen" ]
        return repository
    }

let run (repository: Repository) (className: string) : TaskResult<RunRecord> =
    Runs.run repository.Workspace policy repository.Commit className none

let reportName = "report.md"

/// Writes a review report and a statement about it, changed by `adjust`, and imports both.
let attestWith (repository: Repository) (adjust: Attestation -> Attestation) : TaskResult<Attestation> =
    taskResult {
        let report = Path.Combine(repository.Scratch, reportName)
        let statement = Path.Combine(repository.Scratch, "statement.json")
        File.WriteAllText(report, "No findings.\n")
        let! digest = TaskResult.ofTask (Files.digestAs reportName report none)

        let accepting: Attestation =
            { SchemaVersion = Schema.Version
              Class = "review"
              Commit = repository.Commit
              Author = "An independent reviewer"
              SignedOn = DateOnly(2026, 12, 31)
              Accepted = true
              Report = digest }

        File.WriteAllBytes(statement, Json.serialize (adjust accepting))
        return! Runs.attest repository.Workspace policy "review" statement report none
    }

/// Records every class the sample gate needs.
let recordAll (repository: Repository) : Task<unit> =
    task {
        let! _ = run repository "proofs" |> Expect.ok
        let! _ = run repository "fuzz" |> Expect.ok
        let! _ = attestWith repository id |> Expect.ok
        return ()
    }

/// Names that a scan must not find, unlike the real ones of whatever machine runs the tests.
let identity: Scan.Identity =
    { User = "planted-user"
      Host = "planted-host" }

let request (repository: Repository) (gate: string) (name: string) : Collection.Request =
    { Gate = gate
      Commit = repository.Commit
      Revision = Schema.FirstRevision
      Corrects = None
      Destination = Path.Combine(repository.Scratch, name) }

let collectAs (repository: Repository) (gate: string) (name: string) : TaskResult<Collection.Collected> =
    Collection.collect repository.Workspace policy identity (request repository gate name) none

let createCollected () : Task<Repository * Collection.Collected> =
    task {
        let! repository = create ()
        do! recordAll repository
        let! collected = collectAs repository "gate" "collected" |> Expect.ok
        return repository, collected
    }

let bundlePath (collected: Collection.Collected) : string =
    Path.Combine(collected.Directory, collected.Record.Reference.Bundle.Path)

let classFile (repository: Repository) (className: string) (file: string) : string =
    Path.Combine(Runs.classDirectory repository.Workspace repository.Commit className, file)
