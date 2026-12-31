namespace Leana.Wire.Tests

open System.IO
open Leana.Corpus

/// Files of this checkout that the tests read.
module Repository =

    let private root: string = Path.Combine(__SOURCE_DIRECTORY__, "..", "..")

    let private corpusDirectory: string = Path.Combine(root, "corpus")

    let readSpec (fileName: string) : string =
        File.ReadAllText(Path.Combine(root, "docs", fileName))

    /// The full path of a committed fixture file.
    let fixturePath (fixture: Fixture) : string =
        Path.Combine(corpusDirectory, "fixtures", Catalog.fileName fixture)

    let private orFail (result: Result<'a, string>) : 'a =
        match result with
        | Ok value -> value
        | Error message -> failwith message

    let entries: Entry list =
        Path.Combine(corpusDirectory, "manifest.tsv") |> Manifest.load |> orFail

    let fixtures: Fixture list = Catalog.load corpusDirectory |> orFail

    /// The committed bytes, not the ones the generator would write.
    let committedBytes (fixture: Fixture) : byte[] =
        File.ReadAllBytes(Path.Combine(corpusDirectory, "fixtures", Catalog.fileName fixture))
