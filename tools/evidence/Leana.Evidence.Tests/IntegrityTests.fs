/// What a bundle says about its commit must be what git and the pinned environment say, and no
/// operation may leave half a result behind.
module Leana.Evidence.Tests.IntegrityTests

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Approval
open Leana.Evidence.Tests.ApprovalTests
open Xunit

let private zeros = String.replicate 64 "0"

let private without (path: string) : Bundle.Entry list -> Bundle.Entry list =
    List.filter (fun entry -> entry.Path <> path)

let private unlist (path: string) (manifest: Manifest) : Manifest =
    { manifest with Files = manifest.Files |> List.filter (fun file -> file.Path <> path) }

type private Forgery = Manifest -> Manifest * (Bundle.Entry list -> Bundle.Entry list)

let private dropTracked: Forgery =
    fun manifest -> unlist "audit/readme.txt" manifest, without "audit/readme.txt"

let private dropPins: Forgery =
    fun manifest ->
        { unlist "audit/toolchain/pins/lock" manifest with Pins = [] }, without "audit/toolchain/pins/lock"

let private exchangeSpec: Forgery =
    fun manifest ->
        let path = "audit/specs/spec.md"
        let content = "another spec\n"
        let forged = Files.digestBytes path (Text.Encoding.UTF8.GetBytes content)
        let swap (file: FileDigest) = if file.Path = path then forged else file

        { manifest with
            Files = List.map swap manifest.Files
            Specs = { manifest.Specs with Files = [ { forged with Path = "docs/spec.md" } ] } },
        (without path >> fun entries -> Forge.entry path content :: entries)

let private zeroTag: Forgery =
    fun manifest ->
        { manifest with Specs = { manifest.Specs with TagCommit = String.replicate 40 "0" } }, id

let private addFile: Forgery =
    fun manifest ->
        let added = Files.digestBytes "audit/added.txt" "x"B
        let ordered = added :: manifest.Files |> List.sortWith (fun a b -> String.CompareOrdinal(a.Path, b.Path))
        { manifest with Files = ordered }, fun entries -> Forge.entry "audit/added.txt" "x" :: entries

[<Fact>]
let ``a manifest that misstates its commit is refused, however consistent it is`` () =
    let forgeries: (string * Forgery) list =
        [ "the manifest lacks 'audit/readme.txt'", dropTracked
          "misstates the pinned toolchain inputs", dropPins
          "misstates the frozen specs", exchangeSpec
          "misstates the frozen specs", zeroTag
          "the manifest adds 'audit/added.txt'", addFile ]

    task {
        for expected, forge in forgeries do
            do!
                withCase (fun case ->
                    task {
                        do! Forge.replace case.Collected forge
                        do! upload case.Session "primary" Sample.none |> Expect.finding expected
                    })
    }

[<Theory>]
[<InlineData("--assume-unchanged")>]
[<InlineData("--skip-worktree")>]
let ``a change hidden from git status blocks a run and a collection`` (flag: string) =
    task {
        use! repository = Sample.create ()
        do! Sample.recordAll repository
        do! Sample.git repository.Root [ "update-index"; flag; "docs/spec.md" ]
        Sample.writeFile repository.Root "docs/spec.md" "edited\n"
        let! collected = Sample.collectAs repository "gate" "collected" |> Expect.error
        Assert.True(collected.IsDirtyTree, EvidenceError.describe collected)
        let! run = Runs.run repository.Workspace Sample.policy repository.Commit "extra" Sample.none |> Expect.error
        Assert.True run.IsInvalidArgument
        do! Sample.git repository.Root [ "update-index"; "--no-assume-unchanged"; "--no-skip-worktree"; "docs/spec.md" ]
    }

[<Fact>]
let ``a replacement ref cannot change what is bundled`` () =
    task {
        use! repository = Sample.create ()
        do! Sample.recordAll repository
        let other = Path.Combine(repository.Scratch, "other.txt")
        File.WriteAllText(other, "replaced\n")
        do! Sample.git repository.Root [ "replace"; "--force"; "HEAD:docs/readme.txt"; "HEAD:pins/lock" ]
        let! collected = Sample.collectAs repository "gate" "collected" |> Expect.ok
        let packaged = collected.Record.Manifest.Files |> List.find (fun file -> file.Path = "audit/readme.txt")
        Assert.Equal(Files.digestBytes "audit/readme.txt" "An ordinary tracked file.\n"B, packaged)
    }

