/// Looks for credentials and personal data before anything leaves the machine. It fails closed: a
/// finding stops the operation unless the policy holds a reviewed allowance for exactly that text.
module Leana.Evidence.Scan

open System
open System.Buffers.Binary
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

/// `Find` gives the texts of a line that the rule objects to.
type private Rule =
    { Name: string
      Find: string -> string seq }

[<Literal>]
let private MinimumEntropyBits = 3.0

let private pattern (expression: string) : Regex =
    Regex(expression, RegexOptions.NonBacktracking ||| RegexOptions.CultureInvariant)

let private rule (name: string) (expression: string) : Rule =
    let compiled = pattern expression

    { Name = name
      Find = fun line -> compiled.Matches line |> Seq.map _.Value }

/// Shannon entropy per character. Words and placeholders score low, random keys high.
let private entropy (text: string) : float =
    text
    |> Seq.countBy id
    |> Seq.sumBy (fun (_, count) ->
        let share = float count / float text.Length
        -share * Math.Log2 share)

let private isIdentifierCharacter (character: char) : bool =
    Char.IsAsciiLetterOrDigit character || character = '_'

let private tryAddress (family: AddressFamily) (text: string) : IPAddress option =
    match IPAddress.TryParse text with
    | true, parsed -> parsed |> Option.ofObj |> Option.filter (fun address -> address.AddressFamily = family)
    | false, _ -> None

/// The first 16 bits of the IPv6 blocks whose addresses hosts use.
let private hostBlocks: (int * int) list =
    [ 0x0064, 0x0064 // translation to IPv4, 64:ff9b::/96
      0x0100, 0x0100 // discard only, 100::/64
      0x2000, 0x3FFF // global unicast, documentation included
      0x5F00, 0x5F00 // segment routing
      0xFC00, 0xFDFF // unique local
      0xFE80, 0xFFFF ] // link local, site local and multicast

/// True for an IPv6 address that can name a machine. The rest of the space is unassigned, and is
/// what paths and list patterns such as `a::b` or `bad::add` happen to spell.
let private namesHost (address: IPAddress) : bool =
    let bytes = address.GetAddressBytes()
    let first = int (BinaryPrimitives.ReadUInt16BigEndian(ReadOnlySpan(bytes, 0, 2)))

    IPAddress.IsLoopback address
    || address.IsIPv4MappedToIPv6
    || hostBlocks |> List.exists (fun (low, high) -> first >= low && first <= high)

/// True when four numbers are not a part of a longer dotted number or of a `v1.2.3.4` version.
let private isFreeStanding (line: string) (found: Match) : bool =
    let finish = found.Index + found.Length
    let isDigitAt index = index >= 0 && index < line.Length && Char.IsAsciiDigit line[index]
    let isDotAt index = index >= 0 && index < line.Length && line[index] = '.'

    let continuesBefore =
        isDigitAt (found.Index - 1)
        || (isDotAt (found.Index - 1) && isDigitAt (found.Index - 2))
        || (found.Index > 0 && Char.ToLowerInvariant line[found.Index - 1] = 'v')

    not (continuesBefore || isDigitAt finish || (isDotAt finish && isDigitAt (finish + 1)))

let private ipv4Rule: Rule =
    let compiled = pattern @"(?:[0-9]{1,3}\.){3}[0-9]{1,3}"

    { Name = "ip-address"
      Find =
        fun line ->
            compiled.Matches line
            |> Seq.filter (fun found ->
                (tryAddress AddressFamily.InterNetwork found.Value).IsSome && isFreeStanding line found)
            |> Seq.map _.Value }

/// A span of one line that holds hexadecimal digits and colons.
[<Struct>]
type private Span = { Start: int; Finish: int }

/// Leaves out a group that is the tail or head of a longer word, such as the `e` of `IPv6e:...`.
let private withoutFragments (line: string) (run: Span) : Span =
    let isWordAt index = index >= 0 && index < line.Length && Char.IsAsciiLetterOrDigit line[index]

    let start =
        if isWordAt (run.Start - 1) && line[run.Start] <> ':' then
            line.IndexOf(':', run.Start)
        else
            run.Start

    let finish =
        if isWordAt run.Finish && line[run.Finish - 1] <> ':' then
            line.LastIndexOf(':', run.Finish - 1) + 1
        else
            run.Finish

    { Start = start; Finish = max start finish }

/// Leaves out colons of punctuation: an address starts or ends with none or with exactly two.
let rec private withoutPunctuation (line: string) (span: Span) : Span =
    let text = line.AsSpan(span.Start, span.Finish - span.Start)

    if text.StartsWith ":::" || (text.StartsWith ":" && not (text.StartsWith "::")) then
        withoutPunctuation line { span with Start = span.Start + 1 }
    elif text.EndsWith ":::" || (text.EndsWith ":" && not (text.EndsWith "::")) then
        withoutPunctuation line { span with Finish = span.Finish - 1 }
    else
        span

/// `::` next to a name is the path separator of F# and Rust, as in `Leana::add`.
let private isPathSeparator (line: string) (span: Span) : bool =
    let text = line.AsSpan(span.Start, span.Finish - span.Start)
    let isNameAt index = index >= 0 && index < line.Length && isIdentifierCharacter line[index]

    (text.StartsWith "::" && (isNameAt (span.Start - 1) || isNameAt span.Finish))
    || (text.EndsWith "::" && isNameAt span.Finish)

let private addressAt (line: string) (span: Span) : string option =
    let trimmed = withoutPunctuation line span
    let text = line.Substring(trimmed.Start, trimmed.Finish - trimmed.Start)

    let isAddress =
        tryAddress AddressFamily.InterNetworkV6 text |> Option.exists namesHost
        && not (isPathSeparator line trimmed)

    if isAddress then Some text else None

