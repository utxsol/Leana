namespace Leana.Frontend

open System.Globalization

type internal TokenKind =
    | Identifier of string
    | Numeral of uint64
    | Symbol of string
    | EndOfFile

type internal Token = { Position: Position; Kind: TokenKind }

module internal Lexer =

    let private start: Position = { Line = 1; Column = 1 }

    /// Longer symbols come before their own prefixes.
    let private symbols: string list =
        [ "&&&"; "|||"; "^^^"; "~~~"; ":="; "=="; "!="; "<="; ">="; "@0"; "@1"; "@ω"
          "<"; ">"; "+"; "-"; "*"; "/"; "%"; "("; ")"; ":"; ","; ";"; "×" ]

    [<Literal>]
    let private Comment = "--"

    [<Literal>]
    let private HexPrefix = "0x"

    let private isSpace (c: char) = c = ' ' || c = '\t' || c = '\r'
    let private isNameStart (c: char) = System.Char.IsAsciiLetter c || c = '_'
    let private isNamePart (c: char) = isNameStart c || System.Char.IsAsciiDigit c

    let private startsAt (source: string) (index: int) (text: string) : bool =
        System.String.CompareOrdinal(source, index, text, 0, text.Length) = 0

    let private wordAt (source: string) (index: int) : string =
        let rec finish position =
            if position < source.Length && isNamePart source[position] then
                finish (position + 1)
            else
                position

        source.Substring(index, finish index - index)

    /// Reads digits, letters and underscores as one word, so `12ab` is one bad number, not two tokens.
    let private numeral position (word: string) : Result<TokenKind, FrontendError> =
        let isHex = word.StartsWith(HexPrefix, System.StringComparison.Ordinal)
        let digits = if isHex then word.Substring HexPrefix.Length else word
        let isDigit = if isHex then System.Char.IsAsciiHexDigit else System.Char.IsAsciiDigit
        let style = if isHex then NumberStyles.AllowHexSpecifier else NumberStyles.None

        if digits = "" || not (Seq.forall isDigit digits) then
            Fault.fail position (Expected("a number", word))
        else
            match System.UInt64.TryParse(digits, style, CultureInfo.InvariantCulture) with
            | true, value -> Ok(Numeral value)
            | false, _ -> Fault.fail position NumberTooLarge

    let private tokenAt (source: string) index position : Result<TokenKind * int, FrontendError> =
        let first = source[index]

        if isNameStart first then
            let word = wordAt source index
            Ok(Identifier word, word.Length)
        elif System.Char.IsAsciiDigit first then
            let word = wordAt source index
            numeral position word |> Result.map (fun kind -> kind, word.Length)
        else
            match symbols |> List.tryFind (startsAt source index) with
            | Some symbol -> Ok(Symbol symbol, symbol.Length)
            | None -> Fault.fail position (UnexpectedCharacter first)

    let private lineEnd (source: string) (index: int) : int =
        match source.IndexOf('\n', index) with
        | -1 -> source.Length
        | found -> found

    /// The tokens in order. The last one is always `EndOfFile`.
    let tokenize (source: string) : Result<Token list, FrontendError> =
        let rec next index (position: Position) tokens =
            if index >= source.Length then
                Ok(List.rev ({ Position = position; Kind = EndOfFile } :: tokens))
            elif source[index] = '\n' then
                next (index + 1) { Line = position.Line + 1; Column = start.Column } tokens
            elif isSpace source[index] then
                next (index + 1) { position with Column = position.Column + 1 } tokens
            elif startsAt source index Comment then
                next (lineEnd source index) position tokens
            else
                match tokenAt source index position with
                | Error error -> Error error
                | Ok(kind, length) ->
                    let after = { position with Column = position.Column + length }
                    next (index + length) after ({ Position = position; Kind = kind } :: tokens)

        if source.Length > SourceLimits.MaxSourceLength then
            Fault.fail start (SourceTooLong(SourceLimits.MaxSourceLength, source.Length))
        else
            next 0 start []