let private rewriteRun (repository: Sample.Repository) (change: RunRecord -> RunRecord) : Task<unit> =
    task {
        let path = Sample.classFile repository "proofs" Schema.RunFile
        let! record = Json.read<RunRecord> path Sample.none |> Expect.ok
        File.WriteAllBytes(path, Json.serialize (change record))
    }

[<Fact>]
let ``a run record written by hand must still be plausible`` () =
    let fakeTool (tool: ToolRecord) = { tool with Sha256 = zeros }

    let forgeries: (string * (Sample.Repository -> RunRecord -> RunRecord)) list =
        [ "not recorded with the policy's tools", fun _ run -> { run with Toolchain = [] }
          "has no digest or version", fun _ run -> { run with Toolchain = [ { run.Toolchain.Head with Version = "" } ] }
          "recorded with other tools",
          fun _ run -> { run with Toolchain = List.map fakeTool run.Toolchain }
          "finished before it started", fun _ run -> { run with FinishedAt = run.StartedAt.AddSeconds -1.0 }
          "started before its commit existed", fun _ run -> { run with StartedAt = run.StartedAt.AddDays -1.0 }
          "the log is empty",
          fun repository run ->
              File.WriteAllText(Sample.classFile repository "proofs" Schema.StdoutFile, "")
              { run with Stdout = Files.digestBytes Schema.StdoutFile [||] } ]

    task {
        for expected, forge in forgeries do
            use! repository = Sample.create ()
            let! _ = Sample.run repository "proofs" |> Expect.ok
            do! rewriteRun repository (forge repository)
            do! Sample.collectAs repository "rehearsal" "collected" |> Expect.finding expected
    }

[<Fact>]
let ``a required output that is empty blocks collection`` () =
    task {
        use! original = Sample.create ()
        let script = File.ReadAllText(Path.Combine(original.Root, "gate.sh"))
        let emptied = script.Replace("echo \"$1 passed\" > ", ": > ")
        Sample.writeFile original.Root "gate.sh" emptied
        let! repository = Sample.commitAll original "Write nothing"
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let collect = Sample.collectAs repository "rehearsal" "collected"
        do! collect |> Expect.finding "missing or empty output 'proofs/result.log'"
    }

[<Fact>]
let ``an attestation written by hand must name its author and hold a report`` () =
    let forgeries: (string * (string -> Attestation -> Attestation)) list =
        [ "names no author", fun _ item -> { item with Author = " " }
          "the report is empty",
          fun directory item ->
              File.WriteAllText(Path.Combine(directory, item.Report.Path), "")
              { item with Report = Files.digestBytes item.Report.Path [||] } ]

    task {
        for expected, forge in forgeries do
            use! repository = Sample.create ()
            do! Sample.recordAll repository
            let directory = Runs.classDirectory repository.Workspace repository.Commit "review"
            let path = Path.Combine(directory, Schema.AttestationFile)
            let! item = Json.read<Attestation> path Sample.none |> Expect.ok
            File.WriteAllBytes(path, Json.serialize (forge directory item))
            do! Sample.collectAs repository "gate" "collected" |> Expect.finding expected
    }

[<Fact>]
let ``the manifest says that run records are unauthenticated, and verification insists`` () =
    withCase (fun case ->
        task {
            Assert.Contains("not authenticated", case.Collected.Record.Manifest.RunRecordTrust)

            do!
                Forge.replace case.Collected (fun manifest -> { manifest with RunRecordTrust = "Signed." }, id)

            let! fault = upload case.Session "primary" Sample.none |> Expect.fault
            Assert.True fault.IsReferenceMismatch
        })

let private forgeTools: Forgery =
    fun manifest ->
        let fake = manifest.Toolchain |> List.map (fun tool -> { tool with Sha256 = zeros })
        let runs = manifest.Runs |> List.map (fun run -> { run with Toolchain = fake })

        let records =
            runs
            |> List.map (fun run ->
                Forge.entry (Schema.classEntry run.Class Schema.RunFile) (Text.Encoding.UTF8.GetString(Json.serialize run)))

        let digests =
            runs
            |> List.map (fun run ->
                Files.digestBytes (Schema.classEntry run.Class Schema.RunFile) (Json.serialize run))

        let swap (file: FileDigest) =
            digests |> List.tryFind (fun other -> other.Path = file.Path) |> Option.defaultValue file

        let alter (entries: Bundle.Entry list) =
            records @ (entries |> List.filter (fun entry -> records |> List.forall (fun r -> r.Path <> entry.Path)))

        { manifest with Toolchain = fake; Runs = runs; Files = List.map swap manifest.Files }, alter

