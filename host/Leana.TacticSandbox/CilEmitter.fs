/// Lowers a validated tactic program to CIL that uses nothing but `ITacticHost` and `ITacticMeter`.
module internal Leana.TacticSandbox.CilEmitter

open System
open System.IO
open System.Reflection
open System.Reflection.Emit
open Leana.TacticContracts

/// Fuel charged for one call or one loop trip.
[<Literal>]
let private UnitFuel = 1

type private Context =
    { Il: ILGenerator
      Status: LocalBuilder
      Macros: Map<MacroName, MethodBuilder> }

let private contractMethods (contract: Type) : Map<string, MethodInfo> =
    contract.GetMethods() |> Array.map (fun m -> m.Name, m) |> Map.ofArray

let private hostMethods = contractMethods typeof<ITacticHost>
let private meterMethods = contractMethods typeof<ITacticMeter>
let private statusMethods = contractMethods typeof<TacticStatus>

let private callHost (il: ILGenerator) (name: string) : unit = il.Emit(OpCodes.Callvirt, hostMethods[name])

let private loadHost (il: ILGenerator) : unit = il.Emit OpCodes.Ldarg_0

let private loadInt (il: ILGenerator) (value: int) : unit = il.Emit(OpCodes.Ldc_I4, value)

let private callMeter (il: ILGenerator) (name: string) : unit =
    il.Emit OpCodes.Ldarg_1
    il.Emit(OpCodes.Callvirt, meterMethods[name])

let private consumeFuel (il: ILGenerator) : unit =
    il.Emit OpCodes.Ldarg_1
    loadInt il UnitFuel
    il.Emit(OpCodes.Callvirt, meterMethods["ConsumeFuel"])

let private loadIndexed (il: ILGenerator) (lookup: string) (index: int) : unit =
    loadHost il
    loadInt il index
    callHost il lookup

let private loadGoal (il: ILGenerator) : unit = loadIndexed il "GoalAt" 0

let private loadHypothesis (il: ILGenerator) (reference: HypothesisRef) : unit =
    loadHost il
    loadGoal il

    match reference with
    | HypothesisRef.Named name ->
        il.Emit(OpCodes.Ldstr, name)
        callHost il "FindHypothesis"
    | HypothesisRef.At index ->
        loadInt il index
        callHost il "HypothesisAt"

let rec private loadExpression (il: ILGenerator) (reference: ExprRef) : unit =
    match reference with
    | ExprRef.Argument index -> loadIndexed il "ExprArgument" index
    | ExprRef.Target ->
        loadHost il
        loadGoal il
        callHost il "Target"
    | ExprRef.TypeOf hypothesis ->
        loadHost il
        loadHypothesis il hypothesis
        callHost il "TypeOf"
    | ExprRef.Child(parent, index) ->
        loadHost il
        loadExpression il parent
        loadInt il index
        callHost il "ChildAt"

/// Calls a host step on the focused goal and stores its status.
let private invokeStep (context: Context) (name: string) (loadArguments: unit -> unit) : unit =
    loadHost context.Il
    loadGoal context.Il
    loadArguments ()
    callHost context.Il name
    context.Il.Emit(OpCodes.Stloc, context.Status)

