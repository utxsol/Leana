module Leana.Evidence.Tests.ApprovalTests

open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Approval
open Leana.Evidence.Stores
open Xunit

let private storeNames = Sample.policy.RequiredStores

type Case =
    { Repository: Sample.Repository
      Collected: Collection.Collected
      Session: Session }

let openCase (repository: Sample.Repository) (collected: Collection.Collected) : Case =
    { Repository = repository
      Collected = collected
      Session =
        { Root = repository.Root
          Directory = collected.Directory
          Identity = Sample.identity } }

let private forEachStore (step: string -> TaskResult<'T>) : Task<unit> =
    task {
        let! _ = storeNames |> TaskResult.traverse step |> Expect.ok
        return ()
    }

let uploadAll (case: Case) : Task<unit> =
    forEachStore (fun name -> upload case.Session name Sample.none)

let validateAll (case: Case) : Task<unit> =
    forEachStore (fun name -> validate case.Session name "A reviewer" Sample.none)

let private userApproval (case: Case) : TaskResult<unit> =
    recordApproval case.Session "The owner" "message of 2026-12-31" Sample.none

let recordUserApproval (case: Case) : Task<unit> = userApproval case |> Expect.ok

let publishAll (case: Case) : Task<unit> =
    forEachStore (fun name -> publish case.Session name Sample.none)

let withCase (work: Case -> Task<unit>) : Task<unit> =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        do! work (openCase repository collected)
    }

let private withPublished (work: Case -> Task<unit>) : Task<unit> =
    withCase (fun case ->
        task {
            do! uploadAll case
            do! validateAll case
            do! recordUserApproval case
            do! publishAll case
            do! work case
        })

/// The bundle as a store keeps it, as `candidates` or `accepted` where the store tells them apart.
let bundleFile (case: Case) (state: string) (store: string) : string =
    let file = case.Collected.Record.Reference.Bundle.Path
    let identity = file.Replace(".tar.gz", "")
    let folder = if store = "primary" then "releases" else state
    Path.Combine(case.Repository.Scratch, store, folder, identity, file)

/// Changes a stored file although it is read-only, as root could.
let private damage (file: string) (change: string -> unit) : unit =
    File.SetUnixFileMode(file, UnixFileMode.UserRead ||| UnixFileMode.UserWrite)
    change file

let private damages: (string -> unit) list =
    [ File.Delete
      fun file -> File.AppendAllText(file, "x")
      fun file -> File.WriteAllBytes(file, (File.ReadAllBytes file)[..100]) ]

let private isDetected (error: EvidenceError) : bool =
    error.IsWrongBundleState || error.IsRejectedBundle || error.IsStoreUnavailable

let private rewrite (case: Case) (file: string) (change: 'T -> 'T) : Task<unit> =
    task {
        let path = Path.Combine(case.Session.Directory, file)
        let! value = Json.read<'T> path Sample.none |> Expect.ok
        File.WriteAllBytes(path, Json.serialize (change value))
    }

[<Fact>]
let ``the whole way ends in a tracked record that passes a later audit`` () =
    withPublished (fun case ->
        task {
            let! destination = approve case.Session Sample.none |> Expect.ok
            let commit = case.Repository.Commit
            Assert.Equal(Path.Combine(case.Repository.Root, "audit", "gates", "gate", commit, "r1"), destination)

            Assert.Equal<string list>(
                [ "approval.json"; "archive.json"; "manifest.json"; "validation-backup.json"; "validation-primary.json" ],
                Files.listRelative destination
            )

            let! record = Verification.readRecord destination Sample.none |> Expect.ok
            Assert.Equal<byte[]>(case.Collected.Record.ManifestBytes, record.ManifestBytes)
            Assert.Equal<string list>(storeNames, record.Reference.Copies |> List.map _.Store)
            Assert.Equal(Some commit, record.Reference.TrustedCommit)
            let! again = approve case.Session Sample.none |> Expect.error
            Assert.True again.IsAlreadyExists
            let! copies = audit { case.Session with Directory = destination } Sample.none |> Expect.ok
            Assert.Equal(2, copies.Length)
        })

[<Fact>]
let ``candidates do not count for approval`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            do! validateAll case
            do! recordUserApproval case
            let! error = approve case.Session Sample.none |> Expect.error
            Assert.True error.IsWrongBundleState
            Assert.False(Directory.Exists(Path.Combine(case.Repository.Root, "audit")))
        })

[<Fact>]
let ``publishing needs a validation of every store and the user's approval`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            let publishFirst () = publish case.Session "primary" Sample.none
            let! _ = validate case.Session "primary" "A reviewer" Sample.none |> Expect.ok
            do! publishFirst () |> Expect.finding "store 'backup': no independent validation"
            let! _ = validate case.Session "backup" "A reviewer" Sample.none |> Expect.ok
            do! publishFirst () |> Expect.finding "no recorded user approval"
            do! recordUserApproval case
            let! _ = publishFirst () |> Expect.ok
            return ()
        })