[<Fact>]
let ``approval refuses a toolchain that its own environment does not give`` () =
    withCase (fun case ->
        task {
            do! Forge.replace case.Collected forgeTools
            let! record = Verification.readRecord case.Session.Directory Sample.none |> Expect.ok
            let forged = openCase case.Repository { case.Collected with Record = record }
            do! uploadAll forged
            do! validateAll forged
            do! recordUserApproval forged
            do! publishAll forged
            do! approve forged.Session Sample.none |> Expect.finding "other tools than this environment has"
        })

/// Cancels as soon as a bundle file appears anywhere below the directory.
let private cancelWhenBundleAppears (directory: string) (source: CancellationTokenSource) : Task =
    task {
        let appeared () =
            try
                Directory.EnumerateFiles(directory, "*.tar.gz", SearchOption.AllDirectories) |> Seq.isEmpty |> not
            with :? DirectoryNotFoundException ->
                false

        while not source.IsCancellationRequested && not (appeared ()) do
            do! Task.Delay 1

        source.Cancel()
    }

[<Fact>]
let ``a cancelled collection leaves no unchecked bundle and can be repeated`` () =
    task {
        use! original = Sample.create ()
        let large = "head -c 33554432 /dev/zero | tr '\\0' a | fold -w 1000 > \"$LEANA_EVIDENCE_DIR/$1/large.log\"\n"
        let script = File.ReadAllText(Path.Combine(original.Root, "gate.sh"))
        Sample.writeFile original.Root "gate.sh" (script.Replace("echo \"note\"", large + "echo \"note\""))
        let! repository = Sample.commitAll original "Write a large log"
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let written = Sample.classFile repository "proofs" (Path.Combine(Schema.OutputsDirectory, "proofs", "large.log"))
        Assert.True(FileInfo(written).Length > 33_000_000L)
        let request = Sample.request repository "rehearsal" "collected"
        use source = new CancellationTokenSource()
        // Off the test's synchronisation context, which the collection may keep busy.
        let watcher = Task.Run(fun () -> cancelWhenBundleAppears repository.Scratch source)
        let collect = Collection.collect repository.Workspace Sample.policy Sample.identity request source.Token
        let! _ = Assert.ThrowsAnyAsync<OperationCanceledException>(fun () -> collect :> Task)
        do! watcher
        Assert.False(Directory.Exists request.Destination)
        Assert.Empty(Directory.GetDirectories(repository.Scratch, "collected*"))
        let! _ = Sample.collectAs repository "rehearsal" "collected" |> Expect.ok
        return ()
    }

[<Fact>]
let ``a directory of records is written whole or not at all`` () =
    Files.withTemporaryDirectory (fun directory ->
        task {
            let destination = Path.Combine(directory, "gates", "r1")
            let clashing = [ "a.json", "1"B; "a.json", "2"B ]
            let! error = Files.writeDirectory destination clashing Sample.none |> Expect.error
            Assert.True error.IsAlreadyExists
            Assert.False(Directory.Exists destination)
            Assert.Empty(Directory.GetDirectories(Path.Combine(directory, "gates")))
            use cancelled = new CancellationTokenSource()
            cancelled.Cancel()
            let write = Files.writeDirectory destination [ "a.json", "1"B ] cancelled.Token
            let! _ = Assert.ThrowsAnyAsync<OperationCanceledException>(fun () -> write :> Task)
            Assert.False(Directory.Exists destination)
            let! _ = Files.writeDirectory destination [ "a.json", "1"B ] Sample.none |> Expect.ok
            Assert.Equal<string list>([ "a.json" ], Files.listRelative destination)
        })

[<Fact>]
let ``a failed write is reported as itself and leaves no file`` () =
    Files.withTemporaryDirectory (fun directory ->
        task {
            let path = Path.Combine(directory, "record.json")
            let full (_: Stream) : Task = Task.FromException(IOException "No space left on device")
            let! error = Assert.ThrowsAsync<IOException>(fun () -> Files.createNew path full :> Task)
            Assert.Equal("No space left on device", error.Message)
            Assert.False(File.Exists path)
            use cancelled = new CancellationTokenSource()
            cancelled.Cancel()
            let write = Files.writeNew path "x"B cancelled.Token
            let! _ = Assert.ThrowsAnyAsync<OperationCanceledException>(fun () -> write :> Task)
            Assert.False(File.Exists path)
            do! Files.writeNew path "x"B Sample.none |> Expect.ok
            let! again = Files.writeNew path "y"B Sample.none |> Expect.error
            Assert.Equal(AlreadyExists path, again)
        })
