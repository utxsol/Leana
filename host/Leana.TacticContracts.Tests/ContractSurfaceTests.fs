module Leana.TacticContracts.Tests.ContractSurfaceTests

open System
open System.Reflection
open System.Runtime.CompilerServices
open Leana.TacticContracts
open Microsoft.FSharp.Reflection
open Xunit

let private declared =
    BindingFlags.Public ||| BindingFlags.Instance ||| BindingFlags.Static ||| BindingFlags.DeclaredOnly

/// Attributes the compiler adds on its own. Every other attribute is part of the surface.
let private compilerNoise =
    [ "CompilationMapping"
      "CompilerGenerated"
      "DebuggerDisplay"
      "DebuggerNonUserCode"
      "DebuggerTypeProxy"
      "NullableContext"
      "Serializable" ]

let private shortName (t: Type) : string =
    (string t).Replace("Leana.TacticContracts.", "").Replace("System.", "")

let private marks (attributes: CustomAttributeData seq) : string =
    attributes
    |> Seq.map (fun a -> a.AttributeType.Name.Replace("Attribute", ""))
    |> Seq.except compilerNoise
    |> Seq.sort
    |> Seq.map (fun name -> $"[{name}] ")
    |> String.concat ""

/// The classes a union compiles to (case classes and `Tags`) follow from its cases, which are pinned.
let private isUnionPart (t: Type) : bool =
    t.DeclaringType |> Option.ofObj |> Option.exists (fun owner -> FSharpType.IsUnion owner)

let private publicTypes: Type list =
    typeof<ITacticHost>.Assembly.GetExportedTypes()
    |> Array.filter (isUnionPart >> not)
    |> Array.sortBy shortName
    |> Array.toList

let private kindOf (t: Type) : string =
    if t.IsEnum then $"enum of {shortName (Enum.GetUnderlyingType t)}"
    elif t.IsInterface then "interface"
    elif FSharpType.IsUnion t then "union"
    elif FSharpType.IsRecord t then "record"
    elif t.IsValueType then "struct"
    else "class"

let private typeLine (t: Type) : string =
    let interfaces =
        t.GetInterfaces() |> Array.map shortName |> Array.sort |> String.concat ", "

    $"{marks (t.GetCustomAttributesData())}{shortName t}: {kindOf t} [{interfaces}]"

let private named (attributes: CustomAttributeData seq) (name: string | null) (t: Type) : string =
    $"{marks attributes}{name}: {shortName t}"

let private caseLine (owner: Type) (case: UnionCaseInfo) : string =
    let fields =
        case.GetFields()
        |> Array.map (fun f -> named (f.GetCustomAttributesData()) f.Name f.PropertyType)
        |> String.concat ", "

    $"{marks (case.GetCustomAttributesData())}{shortName owner} {case.Tag} = {case.Name}({fields})"

let private enumLines (t: Type) : string list =
    [ for name in Enum.GetNames t -> $"{shortName t}.{name} = {Convert.ToInt64(Enum.Parse(t, name))}" ]

let private methodLine (method: MethodInfo) : string =
    let parameters =
        method.GetParameters()
        |> Array.map (fun p -> named (p.GetCustomAttributesData()) p.Name p.ParameterType)
        |> String.concat ", "

    let scope = if method.IsStatic then "static " else ""
    let result = marks (method.ReturnParameter.GetCustomAttributesData())
    $"{marks (method.GetCustomAttributesData())}{scope}{method.Name}({parameters}): {result}{shortName method.ReturnType}"

/// A hand-written member. Compiler-generated ones follow from the type's line and its union cases.
let private memberLine (declaredMember: MemberInfo) : string option =
    let attributes = marks (declaredMember.GetCustomAttributesData())

    match declaredMember with
    | generated when generated.IsDefined(typeof<CompilerGeneratedAttribute>, false) -> None
    | :? Type -> None
    | :? MethodInfo as method -> Some(methodLine method)
    | :? FieldInfo as field when field.IsLiteral ->
        Some $"{attributes}literal {field.Name}: {shortName field.FieldType} = {field.GetRawConstantValue()}"
    | :? PropertyInfo as property -> Some $"{attributes}property {property.Name}: {shortName property.PropertyType}"
    | other -> Some $"{attributes}{other.MemberType} {other}"

let private membersOf (t: Type) : string list =
    t.GetMembers declared |> Array.toList |> List.choose memberLine |> List.sort

/// The interfaces F# generates for a union with structural equality and comparison.
let private structural (name: string) : string =
    let collections = "Collections.IStructuralComparable, Collections.IStructuralEquatable"
    $"[{collections}, IComparable, IComparable`1[{name}], IEquatable`1[{name}]]"

let private enumInterfaces = "[IComparable, IConvertible, IFormattable, ISpanFormattable]"