/// Where an address may begin in a run: at its start, after one label such as `bad:`, or after any
/// `::`, as in `client::2001:db8::1`.
let private addressStarts (line: string) (whole: Span) : int seq =
    seq {
        yield whole.Start

        match line.IndexOf(':', whole.Start, whole.Finish - whole.Start) with
        | -1 -> ()
        | colon -> yield colon

        for index in whole.Start .. whole.Finish - 2 do
            if line[index] = ':' && line[index + 1] = ':' then
                yield index + 2
    }

let private addressIn (line: string) (run: Span) : string option =
    let whole = withoutFragments line run
    addressStarts line whole |> Seq.tryPick (fun start -> addressAt line { whole with Start = start })

let private ipv6Rule: Rule =
    let compiled = pattern @"[0-9A-Fa-f]*:[0-9A-Fa-f]*:[0-9A-Fa-f:]*"

    { Name = "ip-address"
      Find =
        fun line ->
            compiled.Matches line
            |> Seq.choose (fun found ->
                addressIn line { Start = found.Index; Finish = found.Index + found.Length }) }

let private secretWords: string =
    @"(?:secret|token|passw(?:or)?d|passphrase|credential|api[_-]?key|access[_-]?key|private[_-]?key|auth[_-]?key)"

/// A secret's name followed by a value that looks random; the value may hold any punctuation.
let private secretRule (name: string) (before: string) : Rule =
    // A quoted value may begin with `-`; an unquoted one that does is the next option.
    let value = @"(?:[""'](?<value>[^\s""'`]{12,})|(?<value>[^\s""'`-][^\s""'`]{11,}))"
    let compiled = pattern (@"(?i)" + before + value)

    { Name = name
      Find =
        fun line ->
            compiled.Matches line
            |> Seq.filter (fun found -> entropy found.Groups["value"].Value >= MinimumEntropyBits)
            |> Seq.map _.Value }

let private fixedRules: Rule list =
    [ rule "github-token" @"\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,})"
      rule "aws-access-key" @"\b(?:AKIA|ASIA|ABIA|ACCA|AGPA|AIDA|ANPA|AROA)[A-Z0-9]{16}\b"
      rule "slack-token" @"\bxox[a-z]-[A-Za-z0-9-]{10,}|\bxapp-[A-Za-z0-9-]{10,}|hooks\.slack\.com/services/[A-Za-z0-9/]+"
      rule
          "api-key"
          @"\b(?:sk-[A-Za-z0-9_-]{20,}|(?:sk|rk)_(?:live|test)_[A-Za-z0-9]{16,}|AIza[A-Za-z0-9_-]{35}|npm_[A-Za-z0-9]{36})"
      rule "json-web-token" @"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*"
      rule "authorization-header" @"(?i)\bbearer\s+[A-Za-z0-9._~+/=-]{16,}"
      rule
          "authorization-header"
          @"(?i)\bauthorization[""']?\s*[:=]\s*[""']?(?:basic\s+[A-Za-z0-9+/=]{8,}|(?:token|apikey|digest)\s+[A-Za-z0-9._~+/=-]{16,}|[0-9a-f]{32,})"
      rule "url-credentials" @"\b[A-Za-z][A-Za-z0-9+.-]*://[^\s/?#:@""']*:[^\s/?#@""']+@[^\s/?#""']+"
      rule "private-key" @"-----BEGIN [A-Z0-9 ]*PRIVATE KEY"
      secretRule "secret-assignment" (secretWords + @"[A-Za-z0-9_-]*[""']?\s*[:=]\s*")
      secretRule "secret-option" (@"--[a-z0-9-]*" + secretWords + @"[a-z0-9-]*(?:\s+|=)")
      rule "email-address" @"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}\b"
      ipv4Rule
      ipv6Rule
      rule "home-directory" @"(?:/home/|/Users/|/var/home/|\\Users\\)[A-Za-z0-9._-]+|/root(?:/|\b)"
      // The whole dotted name is the match, so an allowance excuses one name and no longer one.
      rule "hostname" @"(?i)\b(?:[a-z0-9_-]+\.)+(?:internal|local|localdomain|lan|corp|home\.arpa)\b" ]

let private identityRule (name: string) (value: string) : Rule list =
    if value = "" then [] else [ rule name $@"(?i)\b{Regex.Escape value}\b" ]

let private rulesFor (identity: Identity) : Rule list =
    fixedRules @ identityRule "username" identity.User @ identityRule "hostname" identity.Host

let private isAllowed (allowances: ScanAllowance list) (file: string) (rule: Rule) (found: string) : bool =
    allowances
    |> List.exists (fun allowance ->
        allowance.Rule = rule.Name
        && allowance.Text = found
        && Policy.coveredBy file allowance.Path)

let private judgeLine (rules: Rule list) (allowances: ScanAllowance list) (file: string) (line: string) : string list =
    rules
    |> List.filter (fun rule -> rule.Find line |> Seq.exists (isAllowed allowances file rule >> not))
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

/// Scans every file of a bundle, its paths included. The bundle also holds the manifest. `source`
/// names the copy in an error, which may be recorded.
let bundle
    (identity: Identity)
    (allowances: ScanAllowance list)
    (limits: Bundle.Limits)
    (source: string)
    (path: string)
    (cancel: CancellationToken)
    : TaskResult<unit> =
    task {
        use stream = File.OpenRead path
        let rules = rulesFor identity
        let visit file content = scanStream rules allowances file content cancel

        match! Bundle.visit limits stream visit cancel with
        | Error fault -> return Error(RejectedBundle(source, fault))
        | Ok findings -> return requireNone (List.concat findings)
    }
