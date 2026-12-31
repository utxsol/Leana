/// Looks for credentials and personal data before anything leaves the machine. It fails closed: a
/// finding stops the operation unless the policy holds a reviewed allowance for exactly that text.
module Leana.Evidence.Scan

open System
open System.IO
open System.Net
open System.Net.Sockets
open System.Text
open System.Text.RegularExpressions
open System.Threading
open System.Threading.Tasks

/// Names of the machine that produced the evidence; they must not appear in it.
type Identity = { User: string; Host: string }

let currentIdentity () : Identity =
    { User = Environment.UserName
      Host = Environment.MachineName }

type private Rule =
    { Name: string
      Pattern: Regex
      Accepts: string -> Match -> bool }

[<Literal>]
let private MinimumEntropyBits = 3.0

let private pattern (expression: string) : Regex =
    Regex(expression, RegexOptions.NonBacktracking ||| RegexOptions.CultureInvariant)

let private rule (name: string) (expression: string) : Rule =
    { Name = name
      Pattern = pattern expression
      Accepts = fun _ _ -> true }

/// Shannon entropy per character. Words and placeholders score low, random keys high.
let private entropy (text: string) : float =
    text
    |> Seq.countBy id
    |> Seq.sumBy (fun (_, count) ->
        let share = float count / float text.Length
        -share * Math.Log2 share)

let private isNameCharacter (character: char) : bool =
    Char.IsAsciiLetterOrDigit character || character = '_' || character = ':'

/// True when the match is not a part of a longer name such as `Leana::add`.
let private standsAlone (line: string) (found: Match) : bool =
    let finish = found.Index + found.Length

    (found.Index = 0 || not (isNameCharacter line[found.Index - 1]))
    && (finish = line.Length || not (isNameCharacter line[finish]))

let private isAddress (family: AddressFamily) (line: string) (found: Match) : bool =
    match IPAddress.TryParse found.Value with
    | true, parsed ->
        parsed |> Option.ofObj |> Option.exists (fun address -> address.AddressFamily = family)
        && standsAlone line found
    | false, _ -> false

/// A bare `::` is the unspecified address, which names no machine; in source and logs it is the
/// F# list operator. Every other IPv6 address has a hexadecimal digit.
let private isHostAddress (line: string) (found: Match) : bool =
    Seq.exists Char.IsAsciiHexDigit found.Value && isAddress AddressFamily.InterNetworkV6 line found

let private secretName: string =
    @"(?i)(?:secret|token|passw(?:or)?d|passphrase|credential|api[_-]?key|access[_-]?key|private[_-]?key|auth[_-]?key)"

let private fixedRules: Rule list =
    [ rule "github-token" @"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,})"
      rule "aws-access-key" @"\b(?:AKIA|ASIA|ABIA|ACCA|AGPA|AIDA|ANPA|AROA)[A-Z0-9]{16}\b"
      rule "slack-token" @"\bxox[a-z]-[A-Za-z0-9-]{10,}|\bxapp-[A-Za-z0-9-]{10,}|hooks\.slack\.com/services/[A-Za-z0-9/]+"
      rule "json-web-token" @"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*"
      rule "authorization-header" @"(?i)\bbearer\s+[A-Za-z0-9._~+/=-]{16,}|\bauthorization:\s*basic\s+[A-Za-z0-9+/=]{8,}"
      rule "private-key" @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY"
      { Name = "secret-assignment"
        Pattern = pattern (secretName + @"[A-Za-z0-9_-]*[""']?\s*[:=]\s*[""']?(?<value>[A-Za-z0-9+/=_.~-]{16,})")
        Accepts = fun _ found -> entropy found.Groups["value"].Value >= MinimumEntropyBits }
      rule "email-address" @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b"
      { Name = "ip-address"
        Pattern = pattern @"\b(?:[0-9]{1,3}\.){3}[0-9]{1,3}\b"
        Accepts = isAddress AddressFamily.InterNetwork }
      { Name = "ip-address"
        Pattern = pattern @"[0-9A-Fa-f]{0,4}(?::[0-9A-Fa-f]{0,4}){2,7}"
        Accepts = isHostAddress }
      rule "home-directory" @"(?:/home/|/Users/|/var/home/|\\Users\\)[A-Za-z0-9._-]+|/root(?:/|\b)"
      rule "hostname" @"(?i)\b[a-z0-9-]+\.(?:internal|local|localdomain|lan|corp|home\.arpa)\b" ]

let private identityRule (name: string) (value: string) : Rule list =
    if value = "" then [] else [ rule name $@"(?i)\b{Regex.Escape value}\b" ]

let private rulesFor (identity: Identity) : Rule list =
    fixedRules @ identityRule "username" identity.User @ identityRule "hostname" identity.Host

let private isAllowed (allowances: ScanAllowance list) (file: string) (rule: Rule) (found: Match) : bool =
    allowances
    |> List.exists (fun allowance ->
        allowance.Rule = rule.Name
        && allowance.Text = found.Value
        && Policy.coveredBy file allowance.Path)

let private judgeLine (rules: Rule list) (allowances: ScanAllowance list) (file: string) (line: string) : string list =
    rules
    |> List.filter (fun rule ->
        rule.Pattern.Matches line
        |> Seq.exists (fun found -> rule.Accepts line found && not (isAllowed allowances file rule found)))
    |> List.map _.Name
    |> List.distinct

/// Reads bytes as Latin-1 without NULs, so that ASCII text is found in UTF-8, UTF-16 and binary data.
let private scanStream
    (rules: Rule list)
    (allowances: ScanAllowance list)
    (file: string)
    (content: Stream)
    (cancel: CancellationToken)
    : Task<SensitiveFinding list> =
    task {
        use reader = new StreamReader(content, Encoding.Latin1, false, -1, true)
        let findings = ResizeArray<SensitiveFinding>()

        for name in judgeLine rules allowances file file do
            findings.Add { File = "(a file path)"; Line = 0; Rule = name }

        let! first = reader.ReadLineAsync cancel
        let mutable line = Option.ofObj first
        let mutable number = 1

        while line.IsSome do
            for text in Option.toList line do
                for name in judgeLine rules allowances file (text.Replace("\000", "")) do
                    findings.Add { File = file; Line = number; Rule = name }

            let! next = reader.ReadLineAsync cancel
            line <- Option.ofObj next
            number <- number + 1

        return List.ofSeq findings
    }

let private requireNone (findings: SensitiveFinding list) : Result<unit, EvidenceError> =
    Check.require findings.IsEmpty (SensitiveData findings)

/// Scans one document that is about to be written or committed.
let document
    (identity: Identity)
    (allowances: ScanAllowance list)
    (file: string)
    (bytes: byte[])
    (cancel: CancellationToken)
    : TaskResult<unit> =
    taskResult {
        use content = new MemoryStream(bytes, false)
        let! findings = TaskResult.ofTask (scanStream (rulesFor identity) allowances file content cancel)
        do! requireNone findings
    }

/// Scans every file of a bundle, its paths included. The bundle also holds the manifest.
let bundle
    (identity: Identity)
    (allowances: ScanAllowance list)
    (limits: Bundle.Limits)
    (path: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    task {
        use source = File.OpenRead path
        let rules = rulesFor identity
        let visit file content = scanStream rules allowances file content cancel

        match! Bundle.visit limits source visit cancel with
        | Error fault -> return Error(RejectedBundle(path, fault))
        | Ok findings -> return requireNone (List.concat findings)
    }
