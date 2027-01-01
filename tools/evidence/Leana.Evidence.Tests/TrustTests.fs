/// An approval takes its requirements and stores from the trusted branch, whatever the commit
/// under test, the working tree or the operator's files say.
module Leana.Evidence.Tests.TrustTests

open System
open System.Buffers.Binary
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

/// Commits a change that is not on the trusted branch and collects a complete gate there.
let private collectAside (original: Sample.Repository) : Task<Sample.Repository * Case> =
    task {
        Sample.writeFile original.Root "docs/readme.txt" "A change nobody merged.\n"
        let! side = Sample.commitAll original "Work aside"
        do! Sample.recordAll side
        let! collected = Sample.collectAs side "gate" "collected" |> Expect.ok
        return side, openCase side collected
    }

/// A trusted branch that has moved on from the first commit, and a complete gate beside it.
let private collectBesideNewerMain (original: Sample.Repository) =
    task {
        Sample.writeFile original.Root "docs/newer.txt" "Newer work.\n"
        let! newer = Sample.commitAll original "Move the branch on"
        do! Sample.publishMain newer
        do! Sample.git original.Root [ "reset"; "--quiet"; "--hard"; original.Commit ]
        let! side, case = collectAside original
        do! upload case.Session "primary" Sample.none |> isUntrusted
        return newer, side, case
    }

[<Fact>]
let ``grafts cannot put a side commit on the trusted branch`` () =
    task {
        use! original = Sample.create ()
        let! newer, side, case = collectBesideNewerMain original
        let grafts = Path.Combine(original.Root, ".git", "info", "grafts")
        File.WriteAllText(grafts, $"{newer.Commit} {side.Commit}\n")
        do! upload case.Session "primary" Sample.none |> isUntrusted
    }

/// Rewrites a commit graph so that it gives `child` the first parent `parent`.
let private forgeCommitGraph (root: string) (child: string) (parent: string) : unit =
    let path = Path.Combine(root, ".git", "objects", "info", "commit-graph")
    let bytes = File.ReadAllBytes path
    let int32At offset = BinaryPrimitives.ReadInt32BigEndian(ReadOnlySpan(bytes, offset, 4))

    let chunk (name: string) =
        [ 0 .. int bytes[6] - 1 ]
        |> List.map (fun index -> 8 + 12 * index)
        |> List.find (fun entry -> Text.Encoding.ASCII.GetString(bytes, entry, 4) = name)
        |> fun entry -> int32At (entry + 8)

    let names, data = chunk "OIDL", chunk "CDAT"

    let position (commit: string) =
        let wanted = Convert.FromHexString commit
        Seq.initInfinite id |> Seq.find (fun index -> bytes[names + 20 * index ..][.. 19] = wanted)

    let parents = data + 36 * position child + 20
    BinaryPrimitives.WriteInt32BigEndian(Span(bytes, parents, 4), position parent)
    File.SetUnixFileMode(path, UnixFileMode.UserRead ||| UnixFileMode.UserWrite)
    File.WriteAllBytes(path, bytes)

[<Fact>]
let ``a forged commit graph cannot put a side commit on the trusted branch`` () =
    task {
        use! original = Sample.create ()
        let! newer, side, case = collectBesideNewerMain original
        do! Sample.git original.Root [ "commit-graph"; "write"; "--reachable" ]
        forgeCommitGraph original.Root newer.Commit side.Commit
        do! upload case.Session "primary" Sample.none |> isUntrusted
    }

[<Fact>]
let ``a shallow clone accepts nothing`` () =
    withCase (fun case ->
        task {
            let shallow = Path.Combine(case.Repository.Root, ".git", "shallow")
            File.WriteAllText(shallow, $"{case.Repository.Commit}\n")
            do! upload case.Session "primary" Sample.none |> isUntrusted
        })

/// Merges one commit from a side branch into the trusted branch, and returns that commit.
let private mergeSideBranch (repository: Sample.Repository) : Task<Sample.Repository> =
    task {
        do! Sample.git repository.Root [ "checkout"; "--quiet"; "-b"; "side" ]
        Sample.writeFile repository.Root "docs/side.txt" "Work of a branch.\n"
        let! side = Sample.commitAll repository "A step of a branch"
        do! Sample.git repository.Root [ "checkout"; "--quiet"; "main" ]
        do! Sample.git repository.Root [ "merge"; "--quiet"; "--no-ff"; "--message"; "Merge"; "side" ]
        do! Sample.publishMain repository
        return side
    }

[<Fact>]
let ``a commit that a merge brought along is not one the trusted branch was at`` () =
    task {
        use! original = Sample.create ()
        let! side = mergeSideBranch original
        do! Sample.git original.Root [ "checkout"; "--quiet"; "--detach"; side.Commit ]
        do! Sample.recordAll side
        let! collected = Sample.collectAs side "gate" "collected" |> Expect.ok
        let case = openCase side collected
        do! upload case.Session "primary" Sample.none |> isUntrusted
    }

[<Fact>]
let ``an audit takes requirements only from a commit the trusted branch was at`` () =
    withCase (fun case ->
        task {
            let! side = mergeSideBranch case.Repository
            do! uploadAll case
            do! validateAll case
            do! recordUserApproval case
            do! publishAll case
            let! destination = approve case.Session Sample.none |> Expect.ok
            let tracked = { case.Session with Directory = destination }
            let! _ = audit tracked Sample.none |> Expect.ok
            let path = Path.Combine(destination, Verification.ReferenceFile)
            let! reference = Json.read<ArchiveReference> path Sample.none |> Expect.ok
            File.WriteAllBytes(path, Json.serialize { reference with TrustedCommit = Some side.Commit })
            do! audit tracked Sample.none |> isUntrusted
        })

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
            Assert.Equal((Sample.filesystemStore scratch "backup").Location, store.Location)
            Assert.NotEqual<string>((Stores.FilesystemStore elsewhere :> Stores.IEvidenceStore).Location, store.Location)
            Assert.True(File.Exists(bundleFile case "candidates" "backup"))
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
