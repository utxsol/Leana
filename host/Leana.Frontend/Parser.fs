namespace Leana.Frontend

open Leana.LLIR

/// Recursive descent over the token list. Every function returns what it read and what is left.
///
///     module     := definition*
///     definition := ["export"] "def" name binder* ":" returns ":=" expression
///     binder     := "(" ["@0" | "@1" | "@ω"] name ":" type ")"
///     returns    := type ["×" type]
///     type       := "BitVec" (8|16|32|64) | "LinearRegion" length align ("RO"|"RW")
///     expression := "let" names ":=" expression ";" expression
///                 | "if" condition "then" expression "else" expression
///                 | operators over applications
///     names      := name | "(" name "," name ")"
///     condition  := expression ("==" | "!=" | "<" | "<=" | ">" | ">=") expression
///                 | ("slt" | "sle" | "sgt" | "sge" | "bit_test") atom atom
///     atom       := number | name | "(" expression [":" type | "," expression] ")"
///
/// Comparisons written as symbols are unsigned. `/` and `%` are unsigned too.
module internal Parser =

    type private Parsed<'T> = Result<'T * Token list, FrontendError>

    /// Deeper nesting is refused, so hostile input cannot exhaust the host's stack.
    [<Literal>]
    let private MaxNesting = 256

    let private keywords: Set<string> =
        Set.ofList [ "export"; "def"; "let"; "if"; "then"; "else"; "BitVec"; "LinearRegion"; "RO"; "RW" ]

    let private describe (kind: TokenKind) : string =
        match kind with
        | Identifier name -> name
        | Numeral value -> string value
        | Symbol symbol -> symbol
        | EndOfFile -> "end of file"

    /// The lexer always ends with `EndOfFile`, and nothing consumes it.
    let private peek (tokens: Token list) : Token = List.head tokens

    let private expected wanted (tokens: Token list) : Result<'T, FrontendError> =
        let token = peek tokens
        Fault.fail token.Position (Expected(wanted, describe token.Kind))

    let private isNext (kind: TokenKind) (tokens: Token list) : bool = (peek tokens).Kind = kind

    let private expect (kind: TokenKind) (tokens: Token list) : Result<Token list, FrontendError> =
        if isNext kind tokens then Ok tokens.Tail else expected (describe kind) tokens

    let private name (tokens: Token list) : Parsed<Named> =
        match peek tokens with
        | { Kind = Identifier text
            Position = position } when not (keywords.Contains text) -> Ok({ Name = text; Position = position }, tokens.Tail)
        | _ -> expected "a name" tokens

    let private number (tokens: Token list) : Parsed<uint64> =
        match peek tokens with
        | { Kind = Numeral value } -> Ok(value, tokens.Tail)
        | _ -> expected "a number" tokens

    // ---- Types ----

    let private scalarType (tokens: Token list) : Parsed<ValueType> =
        let position = (peek tokens).Position

        number tokens
        |> Result.bind (fun (bits, rest) ->
            match bits with
            | 8UL -> Ok(Scalar Bits8, rest)
            | 16UL -> Ok(Scalar Bits16, rest)
            | 32UL -> Ok(Scalar Bits32, rest)
            | 64UL -> Ok(Scalar Bits64, rest)
            | _ -> Fault.fail position (UnsupportedWidth bits))

    let private uint32Number (tokens: Token list) : Parsed<uint32> =
        let position = (peek tokens).Position

        number tokens
        |> Result.bind (fun (value, rest) ->
            if value <= uint64 System.UInt32.MaxValue then
                Ok(uint32 value, rest)
            else
                Fault.fail position NumberTooLarge)

    let private regionType (tokens: Token list) : Parsed<ValueType> =
        result {
            let! length, rest = uint32Number tokens
            let! align, rest = uint32Number rest

            let region permission =
                Region
                    { Length = length
                      Align = align
                      Permission = permission
                      Window = ValueNone }

            match (peek rest).Kind with
            | Identifier "RO" -> return region ReadOnly, rest.Tail
            | Identifier "RW" -> return region ReadWrite, rest.Tail
            | _ -> return! expected "RO or RW" rest
        }

    let private valueType (tokens: Token list) : Parsed<ValueType> =
        match (peek tokens).Kind with
        | Identifier "BitVec" -> scalarType tokens.Tail
        | Identifier "LinearRegion" -> regionType tokens.Tail
        | _ -> expected "a type" tokens

    let private returnType (tokens: Token list) : Parsed<ReturnType> =
        result {
            let! first, rest = valueType tokens

            if isNext (Symbol "×") rest then
                let! second, rest = valueType rest.Tail
                return Pair(first, second), rest
            else
                return Single first, rest
        }

    // ---- Expressions ----

    let private comparisonSymbol (kind: TokenKind) : Comparison voption =
        match kind with
        | Symbol "==" -> ValueSome Eq
        | Symbol "!=" -> ValueSome Ne
        | Symbol "<" -> ValueSome ULt
        | Symbol "<=" -> ValueSome ULe
        | Symbol ">" -> ValueSome UGt
        | Symbol ">=" -> ValueSome UGe
        | _ -> ValueNone

    let private comparisonName (kind: TokenKind) : Comparison voption =
        match kind with
        | Identifier "slt" -> ValueSome SLt
        | Identifier "sle" -> ValueSome SLe
        | Identifier "sgt" -> ValueSome SGt
        | Identifier "sge" -> ValueSome SGe
        | Identifier "bit_test" -> ValueSome BitTest
        | _ -> ValueNone

    /// Binary operators from loosest to tightest, all left-associative.
    let private operatorLevels: Map<string, BinaryOp> list =
        [ Map.ofList [ "|||", Or ]
          Map.ofList [ "^^^", Xor ]
          Map.ofList [ "&&&", And ]
          Map.ofList [ "+", Add; "-", Sub ]
          Map.ofList [ "*", Mul; "/", UDivNz; "%", URemNz ] ]

    let private startsAtom (tokens: Token list) : bool =
        match (peek tokens).Kind with
        | Identifier text -> not (keywords.Contains text)
        | Numeral _
        | Symbol "(" -> true
        | Symbol _
        | EndOfFile -> false

    let private letNames (tokens: Token list) : Parsed<Named list> =
        if isNext (Symbol "(") tokens then
            result {
                let! first, rest = name tokens.Tail
                let! rest = expect (Symbol ",") rest
                let! second, rest = name rest
                let! rest = expect (Symbol ")") rest
                return [ first; second ], rest
            }
        else
            name tokens |> Result.map (fun (single, rest) -> [ single ], rest)

    let rec private expression (depth: int) (tokens: Token list) : Parsed<Expression> =
        let position = (peek tokens).Position

        if depth > MaxNesting then
            Fault.fail position NestingTooDeep
        else
            match (peek tokens).Kind with
            | Identifier "let" -> letExpression (depth + 1) position tokens.Tail
            | Identifier "if" -> conditional (depth + 1) position tokens.Tail
            | _ -> operators depth operatorLevels tokens

    and private letExpression depth position tokens : Parsed<Expression> =
        result {
            let! names, rest = letNames tokens
            let! rest = expect (Symbol ":=") rest
            let! value, rest = expression depth rest
            let! rest = expect (Symbol ";") rest
            // A long chain of `let` is not nesting to the reader, but it is to the stack.
            let! body, rest = expression depth rest

            return
                { Position = position
                  Kind = Let(names, value, body) },
                rest
        }

    and private conditional depth position tokens : Parsed<Expression> =
        result {
            let! condition, rest = condition depth tokens
            let! rest = expect (Identifier "then") rest
            let! whenTrue, rest = expression depth rest
            let! rest = expect (Identifier "else") rest
            let! whenFalse, rest = expression depth rest

            return
                { Position = position
                  Kind = Conditional(condition, whenTrue, whenFalse) },
                rest
        }

    and private condition depth tokens : Parsed<ConditionSyntax> =
        let position = (peek tokens).Position

        let make comparison left right =
            { Position = position
              Comparison = comparison
              Left = left
              Right = right }

        match comparisonName (peek tokens).Kind with
        | ValueSome comparison ->
            result {
                let! left, rest = atom depth tokens.Tail
                let! right, rest = atom depth rest
                return make comparison left right, rest
            }
        | ValueNone ->
            result {
                let! left, rest = operators depth operatorLevels tokens

                match comparisonSymbol (peek rest).Kind with
                | ValueSome comparison ->
                    let! right, rest = operators depth operatorLevels rest.Tail
                    return make comparison left right, rest
                | ValueNone -> return! expected "a comparison" rest
            }

    and private operators depth (levels: Map<string, BinaryOp> list) tokens : Parsed<Expression> =
        match levels with
        | [] -> prefix depth tokens
        | level :: tighter ->
            let rec extend (left: Expression) (rest: Token list) : Parsed<Expression> =
                let token = peek rest

                let operator =
                    match token.Kind with
                    | Symbol symbol -> level.TryFind symbol
                    | Identifier _
                    | Numeral _
                    | EndOfFile -> None

                match operator with
                | None -> Ok(left, rest)
                | Some operator ->
                    match operators depth tighter rest.Tail with
                    | Error error -> Error error
                    | Ok(right, rest) ->
                        extend
                            { Position = token.Position
                              Kind = Operate(operator, left, right) }
                            rest

            operators depth tighter tokens |> Result.bind (fun (left, rest) -> extend left rest)

    and private prefix depth tokens : Parsed<Expression> =
        let position = (peek tokens).Position

        let invert operator =
            if depth > MaxNesting then
                Fault.fail position NestingTooDeep
            else
                prefix (depth + 1) tokens.Tail
                |> Result.map (fun (source, rest) ->
                    { Position = position
                      Kind = Invert(operator, source) },
                    rest)

        match (peek tokens).Kind with
        | Symbol "-" -> invert Neg
        | Symbol "~~~" -> invert Not
        | Identifier text when not (keywords.Contains text) -> application depth position text tokens.Tail
        | _ -> atom depth tokens

    and private application depth position text tokens : Parsed<Expression> =
        let rec arguments (found: Expression list) rest =
            if startsAtom rest then
                match atom depth rest with
                | Ok(argument, rest) -> arguments (argument :: found) rest
                | Error error -> Error error
            else
                Ok(List.rev found, rest)

        arguments [] tokens
        |> Result.map (fun (found, rest) ->
            { Position = position
              Kind = if found.IsEmpty then Reference text else Apply(text, found) },
            rest)

    and private atom depth tokens : Parsed<Expression> =
        let position = (peek tokens).Position

        match (peek tokens).Kind with
        | Numeral value -> Ok({ Position = position; Kind = Number value }, tokens.Tail)
        | Identifier text when not (keywords.Contains text) ->
            Ok({ Position = position; Kind = Reference text }, tokens.Tail)
        | Symbol "(" -> parenthesized (depth + 1) position tokens.Tail
        | _ -> expected "an expression" tokens

    and private parenthesized depth position tokens : Parsed<Expression> =
        result {
            let! first, rest = expression depth tokens

            match (peek rest).Kind with
            | Symbol ":" ->
                let! annotation, rest = valueType rest.Tail
                let! rest = expect (Symbol ")") rest

                return
                    { Position = position
                      Kind = Annotated(first, annotation) },
                    rest
            | Symbol "," ->
                let! second, rest = expression depth rest.Tail
                let! rest = expect (Symbol ")") rest

                return
                    { Position = position
                      Kind = Tuple(first, second) },
                    rest
            | _ ->
                let! rest = expect (Symbol ")") rest
                return first, rest
        }

    // ---- Definitions ----

    let private grade (tokens: Token list) : Grade voption * Token list =
        match (peek tokens).Kind with
        | Symbol "@0" -> ValueSome Erased, tokens.Tail
        | Symbol "@1" -> ValueSome Linear, tokens.Tail
        | Symbol "@ω" -> ValueSome Unrestricted, tokens.Tail
        | _ -> ValueNone, tokens

    let private binder (tokens: Token list) : Parsed<Binder> =
        result {
            let! rest = expect (Symbol "(") tokens
            let written, rest = grade rest
            let! name, rest = name rest
            let! rest = expect (Symbol ":") rest
            let! valueType, rest = valueType rest
            let! rest = expect (Symbol ")") rest

            return
                { Name = name
                  Grade = ValueOption.defaultValue Unrestricted written
                  Type = valueType },
                rest
        }

    let rec private binders (found: Binder list) tokens : Parsed<Binder list> =
        if isNext (Symbol "(") tokens then
            match binder tokens with
            | Ok(next, rest) -> binders (next :: found) rest
            | Error error -> Error error
        else
            Ok(List.rev found, tokens)

    let private definition (tokens: Token list) : Parsed<Definition> =
        let visibility, rest =
            if isNext (Identifier "export") tokens then
                ExportedEntrypoint, tokens.Tail
            else
                Internal, tokens

        result {
            let! rest = expect (Identifier "def") rest
            let! name, rest = name rest
            let! binders, rest = binders [] rest
            let! rest = expect (Symbol ":") rest
            let! returns, rest = returnType rest
            let! rest = expect (Symbol ":=") rest
            let! body, rest = expression 0 rest

            return
                { Name = name
                  Visibility = visibility
                  Binders = binders
                  Returns = returns
                  Body = body },
                rest
        }

    let parse (tokens: Token list) : Result<Definition list, FrontendError> =
        let rec next (found: Definition list) rest =
            if isNext EndOfFile rest then
                Ok(List.rev found)
            else
                match definition rest with
                | Ok(item, rest) -> next (item :: found) rest
                | Error error -> Error error

        next [] tokens
