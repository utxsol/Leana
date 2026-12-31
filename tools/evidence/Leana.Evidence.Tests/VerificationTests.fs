/// Every way a bundle can be wrong. "Resealed" means that the archive reference was recomputed for
/// the altered bundle, so the check under test is reached instead of the whole-file digest.
module Leana.Evidence.Tests.VerificationTests

open System.Formats.Tar
open System.IO
open System.IO.Compression
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Verification
open Xunit

let private verifyWith (limits: Bundle.Limits) (record: GateRecord) (bundle: string) : TaskResult<unit> =
    Verification.verify limits record "a test" bundle Sample.none

let private verify: GateRecord -> string -> TaskResult<unit> = verifyWith Bundle.standardLimits

let private readEntries (bundle: string) : Task<Bundle.Entry list> =
    task {
        use stream = File.OpenRead bundle
        use expanded = new GZipStream(stream, CompressionMode.Decompress)
        use reader = new TarReader(expanded)
        let entries = ResizeArray<Bundle.Entry>()
        let mutable next = reader.GetNextEntry true |> Option.ofObj

        while next.IsSome do
            for entry in Option.toList next do
                use content = new MemoryStream()
                entry.DataStream |> Option.ofObj |> Option.iter _.CopyTo(content)

                entries.Add
                    { Path = entry.Name
                      Content = Bundle.FromBytes(content.ToArray()) }

            next <- reader.GetNextEntry true |> Option.ofObj

        return List.ofSeq entries
    }

let private reseal (record: GateRecord) (bundle: string) : Task<GateRecord> =
    task {
        let! digest = Files.digestAs record.Reference.Bundle.Path bundle Sample.none
        return { record with Reference = { record.Reference with Bundle = digest } }
    }

/// Rewrites the bundle with changed entries and reseals it.
let private rebuild
    (collected: Collection.Collected)
    (change: Bundle.Entry list -> Bundle.Entry list)
    : Task<GateRecord * string> =
    task {
        let! entries = readEntries (Sample.bundlePath collected)
        let path = Path.Combine(collected.Directory, "altered.tar.gz")

        do!
            task {
                use stream = File.Create path
                do! Bundle.write stream (change entries) Sample.none
            }

        let! record = reseal collected.Record path
        return record, path
    }

/// Replaces the manifest inside and outside the bundle and reseals everything.
let private withManifest
    (collected: Collection.Collected)
    (change: Manifest -> Manifest)
    : Task<GateRecord * string> =
    task {
        let manifest = change collected.Record.Manifest
        let bytes = Json.serialize manifest

        let! record, path =
            rebuild collected (fun entries ->
                { Path = Schema.ManifestEntry
                  Content = Bundle.FromBytes bytes }
                :: (entries |> List.filter (fun entry -> entry.Path <> Schema.ManifestEntry)))

        let reference = { record.Reference with ManifestSha256 = (Files.digestBytes "" bytes).Sha256 }

        return
            { Manifest = manifest
              ManifestBytes = bytes
              Reference = reference },
            path
    }

let private rebuiltFault (change: Bundle.Entry list -> Bundle.Entry list) : Task<BundleFault> =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let! record, path = rebuild collected change
        return! verify record path |> Expect.fault
    }

let private manifestFault (change: Manifest -> Manifest) : Task<BundleFault> =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let! record, path = withManifest collected change
        return! verify record path |> Expect.fault
    }

let private log = "audit/proofs/result.log"

let private entry (path: string) (content: string) : Bundle.Entry =
    { Path = path
      Content = Bundle.FromBytes(System.Text.Encoding.UTF8.GetBytes content) }

let private without (path: string) : Bundle.Entry list -> Bundle.Entry list =
    List.filter (fun entry -> entry.Path <> path)

[<Fact>]
let ``an untouched bundle verifies, also after an identical rebuild`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        do! verify collected.Record (Sample.bundlePath collected) |> Expect.ok
        let! record, path = rebuild collected id
        Assert.Equal(collected.Record.Reference, record.Reference)
        do! verify record path |> Expect.ok
    }

[<Fact>]
let ``one flipped bit is a digest mismatch`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let path = Sample.bundlePath collected
        let bytes = File.ReadAllBytes path
        bytes[bytes.Length / 2] <- bytes[bytes.Length / 2] ^^^ 1uy
        File.WriteAllBytes(path, bytes)
        let! fault = verify collected.Record path |> Expect.fault
        Assert.True fault.IsBundleDigestMismatch
    }

