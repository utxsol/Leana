namespace Leana.Codegen.X64

open Leana.LLIR

/// `.eh_frame`: DWARF call frame information, so debuggers, perf and .NET can walk past our frames.
module internal UnwindTable =

    [<Literal>]
    let private Alignment = 8

    [<Literal>]
    let private WordBytes = 8

    [<Literal>]
    let private ReturnAddressColumn = 16uy

    /// Addresses in the table are signed 32-bit distances from the field itself.
    [<Literal>]
    let private PcRelativeSigned32 = 0x1Buy

    // DWARF call frame instructions.
    [<Literal>]
    let private AdvanceLocation = 0x04uy

    [<Literal>]
    let private DefineCfa = 0x0Cuy

    [<Literal>]
    let private DefineCfaRegister = 0x0Duy

    [<Literal>]
    let private DefineCfaOffset = 0x0Euy

    [<Literal>]
    let private RegisterAtOffset = 0x80uy

    [<Literal>]
    let private RestoreRegister = 0xC0uy

    [<Literal>]
    let private NoOperation = 0x00uy

    /// The section and the places in it that need a function's address: (offset, function offset).
    type UnwindSection =
        { Bytes: byte array
          FunctionPointers: (int * int) list }

    /// Prefixes the length and pads the entry to a multiple of 8 bytes.
    let private entry (body: byte array) : byte array =
        let unpadded = sizeof<uint32> + body.Length
        let padding = (Alignment - unpadded % Alignment) % Alignment
        let length = LittleEndian.bytes32 (uint32 (body.Length + padding))
        Array.concat [ length; body; Array.create padding NoOperation ]

    /// At a function's first instruction the caller's stack pointer is rsp + 8, and the return
    /// address is just below it.
    let private commonEntry: byte array =
        let version, codeAlignment, dataAlignment = 1uy, 1uy, 0x78uy // SLEB128 -8
        let augmentation = [| byte 'z'; byte 'R'; 0uy |]
        let rsp = Isa.dwarfNumber Rsp

        Array.concat
            [ LittleEndian.bytes32 0u // marks a common entry
              [| version |]
              augmentation
              [| codeAlignment; dataAlignment; ReturnAddressColumn; 1uy; PcRelativeSigned32 |]
              [| DefineCfa; rsp; byte WordBytes; RegisterAtOffset ||| ReturnAddressColumn; 1uy |] ]
        |> entry

    let private advance (from: int) (until: int) : byte array =
        Array.append [| AdvanceLocation |] (LittleEndian.bytes32 (uint32 (until - from)))

    /// `slot` counts words down from the caller's stack pointer; the return address is slot 1.
    let private savedAt register (slot: int) : byte array =
        [| RegisterAtOffset ||| Isa.dwarfNumber register; byte slot |]

    let private released (placed: PlacedFunction) (saved: Register list) : byte array =
        match placed.Marks.TryFind FrameReleased with
        | None -> [||]
        | Some released ->
            Array.concat
                [ advance placed.Marks[RegistersSaved] released
                  [| DefineCfa; Isa.dwarfNumber Rsp; byte WordBytes |]
                  Rbp :: saved
                  |> List.map (fun register -> RestoreRegister ||| Isa.dwarfNumber register)
                  |> Array.ofList ]

    let private rules (placed: PlacedFunction) (saved: Register list) : byte array =
        let marks = placed.Marks
        let framePointerSlot = 2

        Array.concat
            [ advance 0 marks[CallerFrameSaved]
              [| DefineCfaOffset; byte (framePointerSlot * WordBytes) |]
              savedAt Rbp framePointerSlot
              advance marks[CallerFrameSaved] marks[FrameAnchored]
              [| DefineCfaRegister; Isa.dwarfNumber Rbp |]
              advance marks[FrameAnchored] marks[RegistersSaved]
              saved
              |> List.mapi (fun index register -> savedAt register (framePointerSlot + 1 + index))
              |> Array.concat
              released placed saved ]

    let build (functions: (PlacedFunction * Register list) list) : UnwindSection =
        let add (bytes: byte array, pointers) (placed: PlacedFunction, saved) =
            let ownPointer = bytes.Length + sizeof<uint32>

            let body =
                Array.concat
                    [ LittleEndian.bytes32 (uint32 ownPointer) // distance back to the common entry
                      LittleEndian.bytes32 0u // the function's address, filled in by the linker
                      LittleEndian.bytes32 (uint32 placed.Length)
                      [| 0uy |] // no augmentation data
                      rules placed saved ]

            Array.append bytes (entry body), (ownPointer + sizeof<uint32>, placed.Offset) :: pointers

        let bytes, pointers = functions |> List.fold add (commonEntry, [])

        { Bytes = bytes
          FunctionPointers = List.rev pointers }
