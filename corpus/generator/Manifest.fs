namespace Leana.Corpus

open System
open System.Globalization
open System.IO

/// What a manifest row describes.
type EntryKind =
    /// A `.kcert` file under `corpus/fixtures`.
    | CertificateFile
    /// A `.kcert` file run with a scratch buffer one word shorter than the kernel asks for.
    | ShortScratchFile
    /// A call-level scenario, run by the Leana.KernelBridge tests.
    | HostScenario

/// Where the expected code comes from.
type Source =
    /// The quoted text appears in this file under `docs/`.
    | SpecDocument of fileName: string
    /// An approved Phase 1 ruling that `docs/` does not contain yet.
    | Ruling of name: string

type Entry =
    { Id: string
      Kind: EntryKind
      /// The status a kernel that runs Stages 1 to 4 must return.
      Expected: uint32
      /// For a precedence fixture, the code the later fault gives when it is alone. For a
      /// short-scratch file, the code the same file gives with enough scratch.
      Masked: uint32 voption
      /// The Stage 5 or 6 code of a fault that Stages 1 to 4 must let through. It replaces
      /// `Expected` once the kernel runs that stage.
      LaterStage: uint32 voption
      Source: Source
      Quote: string }

/// Reads `corpus/manifest.tsv`: id, kind, expected, masked, later_stage, source, quote.
module Manifest =

    [<Literal>]
    let private NoCode = "-"

    [<Literal>]
    let private RulingPrefix = "ruling:"

    let private parseCode (text: string) : Result<uint32, string> =
        let digits = if text.StartsWith "0x" then text.Substring 2 else ""

        match UInt32.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) with
        | true, code -> Ok code
        | false, _ -> Error $"'{text}' is not a 0x-prefixed code"

    let private parseOptionalCode (text: string) : Result<uint32 voption, string> =
        if text = NoCode then
            Ok ValueNone
        else
            parseCode text |> Result.map ValueSome

    let private parseKind (text: string) : Result<EntryKind, string> =
        match text with
        | "kcert" -> Ok CertificateFile
        | "kcert-short-scratch" -> Ok ShortScratchFile
        | "host" -> Ok HostScenario
        | _ -> Error $"unknown kind '{text}'"

    let private parseSource (text: string) : Source =
        if text.StartsWith RulingPrefix then
            Ruling(text.Substring RulingPrefix.Length)
        else
            SpecDocument text

    let private parseRow (row: string) : Result<Entry, string> =
        match row.Split '\t' with
        | [| id; kind; expected; masked; laterStage; source; quote |] ->
            match parseKind kind, parseCode expected, parseOptionalCode masked, parseOptionalCode laterStage with
            | Ok kind, Ok expected, Ok masked, Ok laterStage ->
                Ok
                    { Id = id
                      Kind = kind
                      Expected = expected
                      Masked = masked
                      LaterStage = laterStage
                      Source = parseSource source
                      Quote = quote }
            | Error message, _, _, _
            | _, Error message, _, _
            | _, _, Error message, _
            | _, _, _, Error message -> Error $"{id}: {message}"
        | columns -> Error $"expected 7 columns, found {columns.Length}: {row}"

    let private combine (parsed: Entry list) (row: Result<Entry, string>) : Result<Entry list, string> =
        row |> Result.map (fun entry -> entry :: parsed)

    /// Parses manifest text whose first line is the column header.
    let parse (text: string) : Result<Entry list, string> =
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        |> Array.skip 1
        |> Array.fold (fun state row -> state |> Result.bind (fun parsed -> combine parsed (parseRow row))) (Ok [])
        |> Result.map List.rev

    let load (path: string) : Result<Entry list, string> = File.ReadAllText path |> parse
