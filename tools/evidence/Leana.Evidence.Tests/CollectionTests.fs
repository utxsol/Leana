module Leana.Evidence.Tests.CollectionTests

open System.IO
open Leana.Evidence
open Xunit

[<Fact>]
let ``the bundle holds logs at their audit paths, run records, specs and the manifest`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        use stream = File.OpenRead(Sample.bundlePath collected)
        let! inspected = Bundle.inspect Bundle.standardLimits stream Sample.none

        let expected =
            [ "audit/policy.json"
              "audit/proofs/result.log"
              "audit/qa-evidence/fuzz/result.log"
              "audit/readme.txt"
              "audit/repro-manifest.json"
              "audit/runs/fuzz/outputs/note.txt"
              "audit/runs/fuzz/run.json"
              "audit/runs/fuzz/stderr.log"
              "audit/runs/fuzz/stdout.log"
              "audit/runs/proofs/outputs/note.txt"
              "audit/runs/proofs/run.json"
              "audit/runs/proofs/stderr.log"
              "audit/runs/proofs/stdout.log"
              "audit/runs/review/attestation.json"
              "audit/runs/review/report.md"
              "audit/specs/spec.md"
              "audit/toolchain/pins/lock" ]

        Assert.Equal(Ok expected, inspected |> Result.map (List.map _.Path))
        let manifest = collected.Record.Manifest
        Assert.Equal("gate", manifest.Gate)
        Assert.Equal(repository.Commit, manifest.Commit)
        Assert.Equal("frozen", manifest.Specs.Tag)
        Assert.Equal(repository.Commit, manifest.Specs.TagCommit)
        Assert.Equal<string list>([ "docs/spec.md" ], manifest.Specs.Files |> List.map _.Path)
        Assert.Equal<string list>([ "pins/lock" ], manifest.Pins |> List.map _.Path)
        Assert.Equal<string list>([ "git" ], manifest.Toolchain |> List.map _.Name)
    }

[<Fact>]
let ``collecting the same evidence twice gives identical bytes`` () =
    task {
        let! repository, first = Sample.createCollected ()
        use _ = repository
        let! second = Sample.collectAs repository "gate" "again" |> Expect.ok
        Assert.Equal(first.Record.Reference, second.Record.Reference)

        for file in [ first.Record.Reference.Bundle.Path; Verification.ManifestFile; Verification.ReferenceFile ] do
            let read (collected: Collection.Collected) = File.ReadAllBytes(Path.Combine(collected.Directory, file))
            Assert.Equal<byte[]>(read first, read second)
    }

[<Fact>]
let ``collection lists every missing class at once`` () =
    task {
        use! repository = Sample.create ()
        let! error = Sample.collectAs repository "gate" "collected" |> Expect.error

        Assert.Equal(
            MissingEvidence [ "proofs: no recorded run"; "fuzz: no recorded run"; "review: no attestation" ],
            error
        )
    }

[<Fact>]
let ``collection refuses a dirty tree, another commit and an existing destination`` () =
    task {
        let! repository, _ = Sample.createCollected ()
        use _ = repository
        let! existing = Sample.collectAs repository "gate" "collected" |> Expect.error
        Assert.True existing.IsAlreadyExists
        Sample.writeFile repository.Root "untracked.txt" "x"
        let! dirty = Sample.collectAs repository "gate" "other" |> Expect.error
        Assert.True dirty.IsDirtyTree
        let! moved = Sample.commitAll repository "Move on"
        let! mismatch = Sample.collectAs repository "gate" "other" |> Expect.error
        Assert.Equal(HeadMismatch(repository.Commit, moved.Commit), mismatch)
        do! Sample.collectAs moved "gate" "other" |> Expect.finding "proofs: no recorded run"
    }

[<Fact>]
let ``evidence recorded at another commit does not count`` () =
    task {
        use! repository = Sample.create ()
        do! Sample.recordAll repository
        Sample.writeFile repository.Root "new.txt" "x"
        let! moved = Sample.commitAll repository "Move on"
        let directory commit = Path.Combine(repository.Workspace.Evidence, "runs", commit)
        Directory.Move(directory repository.Commit, directory moved.Commit)
        do! Sample.collectAs moved "gate" "collected" |> Expect.finding $"recorded at commit {repository.Commit}"
    }

[<Fact>]
let ``a failed command is recorded and blocks collection`` () =
    task {
        use! original = Sample.create ()
        Sample.writeFile original.Root "exit-code" "3"
        let! repository = Sample.commitAll original "Fail"
        let! record = Sample.run repository "proofs" |> Expect.ok
        Assert.Equal(3, record.ExitCode)
        do! Sample.collectAs repository "rehearsal" "collected" |> Expect.finding "proofs: the command exited with 3"
    }

[<Fact>]
let ``changed, added, removed and emptied logs block collection`` () =
    let alterations: (string * (string -> unit)) list =
        [ "stdout.log", (fun file -> File.AppendAllText(file, "x"))
          "outputs/proofs/result.log", (fun file -> File.WriteAllText(file, "forged"))
          "outputs/proofs/result.log", File.Delete
          "outputs/extra.log", (fun file -> File.WriteAllText(file, "extra")) ]

    task {
        for file, alter in alterations do
            use! repository = Sample.create ()
            let! _ = Sample.run repository "proofs" |> Expect.ok
            alter (Sample.classFile repository "proofs" file)
            do! Sample.collectAs repository "rehearsal" "collected" |> Expect.finding "changed after it was recorded"
    }

[<Fact>]
let ``a link among the recorded outputs blocks collection`` () =
    let links: (string -> string -> unit) list =
        [ fun link target -> File.CreateSymbolicLink(link, target) |> ignore
          fun link target -> Directory.CreateSymbolicLink(link, Path.GetDirectoryName target |> string) |> ignore ]

    task {
        for createLink in links do
            use! repository = Sample.create ()
            let! _ = Sample.run repository "proofs" |> Expect.ok
            let outside = Path.Combine(repository.Scratch, "outside", "secret.log")
            Sample.writeFile repository.Scratch "outside/secret.log" "outside the evidence"
            createLink (Sample.classFile repository "proofs" "outputs/linked") outside

            do!
                Sample.collectAs repository "rehearsal" "collected"
                |> Expect.finding "output 'linked' is a link"
    }

[<Fact>]
let ``a required output that was never written blocks collection`` () =
    task {
        use! repository = Sample.create ()
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let proofs = Sample.policy.CommandClasses.Head
        let demanding = { proofs with RequiredOutputs = [ "proofs/result.log"; "proofs/other.log" ] }
        let policy = { Sample.policy with CommandClasses = [ demanding ] }
        let request = Sample.request repository "rehearsal" "collected"

        do!
            Collection.collect repository.Workspace policy Sample.identity request Sample.none
            |> Expect.finding "missing or empty output 'proofs/other.log'"
    }

[<Fact>]
let ``only a revision above 1 is a correction, and it names the earlier bundle and a reason`` () =
    task {
        let! repository, first = Sample.createCollected ()
        use _ = repository

        let correction =
            { Revision = 1
              BundleSha256 = first.Record.Reference.Bundle.Sha256
              Reason = "The review report was incomplete." }

        let collect revision corrects =
            let request = Sample.request repository "gate" "corrected"

            Collection.collect
                repository.Workspace
                Sample.policy
                Sample.identity
                { request with Revision = revision; Corrects = corrects }
                Sample.none

        let refused =
            [ 0, None
              2, None
              1, Some correction
              2, Some { correction with Reason = " " }
              2, Some { correction with Revision = 2 }
              2, Some { correction with Revision = 0 } ]

        for revision, corrects in refused do
            let! error = collect revision corrects |> Expect.error
            Assert.True error.IsInvalidArgument

        let! second = collect 2 (Some correction) |> Expect.ok
        let! stored = Verification.readRecord second.Directory Sample.none |> Expect.ok
        Assert.Equal(Some correction, stored.Manifest.Corrects)
        Assert.Equal($"gate-{repository.Commit}-r2.tar.gz", stored.Reference.Bundle.Path)
        Assert.Equal($"gate-{repository.Commit}-r1.tar.gz", first.Record.Reference.Bundle.Path)
    }

[<Fact>]
let ``sensitive data in a log blocks collection and leaves no bundle`` () =
    task {
        use! original = Sample.create ()
        let script = File.ReadAllText(Path.Combine(original.Root, "gate.sh"))
        Sample.writeFile original.Root "gate.sh" (script.Replace("echo \"running $1\"", "echo \"as planted-user\""))
        let! repository = Sample.commitAll original "Leak"
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let! error = Sample.collectAs repository "rehearsal" "collected" |> Expect.error

        Assert.Equal(
            SensitiveData [ { File = "audit/runs/proofs/stdout.log"; Line = 1; Rule = "username" } ],
            error
        )

        Assert.False(Directory.Exists(Path.Combine(repository.Scratch, "collected")))
    }

[<Fact>]
let ``a spec that differs from its frozen tag blocks collection`` () =
    task {
        use! original = Sample.create ()
        Sample.writeFile original.Root "docs/spec.md" "changed\n"
        let! repository = Sample.commitAll original "Change the spec"
        let! _ = Sample.run repository "proofs" |> Expect.ok
        do! Sample.collectAs repository "rehearsal" "collected" |> Expect.finding "'docs/spec.md' differs from frozen"
    }
