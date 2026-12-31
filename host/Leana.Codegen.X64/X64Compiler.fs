namespace Leana.Codegen.X64

open Leana.LLIR

/// The `abi_flags` word of an X64_LOWER_MAP record (docs/LX64-ABI.md section 6).
module AbiFlags =

    [<Literal>]
    let SysVAmd64 = 0x0001u

    [<Literal>]
    let NoRedZone = 0x0002u

    [<Literal>]
    let PicRipRelative = 0x0004u

    [<Literal>]
    let FreestandingNoExternCalls = 0x0010u

/// The facts one X64_LOWER_MAP record states about a function (docs/LX64-ABI.md section 6).
type X64FunctionInfo =
    { Name: string
      Visibility: Visibility
      TextOffset: int
      TextLength: int
      FrameBytes: uint32
      /// Whether the function contains `trap_abort`, the only source of `ud2`.
      CanTrap: bool
      CallsExtern: bool }

    /// This backend always emits the first three properties and never emits `endbr64`.
    member info.AbiFlags: uint32 =
        AbiFlags.SysVAmd64
        ||| AbiFlags.NoRedZone
        ||| AbiFlags.PicRipRelative
        ||| (if info.CallsExtern then 0u else AbiFlags.FreestandingNoExternCalls)

/// A relocatable object. Nothing about it is verified: it is outside the proof boundary (TCB-08) and
/// rests on differential testing against the sBPF build.
type X64Program =
    { Object: byte array
      Functions: X64FunctionInfo list }

module X64Compiler =

    let private callsExtern (code: Asm list) : bool =
        code
        |> List.exists (fun item ->
            match Isa.roleOf item with
            | ExternCall -> true
            | LabelMark _
            | PlainInstruction -> false)

    let private describe (placed: PlacedFunction) (lowered: LoweredFunction) : X64FunctionInfo =
        { Name = placed.Function.Name
          Visibility = placed.Function.Visibility
          TextOffset = placed.Offset
          TextLength = placed.Length
          FrameBytes = placed.Function.Frame.FrameBytes
          CanTrap = List.contains Trap lowered.Code
          CallsExtern = callsExtern lowered.Code }

    /// Whatever links the object, a function called `_init` or `_fini` would run when the library is
    /// loaded or unloaded, which docs/LX64-ABI.md section 5 rules out. The third cannot be defined.
    let private reservedNames = Set.ofList [ "_init"; "_fini"; "_GLOBAL_OFFSET_TABLE_" ]

    let private checkNames (functions: Function list) : Result<unit, X64Error> =
        match functions |> List.tryFind (fun func -> reservedNames.Contains func.Name) with
        | Some func -> Error(ReservedSymbolName func.Name)
        | None -> Ok()

    let compile (validated: ValidatedModule) : Result<X64Program, X64Error> =
        let llir = validated.Module

        checkNames llir.Functions
        |> Result.bind (fun () ->
            llir.Functions
            |> Results.map (fun func -> FunctionLowering.lower (validated.Facts func.Id) func))
        |> Result.map (fun lowered ->
            let text = TextLayout.layOut lowered
            let unwind = List.zip text.Functions (lowered |> List.map _.Saved) |> UnwindTable.build

            // Constants keep their sBPF offsets, so both targets read the same layout.
            { Object = ObjectFile.write llir (Rodata.image llir.Rodata) text unwind
              Functions = List.map2 describe text.Functions lowered })
