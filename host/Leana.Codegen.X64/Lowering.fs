namespace Leana.Codegen.X64

open Leana.LLIR

/// Lowers one LLIR instruction to baseline x86-64.
///
/// Invariant: a scalar narrower than 64 bits always sits zero-extended in its home, as on sBPF.
module internal Lowering =

    open Moves

    /// A register the result can be computed in: its home, or rax on the way to its frame cell.
    let private workRegister (home: Home<Register>) : Register =
        match home with
        | InRegister register -> register
        | Spilled _ -> Rax

    /// Gives an operand as an immediate or a register, loading it into `scratch` if it is neither.
    let private operandIn scratch context (operand: Operand) : Asm list * RegisterOrImmediate =
        match sourceOf context operand with
        | FromConstant value when Literals.fitsSigned32 value -> [], Imm(int32 value)
        | FromHome(InRegister register) -> [], Reg register
        | (FromConstant _ | FromHome(Spilled _) | FromHomePlus _ | FromFrame _) as source ->
            read context scratch source, Reg scratch

    let private registerIn scratch context (operand: Operand) : Asm list * Register =
        match sourceOf context operand with
        | FromHome(InRegister register) -> [], register
        | (FromHome(Spilled _) | FromConstant _ | FromHomePlus _ | FromFrame _) as source ->
            read context scratch source, scratch

    // ---- Arithmetic ----

    /// `work <- left; work <- work op right`, in the result's own register where that is safe.
    let private twoAddress context home width left right (operation: Register -> RegisterOrImmediate -> Asm) =
        let prelude, right = Literals.forWidth width right |> operandIn R11 context
        let target = workRegister home
        let leftSource = sourceOf context left

        // Copying `left` into the target would destroy `right` if they share the register.
        let work =
            if right = Reg target && leftSource <> FromHome(InRegister target) then
                Rax
            else
                target

        prelude
        @ read context work leftSource
        @ [ operation work right ]
        @ write context home work

    let private shift context home width left count operation : Asm list =
        let work = workRegister home

        match Literals.maskCount width count with
        | Literal count ->
            read context work (sourceOf context left)
            @ [ ShiftConstant(operation, width, work, byte count) ]
        | Value _ ->
            read context Rcx (sourceOf context count)
            @ read context work (sourceOf context left)
            @ [ ShiftVariable(operation, width, work) ]
        @ write context home work

    let private divide context home width left right (answer: Register) : Asm list =
        let prelude, divisor = registerIn R11 context right

        prelude
        @ read context Rax (sourceOf context left)
        @ [ Arithmetic(IntXor, Alu32, Rdx, Reg Rdx); UnaryArithmetic(IntDivide, width, divisor) ]
        @ write context home answer

    let private lowerBinary context (result', width, operator, left, right) : Asm list =
        let home = homeOf context result'

        let arithmetic operation =
            twoAddress context home width left right (fun work right -> Arithmetic(operation, width, work, right))

        match operator with
        | Add -> arithmetic IntAdd
        | Sub -> arithmetic IntSub
        | And -> arithmetic IntAnd
        | Or -> arithmetic IntOr
        | Xor -> arithmetic IntXor
        | Mul -> twoAddress context home width left right (fun work right -> Multiply(width, work, right))
        | Shl -> shift context home width left right ShiftLeft
        | LShr -> shift context home width left right ShiftRight
        | AShr -> shift context home width left right ShiftRightSigned
        | UDivNz -> divide context home width left right Rax
        | URemNz -> divide context home width left right Rdx

    /// Copies the source into the result's work register and applies `operation` there.
    let private lowerInPlace context result' source (operation: Register -> Asm list) : Asm list =
        let home = homeOf context result'
        let work = workRegister home
        read context work (sourceOf context source) @ operation work @ write context home work

    let private lowerUnary context (result', width, operator, source) : Asm list =
        let operation =
            match operator with
            | Neg -> IntNegate
            | Not -> IntNot

        lowerInPlace context result' source (fun work -> [ UnaryArithmetic(operation, width, work) ])

    /// Clears the bits above `width`.
    let zeroExtend (width: ScalarWidth) (register: Register) : Asm list =
        match width with
        | Bits8
        | Bits16 -> [ Arithmetic(IntAnd, Alu32, register, Imm(int32 (Widths.maxValue width))) ]
        | Bits32 -> [ MoveRegister(Alu32, register, register) ]
        | Bits64 -> []

    // ---- Memory ----

    /// The base register and constant distance of a region's first byte.
    let private regionBase (context: FunctionContext) region : Asm list * Register * int64 =
        match context.Placement.Facts.Addresses[region] with
        | OnStack window -> [], Rbp, int64 window.Start - int64 context.Placement.SlotDepths[window.Slot]
        | Based(root, delta) ->
            let prelude, register = registerIn R10 context (Value root)
            prelude, register, int64 delta

    /// Turns a base and distance into an address operand, moving the sum into r10 if the distance
    /// does not fit the displacement.
    let private displaced (address: Register) (distance: int64) : Asm list * Register * int32 =
        if distance <= int64 System.Int32.MaxValue then
            [], address, int32 distance
        else
            let sum = [ MoveConstant(R11, uint64 distance); Arithmetic(IntAdd, Alu64, R10, Reg R11) ]
            moveRegister R10 address @ sum, R10, 0

    /// Forms an address as register and displacement. Uses r10 and r11 only.
    let private addressOf context region (offset: Operand) : Asm list * Register * int32 =
        let prelude, address, distance = regionBase context region

        match offset with
        | Literal literal ->
            let sum, address, displacement = displaced address (distance + int64 literal)
            prelude @ sum, address, displacement
        | Value _ ->
            let offsetPrelude, offsetRegister = registerIn R11 context offset
            let add = Arithmetic(IntAdd, Alu64, R10, Reg offsetRegister)
            let sum, address', displacement = displaced R10 distance
            prelude @ moveRegister R10 address @ offsetPrelude @ [ add ] @ sum, address', displacement

    let private lowerLoad context (load: LoadOperation) : Asm list =
        let prelude, address, displacement = addressOf context load.Region load.Offset
        let home = homeOf context load.Result
        let work = workRegister home
        prelude @ [ Load(load.Width, work, address, displacement) ] @ write context home work

    let private lowerStore context (store: StoreOperation) : Asm list =
        let prelude, address, displacement = addressOf context store.Region store.Offset
        let sourcePrelude, source = registerIn Rax context store.Source
        prelude @ sourcePrelude @ [ Store(store.Width, address, displacement, source) ]

    let private lowerRodata (context: FunctionContext) (view: RodataOperation) : Asm list =
        let home = homeOf context view.Region
        let work = workRegister home
        LoadRodataAddress(work, view.Symbol, view.Start) :: write context home work

    // ---- Bulk memory, as inline byte loops ----

    let private advance register : Asm = Arithmetic(IntAdd, Alu64, register, Imm 1)

    /// Repeats `body` `length` times, counting down in rcx. `key` makes the labels unique.
    let private byteLoop key (length: uint32) (body: Asm list) : Asm list =
        if length = 0u then
            []
        else
            [ MoveConstant(Rcx, uint64 length); Mark(BulkLoop key) ]
            @ body
            @ [ Arithmetic(IntSub, Alu64, Rcx, Imm 1)
                Arithmetic(IntTest, Alu64, Rcx, Reg Rcx)
                JumpIf(NotEqual, BulkLoop key) ]

    let private lowerCopy context (copy: CopyOperation) : Asm list =
        passIn context [ R10; R11 ] [ Value copy.Destination; Value copy.Source ]
        @ byteLoop
            copy.Cu.Returned
            copy.Length
            [ Load(Bits8, Rax, R11, 0); Store(Bits8, R10, 0, Rax); advance R10; advance R11 ]

    let private lowerFill context (fill: FillOperation) : Asm list =
        passIn context [ R10; Rax ] [ Value fill.Destination; fill.Fill ]
        @ byteLoop fill.Cu.Returned fill.Length [ Store(Bits8, R10, 0, Rax); advance R10 ]

    /// The result is the first non-zero difference of two bytes, as `sol_memcmp_` defines it.
    let private lowerCompare context (compare: CompareOperation) : Asm list =
        let key = compare.Cu.Returned

        let body =
            [ Load(Bits8, Rax, R10, 0)
              Load(Bits8, Rdx, R11, 0)
              Arithmetic(IntSub, Alu32, Rax, Reg Rdx)
              Arithmetic(IntTest, Alu32, Rax, Reg Rax)
              JumpIf(NotEqual, BulkEnd key)
              advance R10
              advance R11 ]

        passIn context [ R10; R11 ] [ Value compare.Left; Value compare.Right ]
        @ [ MoveConstant(Rax, 0UL) ]
        @ byteLoop key compare.Length body
        @ [ Mark(BulkEnd key) ]
        @ write context (homeOf context compare.Result) Rax

    // ---- Calls ----

    let private lowerCall context (call: CallOperation) : Asm list =
        let results =
            List.zip call.Results (List.take call.Results.Length [ Rax; Rdx ])
            |> List.collect (fun (value, register) -> write context (homeOf context value) register)

        passIn context Isa.arguments call.Arguments
        @ [ CallFunction call.Callee ]
        @ results

    /// C leaves the upper bits of a narrow result undefined, so they are cleared.
    let private lowerExternCall (context: FunctionContext) (call: ExternCallOperation) : Asm list =
        let narrow =
            match context.Placement.Facts.Types[call.Result] with
            | Scalar width -> zeroExtend width Rax
            | Region _
            | StackToken _
            | CuToken -> []

        passIn context Isa.arguments call.Arguments
        @ [ CallExtern call.Symbol ]
        @ narrow
        @ write context (homeOf context call.Result) Rax

    /// Caller-saved registers do not survive these. Bulk operations are inline and use only
    /// registers that never hold a value.
    let clobbersVolatile (instruction: Instruction) : bool =
        match instruction with
        | CallDirect _
        | SyscallStatic _
        | ExternCCall _ -> true
        | MemCopyDisjoint _
        | MemSet _
        | MemCompare _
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

    let lowerInstruction
        (context: FunctionContext)
        (instruction: Instruction)
        : Result<Asm list, X64Error> =
        match instruction with
        | Binary(result', width, operator, left, right) ->
            Ok(lowerBinary context (result', width, operator, left, right))
        | Unary(result', width, operator, source) -> Ok(lowerUnary context (result', width, operator, source))
        | ByteSwap(result', width, source) ->
            Ok(lowerInPlace context result' source (fun work -> [ SwapBytes(width, work) ]))
        | ZeroExtend(result', source) -> Ok(lowerInPlace context result' (Value source) (fun _ -> []))
        | Truncate(result', target, source) -> Ok(lowerInPlace context result' (Value source) (zeroExtend target))
        | RegionLoad load -> Ok(lowerLoad context load)
        | RegionStore store -> Ok(lowerStore context store)
        | RegionFromRodata view -> Ok(lowerRodata context view)
        | RegionSplit _
        | RegionJoin _
        | RegionDowngrade _
        | RodataRelease _
        | StackAlloc _
        | StackAsRegion _
        | StackFree _ -> Ok []
        | MemCopyDisjoint copy -> Ok(lowerCopy context copy)
        | MemSet fill -> Ok(lowerFill context fill)
        | MemCompare compare -> Ok(lowerCompare context compare)
        | CallDirect call -> Ok(lowerCall context call)
        | SyscallStatic call -> Error(SyscallWithoutHostShim(context.Function.Id, call.Syscall))
        | ExternCCall call -> Ok(lowerExternCall context call)

    let private branchOn (comparison: Comparison) : ArithmeticOperation * BranchCondition =
        match comparison with
        | Eq -> IntCompare, Equal
        | Ne -> IntCompare, NotEqual
        | ULt -> IntCompare, Below
        | ULe -> IntCompare, BelowOrEqual
        | UGt -> IntCompare, Above
        | UGe -> IntCompare, AboveOrEqual
        | SLt -> IntCompare, Less
        | SLe -> IntCompare, LessOrEqual
        | SGt -> IntCompare, Greater
        | SGe -> IntCompare, GreaterOrEqual
        | BitTest -> IntTest, NotEqual

    /// Jumps to `label` when the condition holds.
    let lowerCondition (context: FunctionContext) (condition: Condition) (label: Label) : Asm list =
        let leftPrelude, left = registerIn Rax context condition.Left
        let rightPrelude, right = Literals.forWidth condition.Width condition.Right |> operandIn R11 context
        let operation, branch = branchOn condition.Comparison
        leftPrelude @ rightPrelude @ [ Arithmetic(operation, condition.Width, left, right); JumpIf(branch, label) ]