[<Fact>]
let ``a truncated bundle is a size mismatch, and corrupt when resealed`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let path = Sample.bundlePath collected
        let bytes = File.ReadAllBytes path
        File.WriteAllBytes(path, bytes[.. bytes.Length / 2])
        let! truncated = verify collected.Record path |> Expect.fault
        Assert.True truncated.IsBundleSizeMismatch
        let! record = reseal collected.Record path
        let! resealed = verify record path |> Expect.fault
        Assert.True resealed.IsCorruptArchive
    }

[<Fact>]
let ``a file that is no archive is corrupt`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let path = Sample.bundlePath collected
        File.WriteAllText(path, "not an archive")
        let! record = reseal collected.Record path
        let! fault = verify record path |> Expect.fault
        Assert.True fault.IsCorruptArchive
    }

[<Fact>]
let ``a missing, extra or renamed file is rejected`` () =
    task {
        let! missing = rebuiltFault (without log)
        Assert.Equal(MissingEntry log, missing)
        let! extra = rebuiltFault (fun entries -> entry "audit/extra.log" "x" :: entries)
        Assert.Equal(ExtraEntry "audit/extra.log", extra)

        let rename (item: Bundle.Entry) = if item.Path = log then { item with Path = "audit/proofs/other.log" } else item
        let! renamed = rebuiltFault (List.map rename)
        Assert.Equal(ExtraEntry "audit/proofs/other.log", renamed)
    }

[<Fact>]
let ``a file with other content is rejected, whether or not its size changes`` () =
    task {
        for content in [ "proofs failed\n"; "x"; "" ] do
            let! fault = rebuiltFault (fun entries -> entry log content :: without log entries)
            Assert.Equal(EntryMismatch log, fault)
    }

[<Theory>]
[<InlineData("../escape.log")>]
[<InlineData("audit/../../escape.log")>]
[<InlineData("/tmp/escape.log")>]
[<InlineData("audit/./proofs/result.log")>]
let ``a path that leaves the bundle or is not in normal form is rejected`` (path: string) =
    task {
        let! fault = rebuiltFault (fun entries -> entry path "x" :: entries)
        Assert.Equal(UnsafePath path, fault)
    }

[<Fact>]
let ``a duplicate entry is rejected even when both copies are identical`` () =
    task {
        let! fault = rebuiltFault (fun entries -> (entries |> List.find (fun item -> item.Path = log)) :: entries)
        Assert.Equal(DuplicateEntry log, fault)
    }

[<Theory>]
[<InlineData(TarEntryType.SymbolicLink)>]
[<InlineData(TarEntryType.HardLink)>]
[<InlineData(TarEntryType.Directory)>]
[<InlineData(TarEntryType.Fifo)>]
let ``links, directories and special files are rejected`` (kind: TarEntryType) =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let path = Path.Combine(collected.Directory, "special.tar.gz")

        do!
            task {
                use stream = File.Create path
                use compressed = new GZipStream(stream, CompressionLevel.Fastest)
                use writer = new TarWriter(compressed, TarEntryFormat.Ustar)
                let special = UstarTarEntry(kind, "audit/special")

                if kind = TarEntryType.SymbolicLink || kind = TarEntryType.HardLink then
                    special.LinkName <- "/etc/passwd"

                do! writer.WriteEntryAsync special
            }

        let! record = reseal collected.Record path
        let! fault = verify record path |> Expect.fault
        Assert.Equal(NotRegularFile "audit/special", fault)
    }

