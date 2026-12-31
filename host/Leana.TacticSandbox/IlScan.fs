/// Decodes method bodies and checks opcodes, fuel and call guards.
module internal Leana.TacticSandbox.IlScan

open System.Reflection.Metadata

/// What a `call` or `callvirt` may target.
[<RequireQualifiedAccess>]
type CallTarget =
    | Contract of Allowlist.ContractMember
    | OwnMethod
    | Unlisted

[<Struct; RequireQualifiedAccess>]
type private Operand =
    | Nothing
    | Local of index: int
    | Constant of value: int
    | Branch of offset: int
    | Text
    | Method of callee: CallTarget

[<Struct>]
type private Instruction =
    { Offset: int
      OpCode: ILOpCode
      Operand: Operand }

/// Two-byte opcodes start with this byte (ECMA-335 III.1.9).
[<Literal>]
let private TwoBytePrefix = 0xFEuy

/// `ldarg.1; ldc.i4 n; callvirt ConsumeFuel; ldarg.1; callvirt EnterCall`.
[<Literal>]
let private PrologueLength = 5

/// `ldarg.1; ldc.i4 n; callvirt ConsumeFuel`.
[<Literal>]
let private FuelLength = 3

let private readOpCode (il: byref<BlobReader>) : ILOpCode =
    let first = il.ReadByte()

    let value =
        if first = TwoBytePrefix then
            (uint16 first <<< 8) ||| uint16 (il.ReadByte())
        else
            uint16 first

    LanguagePrimitives.EnumOfValue value

/// The allowlisted opcodes that take no operand and push no constant.
let private plainOpCodes =
    Set.ofList
        [ ILOpCode.Ldarg_0
          ILOpCode.Ldarg_1
          ILOpCode.Ldloc_0
          ILOpCode.Ldloc_1
          ILOpCode.Ldloc_2
          ILOpCode.Ldloc_3
          ILOpCode.Stloc_0
          ILOpCode.Stloc_1
          ILOpCode.Stloc_2
          ILOpCode.Stloc_3
          ILOpCode.Sub
          ILOpCode.Ret ]

/// The rest of the opcode allowlist. Any opcode that is not listed ends the scan of its method.
let private readOperand resolve (opcode: ILOpCode) (il: byref<BlobReader>) : Operand voption =
    match opcode with
    | _ when plainOpCodes.Contains opcode -> ValueSome Operand.Nothing
    | ILOpCode.Ldloc_s
    | ILOpCode.Stloc_s -> ValueSome(Operand.Local(int (il.ReadByte())))
    | ILOpCode.Ldloc
    | ILOpCode.Stloc -> ValueSome(Operand.Local(int (il.ReadUInt16())))
    | ILOpCode.Ldc_i4 -> ValueSome(Operand.Constant(il.ReadInt32()))
    | ILOpCode.Ldc_i4_s -> ValueSome(Operand.Constant(int (il.ReadSByte())))
    | _ when opcode >= ILOpCode.Ldc_i4_m1 && opcode <= ILOpCode.Ldc_i4_8 ->
        ValueSome(Operand.Constant(int opcode - int ILOpCode.Ldc_i4_0))
    | ILOpCode.Br
    | ILOpCode.Brfalse
    | ILOpCode.Bne_un ->
        let distance = il.ReadInt32()
        ValueSome(Operand.Branch(il.Offset + distance))
    | ILOpCode.Ldstr ->
        il.ReadInt32() |> ignore
        ValueSome Operand.Text
    | ILOpCode.Call
    | ILOpCode.Callvirt -> ValueSome(Operand.Method(resolve (il.ReadInt32())))
    | _ -> ValueNone

let private decode (methodName: string) resolve (body: BlobReader) : Result<Instruction[], GateViolation> =
    let mutable il = body
    let code = ResizeArray<Instruction>()
    let mutable violation = ValueNone

    while violation.IsNone && il.RemainingBytes > 0 do
        let offset = il.Offset
        let opcode = readOpCode &il

        match readOperand resolve opcode &il with
        | ValueSome operand -> code.Add { Offset = offset; OpCode = opcode; Operand = operand }
        | ValueNone -> violation <- ValueSome(GateViolation.ForbiddenOpcode(methodName, opcode))

    match violation with
    | ValueSome found -> Error found
    | ValueNone -> Ok(code.ToArray())

/// Interface methods must be reached with `callvirt`, static ones with `call`.
let private isLegalCall (instruction: Instruction) : bool =
    match instruction.Operand with
    | Operand.Method(CallTarget.Contract target) ->
        target.Signature.IsInstance = (instruction.OpCode = ILOpCode.Callvirt)
    | Operand.Method CallTarget.OwnMethod -> instruction.OpCode = ILOpCode.Call
    | Operand.Method CallTarget.Unlisted -> false
    | Operand.Nothing
    | Operand.Local _
    | Operand.Constant _
    | Operand.Branch _
    | Operand.Text -> true

