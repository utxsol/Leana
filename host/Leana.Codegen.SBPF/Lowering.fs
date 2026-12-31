namespace Leana.Codegen.SBPF

open Leana.LLIR

/// Lowers one LLIR instruction to sBPF v3.
///
/// Invariant: a scalar narrower than 64 bits always sits zero-extended in its home, so `zext` is a
/// plain copy and 64-bit comparisons of widened values are exact.
module internal Lowering =

    open Moves

    /// A register the result can be computed in: its home, or r0 on the way to its frame cell.
    let private workRegister (home: Home<Register>) : Register =
        match home with
        | InRegister register -> register
        | Spilled _ -> R0

    /// Gives an operand as an immediate or a register, loading it into `scratch` if it is neither.
    let private operandIn scratch context (operand: Operand) : Asm list * AsmOperand =
        match sourceOf context operand with
        | FromConstant value when Isa.fitsImmediate value -> [], Imm(int32 value)
        | FromHome(InRegister register) -> [], Reg register
        | (FromConstant _ | FromHome(Spilled _) | FromHomePlus _ | FromFrame _) as source ->
            read scratch source, Reg scratch

    let private registerIn scratch context (operand: Operand) : Asm list * Register =
        match sourceOf context operand with
        | FromHome(InRegister register) -> [], register
        | (FromHome(Spilled _) | FromConstant _ | FromHomePlus _ | FromFrame _) as source -> read scratch source, scratch

    /// 32-bit instructions read only the low half, so the literal is given as its sign-extended
    /// twin, which always fits the immediate field.
    let private literalFor (width: AluWidth) (operand: Operand) : Operand =
        match width, operand with
        | Alu32, Literal value -> Literal(uint64 (int64 (int32 (uint32 value))))
        | (Alu32 | Alu64), _ -> operand

    let private aluOperation (operator: BinaryOp) : AluOperation =
        match operator with
        | Add -> AluAdd
        | Sub -> AluSub
        | Mul -> AluMul
        | And -> AluAnd
        | Or -> AluOr
        | Xor -> AluXor
        | Shl -> AluLsh
        | LShr -> AluRsh
        | AShr -> AluArsh
        | UDivNz -> AluDiv
        | URemNz -> AluMod

    /// Agave sign-extends the 64-bit result of `add32`, `sub32` and `mul32` in v3, although
    /// docs/LSBPF.md says every ALU32 result is zero-extended. `mov32 r, r` clears the upper half.
    let private clearUpperHalf width operator register : Asm list =
        match width, operator with
        | Alu32, (Add | Sub | Mul) -> [ Alu(Alu32, AluMov, register, Reg register) ]
        | Alu32, (And | Or | Xor | Shl | LShr | AShr | UDivNz | URemNz)
        | Alu64, _ -> []

    /// Agave refuses an immediate shift at or above the width, so the mask is applied here.
    let private maskShift width operator (right: Operand) : Operand =
        match operator, right with
        | (Shl | LShr | AShr), Literal count -> Literal(count % uint64 (Widths.bits (Widths.ofAlu width)))
        | (Shl | LShr | AShr | Add | Sub | Mul | And | Or | Xor | UDivNz | URemNz), _ -> right

    let private lowerBinary context (result', width, operator, left, right) : Asm list =
        let home = homeOf context result'
        let prelude, right = maskShift width operator right |> literalFor width |> operandIn R5 context
        let target = workRegister home
        let leftSource = sourceOf context left

        // Copying `left` into the target would destroy `right` if they share the register.
        let work =
            if right = Reg target && leftSource <> FromHome(InRegister target) then
                R0
            else
                target

        prelude
        @ read work leftSource
        @ [ Alu(width, aluOperation operator, work, right) ]
        @ clearUpperHalf width operator work
        @ write home work

    /// Copies the source into the result's work register and applies `operation` there.
    let private lowerInPlace context result' source (operation: Register -> Asm list) : Asm list =
        let home = homeOf context result'
        let work = workRegister home
        read work (sourceOf context source) @ operation work @ write home work

    let private lowerUnary context (result', width, operator, source) : Asm list =
        lowerInPlace context result' source (fun work ->
            match operator with
            | Neg -> [ Negate(width, work) ]
            | Not -> [ Alu(width, AluXor, work, Imm -1) ])

    let private lowerTruncate context (result', target, source) : Asm list =
        lowerInPlace context result' (Value source) (fun work ->
            match target with
            | Bits8
            | Bits16 -> [ Alu(Alu64, AluAnd, work, Imm(int32 (Widths.maxValue target))) ]
            | Bits32 -> [ Alu(Alu32, AluMov, work, Reg work) ]
            | Bits64 -> [])

    // ---- Memory ----

    /// The base register and constant distance of a region's first byte.
    let private regionBase (context: FunctionContext) region : Asm list * Register * int64 =
        match context.Facts.Addresses[region] with
        | OnStack window -> [], R10, int64 window.Start - int64 context.SlotDepths[window.Slot]
        | Based(root, delta) ->
            let prelude, register = registerIn R5 context (Value root)
            prelude, register, int64 delta

    let private fitsOffset (distance: int64) : bool =
        distance >= int64 System.Int16.MinValue && distance <= int64 System.Int16.MaxValue

    let private addDistance register (distance: int64) : Asm list =
        if distance < 0L then
            [ Alu(Alu64, AluAdd, register, Imm(int32 distance)) ]
        else
            addBytes register (uint32 distance)

    /// Forms an address as register and 16-bit offset. Uses r5 for the address when it needs a
    /// register of its own, and r0 only in passing.
    let private addressOf context region (offset: Operand) : Asm list * Register * int16 =
        let prelude, baseRegister, distance = regionBase context region

        match offset with
        | Literal literal when fitsOffset (distance + int64 literal) ->
            prelude, baseRegister, int16 (distance + int64 literal)
        | Literal literal ->
            // `prelude` is empty unless the base is already in r5.
            let copy = if baseRegister = R5 then [] else [ Alu(Alu64, AluMov, R5, Reg baseRegister) ]
            prelude @ copy @ addDistance R5 distance @ addDistance R5 (int64 literal), R5, 0s
        | Value _ ->
            let copy = if baseRegister = R5 then [] else [ Alu(Alu64, AluMov, R5, Reg baseRegister) ]
            let offsetPrelude, offsetRegister = registerIn R0 context offset
            let sum = copy @ offsetPrelude @ [ Alu(Alu64, AluAdd, R5, Reg offsetRegister) ]

            if fitsOffset distance then
                prelude @ sum, R5, int16 distance
            else
                prelude @ sum @ addDistance R5 distance, R5, 0s

    let private lowerLoad context (load: LoadOperation) : Asm list =
        let prelude, address, offset = addressOf context load.Region load.Offset
        let home = homeOf context load.Result
        let work = workRegister home
        prelude @ [ LoadMemory(load.Width, work, address, offset) ] @ write home work

    let private lowerStore context (store: StoreOperation) : Asm list =
        let prelude, address, offset = addressOf context store.Region store.Offset
        let sourcePrelude, source = registerIn R0 context store.Source
        prelude @ sourcePrelude @ [ StoreMemory(store.Width, address, offset, source) ]

    let private lowerRodata (context: FunctionContext) (view: RodataOperation) : Asm list =
        let home = homeOf context view.Region
        let work = workRegister home
        LoadConstant(work, uint64 (context.Rodata[view.Symbol] + view.Start)) :: write home work

    // ---- Calls ----

    let private callSyscall sources syscall length : Asm list =
        passArguments sources @ [ CallSyscall(syscall, length) ]

    let private lowerCompare (context: FunctionContext) (compare: CompareOperation) : Asm list =
        let cell = cellOffset context.CompareCell
        let regions = [ compare.Left; compare.Right ] |> List.map (Value >> sourceOf context)
        let sources = regions @ [ FromConstant(uint64 compare.Length); FromFrame(-(int cell)) ]
        let home = homeOf context compare.Result
        let work = workRegister home

        callSyscall sources SolMemcmp compare.Length
        @ [ LoadMemory(Bits32, work, R10, cell) ]
        @ write home work

    let private lowerCall context (call: CallOperation) : Asm list =
        let results =
            call.Results
            |> List.collect (fun value -> write (homeOf context value) R0)

        passArguments (call.Arguments |> List.map (sourceOf context))
        @ [ CallFunction call.Callee ]
        @ results

    let private lowerSyscall (context: FunctionContext) (call: SyscallOperation) : Asm list =
        let parameters = Syscalls.contract call.Syscall |> ValueOption.defaultValue []

        let sources =
            List.zip parameters call.Arguments
            |> List.collect (fun (parameter, argument) ->
                match parameter with
                | Syscalls.ScalarArgument
                | Syscalls.FixedRegion _ -> [ sourceOf context argument ]
                | Syscalls.SizedRegion _ ->
                    let length = CuCharge.sizedLength context.Facts.Types call
                    [ sourceOf context argument; FromConstant(uint64 length) ])

        callSyscall sources call.Syscall (CuCharge.sizedLength context.Facts.Types call)
        @ write (homeOf context call.Result) R0

    /// The registers r1 to r5 do not survive these, so nothing may live in one across them.
    let clobbersVolatile (instruction: Instruction) : bool =
        match instruction with
        | CallDirect _
        | SyscallStatic _
        | ExternCCall _
        | MemCopyDisjoint _
        | MemSet _
        | MemCompare _ -> true
        | Binary _
        | Unary _
        | ByteSwap _
        | ZeroExtend _
        | Truncate _
        | RegionLoad _
        | RegionStore _
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RegionFromRodata _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _ -> false

    let lowerInstruction (context: FunctionContext) (instruction: Instruction) : Asm list =
        match instruction with
        | Binary(result', width, operator, left, right) ->
            lowerBinary context (result', width, operator, left, right)
        | Unary(result', width, operator, source) -> lowerUnary context (result', width, operator, source)
        | ByteSwap(result', width, source) ->
            lowerInPlace context result' source (fun work -> [ ToBigEndian(width, work) ])
        | ZeroExtend(result', source) -> lowerInPlace context result' (Value source) (fun _ -> [])
        | Truncate(result', target, source) -> lowerTruncate context (result', target, source)
        | RegionLoad load -> lowerLoad context load
        | RegionStore store -> lowerStore context store
        | RegionFromRodata view -> lowerRodata context view
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _ -> []
        | MemCopyDisjoint copy ->
            let regions = [ copy.Destination; copy.Source ] |> List.map (Value >> sourceOf context)
            callSyscall (regions @ [ FromConstant(uint64 copy.Length) ]) SolMemcpy copy.Length
        | MemSet fill ->
            let sources = [ Value fill.Destination; fill.Fill; Literal(uint64 fill.Length) ]
            callSyscall (List.map (sourceOf context) sources) SolMemset fill.Length
        | MemCompare compare -> lowerCompare context compare
        | CallDirect call -> lowerCall context call
        | SyscallStatic call -> lowerSyscall context call
        // The validator allows these in NativeX64Ext modules only, which the compiler refuses first.
        | ExternCCall _ -> []

    /// Jumps to `label` when the condition holds.
    let lowerCondition (context: FunctionContext) (condition: Condition) (label: Label) : Asm list =
        let leftPrelude, left = registerIn R0 context condition.Left
        let rightPrelude, right = literalFor condition.Width condition.Right |> operandIn R5 context
        leftPrelude @ rightPrelude @ [ JumpIf(condition.Width, condition.Comparison, left, right, label) ]