[<Fact>]
let ``approval requires a passing validation in every store`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            do! userApproval case |> Expect.finding "store 'primary': no independent validation"
            Assert.False(File.Exists(Path.Combine(case.Session.Directory, Dossier.ApprovalFile)))
            let! _ = validate case.Session "primary" "A reviewer" Sample.none |> Expect.ok
            do! userApproval case |> Expect.finding "store 'backup': no independent validation"
            let! _ = validate case.Session "backup" "Another reviewer" Sample.none |> Expect.ok
            do! recordUserApproval case
            Assert.True(File.Exists(Path.Combine(case.Session.Directory, Dossier.ApprovalFile)))
        })

[<Fact>]
let ``a validation or approval of anything else does not count`` () =
    let zeros = String.replicate 64 "0"
    let backup = Dossier.validationFile "backup"

    let validation (change: StoreValidation -> StoreValidation) (case: Case) = rewrite case backup change
    let approval (change: UserApproval -> UserApproval) (case: Case) = rewrite case Dossier.ApprovalFile change

    let forgeries: (string * (Case -> Task<unit>)) list =
        [ "the validation failed", validation (fun item -> { item with Passed = false })
          "the validation is about another bundle", validation (fun item -> { item with BundleSha256 = zeros })
          "the validation is about another bundle", validation (fun item -> { item with ManifestSha256 = zeros })
          "the validation is about another bundle", validation (fun item -> { item with Revision = 2 })
          "the validation is about another location", validation (fun item -> { item with Location = "/elsewhere" })
          "the validation names no reviewer", validation (fun item -> { item with Reviewer = "" })
          "the user approval is about another bundle", approval (fun item -> { item with BundleSha256 = zeros })
          "names no approver or reference", approval (fun item -> { item with Reference = " " }) ]

    withPublished (fun case ->
        task {
            for expected, forge in forgeries do
                let originals =
                    [ backup; Dossier.ApprovalFile ]
                    |> List.map (fun file -> Path.Combine(case.Session.Directory, file))

                let contents = originals |> List.map File.ReadAllBytes
                do! forge case
                do! approve case.Session Sample.none |> Expect.finding expected
                List.iter2 (fun file (bytes: byte[]) -> File.WriteAllBytes(file, bytes)) originals contents

            let! _ = approve case.Session Sample.none |> Expect.ok
            return ()
        })

[<Fact>]
let ``a damaged candidate gets a recorded failed validation, which blocks publishing`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            damage (bundleFile case "candidates" "backup") (fun file -> File.AppendAllText(file, "x"))
            let! good = validate case.Session "primary" "A reviewer" Sample.none |> Expect.ok
            let! bad = validate case.Session "backup" "A reviewer" Sample.none |> Expect.ok
            Assert.True good.Passed
            Assert.Equal(case.Repository.Commit, good.ToolCommit)
            Assert.False bad.Passed
            let recorded = Path.Combine(case.Session.Directory, Dossier.validationFile "backup")
            Assert.DoesNotContain(case.Repository.Scratch, File.ReadAllText recorded)
            Assert.NotEqual<string>(good.BundleSha256, bad.BundleSha256)
            do! userApproval case |> Expect.finding "store 'backup': the validation failed"
            do! publish case.Session "primary" Sample.none |> Expect.finding "store 'backup': the validation failed"
            let! retry = validate case.Session "backup" "A reviewer" Sample.none |> Expect.error
            Assert.True retry.IsAlreadyExists
        })

[<Fact>]
let ``approval and audit detect a missing or altered copy in either store`` () =
    task {
        for name in storeNames do
            for change in damages do
                do!
                    withPublished (fun case ->
                        task {
                            let! destination = approve case.Session Sample.none |> Expect.ok
                            damage (bundleFile case "accepted" name) change
                            let tracked = { case.Session with Directory = destination }
                            let! audited = audit tracked Sample.none |> Expect.error
                            Assert.True(isDetected audited, EvidenceError.describe audited)
                            Directory.Delete(destination, true)
                            let! approved = approve case.Session Sample.none |> Expect.error
                            Assert.True(isDetected approved, EvidenceError.describe approved)
                            Assert.False(Directory.Exists destination)
                        })
    }

[<Fact>]
let ``approval fails when a store cannot be reached`` () =
    withPublished (fun case ->
        task {
            let refused () =
                task {
                    let! error = approve case.Session Sample.none |> Expect.error
                    Assert.True(error.IsStoreUnavailable, EvidenceError.describe error)
                    Assert.False(Directory.Exists(Path.Combine(case.Repository.Root, "audit")))
                }

            let failure = Path.Combine(case.Repository.Scratch, "primary", "failure")
            File.WriteAllText(failure, "HTTP 502: Bad Gateway")
            do! refused ()
            File.Delete failure
            let backup = Path.Combine(case.Repository.Scratch, "backup")
            Directory.Move(backup, backup + "-gone")
            do! refused ()
        })

