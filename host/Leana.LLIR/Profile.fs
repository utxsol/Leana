namespace Leana.LLIR

/// Limits that depend on the declared target profile, and the placement of read-only data.
module Profile =

    /// Virtual addresses 0 to 7 of `.rodata` are the sBPF v3 null guard.
    [<Literal>]
    let NullGuardBytes = 8u

    let maxParameters (profile: TargetProfile) : int =
        match profile with
        | PortableDual -> 5
        | NativeX64Ext -> 6

    /// A symbol that is also one of the module's own functions would be ambiguous to the linker.
    let private isExtern (llir: Module) (symbol: string) : bool =
        List.contains symbol llir.ExternSymbols
        && not (llir.Functions |> List.exists (fun func -> func.Name = symbol))

    let private checkInstruction (llir: Module) (instruction: Instruction) : Result<unit, Violation> =
        match llir.Profile, instruction with
        | PortableDual, ExternCCall call -> Error(ExternCallInPortableModule call.Symbol)
        | NativeX64Ext, SyscallStatic call -> Error(SyscallInNativeModule call.Syscall)
        | NativeX64Ext, ExternCCall call when not (isExtern llir call.Symbol) ->
            Error(ExternSymbolNotAllowed call.Symbol)
        | NativeX64Ext, ExternCCall call when call.Arguments.Length > maxParameters NativeX64Ext ->
            Error(TooManyParameters(maxParameters NativeX64Ext, call.Arguments.Length))
        | (PortableDual | NativeX64Ext), _ -> Ok()

    let internal checkFunction (llir: Module) (func: Function) : Result<unit, ValidationError> =
        let limit, actual = maxParameters llir.Profile, func.Parameters.Length
        let tooMany = Violation.at (Location.inFunction func.Id) (TooManyParameters(limit, actual))

        result {
            do! Results.require (actual <= limit) tooMany

            do!
                func.Blocks
                |> Results.iter (fun block ->
                    block.Instructions
                    |> Results.iter (checkInstruction llir)
                    |> Result.mapError (Violation.at (Location.inBlock func.Id block.Id)))
        }

    let private checkSymbol (profile: TargetProfile) (free: uint32) (symbol: RodataSymbol) =
        let aligned =
            symbol.Align > 0u
            && symbol.Align <= Limits.FrameAlign
            && System.UInt32.IsPow2 symbol.Align
            && symbol.Offset % symbol.Align = 0u

        result {
            do!
                match profile with
                | PortableDual -> Results.require (symbol.Offset >= NullGuardBytes) (RodataBelowNullGuard symbol.Offset)
                | NativeX64Ext -> Ok()

            do! Results.require aligned RodataMisaligned
            do! Results.require (not symbol.Bytes.IsEmpty) RodataEmpty
            do! Results.require (symbol.Offset >= free) RodataOverlap
            return symbol.Offset + uint32 symbol.Bytes.Length
        }

    /// Checks that constants avoid the null guard, are aligned, and do not overlap.
    let internal checkRodata (llir: Module) : Result<unit, ValidationError> =
        let ids = llir.Rodata |> List.map _.Id
        let repeated = ids |> List.countBy id |> List.tryFind (fun (_, count) -> count > 1)

        let placed () =
            llir.Rodata
            |> List.sortBy _.Offset
            |> Results.fold (checkSymbol llir.Profile) 0u
            |> Result.map ignore

        match repeated with
        | Some(id, _) -> Error(DuplicateRodata id)
        | None -> placed ()
        |> Result.mapError (Violation.at Location.wholeModule)