/// The public types that freeze at Gate G1. A difference in any frozen list below is a contract change.
let private frozenTypes =
    [ $"""[Struct] CheckpointId: union {structural "CheckpointId"}"""
      $"""[Struct] ExprId: union {structural "ExprId"}"""
      $"ExprShape: enum of Int32 {enumInterfaces}"
      $"""[Struct] GoalId: union {structural "GoalId"}"""
      $"""[RequireQualifiedAccess] HandleKind: union {structural "HandleKind"}"""
      $"""[Struct] HypId: union {structural "HypId"}"""
      "ITacticHost: interface []"
      "ITacticMeter: interface []"
      $"RewriteDirection: enum of Int32 {enumInterfaces}"
      $"""[Struct] RuleId: union {structural "RuleId"}"""
      $"""[Struct] RuleSetId: union {structural "RuleSetId"}"""
      $"""[RequireQualifiedAccess] TacticFailure: union {structural "TacticFailure"}"""
      $"""[RequireQualifiedAccess] [Struct] TacticStatus: union {structural "TacticStatus"}""" ]

/// In tag order. A single-case handle's field type is its underlying type.
let private frozenCases =
    [ "CheckpointId 0 = CheckpointId(value: UInt32)"
      "ExprId 0 = ExprId(value: UInt32)"
      "GoalId 0 = GoalId(value: UInt32)"
      "HandleKind 0 = Goal()"
      "HandleKind 1 = Expression()"
      "HandleKind 2 = Hypothesis()"
      "HandleKind 3 = Rule()"
      "HandleKind 4 = RuleSet()"
      "HandleKind 5 = Checkpoint()"
      "HypId 0 = HypId(value: UInt32)"
      "RuleId 0 = RuleId(value: Int32)"
      "RuleSetId 0 = RuleSetId(value: Int32)"
      "TacticFailure 0 = InvalidHandle(kind: HandleKind)"
      "TacticFailure 1 = InvalidText(reason: String)"
      "TacticFailure 2 = InvalidNumber(value: Int32)"
      "TacticFailure 3 = NotApplicable(reason: String)"
      "TacticFailure 4 = LimitReached(reason: String)"
      "TacticFailure 5 = OracleFailed(reason: String)"
      "TacticFailure 6 = Raised(message: String)"
      "TacticStatus 0 = Succeeded()"
      "TacticStatus 1 = Failed([Nullable] failure: TacticFailure)" ]

/// `ExprShape` values 1 to 13 are the `.kcert` v1.0 node tags.
let private frozenEnumMembers =
    [ "ExprShape.Unknown = 0"
      "ExprShape.Universe = 1"
      "ExprShape.Variable = 2"
      "ExprShape.Pi = 3"
      "ExprShape.Lambda = 4"
      "ExprShape.Application = 5"
      "ExprShape.Let = 6"
      "ExprShape.BitVecType = 7"
      "ExprShape.BitVecLiteral = 8"
      "ExprShape.BitVecOperation = 9"
      "ExprShape.LinearRegion = 10"
      "ExprShape.Inductive = 11"
      "ExprShape.LratDischarge = 12"
      "ExprShape.SbpfAnchor = 13"
      "RewriteDirection.LeftToRight = 0"
      "RewriteDirection.RightToLeft = 1" ]

/// Parameter names are frozen too: F# callers can pass arguments by name.
let private frozenHostSurface =
    [ "Apply(goal: GoalId, func: ExprId): TacticStatus"
      "Assumption(goal: GoalId): TacticStatus"
      "BvDecide(goal: GoalId): TacticStatus"
      "Cases(goal: GoalId, scrutinee: ExprId): TacticStatus"
      "Change(goal: GoalId, newTarget: ExprId): TacticStatus"
      "Checkpoint(): CheckpointId"
      "ChildAt(expression: ExprId, index: Int32): ExprId"
      "ChildCount(expression: ExprId): Int32"
      "Contradiction(goal: GoalId): TacticStatus"
      "Destruct(goal: GoalId, hypothesis: HypId): TacticStatus"
      "Exact(goal: GoalId, proof: ExprId): TacticStatus"
      "ExprArgument(index: Int32): ExprId"
      "FailWith(message: String): TacticStatus"
      "FindHypothesis(goal: GoalId, name: String): HypId"
      "FrameLinear(goal: GoalId): TacticStatus"
      "GoalAt(index: Int32): GoalId"
      "GoalCount(): Int32"
      "HypothesisAt(goal: GoalId, index: Int32): HypId"
      "HypothesisCount(goal: GoalId): Int32"
      "Induction(goal: GoalId, hypothesis: HypId): TacticStatus"
      "Intro(goal: GoalId, binderName: String): TacticStatus"
      "ProveBounds(goal: GoalId): TacticStatus"
      "ProveCu(goal: GoalId): TacticStatus"
      "Refl(goal: GoalId): TacticStatus"
      "Rewrite(goal: GoalId, rule: RuleId, direction: RewriteDirection): TacticStatus"
      "Rollback(checkpoint: CheckpointId): TacticStatus"
      "RuleArgument(index: Int32): RuleId"
      "RuleSetArgument(index: Int32): RuleSetId"
      "ShapeOf(expression: ExprId): ExprShape"
      "Simp(goal: GoalId, rules: RuleSetId, maxSteps: Int32): TacticStatus"
      "SmtHint(goal: GoalId): TacticStatus"
      "Split(goal: GoalId): TacticStatus"
      "SplitRegion(goal: GoalId, region: HypId, offset: ExprId): TacticStatus"
      "Target(goal: GoalId): ExprId"
      "Trace(message: String): Void"
      "TypeOf(hypothesis: HypId): ExprId"
      "Unfold(goal: GoalId, definition: ExprId): TacticStatus" ]