[<Fact>]
let ``the bundle can be recovered from either store when the other is lost`` () =
    withPublished (fun case ->
        task {
            let scratch = case.Repository.Scratch
            let original = File.ReadAllBytes(Sample.bundlePath case.Collected)

            let remote: IEvidenceStore =
                GitHubReleaseStore(Sample.githubSettings "primary" (Path.Combine(scratch, "primary", "gh")))

            let survivors =
                [ Path.Combine(scratch, "primary", "releases"), Sample.filesystemStore scratch "backup"
                  Path.Combine(scratch, "backup"), remote ]

            for lost, surviving in survivors do
                Directory.Move(lost, lost + "-lost")
                let destination = Path.Combine(scratch, $"recovered-from-{surviving.Name}")
                do! fetch case.Collected.Record surviving destination Sample.none |> Expect.ok
                Assert.Equal<byte[]>(original, File.ReadAllBytes destination)
                Directory.Move(lost + "-lost", lost)
        })

[<Fact>]
let ``a corrupt copy is never handed to the caller, and a damaged bundle is never uploaded`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            damage (bundleFile case "candidates" "backup") (fun file -> File.AppendAllText(file, "x"))
            let destination = Path.Combine(case.Repository.Scratch, "recovered")
            let backup = Sample.filesystemStore case.Repository.Scratch "backup"
            let! _ = fetch case.Collected.Record backup destination Sample.none |> Expect.fault
            Assert.False(File.Exists destination)
            File.AppendAllText(Sample.bundlePath case.Collected, "x")
            let! fault = upload case.Session "primary" Sample.none |> Expect.fault
            Assert.True fault.IsBundleSizeMismatch
        })

[<Fact>]
let ``an upload and every committed record are scanned`` () =
    withCase (fun case ->
        task {
            let leaky = { case.Session with Identity = { Sample.identity with User = "frozen" } }
            let! refusedUpload = upload leaky "primary" Sample.none |> Expect.error
            Assert.True refusedUpload.IsSensitiveData
            do! uploadAll case
            do! validateAll case
            let! refusedReviewer = validate case.Session "primary" "planted-user" Sample.none |> Expect.error
            Assert.True refusedReviewer.IsSensitiveData
            let! refusedApprover = recordApproval case.Session "owner@example.com" "chat" Sample.none |> Expect.error
            Assert.True refusedApprover.IsSensitiveData
            Assert.False(File.Exists(Path.Combine(case.Session.Directory, Dossier.ApprovalFile)))
        })

[<Fact>]
let ``a rehearsal is refused by the real stores and is never approved`` () =
    task {
        use! repository = Sample.create ()
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let! collected = Sample.collectAs repository "rehearsal" "collected" |> Expect.ok
        let case = openCase repository collected
        let! refused = upload case.Session "primary" Sample.none |> Expect.error
        Assert.True refused.IsInvalidArgument
        Sample.writeStores repository.Root { Sample.storeSettings repository.Scratch with AcceptsRehearsals = true }
        let! trusted = Sample.commitAll repository "Let the stores take rehearsals"
        do! Sample.publishMain trusted
        do! uploadAll case
        do! validateAll case
        do! recordUserApproval case
        do! publishAll case
        let! error = approve case.Session Sample.none |> Expect.error
        Assert.Equal(GateNotApprovable "rehearsal", error)
    }

[<Fact>]
let ``the trusted policy alone decides how many stores are required`` () =
    task {
        use! original = Sample.create ()
        let names = Sample.policy.RequiredStores @ [ "offsite" ]
        Sample.writePolicy original.Root { Sample.policy with RequiredStores = names }
        let settings = Sample.storeSettings original.Scratch
        let offsite = Sample.filesystemSettings original.Scratch "offsite"
        Sample.writeStores original.Root { settings with Filesystem = settings.Filesystem @ [ offsite ] }
        Sample.filesystemStore original.Scratch "offsite" |> ignore
        let! repository = Sample.commitAll original "Require a third store"
        do! Sample.publishMain repository
        do! Sample.recordAll repository
        let! collected = Sample.collectAs repository "gate" "collected" |> Expect.ok
        let case = openCase repository collected
        do! uploadAll case
        do! validateAll case
        do! userApproval case |> Expect.finding "store 'offsite': no independent validation"
        do! publish case.Session "primary" Sample.none |> Expect.finding "store 'offsite': no independent validation"
        let! _ = upload case.Session "offsite" Sample.none |> Expect.ok
        let! _ = validate case.Session "offsite" "A reviewer" Sample.none |> Expect.ok
        do! recordUserApproval case

        for name in names do
            let! _ = publish case.Session name Sample.none |> Expect.ok
            ()

        let! _ = approve case.Session Sample.none |> Expect.ok
        return ()
    }
