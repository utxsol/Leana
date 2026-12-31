module Leana.Evidence.Tests.ApprovalTests

open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Stores
open Xunit

let private storeAt (repository: Sample.Repository) (name: string) : IEvidenceStore =
    let directory = Directory.CreateDirectory(Path.Combine(repository.Scratch, name)).FullName
    FilesystemStore { Name = name; Directory = directory }

let private storedFile (repository: Sample.Repository) (name: string) (collected: Collection.Collected) : string =
    let bundle = collected.Record.Reference.Bundle.Path
    Path.Combine(repository.Scratch, name, "gate", repository.Commit, bundle)

let private approve (repository: Sample.Repository) (collected: Collection.Collected) (stores: IEvidenceStore list) =
    Approval.approve repository.Root collected.Directory "gate" repository.Commit stores Sample.none

let private withPublished
    (work: Sample.Repository -> Collection.Collected -> IEvidenceStore list -> Task<unit>)
    : Task<unit> =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let stores = [ storeAt repository "primary"; storeAt repository "backup" ]
        let! _ = stores |> TaskResult.traverse (Approval.publish collected.Directory Sample.none) |> Expect.ok
        do! work repository collected stores
    }

let private gateDirectory (repository: Sample.Repository) : string =
    Path.Combine(repository.Root, "audit", "gates", "gate", repository.Commit)

[<Fact>]
let ``approval records the manifest and both copies, and the record can be audited later`` () =
    withPublished (fun repository collected stores ->
        task {
            let! destination = approve repository collected stores |> Expect.ok
            Assert.Equal(gateDirectory repository, destination)
            let! record = Verification.readRecord destination Sample.none |> Expect.ok
            Assert.Equal<byte[]>(collected.Record.ManifestBytes, record.ManifestBytes)
            Assert.Equal<string list>([ "primary"; "backup" ], record.Reference.Copies |> List.map _.Store)
            let! _ = Approval.verifyCopies record stores Sample.none |> Expect.ok
            let! again = approve repository collected stores |> Expect.error
            Assert.True again.IsAlreadyExists
        })

[<Fact>]
let ``approval fails when either copy is missing, corrupt or truncated`` () =
    let damages: (string -> unit) list =
        [ File.Delete
          fun file -> File.AppendAllText(file, "x")
          fun file -> File.WriteAllBytes(file, (File.ReadAllBytes file)[..100]) ]

    task {
        for name in [ "primary"; "backup" ] do
            for damage in damages do
                do!
                    withPublished (fun repository collected stores ->
                        task {
                            damage (storedFile repository name collected)
                            let! error = approve repository collected stores |> Expect.error
                            Assert.True(error.IsStoreUnavailable || error.IsRejectedBundle)
                            Assert.False(Directory.Exists(gateDirectory repository))
                        })
    }

[<Fact>]
let ``one store is not enough`` () =
    withPublished (fun repository collected stores ->
        task {
            let! error = approve repository collected [ stores.Head ] |> Expect.error
            Assert.True error.IsInvalidArgument
        })

[<Fact>]
let ``the bundle can be recovered from either store when the other is lost`` () =
    withPublished (fun repository collected stores ->
        task {
            let original = File.ReadAllBytes(Sample.bundlePath collected)

            for lost, surviving in [ "primary", stores[1]; "backup", stores[0] ] do
                let kept = storedFile repository lost collected
                File.Move(kept, kept + ".lost")
                let destination = Path.Combine(repository.Scratch, $"without-{lost}")
                do! Approval.fetch collected.Record destination Sample.none surviving |> Expect.ok
                Assert.Equal<byte[]>(original, File.ReadAllBytes destination)
                File.Move(kept + ".lost", kept)
        })

[<Fact>]
let ``a corrupt copy is never handed to the caller`` () =
    withPublished (fun repository collected stores ->
        task {
            File.AppendAllText(storedFile repository "primary" collected, "x")
            let destination = Path.Combine(repository.Scratch, "recovered")
            let! _ = Approval.fetch collected.Record destination Sample.none stores.Head |> Expect.fault
            Assert.False(File.Exists destination)
        })

[<Fact>]
let ``a damaged bundle is not published`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        File.AppendAllText(Sample.bundlePath collected, "x")
        let store = storeAt repository "primary"
        let! fault = Approval.publish collected.Directory Sample.none store |> Expect.fault
        Assert.True fault.IsBundleSizeMismatch
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(repository.Scratch, "primary")))
    }

[<Fact>]
let ``a rehearsal is never approved`` () =
    task {
        use! repository = Sample.create ()
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let! collected = Sample.collectAs repository "rehearsal" "collected" |> Expect.ok
        let stores = [ storeAt repository "primary"; storeAt repository "backup" ]
        let! _ = stores |> TaskResult.traverse (Approval.publish collected.Directory Sample.none) |> Expect.ok

        let! error =
            Approval.approve repository.Root collected.Directory "rehearsal" repository.Commit stores Sample.none
            |> Expect.error

        Assert.Equal(GateNotApprovable "rehearsal", error)
    }

[<Fact>]
let ``evidence collected under a weaker policy than the committed one is not approved`` () =
    task {
        use! repository = Sample.create ()
        let! _ = Sample.run repository "proofs" |> Expect.ok

        let weaker =
            { Sample.policy with
                Gates = [ { Name = "gate"; Approvable = true; Classes = [ "proofs" ] } ] }

        let destination = Path.Combine(repository.Scratch, "collected")

        let! collected =
            Collection.collect repository.Workspace weaker "gate" repository.Commit destination Sample.none
            |> Expect.ok

        let stores = [ storeAt repository "primary"; storeAt repository "backup" ]
        let! _ = stores |> TaskResult.traverse (Approval.publish collected.Directory Sample.none) |> Expect.ok
        do! approve repository collected stores |> Expect.finding "review: no attestation"
    }
