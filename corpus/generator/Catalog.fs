namespace Leana.Corpus

open System.IO

/// A manifest row together with the bytes it stands for.
type Fixture =
    { Entry: Entry
      Recipe: Recipe
      Bytes: byte[] }

module Catalog =

    let recipes: (string * Recipe) list =
        ValidFixtures.all
        @ FramingFixtures.all
        @ AuxPoolFixtures.all
        @ ArenaFixtures.all
        @ LratFixtures.all
        @ LratRuleFixtures.all
        @ LaterStageFixtures.all
        @ PrecedenceFixtures.all
        @ ScratchFixtures.all

    let build (recipe: Recipe) : byte[] =
        match recipe with
        | Valid draft -> Draft.build draft []
        | SingleFault(baseline, fault) -> Draft.build baseline [ fault ]
        | Precedence(baseline, earlier, later) -> Draft.build baseline [ earlier; later ]

    let private isCertificate (entry: Entry) : bool =
        match entry.Kind with
        | CertificateFile
        | ShortScratchFile -> true
        | HostScenario -> false

    let private duplicates (ids: string list) : string list =
        ids |> List.countBy id |> List.filter (fun (_, count) -> count > 1) |> List.map fst

    /// Pairs every manifest row with its recipe. Any row or recipe without a partner is an error.
    let join (entries: Entry list) : Result<Fixture list, string> =
        let rows = entries |> List.filter isCertificate
        let rowIds = rows |> List.map _.Id
        let recipeIds = recipes |> List.map fst
        let unmatched = List.except recipeIds rowIds @ List.except rowIds recipeIds
        let repeated = duplicates (entries |> List.map _.Id) @ duplicates recipeIds

        match unmatched, repeated with
        | [], [] ->
            let byId = Map.ofList recipes

            rows
            |> List.map (fun entry ->
                let recipe = byId[entry.Id]

                { Entry = entry
                  Recipe = recipe
                  Bytes = build recipe })
            |> Ok
        | _ -> Error $"without a partner: %A{unmatched}; repeated: %A{repeated}"

    let load (corpusDirectory: string) : Result<Fixture list, string> =
        Path.Combine(corpusDirectory, "manifest.tsv") |> Manifest.load |> Result.bind join

    let fileName (fixture: Fixture) : string = fixture.Entry.Id + ".kcert"
