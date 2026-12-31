namespace Leana.LLIR

/// Something a move can read.
type MoveSource<'Reg> =
    | FromHome of Home<'Reg>
    /// A region's base address plus a constant distance.
    | FromHomePlus of Home<'Reg> * bytes: uint32
    | FromConstant of uint64
    /// The address this many bytes below the top of the frame.
    | FromFrame of depth: int

type Move<'Reg> = Home<'Reg> * MoveSource<'Reg>

/// Where one function's values live, in terms of a backend's registers.
type Placement<'Reg when 'Reg: comparison> =
    { Facts: FunctionFacts
      Homes: Map<ValueId, Home<'Reg>>
      /// Distance of each slot's first byte below the top of the frame.
      SlotDepths: Map<SlotId, uint32> }

/// The register-independent half of lowering: finding values, and working out which moves a block
/// edge or a function entry needs.
module Placement =

    let homeOf (placement: Placement<'Reg>) (value: ValueId) : Home<'Reg> = placement.Homes[value]

    let private regionSource (placement: Placement<'Reg>) (address: Address) : MoveSource<'Reg> =
        match address with
        | Based(root, 0u) -> FromHome(homeOf placement root)
        | Based(root, delta) -> FromHomePlus(homeOf placement root, delta)
        | OnStack window -> FromFrame(int placement.SlotDepths[window.Slot] - int window.Start)

    /// The run-time value of an operand that has one: a scalar, a literal or a region.
    let sourceOf (placement: Placement<'Reg>) (operand: Operand) : MoveSource<'Reg> =
        match operand with
        | Literal value -> FromConstant value
        | Value value ->
            match placement.Facts.Addresses.TryFind value with
            | Some address -> regionSource placement address
            | None -> FromHome(homeOf placement value)

    let private hasRuntimeValue (placement: Placement<'Reg>) (parameter: Parameter) : bool =
        Allocation.carrier placement.Facts parameter.Id = ValueSome parameter.Id

    /// Moves an edge's arguments into the homes of the target's parameters.
    let edgeMoves (placement: Placement<'Reg>) (edge: Edge) : Move<'Reg> list =
        List.zip placement.Facts.Flow.Blocks[edge.Target].Parameters edge.Arguments
        |> List.filter (fst >> hasRuntimeValue placement)
        |> List.map (fun (parameter, argument) -> homeOf placement parameter.Id, sourceOf placement argument)

    /// Moves a function's parameters from the registers they arrive in to their homes. The last
    /// parameter of the entry block is the CuToken, which arrives nowhere.
    let parameterMoves (placement: Placement<'Reg>) (incoming: 'Reg list) (entry: Block) : Move<'Reg> list =
        let received = entry.Parameters |> List.take (entry.Parameters.Length - 1)

        List.zip received (List.take received.Length incoming)
        |> List.filter (fst >> hasRuntimeValue placement)
        |> List.map (fun (parameter, register) -> homeOf placement parameter.Id, FromHome(InRegister register))

    /// Performs all moves as if at once: first the plain copies, in an order that loses nothing, then
    /// `finish` for every move that also adds or loads something. The second half can wait because it
    /// reads only its own destination, which may until then be some copy's source.
    let inOrder
        (temporary: 'Reg)
        (copy: Home<'Reg> -> Home<'Reg> -> 'Code list)
        (finish: Move<'Reg> -> 'Code list)
        (moves: Move<'Reg> list)
        : 'Code list =
        let copies =
            moves
            |> List.choose (fun (destination, source) ->
                match source with
                | FromHome home
                | FromHomePlus(home, _) -> Some(destination, home)
                | FromConstant _
                | FromFrame _ -> None)

        let copied = ParallelMove.sequence (InRegister temporary) copies
        List.collect (fun (destination, source) -> copy destination source) copied @ List.collect finish moves

/// Rewrites of literal operands that hold for every target.
module Literals =

    /// 32-bit instructions read only the low half, so a 32-bit literal is given as its sign-extended
    /// twin, which always fits a signed 32-bit immediate field.
    let forWidth (width: AluWidth) (operand: Operand) : Operand =
        match width, operand with
        | Alu32, Literal value -> Literal(uint64 (int64 (int32 (uint32 value))))
        | (Alu32 | Alu64), _ -> operand

    /// Reduces a literal shift count modulo the width. Agave refuses an immediate at or above it.
    let maskCount (width: AluWidth) (count: Operand) : Operand =
        match count with
        | Literal count -> Literal(count % uint64 (Widths.bits (Widths.ofAlu width)))
        | Value _ -> count

    /// Whether a 64-bit value equals the sign extension of its low 32 bits.
    let fitsSigned32 (value: uint64) : bool = uint64 (int64 (int32 (uint32 value))) = value