let private frozenMeterSurface =
    [ "ConsumeFuel(amount: Int32): Void"; "EnterCall(): Void"; "LeaveCall(): Void" ]

/// Hand-written members of every other public type.
let private frozenValueMembers =
    [ "ExprId.property Missing: ExprId"
      "ExprId.static get_Missing(): ExprId"
      "GoalId.property Missing: GoalId"
      "GoalId.static get_Missing(): GoalId"
      "HypId.property Missing: HypId"
      "HypId.static get_Missing(): HypId"
      "RuleId.property Missing: RuleId"
      "RuleId.static get_Missing(): RuleId"
      "RuleSetId.property Missing: RuleSetId"
      "RuleSetId.static get_Missing(): RuleSetId"
      "TacticStatus.static HasSucceeded(status: TacticStatus): Boolean" ]

[<Fact>]
let ``the public types are exactly the frozen ones`` () =
    Assert.Equal<string list>(frozenTypes, List.map typeLine publicTypes)

[<Fact>]
let ``union cases have exactly the frozen tags, names and fields`` () =
    let cases =
        publicTypes
        |> List.filter (fun t -> FSharpType.IsUnion t)
        |> List.collect (fun t -> [ for case in FSharpType.GetUnionCases t -> caseLine t case ])

    Assert.Equal<string list>(frozenCases, cases)

[<Fact>]
let ``enum members have exactly the frozen names and numbers`` () =
    let members = publicTypes |> List.filter (fun t -> t.IsEnum) |> List.collect enumLines
    Assert.Equal<string list>(frozenEnumMembers, members)

[<Fact>]
let ``ITacticHost has exactly the frozen members`` () =
    Assert.Equal<string list>(frozenHostSurface, membersOf typeof<ITacticHost>)

[<Fact>]
let ``ITacticMeter has exactly the frozen members`` () =
    Assert.Equal<string list>(frozenMeterSurface, membersOf typeof<ITacticMeter>)

[<Fact>]
let ``the other public types have exactly the frozen members`` () =
    let isPinnedElsewhere (t: Type) =
        t.IsEnum || t = typeof<ITacticHost> || t = typeof<ITacticMeter>

    let members =
        publicTypes
        |> List.filter (isPinnedElsewhere >> not)
        |> List.collect (fun t -> [ for line in membersOf t -> $"{shortName t}.{line}" ])

    Assert.Equal<string list>(frozenValueMembers, members)

[<Fact>]
let ``each handle's Missing value is frozen`` () =
    Assert.Equal(GoalId UInt32.MaxValue, GoalId.Missing)
    Assert.Equal(ExprId UInt32.MaxValue, ExprId.Missing)
    Assert.Equal(HypId UInt32.MaxValue, HypId.Missing)
    Assert.Equal(RuleId -1, RuleId.Missing)
    Assert.Equal(RuleSetId -1, RuleSetId.Missing)

[<Fact>]
let ``contract signatures use only plain primitives and contract value types`` () =
    let primitives = [ typeof<Void>; typeof<int32>; typeof<string> ]

    let isAllowed (candidate: Type) =
        List.contains candidate primitives
        || (candidate.Assembly = typeof<ITacticHost>.Assembly && candidate.IsValueType)

    let used =
        [ typeof<ITacticHost>; typeof<ITacticMeter> ]
        |> List.collect (fun contract -> contract.GetMethods() |> Array.toList)
        |> List.collect (fun m ->
            m.ReturnType :: [ for p in m.GetParameters() -> p.ParameterType ])

    Assert.Empty(used |> List.filter (isAllowed >> not))

[<Fact>]
let ``only a succeeded status reports success`` () =
    Assert.True(TacticStatus.HasSucceeded TacticStatus.Succeeded)
    Assert.False(TacticStatus.HasSucceeded(TacticStatus.Failed(TacticFailure.Raised "no")))
