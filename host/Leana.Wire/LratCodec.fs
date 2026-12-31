namespace Leana.Wire

/// Section 3: word-aligned binary LRAT obligations.
module internal LratCodec =

    let private literalWord (literal: Literal) : uint32 =
        match literal with
        | Positive(VarId id) -> id <<< 1
        | Negative(VarId id) -> (id <<< 1) ||| 1u

    let private hintWord (hint: Hint) : uint32 =
        match hint with
        | Rup(ClauseId id) -> id
        | RatMarker(ClauseId id) -> id ||| LratOp.RatMarkerBit

    let private hintOfWord (word: uint32) : Hint =
        if word &&& LratOp.RatMarkerBit = 0u then
            Rup(ClauseId word)
        else
            RatMarker(ClauseId(word ^^^ LratOp.RatMarkerBit))

    let private encodeStep (step: DerivationStep) : uint32[] =
        match step with
        | Add clause ->
            let (ClauseId id) = clause.ClauseId

            Array.concat
                [ [| LratOp.AddClause
                     id
                     uint32 clause.Literals.Length
                     uint32 clause.Hints.Length |]
                  Array.map literalWord clause.Literals
                  Array.map hintWord clause.Hints ]
        | Delete ids ->
            let words = ids |> Array.map (fun (ClauseId id) -> id)
            Array.append [| LratOp.DeleteClause; uint32 ids.Length |] words

    let private encodeInitialClause (literals: Literal[]) : uint32[] =
        Array.append [| uint32 literals.Length |] (Array.map literalWord literals)

    let private encodeObligation (index: int) (obligation: Obligation) : uint32[] =
        Array.concat
            [ [| uint32 index
                 obligation.MaxVarId
                 uint32 obligation.InitialClauses.Length
                 uint32 obligation.Steps.Length |]
              Array.collect encodeInitialClause obligation.InitialClauses
              Array.collect encodeStep obligation.Steps ]

    let encode (obligations: Obligation[]) : uint32[] =
        obligations |> Array.mapi encodeObligation |> Array.concat

    let private truncated = StatusCode.ERR_LRAT_TRUNCATED_STREAM

    let private badOpOrVar = StatusCode.ERR_LRAT_BAD_OP_OR_VAR

    let private toLiterals (cursor: WordCursor) (maxVarId: uint32) (words: uint32[]) : Result<Literal[], DecodeError> =
        let inRange word =
            let id = word >>> 1
            id >= 1u && id <= maxVarId

        let toLiteral word =
            if word &&& 1u = 0u then
                Positive(VarId(word >>> 1))
            else
                Negative(VarId(word >>> 1))

        require (Array.forall inRange words) (cursor.Fault badOpOrVar)
        |> Result.map (fun () -> Array.map toLiteral words)

    let private readInitialClause (cursor: WordCursor) (maxVarId: uint32) : Result<Literal[], DecodeError> =
        result {
            let! count = cursor.TakeWord truncated
            let! words = cursor.Take(count, truncated)
            return! toLiterals cursor maxVarId words
        }

    let private readAdd (cursor: WordCursor) (maxVarId: uint32) : Result<DerivationStep, DecodeError> =
        result {
            let! id = cursor.TakeWord truncated
            let! literalCount = cursor.TakeWord truncated
            let! hintCount = cursor.TakeWord truncated
            let! literalWords = cursor.Take(literalCount, truncated)
            let! hintWords = cursor.Take(hintCount, truncated)
            let! literals = toLiterals cursor maxVarId literalWords

            return
                Add
                    { ClauseId = ClauseId id
                      Literals = literals
                      Hints = Array.map hintOfWord hintWords }
        }

    let private readDelete (cursor: WordCursor) : Result<DerivationStep, DecodeError> =
        result {
            let! count = cursor.TakeWord truncated
            let! ids = cursor.Take(count, truncated)
            return Delete(Array.map ClauseId ids)
        }

    let private readStep (cursor: WordCursor) (maxVarId: uint32) : Result<DerivationStep, DecodeError> =
        result {
            let start = cursor.Fault badOpOrVar
            let! op = cursor.TakeWord truncated

            return!
                match op with
                | LratOp.AddClause -> readAdd cursor maxVarId
                | LratOp.DeleteClause -> readDelete cursor
                | _ -> Error start
        }

    let private readObligation (cursor: WordCursor) (index: int) : Result<Obligation, DecodeError> =
        result {
            let! id = cursor.TakeWord truncated
            let! maxVarId = cursor.TakeWord truncated
            let! initialCount = cursor.TakeWord truncated
            let! stepCount = cursor.TakeWord truncated
            do! require (id = uint32 index) (cursor.Fault StatusCode.ERR_LRAT_BAD_OBLIGATION_ID)
            do! require (maxVarId >= 1u && maxVarId <= Layout.MaxLratVarId) (cursor.Fault badOpOrVar)
            let! initial = Decoding.readCount initialCount (fun _ -> readInitialClause cursor maxVarId)
            let! steps = Decoding.readCount stepCount (fun _ -> readStep cursor maxVarId)

            return
                { MaxVarId = maxVarId
                  InitialClauses = initial
                  Steps = steps }
        }

    let decode (words: uint32[]) : Result<Obligation[], DecodeError> =
        let cursor = WordCursor(words, LratSection)
        Decoding.readToEnd cursor (readObligation cursor)
