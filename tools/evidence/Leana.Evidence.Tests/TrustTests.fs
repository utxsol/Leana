/// An approval takes its requirements and stores from the trusted branch, whatever the commit
/// under test, the working tree or the operator's files say.
module Leana.Evidence.Tests.TrustTests

open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Approval
open Leana.Evidence.Tests.ApprovalTests
open Xunit

/// A policy that asks for nothing but a signed statement.
let private weak: Policy =
    { Sample.policy with
        Gates = [ { Name = "gate"; Approvable = true; Classes = [ "review" ] } ] }

/// Commits the weak policy and collects under it, without any command having run.
let private collectWeakly (original: Sample.Repository) : Task<Sample.Repository * Case> =
    task {
        Sample.writePolicy original.Root weak
        let! repository = Sample.commitAll original "Ask for less"
        let! _ = Sample.attestWith repository id |> Expect.ok
        let request = Sample.request repository "gate" "collected"

        let! collected =
            Collection.collect repository.Workspace weak Sample.identity request Sample.none |> Expect.ok

        return repository, openCase repository collected
    }

let private isUntrusted (work: TaskResult<'T>) : Task<unit> =
    task {
        let! error = Expect.error work
        Assert.True(error.IsUntrusted, EvidenceError.describe error)
    }

[<Fact>]
let ``a commit beside the trusted branch cannot be accepted under its own policy`` () =
    task {
        use! original = Sample.create ()
        let! _, case = collectWeakly original
        do! upload case.Session "primary" Sample.none |> isUntrusted
        do! validate case.Session "primary" "A reviewer" Sample.none |> isUntrusted
        do! recordApproval case.Session "The owner" "chat" Sample.none |> isUntrusted
        do! publish case.Session "primary" Sample.none |> isUntrusted
        do! approve case.Session Sample.none |> isUntrusted
        do! audit case.Session Sample.none |> isUntrusted
    }

[<Fact>]
let ``a commit on the trusted branch still meets the branch's current policy`` () =
    task {
        use! original = Sample.create ()
        let! repository, case = collectWeakly original
        do! Sample.publishMain repository
        Sample.writePolicy repository.Root Sample.policy
        let! restored = Sample.commitAll repository "Ask for everything again"
        do! Sample.publishMain restored
        do! upload case.Session "primary" Sample.none |> Expect.finding "proofs: no recorded run"
        do! approve case.Session Sample.none |> Expect.finding "proofs: no recorded run"
    }

[<Fact>]
let ``a store configuration that is not on the trusted branch is ignored`` () =
    withCase (fun case ->
        task {
            let scratch = case.Repository.Scratch
            let elsewhere = Sample.filesystemSettings scratch "elsewhere"
            Sample.writeStores case.Repository.Root { Sample.storeSettings scratch with Filesystem = [ elsewhere ] }
            let! _ = Sample.commitAll case.Repository "Point somewhere else"
            let! store = upload case.Session "backup" Sample.none |> Expect.ok
            Assert.Equal(Path.Combine(scratch, "backup"), store.Location)
        })

[<Fact>]
let ``two copies of one kind are not a copy and its backup`` () =
    withCase (fun case ->
        task {
            let scratch = case.Repository.Scratch

            let unlocked (name: string) : Stores.FilesystemSettings =
                { Sample.filesystemSettings scratch name with Lock = [ "true" ] }

            Sample.writeStores
                case.Repository.Root
                { Sample.storeSettings scratch with
                    Filesystem = [ unlocked "primary"; unlocked "backup" ]
                    GithubRelease = [] }

            let! trusted = Sample.commitAll case.Repository "Use two directories"
            do! Sample.publishMain trusted
            let! error = upload case.Session "backup" Sample.none |> Expect.error
            let reason = "the required stores must hold one filesystem copy and one GitHub release copy"
            Assert.Equal(Untrusted reason, error)
        })

[<Fact>]
let ``decisions are recorded only from a checkout and tools of the trusted branch`` () =
    withCase (fun case ->
        task {
            do! uploadAll case
            do! validateAll case
            Sample.writeFile case.Repository.Root "docs/readme.txt" "Local work.\n"
            let! side = Sample.commitAll case.Repository "Local work"
            do! validate case.Session "primary" "A reviewer" Sample.none |> isUntrusted
            do! recordApproval case.Session "The owner" "chat" Sample.none |> isUntrusted
            do! Sample.git case.Repository.Root [ "reset"; "--quiet"; "--hard"; case.Repository.Commit ]
            let path = Path.Combine(case.Session.Directory, Dossier.validationFile "backup")
            let! validation = Json.read<StoreValidation> path Sample.none |> Expect.ok
            File.WriteAllBytes(path, Json.serialize { validation with ToolCommit = side.Commit })
            do! recordApproval case.Session "The owner" "chat" Sample.none |> isUntrusted
        })