let private emitStep (context: Context) (step: Step) : unit =
    let il = context.Il
    let invoke = invokeStep context
    let onGoal (name: string) : unit = invoke name ignore
    let onExpression name expression : unit = invoke name (fun () -> loadExpression il expression)
    let onHypothesis name hypothesis : unit = invoke name (fun () -> loadHypothesis il hypothesis)

    match step with
    | Step.Intro name -> invoke "Intro" (fun () -> il.Emit(OpCodes.Ldstr, name))
    | Step.Exact proof -> onExpression "Exact" proof
    | Step.Apply func -> onExpression "Apply" func
    | Step.Split -> onGoal "Split"
    | Step.Destruct hypothesis -> onHypothesis "Destruct" hypothesis
    | Step.Cases scrutinee -> onExpression "Cases" scrutinee
    | Step.Induction hypothesis -> onHypothesis "Induction" hypothesis
    | Step.Assumption -> onGoal "Assumption"
    | Step.Contradiction -> onGoal "Contradiction"
    | Step.Refl -> onGoal "Refl"
    | Step.Rewrite(RuleArgument rule, direction) ->
        invoke "Rewrite" (fun () ->
            loadIndexed il "RuleArgument" rule
            loadInt il (int direction))
    | Step.Simp(RuleSetArgument rules, maxSteps) ->
        invoke "Simp" (fun () ->
            loadIndexed il "RuleSetArgument" rules
            loadInt il maxSteps)
    | Step.Unfold definition -> onExpression "Unfold" definition
    | Step.Change newTarget -> onExpression "Change" newTarget
    | Step.SplitRegion(region, offset) ->
        invoke "SplitRegion" (fun () ->
            loadHypothesis il region
            loadExpression il offset)
    | Step.FrameLinear -> onGoal "FrameLinear"
    | Step.ProveBounds -> onGoal "ProveBounds"
    | Step.ProveCu -> onGoal "ProveCu"
    | Step.BvDecide -> onGoal "BvDecide"
    | Step.SmtHint -> onGoal "SmtHint"

let private setSucceeded (context: Context) : unit =
    context.Il.Emit(OpCodes.Call, statusMethods["get_Succeeded"])
    context.Il.Emit(OpCodes.Stloc, context.Status)

let private branchIfFailed (context: Context) (target: Label) : unit =
    context.Il.Emit(OpCodes.Ldloc, context.Status)
    context.Il.Emit(OpCodes.Call, statusMethods["HasSucceeded"])
    context.Il.Emit(OpCodes.Brfalse, target)

let private saveCheckpoint (il: ILGenerator) : LocalBuilder =
    let checkpoint = il.DeclareLocal typeof<CheckpointId>
    loadHost il
    callHost il "Checkpoint"
    il.Emit(OpCodes.Stloc, checkpoint)
    checkpoint

let private rollback (context: Context) (checkpoint: LocalBuilder) : unit =
    loadHost context.Il
    context.Il.Emit(OpCodes.Ldloc, checkpoint)
    callHost context.Il "Rollback"
    context.Il.Emit(OpCodes.Stloc, context.Status)

let private emitOrElse (context: Context) (emitFirst: unit -> unit) (emitSecond: unit -> unit) : unit =
    let il = context.Il
    let firstFailed = il.DefineLabel()
    let finished = il.DefineLabel()
    let checkpoint = saveCheckpoint il
    emitFirst ()
    branchIfFailed context firstFailed
    il.Emit(OpCodes.Br, finished)
    il.MarkLabel firstFailed
    rollback context checkpoint
    branchIfFailed context finished
    emitSecond ()
    il.MarkLabel finished

/// The back-edge at the end is the only backward branch the emitter ever produces, and it always burns fuel.
let private emitRepeat (context: Context) (maxTrips: int) (emitBody: unit -> unit) : unit =
    let il = context.Il
    let tripsLeft = il.DeclareLocal typeof<int32>
    let loopHead = il.DefineLabel()
    let tripFailed = il.DefineLabel()
    let finished = il.DefineLabel()
    loadInt il maxTrips
    il.Emit(OpCodes.Stloc, tripsLeft)
    il.MarkLabel loopHead
    setSucceeded context
    il.Emit(OpCodes.Ldloc, tripsLeft)
    il.Emit(OpCodes.Brfalse, finished)
    let checkpoint = saveCheckpoint il
    emitBody ()
    branchIfFailed context tripFailed
    il.Emit(OpCodes.Ldloc, tripsLeft)
    loadInt il 1
    il.Emit OpCodes.Sub
    il.Emit(OpCodes.Stloc, tripsLeft)
    consumeFuel il
    il.Emit(OpCodes.Br, loopHead)
    il.MarkLabel tripFailed
    rollback context checkpoint
    il.MarkLabel finished