[<Fact>]
let ``the ceilings on entry size, entry count and expanded size are enforced`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let limits = Bundle.standardLimits
        let judge limits = verifyWith limits collected.Record (Sample.bundlePath collected) |> Expect.fault
        let! oversized = judge { limits with MaxEntryBytes = 10L }
        Assert.True oversized.IsOversizedEntry
        let! crowded = judge { limits with MaxEntries = 3 }
        Assert.Equal(TooManyEntries 3, crowded)
        let! expanded = judge { limits with MaxExpandedBytes = 4096L }
        Assert.Equal(ExpandedTooLarge 4096L, expanded)
    }

let private withFirstRun (change: RunRecord -> RunRecord) (manifest: Manifest) : Manifest =
    { manifest with Runs = change manifest.Runs.Head :: manifest.Runs.Tail }

[<Fact>]
let ``a recorded failure, rejection or foreign commit is rejected`` () =
    let foreign = String.replicate 40 "0"

    task {
        let! failed = manifestFault (withFirstRun (fun run -> { run with ExitCode = 1 }))
        Assert.Equal(FailedResult "proofs", failed)
        let reject (item: Attestation) = { item with Accepted = false }
        let! rejected = manifestFault (fun manifest -> { manifest with Attestations = List.map reject manifest.Attestations })
        Assert.Equal(FailedResult "review", rejected)
        let! moved = manifestFault (withFirstRun (fun run -> { run with Commit = foreign }))
        Assert.Equal(ForeignCommit("proofs", foreign), moved)
    }

[<Fact>]
let ``a missing, unexpected or repeated class is rejected`` () =
    task {
        let! missing = manifestFault (fun manifest -> { manifest with Runs = manifest.Runs.Tail })
        Assert.Equal(MissingClass "proofs", missing)
        let! repeated = manifestFault (fun manifest -> { manifest with Runs = manifest.Runs.Head :: manifest.Runs })
        Assert.Equal(UnexpectedClass "proofs", repeated)
        let! unexpected = manifestFault (fun manifest -> { manifest with RequiredClasses = [ "fuzz"; "review" ] })
        Assert.Equal(UnexpectedClass "proofs", unexpected)
    }

[<Fact>]
let ``a manifest that disagrees with the run records or outputs in the bundle is rejected`` () =
    task {
        let! command = manifestFault (withFirstRun (fun run -> { run with Command = [ "true" ] }))
        Assert.Equal(MissingEntry "audit/runs/proofs/run.json", command)

        let! unlisted =
            manifestFault (fun manifest ->
                { manifest with Files = manifest.Files |> List.filter (fun file -> file.Path <> log) })

        Assert.Equal(MissingEntry "proofs/result.log", unlisted)
    }

[<Fact>]
let ``the policy, specs and pins that the manifest names must be in the bundle`` () =
    task {
        for packaged in [ "audit/policy.json"; "audit/specs/spec.md"; "audit/toolchain/pins/lock" ] do
            let! repository, collected = Sample.createCollected ()
            use _ = repository
            let drop (file: FileDigest) = file.Path <> packaged

            let! record, path =
                withManifest collected (fun manifest -> { manifest with Files = List.filter drop manifest.Files })

            let! fault = verify record path |> Expect.fault
            Assert.Equal(MissingEntry packaged, fault)
    }

[<Fact>]
let ``an archive in another tar format is rejected`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let path = Path.Combine(collected.Directory, "pax.tar.gz")

        do!
            task {
                use stream = File.Create path
                use compressed = new GZipStream(stream, CompressionLevel.Fastest)
                use writer = new TarWriter(compressed, TarEntryFormat.Pax)
                do! writer.WriteEntryAsync(PaxTarEntry(TarEntryType.RegularFile, "audit/pax.log"))
            }

        let! record = reseal collected.Record path
        let! fault = verify record path |> Expect.fault
        Assert.True fault.IsCorruptArchive
    }

[<Fact>]
let ``a tracked manifest other than the bundled one is rejected`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let bytes = Array.append collected.Record.ManifestBytes "\n"B
        let exchanged = { collected.Record with ManifestBytes = bytes }
        let! unreferenced = verify exchanged (Sample.bundlePath collected) |> Expect.fault
        Assert.True unreferenced.IsReferenceMismatch
        let reference = { exchanged.Reference with ManifestSha256 = (Files.digestBytes "" bytes).Sha256 }
        let! referenced = verify { exchanged with Reference = reference } (Sample.bundlePath collected) |> Expect.fault
        Assert.Equal(EntryMismatch Schema.ManifestEntry, referenced)
    }

[<Fact>]
let ``a reference to another gate, commit or revision is rejected`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository
        let reference = collected.Record.Reference

        for other in [ { reference with Gate = "other" }; { reference with Commit = "other" }; { reference with Revision = 2 } ] do
            let! fault = verify { collected.Record with Reference = other } (Sample.bundlePath collected) |> Expect.fault
            Assert.True fault.IsReferenceMismatch
    }
