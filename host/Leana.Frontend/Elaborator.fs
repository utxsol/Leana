namespace Leana.Frontend

open Leana.LLIR

/// Turns parsed definitions into LLIR: resolves names, checks types and widths, and checks that
/// every linear value is used exactly once on every path.
///
/// Nothing here is trusted. The LLIR validator checks the result again from scratch.
module internal Elaborator =

    open Emitter

    type private Signature =
        { Id: FunctionId
          Parameters: ValueType list
          Returns: ValueType list }

    type private Local =
        | ScalarLocal of Operand * ScalarWidth
        | RegionLocal of LinearId

    type private Scope =
        { Functions: Map<string, Signature>
          Locals: Map<string, Local> }

    let private returnTypes (returns: ReturnType) : ValueType list =
        match returns with
        | Single single -> [ single ]
        | Pair(first, second) -> [ first; second ]

    let private typeOf (part: Component) : ValueType =
        match part with
        | ScalarPart(_, width) -> Scalar width
        | RegionPart(_, region) -> Region region

    // ---- Widths of expressions, found without emitting anything ----

    /// What is known in advance about each part of a value. Empty if not even their number is known.
    type private Expected = ValueType voption list

    /// The width of each part of a value, where evident. A region has none.
    type private Hint = ScalarWidth voption list

    /// `a + b - c` as `a` and `[ + b; - c ]`. A loop, because chains can be very long.
    let private unchain (expression: Expression) : Expression * (Position * BinaryOp * Expression) list =
        let rec walk (expression: Expression) steps =
            match expression.Kind with
            | Operate(operator, left, right) -> walk left ((expression.Position, operator, right) :: steps)
            | Number _
            | Reference _
            | Annotated _
            | Invert _
            | Apply _
            | Tuple _
            | Block _
            | Conditional _ -> expression, steps

        walk expression []

    let private hintOfType (valueType: ValueType) : ScalarWidth voption =
        match valueType with
        | Scalar width -> ValueSome width
        | Region _
        | StackToken _
        | CuToken -> ValueNone

    let private singleWidth (hint: Hint) : ScalarWidth voption =
        match hint with
        | [ width ] -> width
        | _ -> ValueNone

    let private firstKnown (find: 'T -> ScalarWidth voption) (items: 'T list) : ScalarWidth voption =
        items |> List.tryPick (find >> ValueOption.toOption) |> ValueOption.ofOption

    /// `known`, with what `other` can add to it part by part.
    let private complete (known: 'T voption list) (other: 'T voption list) : 'T voption list =
        if known.IsEmpty then
            other
        elif known.Length = other.Length then
            List.map2 (fun part added -> ValueOption.orElse added part) known other
        else
            known

    let private returnHint (scope: Scope) (name: string) : Hint =
        match scope.Functions.TryFind name with
        | Some signature -> signature.Returns |> List.map hintOfType
        | None -> []

    /// The widths an expression evidently has, whichever arm or operand shows them. `inner` holds
    /// the names bound inside the expression itself. Numbers take their width from this, so it is
    /// asked before the expression is elaborated. A wrong or missing answer only leads to an error,
    /// since the elaborated expression is still checked.
    let rec private hintWithin (inner: Map<string, ScalarWidth voption>) scope (expression: Expression) : Hint =
        let hintOf = hintWithin inner scope
        let widthOf = hintOf >> singleWidth

        match expression.Kind with
        | Annotated(_, annotation) -> [ hintOfType annotation ]
        | Reference name -> referenceHint inner scope name
        | Operate _ ->
            let first, steps = unchain expression
            [ first :: List.map (fun (_, _, operand) -> operand) steps |> firstKnown widthOf ]
        | Invert(_, source) -> [ widthOf source ]
        | Apply(name, arguments) ->
            match Builtins.find name with
            | ValueSome(builtin, _) -> builtinHint widthOf builtin arguments
            | ValueNone -> returnHint scope name
        | Conditional(_, whenTrue, whenFalse) -> complete (hintOf whenTrue) (hintOf whenFalse)
        | Tuple(first, second) -> [ widthOf first; widthOf second ]
        | Block(bindings, body) -> hintWithin (List.fold (bindHint scope) inner bindings) scope body
        | Number _ -> [ ValueNone ]

    and private referenceHint inner scope name : Hint =
        match inner.TryFind name, scope.Locals.TryFind name with
        | Some width, _ -> [ width ]
        | None, Some(ScalarLocal(_, width)) -> [ ValueSome width ]
        | None, Some(RegionLocal _) -> [ ValueNone ]
        | None, None -> returnHint scope name

    and private builtinHint widthOf builtin arguments : Hint =
        match builtin with
        | Shift _ -> [ arguments |> List.truncate 1 |> firstKnown widthOf ]
        | Widen -> [ ValueSome Bits64 ]
        | Narrow width -> [ ValueSome width ]
        | LoadFrom width -> [ ValueSome width; ValueNone ]
        | SplitAt -> [ ValueNone; ValueNone ]
        | StoreTo _
        | JoinParts -> [ ValueNone ]

    and private bindHint scope inner (binding: LetBinding) : Map<string, ScalarWidth voption> =
        let hint = hintWithin inner scope binding.Value
        let unknown = binding.Names |> List.map (fun _ -> ValueNone)
        let hint = if hint.Length = unknown.Length then hint else unknown

        List.zip binding.Names hint
        |> List.fold (fun inner (name, width) -> inner.Add(name.Name, width)) inner

    let private hintOf (scope: Scope) (expression: Expression) : Hint = hintWithin Map.empty scope expression

    let private widthOf (scope: Scope) (expression: Expression) : ScalarWidth voption = hintOf scope expression |> singleWidth

    let private expectWidths (hint: Hint) : Expected = hint |> List.map (ValueOption.map Scalar)
    let private expectTypes (types: ValueType list) : Expected = types |> List.map ValueSome

    // ---- Checks on elaborated parts ----

    let private aluWidth position (width: ScalarWidth) : Emit<AluWidth> =
        match width with
        | Bits32 -> emit { return Alu32 }
        | Bits64 -> emit { return Alu64 }
        | Bits8
        | Bits16 -> failAt position (NoArithmeticAt width)

    let private conform position (expected: Expected) (parts: Component list) : Emit<unit> =
        let mismatch (wanted, part) =
            match wanted with
            | ValueSome wanted when wanted <> typeOf part -> Some(WrongType(wanted, typeOf part))
            | ValueSome _
            | ValueNone -> None

        if expected.IsEmpty then
            emit { return () }
        elif parts.Length <> expected.Length then
            failAt position (WrongShape(expected.Length, parts.Length))
        else
            match List.zip expected parts |> List.tryPick mismatch with
            | Some fault -> failAt position fault
            | None -> emit { return () }

    let private single position (parts: Component list) : Emit<Component> =
        match parts with
        | [ part ] -> emit { return part }
        | _ -> failAt position (WrongShape(1, parts.Length))

    let private asScalar position (part: Component) : Emit<Operand * ScalarWidth> =
        match part with
        | ScalarPart(operand, width) -> emit { return operand, width }
        | RegionPart(_, region) -> failAt position (NotAScalar(Region region))

    let private asRegion position (part: Component) : Emit<LinearId * RegionType> =
        match part with
        | RegionPart(id, region) -> emit { return id, region }
        | ScalarPart(_, width) -> failAt position (NotARegion(Scalar width))

    let private numberPart position (expected: Expected) (value: uint64) : Emit<Component list> =
        match expected with
        | [ ValueSome(Scalar width) ] ->
            emit {
                do! require (value <= Widths.maxValue width) position (NumberTooWide(value, width))
                return [ ScalarPart(Literal value, width) ]
            }
        | [ ValueSome other ] -> failAt position (NumberIsNot other)
        | []
        | [ ValueNone ] -> failAt position NumberNeedsType
        | several -> failAt position (WrongShape(several.Length, 1))

    // ---- Expressions ----

    /// Checks the result against what `expected` says.
    let rec private elaborate scope (expected: Expected) (expression: Expression) : Emit<Component list> =
        emit {
            let! parts = elaborateKind scope expected expression
            do! conform expression.Position expected parts
            return parts
        }

    and private elaborateKind scope expected expression : Emit<Component list> =
        let position = expression.Position

        match expression.Kind with
        | Number value -> numberPart position expected value
        | Reference name -> reference scope position name
        | Annotated(inner, annotation) -> elaborate scope (expectTypes [ annotation ]) inner
        | Operate _ -> operate scope expected expression
        | Invert(operator, source) -> invert scope expected position operator source
        | Apply(name, arguments) -> apply scope expected position name arguments
        | Tuple(first, second) -> tuple scope expected position first second
        | Block(bindings, body) -> block scope expected bindings body
        | Conditional(condition, whenTrue, whenFalse) ->
            conditional scope expected position condition whenTrue whenFalse

    and private reference scope position name : Emit<Component list> =
        match scope.Locals.TryFind name with
        | Some(ScalarLocal(operand, width)) -> emit { return [ ScalarPart(operand, width) ] }
        | Some(RegionLocal id) ->
            emit {
                let! part = move position name id
                return [ part ]
            }
        | None -> apply scope [] position name []

    /// An operand whose width is `hint` if known, and otherwise whatever the expression turns out to have.
    and private scalar scope (hint: ScalarWidth voption) (expression: Expression) : Emit<Operand * ScalarWidth> =
        emit {
            let! parts = elaborate scope (expectWidths [ hint ]) expression
            let! part = single expression.Position parts
            return! asScalar expression.Position part
        }

    and private scalarOf scope (width: ScalarWidth) (expression: Expression) : Emit<Operand> =
        emit {
            let! operand, _ = scalar scope (ValueSome width) expression
            return operand
        }

    and private region scope (expression: Expression) : Emit<LinearId * RegionType> =
        emit {
            let! parts = elaborate scope [] expression
            let! part = single expression.Position parts
            return! asRegion expression.Position part
        }

    /// The first operand of an arithmetic operation, with the width its context or it itself gives.
    and private arithmeticOperand scope expected position whole operand : Emit<Operand * AluWidth> =
        emit {
            let wanted = expected |> List.map (ValueOption.bind hintOfType) |> singleWidth
            let hint = wanted |> ValueOption.orElseWith (fun () -> widthOf scope whole)
            let! first, width = scalar scope hint operand
            let! width = aluWidth position width
            return first, width
        }

    and private binary position width operator left right : Emit<Operand> =
        emit {
            let! result = freshValue position
            do! append position (Binary(result, width, operator, left, right))
            return Value result
        }

    and private operate scope expected expression : Emit<Component list> =
        let first, steps = unchain expression

        emit {
            let! left, width = arithmeticOperand scope expected expression.Position expression first

            let step left (position, operator, operand) =
                emit {
                    let! right = scalarOf scope (Widths.ofAlu width) operand
                    return! binary position width operator left right
                }

            let! result = fold step left steps
            return [ ScalarPart(result, Widths.ofAlu width) ]
        }

    and private invert scope expected position operator source : Emit<Component list> =
        emit {
            let! operand, width = arithmeticOperand scope expected position source source
            let! result = freshValue position
            do! append position (Unary(result, width, operator, operand))
            return [ ScalarPart(Value result, Widths.ofAlu width) ]
        }

    and private tuple scope expected position first second : Emit<Component list> =
        emit {
            let! firstExpected, secondExpected =
                match expected with
                | [] -> emit { return [], [] }
                | [ first; second ] -> emit { return [ first ], [ second ] }
                | other -> failAt position (WrongShape(other.Length, 2))

            let! firstParts = elaborate scope firstExpected first
            let! firstPart = single first.Position firstParts
            let! secondParts = elaborate scope secondExpected second
            let! secondPart = single second.Position secondParts
            return [ firstPart; secondPart ]
        }

    // ---- Applications ----

    and private apply scope expected position name arguments : Emit<Component list> =
        match scope.Locals.ContainsKey name, Builtins.find name, scope.Functions.TryFind name with
        | true, _, _ -> failAt position (NotAFunction name)
        | false, ValueSome(builtin, count), _ ->
            applyBuiltin scope expected position builtin arguments
            |> ValueOption.defaultWith (fun () ->
                failAt position (WrongArgumentCount(name, count, arguments.Length)))
        | false, ValueNone, Some signature ->
            emit {
                let count = signature.Parameters.Length
                let counts = WrongArgumentCount(name, count, arguments.Length)
                do! require (arguments.Length = count) position counts
                return! call scope position signature arguments
            }
        | false, ValueNone, None ->
            match Builtins.findComparison name with
            | ValueSome _ -> failAt position (ComparisonOutsideCondition name)
            | ValueNone -> failAt position (UnknownName name)

    and private call scope position signature arguments : Emit<Component list> =
        let argument (valueType, expression: Expression) =
            emit {
                let! parts = elaborate scope (expectTypes [ valueType ]) expression
                return! single expression.Position parts
            }

        emit {
            let! parts = List.zip signature.Parameters arguments |> map argument
            let! operands = map (toOperand position) parts
            let! results = signature.Returns |> map (fun _ -> freshValue position)
            let! cu = threadCu position

            do!
                append
                    position
                    (CallDirect
                        { Results = results
                          Callee = signature.Id
                          Arguments = operands
                          Cu = cu })

            return! toComponents position (List.zip results signature.Returns)
        }

    /// `ValueNone` if the operation takes another number of arguments.
    and private applyBuiltin scope expected position builtin arguments : Emit<Component list> voption =
        match builtin, arguments with
        | Shift operator, [ value; count ] -> ValueSome(shift scope expected position operator value count)
        | Widen, [ source ] -> ValueSome(widen scope position source)
        | Narrow width, [ source ] -> ValueSome(narrow scope position width source)
        | LoadFrom width, [ source; offset ] -> ValueSome(load scope position width source offset)
        | StoreTo width, [ target; offset; value ] -> ValueSome(store scope position width target offset value)
        | SplitAt, [ source; length ] -> ValueSome(split scope position source length)
        | JoinParts, [ low; high ] -> ValueSome(join scope position low high)
        | (Shift _ | Widen | Narrow _ | LoadFrom _ | StoreTo _ | SplitAt | JoinParts), _ -> ValueNone

    and private shift scope expected position operator value count : Emit<Component list> =
        emit {
            let! left, width = arithmeticOperand scope expected position value value
            let! right = scalarOf scope (Widths.ofAlu width) count
            let! result = binary position width operator left right
            return [ ScalarPart(result, Widths.ofAlu width) ]
        }

    and private widen scope position source : Emit<Component list> =
        emit {
            let! operand, width = scalar scope (widthOf scope source) source
            do! require (width <> Bits64) position (CannotWiden width)

            match operand with
            | Literal _ -> return [ ScalarPart(operand, Bits64) ]
            | Value value ->
                let! result = freshValue position
                do! append position (ZeroExtend(result, value))
                return [ ScalarPart(Value result, Bits64) ]
        }

    and private narrow scope position width source : Emit<Component list> =
        emit {
            match! scalarOf scope Bits64 source with
            | Literal value -> return [ ScalarPart(Literal(value &&& Widths.maxValue width), width) ]
            | Value value ->
                let! result = freshValue position
                do! append position (Truncate(result, width, value))
                return [ ScalarPart(Value result, width) ]
        }

    // ---- Regions ----

    and private load scope position width source offset : Emit<Component list> =
        emit {
            let! source, regionType = region scope source
            let! offset = scalarOf scope Bits32 offset
            let! before = consume position source
            let! result = freshValue position
            let! after = freshValue position

            do!
                append
                    position
                    (RegionLoad
                        { Result = result
                          RegionOut = after
                          Region = before
                          Offset = offset
                          Width = width })

            return! toComponents position [ result, Scalar width; after, Region regionType ]
        }

    and private store scope position width target offset value : Emit<Component list> =
        emit {
            let! target, regionType = region scope target
            let! offset = scalarOf scope Bits32 offset
            let! value = scalarOf scope width value
            let! before = consume position target
            let! after = freshValue position

            do!
                append
                    position
                    (RegionStore
                        { RegionOut = after
                          Region = before
                          Offset = offset
                          Width = width
                          Source = value })

            return! toComponents position [ after, Region regionType ]
        }

    /// The split point is part of the resulting types, so it has to be written as a number.
    and private splitPoint (length: Expression) : Emit<uint32> =
        match length.Kind with
        | Number value ->
            emit {
                do! require (value <= Widths.maxValue Bits32) length.Position (NumberTooWide(value, Bits32))
                return uint32 value
            }
        | Reference _
        | Annotated _
        | Operate _
        | Invert _
        | Apply _
        | Tuple _
        | Block _
        | Conditional _ -> failAt length.Position MustBeLiteral

    and private split scope position source length : Emit<Component list> =
        emit {
            let! source, regionType = region scope source
            let! at = splitPoint length
            do! require (at <= regionType.Length) position (Refused(SplitOutOfBounds regionType.Length))
            let! before = consume position source
            let! low = freshValue position
            let! high = freshValue position

            do!
                append
                    position
                    (RegionSplit
                        { Low = low
                          High = high
                          Region = before
                          At = at })

            let part length = Region { regionType with Length = length }
            return! toComponents position [ low, part at; high, part (regionType.Length - at) ]
        }

    /// What errors call an operand of `join`.
    and private partName (expression: Expression) : PartName =
        match expression.Kind with
        | Reference name -> Variable name
        | Apply(name, _) -> ResultOf name
        | Annotated(inner, _) -> partName inner
        | Block(_, body) -> partName body
        | Number _
        | Operate _
        | Invert _
        | Tuple _
        | Conditional _ -> Unnamed

    and private joinPart (expression: Expression) : JoinPart =
        { Name = partName expression
          Position = expression.Position }

    /// Whether the parts are neighbours is for the LLIR validator to say, which works out where
    /// each region lies.
    and private join scope position low high : Emit<Component list> =
        let parts = joinPart low, joinPart high

        emit {
            let! low, lowType = region scope low
            let! high, highType = region scope high
            let fits = lowType.Length <= System.UInt32.MaxValue - highType.Length
            do! require fits position (Refused RegionLengthOverflow)
            let! low = consume position low
            let! high = consume position high
            do! recordJoin high parts
            let! joined = freshValue position
            do! append position (RegionJoin { Joined = joined; Low = low; High = high })
            let whole = { lowType with Length = lowType.Length + highType.Length }
            return! toComponents position [ joined, Region whole ]
        }

    // ---- Bindings ----

    /// Brings names into scope for the parts of a value, and lists the linear ones.
    and private bind (scope: Scope) (names: Named list) parts : Scope * (Named * LinearId) list =
        let add (scope: Scope, owned) (name: Named, part) =
            let local, owned =
                match part with
                | ScalarPart(operand, width) -> ScalarLocal(operand, width), owned
                | RegionPart(id, _) -> RegionLocal id, (name, id) :: owned

            { scope with Locals = scope.Locals.Add(name.Name, local) }, owned

        List.zip names parts |> List.fold add (scope, [])

    and private requireUsed (owned: (Named * LinearId) list) : Emit<unit> =
        emit {
            let! regions = live

            match owned |> List.tryFind (fun (_, id) -> regions.ContainsKey id) with
            | Some(name, _) -> return! failAt name.Position (LinearValueUnused name.Name)
            | None -> return ()
        }

    and private block scope expected (bindings: LetBinding list) body : Emit<Component list> =
        let step (scope, owned) (binding: LetBinding) =
            emit {
                let! parts = elaborate scope (hintOf scope binding.Value |> expectWidths) binding.Value
                let counts = WrongShape(binding.Names.Length, parts.Length)
                do! require (parts.Length = binding.Names.Length) binding.Value.Position counts
                let scope, added = bind scope binding.Names parts
                return scope, added @ owned
            }

        emit {
            let! inner, owned = fold step (scope, []) bindings
            let! parts = elaborate inner expected body
            do! requireUsed (List.rev owned)
            return parts
        }

    // ---- Conditionals ----

    and private condition scope (syntax: ConditionSyntax) : Emit<Condition> =
        emit {
            let hint = firstKnown (widthOf scope) [ syntax.Left; syntax.Right ]
            let! left, width = scalar scope hint syntax.Left
            let! alu = aluWidth syntax.Left.Position width
            let! right = scalarOf scope width syntax.Right

            return
                { Width = alu
                  Comparison = syntax.Comparison
                  Left = left
                  Right = right }
        }

    /// Elaborates one arm in a block of its own that ends by passing the arm's result to `target`.
    and private arm scope expected (id: BlockId) (target: BlockId) (body: Expression) : Emit<ValueType list> =
        emit {
            let! _ = openBlock body.Position id []
            let! parts = elaborate scope expected body
            let! operands = map (toOperand body.Position) parts
            let! edge = edgeTo target operands
            do! closeBlock (Branch edge)
            return List.map typeOf parts
        }

    /// Both arms must have left the same linear variables unused.
    and private requireAgreement (scope: Scope) position (first: Map<LinearId, LiveRegion>) second : Emit<unit> =
        let differs (_, local) =
            match local with
            | RegionLocal id -> first.ContainsKey id <> Map.containsKey id second
            | ScalarLocal _ -> false

        match scope.Locals |> Map.toList |> List.tryFind differs with
        | Some(name, _) -> failAt position (ArmsDisagreeOnLinearValue name)
        | None -> emit { return () }

    and private conditional scope expected position syntax whenTrue whenFalse : Emit<Component list> =
        emit {
            let! condition = condition scope syntax
            let! trueBlock = freshBlock whenTrue.Position
            let! falseBlock = freshBlock whenFalse.Position
            let! joinBlock = freshBlock position
            let! trueEdge = edgeTo trueBlock []
            let! falseEdge = edgeTo falseBlock []
            do! closeBlock (BranchIf(condition, trueEdge, falseEdge))
            let! before = live
            let! types = arm scope expected trueBlock joinBlock whenTrue
            let! afterTrue = live
            do! restoreLive before
            let! _ = arm scope (expectTypes types) falseBlock joinBlock whenFalse
            let! afterFalse = live
            do! requireAgreement scope position afterTrue afterFalse
            return! openBlock position joinBlock types
        }

    // ---- Definitions ----

    let private checkBinder (binder: Binder) : Result<unit, FrontendError> =
        let fail fault = Fault.fail binder.Name.Position fault

        match binder.Grade, RegionTypes.isRegion binder.Type with
        | Erased, _ -> fail ErasedBinderUnsupported
        | Linear, false -> fail ScalarMustBeUnrestricted
        | Unrestricted, true -> fail RegionMustBeLinear
        | Linear, true
        | Unrestricted, false -> Ok()

    let private requireDistinct (names: Named list) : Result<unit, FrontendError> =
        let record (seen: Set<string>) (name: Named) =
            Results.require (not (seen.Contains name.Name)) (Fault.at name.Position (DuplicateName name.Name))
            |> Result.map (fun () -> seen.Add name.Name)

        names |> Results.fold record Set.empty |> Result.map ignore

    let private body functions (definition: Definition) : Emit<unit> =
        let position = definition.Name.Position
        let scope = { Functions = functions; Locals = Map.empty }

        emit {
            let! entry = freshBlock position
            let! parameters = definition.Binders |> List.map _.Type |> openBlock position entry
            let scope, owned = bind scope (definition.Binders |> List.map _.Name) parameters
            let! parts = elaborate scope (returnTypes definition.Returns |> expectTypes) definition.Body
            do! requireUsed (List.rev owned)
            let! operands = map (toOperand definition.Body.Position) parts
            return! fun state -> closeBlock (Return(operands, state.Cu)) state
        }

    let private elaborateDefinition functions (definition: Definition) : Result<Function * FunctionOrigins, FrontendError> =
        result {
            do! Results.iter checkBinder definition.Binders
            do! definition.Binders |> List.map _.Name |> requireDistinct
            let! (), final = body functions definition (Emitter.start definition.Name.Position)

            return
                { Id = functions[definition.Name.Name].Id
                  Name = definition.Name.Name
                  Visibility = definition.Visibility
                  Parameters = definition.Binders |> List.map _.Type
                  Returns = definition.Returns
                  Frame = Planner.frameOf []
                  Claims = Planner.unplanned
                  Blocks = List.rev final.Finished },
                final.Origins
        }

    let private signatureOf (index: int) (definition: Definition) : string * Signature =
        definition.Name.Name,
        { Id = FunctionId index
          Parameters = definition.Binders |> List.map _.Type
          Returns = returnTypes definition.Returns }

    let private requireCount (definitions: Definition list) : Result<unit, FrontendError> =
        match List.tryItem Limits.MaxFunctions definitions with
        | Some extra -> Fault.fail extra.Name.Position (Refused(TooManyFunctions definitions.Length))
        | None -> Ok()

    /// Functions may call each other in any order. Each comes back with its origins, still without
    /// frames, charges and claims.
    let elaborateAll (definitions: Definition list) : Result<(Function * FunctionOrigins) list, FrontendError> =
        result {
            do! requireCount definitions
            do! definitions |> List.map _.Name |> requireDistinct
            let functions = definitions |> List.mapi signatureOf |> Map.ofList
            return! definitions |> Results.map (elaborateDefinition functions)
        }
