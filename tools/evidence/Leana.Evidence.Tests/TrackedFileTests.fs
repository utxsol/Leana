/// How tracked files are chosen for a bundle: first for any policy, then for the committed one
/// against this repository's own tree.
module Leana.Evidence.Tests.TrackedFileTests

open System
open System.IO
open System.Threading.Tasks
open Leana.Evidence
open Xunit

let private collectWith
    (repository: Sample.Repository)
    (tracked: TrackedFiles list)
    : TaskResult<Collection.Collected> =
    let policy = { Sample.policy with TrackedFiles = tracked }
    let request = Sample.request repository "rehearsal" "collected"
    Collection.collect repository.Workspace policy Sample.identity request Sample.none

/// A repository with these further files, and a recorded run that the rehearsal gate accepts.
let private withTree (prepare: string -> unit) : Task<Sample.Repository> =
    task {
        let! original = Sample.create ()
        prepare original.Root
        let! repository = Sample.commitAll original "Add tracked files"
        let! _ = Sample.run repository "proofs" |> Expect.ok
        return repository
    }

let private sources (root: string) : unit =
    Sample.writeFile root "src/a.c" "a"
    Sample.writeFile root "src/deep/b.c" "b"
    Sample.writeFile root "src/notes.txt" "not selected"
    Sample.writeFile root "other/a.c" "another a"

let private tracked (source: string) (suffix: string) : TrackedFiles =
    { Source = source
      Suffix = suffix
      Destination = "audit/code/" }

[<Fact>]
let ``a directory keeps its layout below the destination, and a single file keeps its name`` () =
    task {
        use! repository = withTree sources
        let! collected = collectWith repository [ tracked "src/" ".c"; tracked "src/notes.txt" "" ] |> Expect.ok

        let packaged =
            collected.Record.Manifest.Files
            |> List.map _.Path
            |> List.filter _.StartsWith("audit/code/", StringComparison.Ordinal)

        Assert.Equal<string list>([ "audit/code/a.c"; "audit/code/deep/b.c"; "audit/code/notes.txt" ], packaged)
    }

[<Fact>]
let ``a source that selects no tracked file blocks collection`` () =
    task {
        use! repository = withTree sources

        for empty in [ tracked "missing/" ""; tracked "src/" ".rs"; tracked "src/no" "" ] do
            do! collectWith repository [ empty ] |> Expect.finding $"no tracked file matches '{empty.Source}'"
    }

[<Fact>]
let ``two tracked files cannot claim one place in the bundle`` () =
    task {
        use! repository = withTree sources

        do!
            collectWith repository [ tracked "src/" ".c"; tracked "other/" ".c" ]
            |> Expect.finding "two evidence files claim 'audit/code/a.c'"
    }

[<Fact>]
let ``a tracked symbolic link blocks collection`` () =
    let link (root: string) =
        sources root
        File.CreateSymbolicLink(Path.Combine(root, "src", "link.c"), "a.c") |> ignore

    task {
        use! repository = withTree link
        do! collectWith repository [ tracked "src/" ".c" ] |> Expect.finding "'src/link.c' is or has a symbolic link"
    }

let private repositoryRoot: string =
    Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", ".."))

/// Writes every output a class requires, in place of the real gate command.
let private standIn (evidence: CommandClass) : string =
    let write (required: string) =
        let file = if required.EndsWith '/' then required + "stand-in.log" else required
        let target = $"\"$LEANA_EVIDENCE_DIR/{file}\""
        $"mkdir -p \"$(dirname {target})\"\necho stand-in {file} > {target}\n"

    "set -eu\necho running\n" + String.concat "" (List.map write evidence.RequiredOutputs)

let private standInName (evidence: CommandClass) : string = $"stand-in-{evidence.Name}.sh"

/// The committed policy, with its commands and tools replaced by ones that take milliseconds.
let private quick (policy: Policy) : Policy =
    { policy with
        Tools = Sample.policy.Tools
        CommandClasses =
            policy.CommandClasses
            |> List.map (fun evidence -> { evidence with Command = [ "bash"; standInName evidence ] }) }

