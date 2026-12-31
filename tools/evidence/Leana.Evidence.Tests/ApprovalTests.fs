module Leana.Evidence.Tests.ApprovalTests

open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Approval
open Leana.Evidence.Stores
open Xunit

let private storeNames = Sample.policy.RequiredStores

type private Case =
    { Repository: Sample.Repository
      Collected: Collection.Collected
      Session: Session }

let private openCase (repository: Sample.Repository) (collected: Collection.Collected) (rehearsals: bool) : Case =
    { Repository = repository
      Collected = collected
      Session =
        { Root = repository.Root
          Directory = collected.Directory
          Identity = Sample.identity
          Configuration =
            { AcceptsRehearsals = rehearsals
              Stores = storeNames |> List.map (Sample.filesystemStore repository.Scratch) } } }

let private forEachStore (step: string -> TaskResult<'T>) : Task<unit> =
    task {
        let! _ = storeNames |> TaskResult.traverse step |> Expect.ok
        return ()
    }

let private uploadAll (case: Case) = forEachStore (fun name -> upload case.Session name Sample.none)

let private validateAll (case: Case) =
    forEachStore (fun name -> validate case.Session name "A reviewer" Sample.none)

let private userApproval (case: Case) : TaskResult<unit> =
    recordApproval case.Session "The owner" "message of 2026-12-31" Sample.none

let private recordUserApproval (case: Case) : Task<unit> = userApproval case |> Expect.ok

let private publishAll (case: Case) = forEachStore (fun name -> publish case.Session name Sample.none)

let private withCase (work: Case -> Task<unit>) : Task<unit> =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        do! work (openCase repository collected false)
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

let private bundleFile (case: Case) (state: string) (store: string) : string =
    let file = case.Collected.Record.Reference.Bundle.Path
    let identity = file.Replace(".tar.gz", "")
    Path.Combine(case.Repository.Scratch, store, state, identity, file)

/// Changes a stored file although it is read-only, as root could.
let private damage (file: string) (change: string -> unit) : unit =
    File.SetUnixFileMode(file, UnixFileMode.UserRead ||| UnixFileMode.UserWrite)
    change file

let private damages: (string -> unit) list =
    [ File.Delete
      fun file -> File.AppendAllText(file, "x")
      fun file -> File.WriteAllBytes(file, (File.ReadAllBytes file)[..100]) ]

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

    let forgeries: (string * (Case -> Task<unit>)) list =
        [ "the validation failed", (fun case -> rewrite case backup (fun (item: StoreValidation) -> { item with Passed = false }))
          "the validation is about another bundle",
          (fun case -> rewrite case backup (fun (item: StoreValidation) -> { item with BundleSha256 = zeros }))
          "the validation is about another bundle",
          (fun case -> rewrite case backup (fun (item: StoreValidation) -> { item with ManifestSha256 = zeros }))
          "the validation is about another bundle",
          (fun case -> rewrite case backup (fun (item: StoreValidation) -> { item with Revision = 2 }))
          "the validation is about another location",
          (fun case -> rewrite case backup (fun (item: StoreValidation) -> { item with Location = "/elsewhere" }))
          "the validation names no reviewer",
          (fun case -> rewrite case backup (fun (item: StoreValidation) -> { item with Reviewer = "" }))
          "the user approval is about another bundle",
          (fun case -> rewrite case Dossier.ApprovalFile (fun (item: UserApproval) -> { item with BundleSha256 = zeros }))
          "names no approver or reference",
          (fun case -> rewrite case Dossier.ApprovalFile (fun (item: UserApproval) -> { item with Reference = " " })) ]

    withPublished (fun case ->
        task {
            for expected, forge in forgeries do
                let originals = [ backup; Dossier.ApprovalFile ] |> List.map (fun file -> Path.Combine(case.Session.Directory, file))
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
                            let! audited = audit { case.Session with Directory = destination } Sample.none |> Expect.error
                            Assert.True(audited.IsWrongBundleState || audited.IsRejectedBundle)
                            Directory.Delete(destination, true)
                            let! approved = approve case.Session Sample.none |> Expect.error
                            Assert.True(approved.IsWrongBundleState || approved.IsRejectedBundle)
                            Assert.False(Directory.Exists destination)
                        })
    }

