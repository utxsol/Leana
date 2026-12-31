namespace Leana.Frontend

open Leana.LLIR

/// Recursive descent over the token list. Every function returns what it read and what is left.
///
///     module     := definition*
///     definition := ["export"] "def" name binder* ":" returns ":=" expression
///     binder     := "(" ["@0" | "@1" | "@ω"] name ":" type ")"
///     returns    := type ["×" type]
///     type       := "BitVec" (8|16|32|64) | "LinearRegion" length ("R"|"RW")
///     expression := ("let" names ":=" expression ";")* tail
///     tail       := "if" condition "then" expression "else" expression
///                 | prefixes and binary operators over applications
///     names      := name | "(" name "," name ")"
///     condition  := operators ("==" | "!=" | "<" | "<=" | ">" | ">=") operators
///                 | ("slt" | "sle" | "sgt" | "sge") atom atom
///     application := name atom+ | atom
///     atom       := number | name | "(" expression [":" type | "," expression] ")"
///
/// Comparisons written as symbols are unsigned, and so are `/` and `%`. `--` starts a comment.
///
/// A region type has no alignment, because docs/LCTT.md section 4 makes that a fact about the base
/// and not an index of the type. It has no base either: that index is erased and not in this subset.
/// BitVec 8 and 16 exist only to be loaded, stored and converted.
module internal Parser =

    type private Parsed<'T> = Result<'T * Token list, FrontendError>

    let private keywords: Set<string> =
        Set.ofList [ "export"; "def"; "let"; "if"; "then"; "else"; "BitVec"; "LinearRegion" ]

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

    /// A name being introduced.
    let private newName (tokens: Token list) : Parsed<Named> =
        let token = peek tokens

        match token.Kind with
        | Identifier text when Builtins.isReserved text -> Fault.fail token.Position (ReservedName text)
        | Identifier text when not (keywords.Contains text) ->
            Ok({ Name = text; Position = token.Position }, tokens.Tail)
        | Identifier _
        | Numeral _
        | Symbol _
        | EndOfFile -> expected "a name" tokens

    let private number (tokens: Token list) : Parsed<uint64> =
        match (peek tokens).Kind with
        | Numeral value -> Ok(value, tokens.Tail)
        | Identifier _
        | Symbol _
        | EndOfFile -> expected "a number" tokens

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

    let private regionType (tokens: Token list) : Parsed<ValueType> =
        let position = (peek tokens).Position

        result {
            let! length, rest = number tokens
            do! Results.require (length <= Widths.maxValue Bits32) (Fault.at position NumberTooLarge)

            let region permission =
                Region
                    { Length = uint32 length
                      Align = RegionTypes.UnknownAlign
                      Permission = permission
                      Window = ValueNone }

            match (peek rest).Kind with
            | Identifier "R" -> return region ReadOnly, rest.Tail
            | Identifier "RW" -> return region ReadWrite, rest.Tail
            | Identifier _
            | Numeral _
            | Symbol _
            | EndOfFile -> return! expected "R or RW" rest
        }

    let private valueType (tokens: Token list) : Parsed<ValueType> =
        match (peek tokens).Kind with
        | Identifier "BitVec" -> scalarType tokens.Tail
        | Identifier "LinearRegion" -> regionType tokens.Tail
        | Identifier _
        | Numeral _
        | Symbol _
        | EndOfFile -> expected "a type" tokens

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

    let private comparisonSymbols: Map<string, Comparison> =
        Map.ofList [ "==", Eq; "!=", Ne; "<", ULt; "<=", ULe; ">", UGt; ">=", UGe ]

    /// Left-associative operators with Lean's binding strengths.
    let private binaryOperators: Map<string, BinaryOp * int> =
        Map.ofList
            [ "|||", (Or, 55)
              "^^^", (Xor, 58)
              "&&&", (And, 60)
              "+", (Add, 65)
              "-", (Sub, 65)
              "*", (Mul, 70)
              "/", (UDivNz, 70)
              "%", (URemNz, 70) ]

    [<Literal>]
    let private Loosest = 0

    let private symbolIn (table: Map<string, 'T>) (tokens: Token list) : 'T voption =
        match (peek tokens).Kind with
        | Symbol symbol -> table.TryFind symbol |> ValueOption.ofOption
        | Identifier _
        | Numeral _
        | EndOfFile -> ValueNone

    /// `slt`, `sle`, `sgt` or `sge`.
    let private namedComparison (tokens: Token list) : Comparison voption =
        match (peek tokens).Kind with
        | Identifier name -> Builtins.findComparison name
        | Numeral _
        | Symbol _
        | EndOfFile -> ValueNone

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
                let! first, rest = newName tokens.Tail
                let! rest = expect (Symbol ",") rest
                let! second, rest = newName rest
                let repeated = Fault.at second.Position (DuplicateName second.Name)
                do! Results.require (first.Name <> second.Name) repeated
                let! rest = expect (Symbol ")") rest
                return [ first; second ], rest
            }
        else
            newName tokens |> Result.map (fun (single, rest) -> [ single ], rest)

    let private node position kind : Expression = { Position = position; Kind = kind }

    let rec private expression (depth: int) (tokens: Token list) : Parsed<Expression> =
        let position = (peek tokens).Position

        if depth > SourceLimits.MaxNesting then
            Fault.fail position (NestingTooDeep SourceLimits.MaxNesting)
        else
            result {
                let! bindings, rest = letBindings (depth + 1) [] tokens
                let! body, rest = tail (depth + 1) rest
                return (if bindings.IsEmpty then body else node position (Block(bindings, body))), rest
            }

    /// Loops over a chain of `let`s, so its length does not cost stack.
    and private letBindings depth (found: LetBinding list) tokens : Parsed<LetBinding list> =
        if isNext (Identifier "let") tokens then
            match letBinding depth tokens.Tail with
            | Ok(binding, rest) -> letBindings depth (binding :: found) rest
            | Error error -> Error error
        else
            Ok(List.rev found, tokens)

    and private letBinding depth tokens : Parsed<LetBinding> =
        result {
            let! names, rest = letNames tokens
            let! rest = expect (Symbol ":=") rest
            let! value, rest = expression depth rest
            let! rest = expect (Symbol ";") rest
            return { Names = names; Value = value }, rest
        }

    and private tail depth tokens : Parsed<Expression> =
        if isNext (Identifier "if") tokens then
            conditional depth tokens
        else
            operators depth Loosest tokens

    and private conditional depth tokens : Parsed<Expression> =
        result {
            let! condition, rest = condition depth tokens.Tail
            let! rest = expect (Identifier "then") rest
            let! whenTrue, rest = expression depth rest
            let! rest = expect (Identifier "else") rest
            let! whenFalse, rest = expression depth rest
            return node (peek tokens).Position (Conditional(condition, whenTrue, whenFalse)), rest
        }

    and private condition depth tokens : Parsed<ConditionSyntax> =
        let make comparison left right =
            { Comparison = comparison
              Left = left
              Right = right }

        match namedComparison tokens with
        | ValueSome comparison ->
            result {
                let! left, rest = atom depth tokens.Tail
                let! right, rest = atom depth rest
                return make comparison left right, rest
            }
        | ValueNone ->
            result {
                let! left, rest = operators depth Loosest tokens

                match symbolIn comparisonSymbols rest with
                | ValueSome comparison ->
                    let! right, rest = operators depth Loosest rest.Tail
                    return make comparison left right, rest
                | ValueNone -> return! expected "a comparison" rest
            }

    /// Reads operators that bind at least as tightly as `weakest`, and loops along a chain.
    and private operators depth (weakest: int) tokens : Parsed<Expression> =
        let rec extend (left: Expression) (rest: Token list) : Parsed<Expression> =
            match symbolIn binaryOperators rest with
            | ValueSome(operator, strength) when strength >= weakest ->
                match operators depth (strength + 1) rest.Tail with
                | Ok(right, after) -> extend (node (peek rest).Position (Operate(operator, left, right))) after
                | Error error -> Error error
            | ValueSome _
            | ValueNone -> Ok(left, rest)

        prefix depth tokens |> Result.bind (fun (left, rest) -> extend left rest)

    and private prefix depth tokens : Parsed<Expression> =
        let position = (peek tokens).Position

        let invert operator =
            if depth > SourceLimits.MaxNesting then
                Fault.fail position (NestingTooDeep SourceLimits.MaxNesting)
            else
                prefix (depth + 1) tokens.Tail
                |> Result.map (fun (source, rest) -> node position (Invert(operator, source)), rest)

        match (peek tokens).Kind with
        | Symbol "-" -> invert Neg
        | Symbol "~~~" -> invert Not
        | Identifier text when not (keywords.Contains text) -> application depth position text tokens.Tail
        | Identifier _
        | Numeral _
        | Symbol _
        | EndOfFile -> atom depth tokens

    and private application depth position name tokens : Parsed<Expression> =
        let rec arguments (found: Expression list) rest =
            if startsAtom rest then
                match atom depth rest with
                | Ok(argument, rest) -> arguments (argument :: found) rest
                | Error error -> Error error
            else
                Ok(List.rev found, rest)

        arguments [] tokens
        |> Result.map (fun (found, rest) ->
            node position (if found.IsEmpty then Reference name else Apply(name, found)), rest)

    and private atom depth tokens : Parsed<Expression> =
        let position = (peek tokens).Position

        match (peek tokens).Kind with
        | Numeral value -> Ok(node position (Number value), tokens.Tail)
        | Identifier text when not (keywords.Contains text) -> Ok(node position (Reference text), tokens.Tail)
        | Symbol "(" -> parenthesized depth position tokens.Tail
        | Identifier _
        | Symbol _
        | EndOfFile -> expected "an expression" tokens

    and private parenthesized depth position tokens : Parsed<Expression> =
        result {
            let! first, rest = expression depth tokens

            if isNext (Symbol ":") rest then
                let! annotation, rest = valueType rest.Tail
                let! rest = expect (Symbol ")") rest
                return node position (Annotated(first, annotation)), rest
            elif isNext (Symbol ",") rest then
                let! second, rest = expression depth rest.Tail
                let! rest = expect (Symbol ")") rest
                return node position (Tuple(first, second)), rest
            else
                let! rest = expect (Symbol ")") rest
                return first, rest
        }

    // ---- Definitions ----

    let private grade (tokens: Token list) : Grade * Token list =
        match (peek tokens).Kind with
        | Symbol "@0" -> Erased, tokens.Tail
        | Symbol "@1" -> Linear, tokens.Tail
        | Symbol "@ω" -> Unrestricted, tokens.Tail
        | Identifier _
        | Numeral _
        | Symbol _
        | EndOfFile -> Unrestricted, tokens

    let private binder (tokens: Token list) : Parsed<Binder> =
        result {
            let! rest = expect (Symbol "(") tokens
            let grade, rest = grade rest
            let! name, rest = newName rest
            let! rest = expect (Symbol ":") rest
            let! valueType, rest = valueType rest
            let! rest = expect (Symbol ")") rest

            return
                { Name = name
                  Grade = grade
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
            let! name, rest = newName rest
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
