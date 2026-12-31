module Leana.Evidence.Tests.RunTests

open System.IO
open Leana.Evidence
open Xunit

[<Fact>]
let ``a run records its command, exit code, times, toolchain and the digest of every log`` () =
    task {
        use! repository = Sample.create ()
        let! record = Sample.run repository "proofs" |> Expect.ok
        Assert.Equal(repository.Commit, record.Commit)
        Assert.Equal<string list>([ "bash"; "gate.sh"; "proofs" ], record.Command)
        Assert.Equal(0, record.ExitCode)
        Assert.True(record.StartedAt <= record.FinishedAt)
        Assert.Equal<string list>([ "git" ], record.Toolchain |> List.map _.Name)
        Assert.StartsWith("git version", record.Toolchain.Head.Version)
        Assert.Equal("git", record.Toolchain.Head.Executable)
        Assert.False(Path.IsPathFullyQualified record.Toolchain.Head.Executable)
        Assert.Equal<string list>([ "note.txt"; "proofs/result.log" ], record.Outputs |> List.map _.Path)
        Assert.Equal("running proofs\n", File.ReadAllText(Sample.classFile repository "proofs" Schema.StdoutFile))
        Assert.Equal("warning\n", File.ReadAllText(Sample.classFile repository "proofs" Schema.StderrFile))
        let! stored = Json.read<RunRecord> (Sample.classFile repository "proofs" Schema.RunFile) Sample.none |> Expect.ok
        Assert.Equal(record, stored)
    }

[<Fact>]
let ``a second run of the same class does not replace the first`` () =
    task {
        use! repository = Sample.create ()
        let! _ = Sample.run repository "proofs" |> Expect.ok
        let! error = Sample.run repository "proofs" |> Expect.error
        Assert.Equal(AlreadyExists(Sample.classFile repository "proofs" "" |> Path.TrimEndingDirectorySeparator), error)
    }

[<Fact>]
let ``a run refuses a dirty tree, another commit and an abbreviated commit`` () =
    task {
        use! repository = Sample.create ()
        let other = String.replicate 40 "0"
        let runAt commit = Runs.run repository.Workspace Sample.policy commit "proofs" Sample.none
        let! mismatch = runAt other |> Expect.error
        Assert.Equal(HeadMismatch(other, repository.Commit), mismatch)
        let! abbreviated = runAt repository.Commit[..7] |> Expect.error
        Assert.True abbreviated.IsInvalidArgument
        Sample.writeFile repository.Root "untracked.txt" "x"
        let! dirty = Sample.run repository "proofs" |> Expect.error
        Assert.Equal(DirtyTree [ "?? untracked.txt" ], dirty)
    }

[<Fact>]
let ``a gate that writes into the tree leaves no record`` () =
    task {
        use! original = Sample.create ()
        Sample.writeFile original.Root "litter" ""
        let! repository = Sample.commitAll original "Litter"
        let! error = Sample.run repository "proofs" |> Expect.error
        Assert.Equal(DirtyTree [ "?? stray.txt" ], error)
        Assert.False(File.Exists(Sample.classFile repository "proofs" Schema.RunFile))
    }

[<Fact>]
let ``a tool that is not on the path stops the run`` () =
    task {
        use! repository = Sample.create ()

        let absent =
            { Name = "absent"
              Executable = "no-such-tool"
              VersionArguments = [] }

        let policy = { Sample.policy with Tools = [ absent ] }
        let! error = Runs.run repository.Workspace policy repository.Commit "proofs" Sample.none |> Expect.error
        Assert.True error.IsCommandUnavailable
    }

[<Fact>]
let ``an attestation must accept this commit, class and report, and name its author`` () =
    task {
        use! repository = Sample.create ()

        let refused: (Attestation -> Attestation) list =
            [ fun item -> { item with Accepted = false }
              fun item -> { item with Class = "proofs" }
              fun item -> { item with Commit = String.replicate 40 "0" }
              fun item -> { item with Author = " " }
              fun item -> { item with SchemaVersion = Schema.Version + 1 }
              fun item -> { item with Report = { item.Report with Sha256 = String.replicate 64 "0" } } ]

        for adjust in refused do
            let! _ = Sample.attestWith repository adjust |> Expect.error
            ()

        let! accepted = Sample.attestWith repository id |> Expect.ok
        Assert.Equal(repository.Commit, accepted.Commit)
    }
