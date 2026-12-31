namespace Leana.Codegen.X64

open Leana.LLIR

/// A reference the linker must fill in: four bytes at `Offset`, relative to the byte after them.
type TextReference =
    { Offset: int
      Target: FixupTarget }

type PlacedFunction =
    { Function: Function
      /// From the start of `.text`; a multiple of 16.
      Offset: int
      Length: int
      /// Offsets from the function's start.
      Marks: Map<Label, int> }

type TextSection =
    { Bytes: byte array
      Functions: PlacedFunction list
      References: TextReference list }

/// Places functions in `.text` and resolves every distance that is known without a linker.
module internal TextLayout =

    [<Literal>]
    let FunctionAlign = 16

    [<Literal>]
    let private FixupBytes = 4

    /// Fills the gap between functions, where control never goes.
    [<Literal>]
    let private Padding = 0x90uy

    type private Coded =
        { Code: byte array
          Marks: Map<Label, int>
          Fixups: (int * FixupTarget) list }

    let private roundUp (offset: int) : int = (offset + FunctionAlign - 1) / FunctionAlign * FunctionAlign

    let private patch (code: byte array) (offset: int) (distance: int) : unit =
        Array.blit (LittleEndian.bytes32 (uint32 distance)) 0 code offset FixupBytes

    let private encodeFunction (instructions: Asm list) : Coded =
        let encoded = instructions |> List.map (fun item -> item, Encoder.encode item)

        let placed =
            encoded
            |> List.mapFold (fun offset (item, code) -> (offset, item, code), offset + code.Bytes.Length) 0
            |> fst

        { Code = encoded |> List.map (fun (_, code) -> code.Bytes) |> Array.concat
          Marks =
            placed
            |> List.choose (fun (offset, item, _) ->
                match Isa.roleOf item with
                | LabelMark label -> Some(label, offset)
                | ExternCall
                | PlainInstruction -> None)
            |> Map.ofList
          Fixups =
            placed
            |> List.choose (fun (offset, _, code) ->
                code.Fixup
                |> ValueOption.toOption
                |> Option.map (fun target -> offset + code.Bytes.Length - FixupBytes, target)) }

    /// Every target inside `.text` is patched here except calls to exported functions, which stay
    /// symbolic as docs/LX64-ABI.md section 5 asks.
    let private resolve (text: byte array) (functions: Map<FunctionId, PlacedFunction>) (start, coded) =
        coded.Fixups
        |> List.choose (fun (fixup, target) ->
            let offset = start + fixup

            let pointTo destination =
                patch text offset (destination - (offset + FixupBytes))
                None

            match target with
            | ToLabel label -> pointTo (start + coded.Marks[label])
            | ToFunction id when functions[id].Function.Visibility = Internal -> pointTo functions[id].Offset
            | ToFunction _
            | ToExtern _
            | ToRodata _ -> Some { Offset = offset; Target = target })

    let layOut (functions: LoweredFunction list) : TextSection =
        let placed =
            functions
            |> List.map (fun lowered -> lowered.Function, encodeFunction lowered.Code)
            |> List.mapFold (fun offset (func, coded) -> (func, offset, coded), roundUp (offset + coded.Code.Length)) 0
            |> fst

        let size = placed |> List.map (fun (_, offset, coded) -> offset + coded.Code.Length) |> List.max
        let text = Array.create size Padding

        for _, offset, coded in placed do
            Array.blit coded.Code 0 text offset coded.Code.Length

        let located =
            placed
            |> List.map (fun (func, offset, coded) ->
                { Function = func
                  Offset = offset
                  Length = coded.Code.Length
                  Marks = coded.Marks })

        let byId = located |> List.map (fun item -> item.Function.Id, item) |> Map.ofList

        { Bytes = text
          Functions = located
          References = placed |> List.collect (fun (_, offset, coded) -> resolve text byId (offset, coded)) }