[<Fact>]
let ``approval fails when a store cannot be reached`` () =
    withPublished (fun case ->
        task {
            for name in storeNames do
                let directory = Path.Combine(case.Repository.Scratch, name)
                Directory.Move(directory, directory + "-gone")
                let! error = approve case.Session Sample.none |> Expect.error
                Assert.True error.IsStoreUnavailable
                Assert.False(Directory.Exists(Path.Combine(case.Repository.Root, "audit")))
                Directory.Move(directory + "-gone", directory)
        })

[<Fact>]
let ``the bundle can be recovered from either store when the other is lost`` () =
    withPublished (fun case ->
        task {
            let original = File.ReadAllBytes(Sample.bundlePath case.Collected)

            for lost, surviving in List.zip storeNames (List.rev case.Session.Configuration.Stores) do
                let directory = Path.Combine(case.Repository.Scratch, lost)
                Directory.Move(directory, directory + "-lost")
                let destination = Path.Combine(case.Repository.Scratch, $"without-{lost}")
                do! fetch case.Collected.Record surviving destination Sample.none |> Expect.ok
                Assert.Equal<byte[]>(original, File.ReadAllBytes destination)
                Directory.Move(directory + "-lost", directory)
        })

[<Fact>]
let ``a corrupt copy is never handed to the caller, and a damaged bundle is never uploaded`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            damage (bundleFile case "candidates" "primary") (fun file -> File.AppendAllText(file, "x"))
            let destination = Path.Combine(case.Repository.Scratch, "recovered")
            let first = case.Session.Configuration.Stores.Head
            let! _ = fetch case.Collected.Record first destination Sample.none |> Expect.fault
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
        let! refused = upload (openCase repository collected false).Session "primary" Sample.none |> Expect.error
        Assert.True refused.IsInvalidArgument
        let case = openCase repository collected true
        do! uploadAll case
        do! validateAll case
        do! recordUserApproval case
        do! publishAll case
        let! error = approve case.Session Sample.none |> Expect.error
        Assert.Equal(GateNotApprovable "rehearsal", error)
    }

[<Fact>]
let ``the policy alone decides how many stores are required`` () =
    task {
        use! original = Sample.create ()
        let policy = { Sample.policy with RequiredStores = [ "primary"; "backup"; "offsite" ] }
        File.WriteAllBytes(Path.Combine(original.Root, Policy.RelativePath), Json.serialize policy)
        let! repository = Sample.commitAll original "Require a third store"
        do! Sample.recordAll repository
        let! collected = Sample.collectAs repository "gate" "collected" |> Expect.ok
        let case = openCase repository collected false
        let offsite = Sample.filesystemStore repository.Scratch "offsite"
        let configuration = { case.Session.Configuration with Stores = offsite :: case.Session.Configuration.Stores }
        let session = { case.Session with Configuration = configuration }
        do! uploadAll case
        do! validateAll case
        do!
            userApproval { case with Session = session }
            |> Expect.finding "store 'offsite': no independent validation"
        do! publish session "primary" Sample.none |> Expect.finding "store 'offsite': no independent validation"
        let! _ = upload session "offsite" Sample.none |> Expect.ok
        let! _ = validate session "offsite" "A reviewer" Sample.none |> Expect.ok
        do! recordUserApproval { case with Session = session }

        for name in policy.RequiredStores do
            let! _ = publish session name Sample.none |> Expect.ok
            ()

        let! _ = approve session Sample.none |> Expect.ok
        return ()
    }

[<Fact>]
let ``evidence collected under a weaker policy than the committed one is refused`` () =
    task {
        use! repository = Sample.create ()
        let! _ = Sample.run repository "proofs" |> Expect.ok

        let weaker =
            { Sample.policy with
                Gates = [ { Name = "gate"; Approvable = true; Classes = [ "proofs" ] } ] }

        let request = Sample.request repository "gate" "collected"

        let! collected =
            Collection.collect repository.Workspace weaker Sample.identity request Sample.none |> Expect.ok

        let case = openCase repository collected false
        do! upload case.Session "primary" Sample.none |> Expect.finding "review: no attestation"
        do! approve case.Session Sample.none |> Expect.finding "review: no attestation"
    }
