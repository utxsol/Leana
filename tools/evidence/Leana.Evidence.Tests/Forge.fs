/// Alters a collected bundle the way someone who controls the files could. "Resealed" means that
/// the archive reference is recomputed, so more than the whole-file digest has to catch it.
module Leana.Evidence.Tests.Forge

open System.Formats.Tar
open System.IO
open System.IO.Compression
open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Verification

let readEntries (bundle: string) : Task<Bundle.Entry list> =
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

let reseal (record: GateRecord) (bundle: string) : Task<GateRecord> =
    task {
        let! digest = Files.digestAs record.Reference.Bundle.Path bundle Sample.none
        return { record with Reference = { record.Reference with Bundle = digest } }
    }

/// Rewrites the bundle with changed entries and reseals it.
let rebuild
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
let withManifest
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

let entry (path: string) (content: string) : Bundle.Entry =
    { Path = path
      Content = Bundle.FromBytes(System.Text.Encoding.UTF8.GetBytes content) }

/// Puts a forged bundle, manifest and reference in place of the collected ones.
let replace (collected: Collection.Collected) (change: Manifest -> Manifest * (Bundle.Entry list -> Bundle.Entry list)) : Task<unit> =
    task {
        let manifest, alter = change collected.Record.Manifest
        let bytes = Json.serialize manifest

        let! record, path =
            rebuild collected (fun entries ->
                { Path = Schema.ManifestEntry
                  Content = Bundle.FromBytes bytes }
                :: (alter entries |> List.filter (fun item -> item.Path <> Schema.ManifestEntry)))

        let file = $"{Schema.identity manifest.Gate manifest.Commit manifest.Revision}.tar.gz"

        let reference =
            { record.Reference with
                Revision = manifest.Revision
                ManifestSha256 = (Files.digestBytes "" bytes).Sha256
                Bundle = { record.Reference.Bundle with Path = file } }

        File.Move(path, Path.Combine(collected.Directory, file), true)
        File.WriteAllBytes(Path.Combine(collected.Directory, ManifestFile), bytes)
        File.WriteAllBytes(Path.Combine(collected.Directory, ReferenceFile), Json.serialize reference)
    }
