namespace Leana.Codegen.SBPF

open Leana.LLIR

/// A deployable sBPF v3 program and the figures Stage 6 will check.
type SbpfProgram =
    { Elf: byte array
      Text: byte array
      Rodata: byte array
      EntryPc: int
      /// Worst-case compute units of the entrypoint, priced from the emitted bytecode.
      WorstCaseCu: uint64
      FunctionCu: Map<FunctionId, uint64>
      Loops: LoopBound list
      SyscallMask: uint64
      StackFrameBytes: uint32 }

module SbpfCompiler =

    let private requirePortable (llir: Module) : Result<unit, SbpfError> =
        match llir.Profile with
        | PortableDual -> Ok()
        | NativeX64Ext -> Error ProfileNotPortable

    let private findEntry (llir: Module) (name: string) : Result<Function, SbpfError> =
        match llir.Functions |> List.tryFind (fun func -> func.Name = name) with
        | Some entry -> Ok entry
        | None -> Error(UnknownEntrypoint name)

    let private checkEntrySignature (entry: Function) : Result<unit, SbpfError> =
        match entry.Parameters, entry.Returns with
        | [ Region _ ], (Single(Scalar Bits64) | Pair(Scalar Bits64, Region _)) -> Ok()
        | _ -> Error(InvalidEntrypointSignature entry.Id)

    /// The entry returns to the VM, which reads r0 alone, so a caller would find no region in r1. Only
    /// dead code can call it: a call that the program reaches would be recursive.
    let private checkEntryNotCalled (llir: Module) (entry: Function) : Result<unit, SbpfError> =
        let callsEntry instruction =
            match Operations.effect instruction with
            | DirectCall callee -> callee = entry.Id
            | StaticSyscall _
            | SlotReset _
            | NoEffect -> false

        let isCalled =
            llir.Functions
            |> List.exists (fun func -> func.Blocks |> List.exists (fun b -> List.exists callsEntry b.Instructions))

        match entry.Returns with
        | Pair _ -> Results.require (not isCalled) (PairEntrypointCalled entry.Id)
        | Single _ -> Ok()

    let private checkSyscallCosts (text: AssembledText) : Result<unit, SbpfError> =
        text.Syscalls
        |> Results.iter (fun site ->
            let priced = Syscalls.worstCaseCost site.Syscall site.MaxLength |> ValueOption.isSome
            Results.require priced (SyscallNotEmittable site.Syscall))

    /// Lays constants out after the zeroed null guard and pads to a whole number of words.
    ///
    /// This repeats the validator's placement rule on purpose: a constant below address 8 must never
    /// reach a file, whichever check would have caught it first.
    let rodataBytes (symbols: RodataSymbol list) : Result<byte array, SbpfError> =
        result {
            do!
                symbols
                |> Results.iter (fun symbol ->
                    Results.require (symbol.Offset >= Profile.NullGuardBytes) (RodataInNullGuard symbol.Offset))

            let used = Rodata.size symbols
            do! Results.require (used <= uint64 Limits.MaxRodataBytes) (RodataImageTooLarge used)
            let image = Rodata.image symbols
            let padded = (image.Length + Isa.SlotBytes - 1) / Isa.SlotBytes * Isa.SlotBytes
            return Array.append image (Array.zeroCreate (padded - image.Length))
        }

    let private checkClaims (llir: Module) (costs: Map<FunctionId, uint64>) : Result<unit, SbpfError> =
        llir.Functions
        |> Results.iter (fun func ->
            let emitted, claimed = costs[func.Id], func.Claims.MaxCu
            Results.require (emitted <= claimed) (CuClaimBelowEmitted(func.Id, emitted, claimed)))

    let private lowerAll (validated: ValidatedModule) (entry: Function) : Result<AssembledText, SbpfError> =
        let llir = validated.Module
        let rodata = llir.Rodata |> List.map (fun symbol -> symbol.Id, symbol.Offset) |> Map.ofList

        let lower (func: Function) =
            let results = if func.Id = entry.Id then Moves.programResults else Moves.internalResults
            FunctionLowering.lower results rodata (validated.Facts func.Id) func

        llir.Functions
        |> Results.map lower
        |> Result.bind (List.concat >> Assembler.assemble)

    let private syscallMask (text: AssembledText) : uint64 =
        text.Syscalls |> List.fold (fun mask site -> mask ||| Syscalls.mask site.Syscall) 0UL

    /// Compiles a validated module into a program that starts at the function called `entryName`.
    let compile (validated: ValidatedModule) (entryName: string) : Result<SbpfProgram, SbpfError> =
        let llir = validated.Module

        result {
            do! requirePortable llir
            let! entry = findEntry llir entryName
            do! checkEntrySignature entry
            do! checkEntryNotCalled llir entry
            let! rodata = rodataBytes llir.Rodata
            let! text = lowerAll validated entry
            let frames = llir.Functions |> List.map (fun func -> func.Id, func.Frame.FrameBytes) |> Map.ofList
            do! BytecodeCheck.check frames text
            do! checkSyscallCosts text
            let costs = CuAnalysis.analyze text (validated.CalleesFirst |> List.map _.Id)
            do! checkClaims llir costs
            let code = text.Slots |> Array.collect (Isa.encode >> LittleEndian.bytes64)
            let entryPc = text.Functions[entry.Id]

            return
                { Elf = Elf.write rodata code entryPc
                  Text = code
                  Rodata = rodata
                  EntryPc = entryPc
                  WorstCaseCu = costs[entry.Id]
                  FunctionCu = costs
                  Loops = text.Loops
                  SyscallMask = syscallMask text
                  StackFrameBytes = llir.Functions |> List.map _.Frame.FrameBytes |> List.max }
        }