let private emitWhenTarget (context: Context) (shape: ExprShape) (emitMatch: unit -> unit) (emitOther: unit -> unit) =
    let il = context.Il
    let otherwise = il.DefineLabel()
    let finished = il.DefineLabel()
    loadHost il
    loadExpression il ExprRef.Target
    callHost il "ShapeOf"
    loadInt il (int shape)
    il.Emit(OpCodes.Bne_Un, otherwise)
    emitMatch ()
    il.Emit(OpCodes.Br, finished)
    il.MarkLabel otherwise
    emitOther ()
    il.MarkLabel finished

let private emitMessage (context: Context) (name: string) (message: string) : unit =
    loadHost context.Il
    context.Il.Emit(OpCodes.Ldstr, message)
    callHost context.Il name

/// Emits code that leaves the tactic's result in the status local and nothing on the evaluation stack.
let rec private emitTactic (context: Context) (tactic: Tactic) : unit =
    match tactic with
    | Tactic.Step step -> emitStep context step
    | Tactic.Sequence tactics ->
        let finished = context.Il.DefineLabel()
        setSucceeded context

        for item in tactics do
            emitTactic context item
            branchIfFailed context finished

        context.Il.MarkLabel finished
    | Tactic.OrElse(first, second) ->
        emitOrElse context (fun () -> emitTactic context first) (fun () -> emitTactic context second)
    | Tactic.Repeat(maxTrips, body) -> emitRepeat context maxTrips (fun () -> emitTactic context body)
    | Tactic.WhenTarget(shape, matches, otherwise) ->
        emitWhenTarget context shape (fun () -> emitTactic context matches) (fun () -> emitTactic context otherwise)
    | Tactic.Call macro ->
        loadHost context.Il
        context.Il.Emit OpCodes.Ldarg_1
        context.Il.Emit(OpCodes.Call, context.Macros[macro])
        context.Il.Emit(OpCodes.Stloc, context.Status)
    | Tactic.Trace message ->
        emitMessage context "Trace" message
        setSucceeded context
    | Tactic.FailWith message ->
        emitMessage context "FailWith" message
        context.Il.Emit(OpCodes.Stloc, context.Status)

/// Wraps a body in the call guard that `IlScan` demands of every method.
let private emitMethod (macros: Map<MacroName, MethodBuilder>) (method: MethodBuilder) (body: Tactic) : unit =
    let il = method.GetILGenerator()
    let status = il.DeclareLocal typeof<TacticStatus>
    consumeFuel il
    callMeter il "EnterCall"
    emitTactic { Il = il; Status = status; Macros = macros } body
    il.Emit(OpCodes.Ldloc, status)
    callMeter il "LeaveCall"
    il.Emit OpCodes.Ret

let private defineMethod (tacticType: TypeBuilder) (name: string) : MethodBuilder =
    tacticType.DefineMethod(
        name,
        TacticShape.MethodFlags,
        typeof<TacticStatus>,
        [| typeof<ITacticHost>; typeof<ITacticMeter> |]
    )

/// Produces the bytes of a tactic assembly. They are not trusted: they still have to pass `SandboxGate`.
let emit (program: ProgramValidation.ValidatedProgram) : byte[] =
    let { Entry = entry; Macros = macros } = ProgramValidation.contents program
    let assembly = PersistedAssemblyBuilder(AssemblyName TacticShape.AssemblyName, typeof<obj>.Assembly)
    let tacticModule = assembly.DefineDynamicModule TacticShape.AssemblyName
    let tacticType = tacticModule.DefineType(TacticShape.TypeName, TacticShape.TypeFlags, typeof<obj>)
    let entryMethod = defineMethod tacticType TacticShape.EntryName

    let macroMethods =
        macros |> List.mapi (fun index (name, _) -> name, defineMethod tacticType $"Macro{index}") |> Map.ofList

    emitMethod macroMethods entryMethod entry

    for name, body in macros do
        emitMethod macroMethods macroMethods[name] body

    tacticType.CreateType() |> ignore
    use image = new MemoryStream()
    assembly.Save image
    image.ToArray()
