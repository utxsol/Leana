module Leana.Corpus.Program

open System.IO

[<Literal>]
let private Usage =
    "usage: Leana.Corpus generate <corpus-dir>   rewrite <corpus-dir>/fixtures from the manifest\n       Leana.Corpus check <corpus-dir>      fail unless <corpus-dir>/fixtures is up to date"

let private fixtureDirectory (corpusDirectory: string) : string =
    Path.Combine(corpusDirectory, "fixtures")

let private existingFiles (directory: string) : string list =
    if Directory.Exists directory then
        Directory.EnumerateFiles directory |> List.ofSeq
    else
        []

let private generate (corpusDirectory: string) (fixtures: Fixture list) : Result<string, string> =
    let directory = fixtureDirectory corpusDirectory
    existingFiles directory |> List.iter File.Delete
    Directory.CreateDirectory directory |> ignore

    for fixture in fixtures do
        File.WriteAllBytes(Path.Combine(directory, Catalog.fileName fixture), fixture.Bytes)

    Ok $"wrote {fixtures.Length} fixtures"

let private check (corpusDirectory: string) (fixtures: Fixture list) : Result<string, string> =
    let directory = fixtureDirectory corpusDirectory
    let expectedNames = fixtures |> List.map Catalog.fileName
    let actualNames = existingFiles directory |> List.map (fun path -> string (Path.GetFileName path))

    let isStale (fixture: Fixture) =
        let path = Path.Combine(directory, Catalog.fileName fixture)
        not (File.Exists path) || File.ReadAllBytes path <> fixture.Bytes

    let stale = fixtures |> List.filter isStale |> List.map Catalog.fileName
    let unknown = List.except expectedNames actualNames

    match stale, unknown with
    | [], [] -> Ok $"{fixtures.Length} fixtures match the manifest and generator"
    | _ -> Error $"missing or stale: %A{stale}; not in the manifest: %A{unknown}"

let private run (command: string) (corpusDirectory: string) : Result<string, string> =
    match command with
    | "generate" -> Catalog.load corpusDirectory |> Result.bind (generate corpusDirectory)
    | "check" -> Catalog.load corpusDirectory |> Result.bind (check corpusDirectory)
    | _ -> Error Usage

[<EntryPoint>]
let main arguments =
    let outcome =
        match arguments with
        | [| command; corpusDirectory |] -> run command corpusDirectory
        | _ -> Error Usage

    match outcome with
    | Ok message ->
        printfn $"{message}"
        0
    | Error message ->
        eprintfn $"{message}"
        1