let private callsMeter (name: string) (instruction: Instruction) : bool =
    match instruction.Operand with
    | Operand.Method(CallTarget.Contract target) ->
        target.DeclaringType = Allowlist.meterTypeName && target.Name = name
    | Operand.Method(CallTarget.OwnMethod | CallTarget.Unlisted)
    | Operand.Nothing
    | Operand.Local _
    | Operand.Constant _
    | Operand.Branch _
    | Operand.Text -> false

/// Is there a `ConsumeFuel` sequence with a positive amount starting at this index?
let private burnsFuelAt (code: Instruction[]) (index: int) : bool =
    index >= 0
    && index + FuelLength <= code.Length
    && code[index].OpCode = ILOpCode.Ldarg_1
    && (match code[index + 1].Operand with
        | Operand.Constant amount -> amount > 0
        | Operand.Nothing
        | Operand.Local _
        | Operand.Branch _
        | Operand.Text
        | Operand.Method _ -> false)
    && callsMeter "ConsumeFuel" code[index + 2]

let private branchTargets (code: Instruction[]) : Set<int> =
    code
    |> Seq.choose (fun instruction ->
        match instruction.Operand with
        | Operand.Branch target -> Some target
        | Operand.Nothing
        | Operand.Local _
        | Operand.Constant _
        | Operand.Text
        | Operand.Method _ -> None)
    |> Set.ofSeq

let private checkOperands (methodName: string) (code: Instruction[]) (targets: Set<int>) : GateViolation list =
    let starts = code |> Seq.map _.Offset |> Set.ofSeq

    [ for instruction in code do
          if not (isLegalCall instruction) then
              GateViolation.ForbiddenOperand(methodName, instruction.Offset)
      for target in targets do
          if not (starts.Contains target) then
              GateViolation.ForbiddenOperand(methodName, target) ]

/// A backward branch must be a `br` straight after a fuel charge that no other branch can skip into.
let private checkBackEdges (methodName: string) (code: Instruction[]) (targets: Set<int>) : GateViolation list =
    let isFueled (index: int) : bool =
        code[index].OpCode = ILOpCode.Br
        && burnsFuelAt code (index - FuelLength)
        && Seq.forall (fun i -> not (targets.Contains code[i].Offset)) [ index - FuelLength + 1 .. index ]

    [ for index in 0 .. code.Length - 1 do
          match code[index].Operand with
          | Operand.Branch target when target <= code[index].Offset && not (isFueled index) ->
              GateViolation.UnfueledBackEdge(methodName, code[index].Offset)
          | Operand.Branch _
          | Operand.Nothing
          | Operand.Local _
          | Operand.Constant _
          | Operand.Text
          | Operand.Method _ -> () ]

let private hasPrologue (code: Instruction[]) (targets: Set<int>) : bool =
    code.Length > PrologueLength
    && burnsFuelAt code 0
    && code[FuelLength].OpCode = ILOpCode.Ldarg_1
    && callsMeter "EnterCall" code[PrologueLength - 1]
    && targets |> Set.forall (fun target -> target >= code[PrologueLength].Offset)

/// `LeaveCall` and `ret` must come as one unit, or a method could undercount its own depth.
let private isEpilogue (code: Instruction[]) (targets: Set<int>) (leaveIndex: int) : bool =
    leaveIndex >= 1
    && leaveIndex + 1 < code.Length
    && code[leaveIndex - 1].OpCode = ILOpCode.Ldarg_1
    && callsMeter "LeaveCall" code[leaveIndex]
    && code[leaveIndex + 1].OpCode = ILOpCode.Ret
    && not (targets.Contains code[leaveIndex].Offset)
    && not (targets.Contains code[leaveIndex + 1].Offset)

let private checkCallGuard (methodName: string) (code: Instruction[]) (targets: Set<int>) : GateViolation list =
    [ if not (hasPrologue code targets) then
          GateViolation.UnguardedCall(methodName, "no fuel and depth check on entry")
      for index in 0 .. code.Length - 1 do
          if callsMeter "EnterCall" code[index] && index <> PrologueLength - 1 then
              GateViolation.UnguardedCall(methodName, "stray EnterCall")

          if callsMeter "LeaveCall" code[index] && not (isEpilogue code targets index) then
              GateViolation.UnguardedCall(methodName, "stray LeaveCall")

          if code[index].OpCode = ILOpCode.Ret && not (isEpilogue code targets (index - 1)) then
              GateViolation.UnguardedCall(methodName, "return without LeaveCall") ]

/// Checks one method body. `resolve` maps a metadata token to what it calls.
let check (methodName: string) (resolve: int -> CallTarget) (body: BlobReader) : GateViolation list =
    match decode methodName resolve body with
    | Error violation -> [ violation ]
    | Ok code ->
        let targets = branchTargets code

        checkOperands methodName code targets
        @ checkBackEdges methodName code targets
        @ checkCallGuard methodName code targets
