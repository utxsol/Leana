namespace Leana.Codegen.X64

open Leana.LLIR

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

/// A relocatable object. Nothing about it is verified: it is outside the proof boundary (TCB-08) and
/// rests on differential testing against the sBPF build.
type X64Program =
    { Object: byte array
      Functions: X64FunctionInfo list }

module X64Compiler =

    /// Constants keep their sBPF offsets, so both targets read the same layout.
    let private rodataBytes (symbols: RodataSymbol list) : byte array =
        let size = symbols |> List.map (fun symbol -> int symbol.Offset + symbol.Bytes.Length) |> List.fold max 0
        let section = Array.zeroCreate<byte> size

        for symbol in symbols do
            Array.blit (Array.ofList symbol.Bytes) 0 section (int symbol.Offset) symbol.Bytes.Length

        section

    let private describe (placed: PlacedFunction) (lowered: LoweredFunction) : X64FunctionInfo =
        { Name = placed.Function.Name
          Visibility = placed.Function.Visibility
          TextOffset = placed.Offset
          TextLength = placed.Length
          FrameBytes = placed.Function.Frame.FrameBytes
          CanTrap = List.contains Trap lowered.Code
          CallsExtern =
            lowered.Code
            |> List.exists (fun instruction ->
                match instruction with
                | CallExtern _ -> true
                | _ -> false) }

    let compile (validated: ValidatedModule) : Result<X64Program, X64Error> =
        let llir = validated.Module

        llir.Functions
        |> Results.map (fun func -> FunctionLowering.lower (validated.Facts func.Id) func)
        |> Result.map (fun lowered ->
            let text = TextLayout.layOut lowered
            let unwind = List.zip text.Functions (lowered |> List.map _.Saved) |> UnwindTable.build

            { Object = ObjectFile.write llir (rodataBytes llir.Rodata) text unwind
              Functions = List.map2 describe text.Functions lowered })