/// A clone of this repository in which the committed policy can be recorded in full. The spec tag
/// is moved to the clone's commit: drift from the frozen specs is `collect`'s concern, not this.
let private cloneThisRepository (scratch: string) (policy: Policy) : Task<Sample.Repository> =
    task {
        let root = Path.Combine(scratch, "tree")
        do! Sample.git scratch [ "clone"; "--quiet"; "--no-local"; repositoryRoot; root ]

        for evidence in policy.CommandClasses do
            Sample.writeFile root (standInName evidence) (standIn evidence)

        Sample.writeFile root Policy.RelativePath (Text.Encoding.UTF8.GetString(Json.serialize policy))

        let repository: Sample.Repository =
            { Scratch = scratch
              Workspace =
                { Root = root
                  Evidence = Path.Combine(scratch, "evidence") }
              Commit = "" }

        let! committed = Sample.commitAll repository "Stand in for the gate commands"
        do! Sample.git root [ "tag"; "--force"; policy.SpecTag ]
        return committed
    }

let private recordEveryClass (repository: Sample.Repository) (policy: Policy) : Task<unit> =
    task {
        for evidence in policy.CommandClasses do
            let! _ = Runs.run repository.Workspace policy repository.Commit evidence.Name Sample.none |> Expect.ok
            ()

        for attested in policy.AttestedClasses do
            let report = Path.Combine(repository.Scratch, Sample.reportName)
            let statement = Path.Combine(repository.Scratch, "statement.json")
            File.WriteAllText(report, "Stand-in report.\n")
            let! digest = Files.digestAs Sample.reportName report Sample.none

            let accepting: Attestation =
                { SchemaVersion = Schema.Version
                  Class = attested.Name
                  Commit = repository.Commit
                  Author = "A stand-in reviewer"
                  SignedOn = DateOnly(2026, 12, 31)
                  Accepted = true
                  Report = digest }

            File.WriteAllBytes(statement, Json.serialize accepting)
            let attest = Runs.attest repository.Workspace policy attested.Name statement report Sample.none
            let! _ = attest |> Expect.ok
            ()
    }

/// The paths of LTCB-AUDIT section 4 that come from tracked files.
let private auditPackage: string list =
    [ "audit/policy.json"
      "audit/kernel-proofs/Leana.Types.fst"
      "audit/kernel-proofs/Leana.Entry.Pulse.fst"
      "audit/c11-tcb/leana_verify.c"
      "audit/axiom-ledger.md"
      "audit/specs/.kcert.md"
      "audit/specs/LLIR.md"
      "audit/specs/LSEC-QA.md"
      "audit/specs/LTCB-AUDIT.md"
      "audit/qa-evidence/corpus/manifest.tsv"
      "audit/toolchain/flake.lock"
      "audit/toolchain/nix/fstar.nix" ]

/// Collects G1 from a clone of this repository under the committed policy, with stand-in gates.
let private collectThisRepository (scratch: string) : Task<Collection.Collected> =
    task {
        let! committed = Policy.read (Path.Combine(repositoryRoot, Policy.RelativePath)) Sample.none |> Expect.ok
        let policy = quick committed
        let! repository = cloneThisRepository scratch policy
        do! recordEveryClass repository policy
        let request = Sample.request repository "g1" "collected"
        return! Collection.collect repository.Workspace policy Sample.identity request Sample.none |> Expect.ok
    }

/// Catches, before a gate runs, a policy that cannot bundle this tree: a source that matches
/// nothing, two files for one path, a path too long for the format, or a tracked file that the
/// scan for sensitive data rejects.
[<Fact>]
let ``the committed policy bundles this repository's tracked files without clash or finding`` () =
    Files.withTemporaryDirectory (fun scratch ->
        task {
            let! collected = collectThisRepository scratch
            let packaged = collected.Record.Manifest.Files |> List.map _.Path |> Set.ofList
            Assert.Empty(auditPackage |> List.filter (packaged.Contains >> not))
        })

/// The extracted C11 sources keep the names Custard writes, now and at release.
[<Fact>]
let ``the manifest records kernel.c and kernel.h by their exact paths and digests`` () =
    Files.withTemporaryDirectory (fun scratch ->
        task {
            let! collected = collectThisRepository scratch

            let written (name: string) =
                let content = Text.Encoding.UTF8.GetBytes $"stand-in c11-tcb/{name}\n"
                Files.digestBytes $"audit/c11-tcb/{name}" content

            let expected = [ written "kernel.c"; written "kernel.h" ]
            let isExpected (file: FileDigest) = expected |> List.exists (fun other -> other.Path = file.Path)
            Assert.Equal<FileDigest list>(expected, collected.Record.Manifest.Files |> List.filter isExpected)
        })
