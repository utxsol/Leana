namespace Leana.Codegen.X64

open System.Globalization
open System.Text.RegularExpressions
open Leana.LLIR

type AuditFault =
    | UnreadableLine of string
    | FunctionMissing of string
    | FunctionNotAligned of string
    | ForbiddenInstruction of string
    | ForbiddenOperand of string
    | ForbiddenMemoryOperand of string
    | IndirectBranch of string
    | BranchLeavesFunction of string
    | CallTargetNotAFunction of string
    | BadPrologue of string
    | BadEpilogue of string
    /// Something other than the prologue or epilogue moves rsp or rbp.
    | StackMovedInBody of string
    | TrapNotExpected of string
    | FrameSizeMismatch of func: string * declared: uint32 * actual: uint32
    // Whole-file faults
    | WrongFileHeader of string
    | ForbiddenSection of string
    | WrongSection of string
    | SectionMissing of string
    | ForbiddenRelocation of string
    | WritableAndExecutable of string
    | StackMarkerMissing
    | TextRelocation
    /// Anything but symbol, hash and binding tables, such as a constructor to run on load.
    | ForbiddenDynamicEntry of string

/// The linker's procedure linkage table: the only code outside `.text` that a call may reach.
type LinkageTable = { Start: uint64; Size: uint64 }

type AuditSubject =
    /// Call targets are still zero in an object, so only their form can be checked.
    | ObjectFile
    | SharedLibrary of LinkageTable voption

/// Audits a disassembly by `llvm-objdump` against docs/LX64-ABI.md section 2 and the structural rows
/// of docs/LSEC-QA.md section 5. It reads the machine code back with an independent decoder, so it
/// shares nothing with the encoder that wrote it.
module CodeAudit =

    /// What the listing must be made with, besides the file.
    let objdumpArguments: string list =
        [ "--disassemble"
          "--section=.text"
          "--disassembler-options=intel"
          "--no-show-raw-insn"
          "--print-imm-hex" ]

    type private Line =
        { Address: uint64
          Mnemonic: string
          Operands: string list
          Text: string }

    type private Listing =
        { Name: string
          Start: uint64
          Lines: Line list }

    let private bodyMnemonics: Set<string> =
        Set.ofList
            [ "add"; "sub"; "imul"; "or"; "and"; "xor"; "neg"; "not"; "mov"; "movabs"; "movzx"; "lea"
              "bswap"; "rol"; "div"; "shl"; "shr"; "sar"; "cmp"; "test"; "call"; "jmp"; "ud2" ]

    let private conditionalJumps: Set<string> =
        Set.ofList [ "je"; "jne"; "ja"; "jae"; "jb"; "jbe"; "jg"; "jge"; "jl"; "jle" ]

    let private stackPointerNames = Set.ofList [ "rsp"; "esp"; "sp"; "spl" ]
    let private framePointerNames = Set.ofList [ "rbp"; "ebp"; "bp"; "bpl" ]

    /// Every word an operand may contain. Vector, segment and control registers are not here.
    let private operandWords: Set<string> =
        let legacy = [ "a"; "b"; "c"; "d" ] |> List.collect (fun x -> [ $"r{x}x"; $"e{x}x"; $"{x}x"; $"{x}l" ])
        let index = [ "si"; "di" ] |> List.collect (fun x -> [ $"r{x}"; $"e{x}"; x; $"{x}l" ])
        let numbered = [ 8..15 ] |> List.collect (fun n -> [ $"r{n}"; $"r{n}d"; $"r{n}w"; $"r{n}b" ])
        let sizes = [ "byte"; "word"; "dword"; "qword"; "ptr"; "rip" ]

        Set.unionMany
            [ stackPointerNames
              framePointerNames
              Set.ofList (legacy @ index @ numbered @ sizes) ]

    let private header = Regex(@"^([0-9a-f]+) <(.+)>:$", RegexOptions.CultureInvariant)
    let private instruction = Regex(@"^\s*([0-9a-f]+):\s+(\S+)\s*(.*)$", RegexOptions.CultureInvariant)
    let private word = Regex(@"\b[a-z][a-z0-9]*\b", RegexOptions.CultureInvariant)
    let private memory = Regex(@"\[([^\]]*)\]", RegexOptions.CultureInvariant)
    let private simpleAddress = Regex(@"^([a-z0-9]+)(?: ([+-]) (0x[0-9a-f]+))?$", RegexOptions.CultureInvariant)
    let private directTarget = Regex(@"^(0x[0-9a-f]+)(?: <.*>)?$", RegexOptions.CultureInvariant)

    let private parseHex (text: string) : uint64 =
        System.UInt64.Parse(text.Replace("0x", ""), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)

    let private tryHex (text: string) : uint64 voption =
        let digits = text.Replace("0x", "")

        match System.UInt64.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) with
        | true, value -> ValueSome value
        | false, _ -> ValueNone

    // ---- Reading the listing ----

    let private parseLine (matched: Match) : Line =
        // The disassembler appends the address of a relative operand as a `#` comment.
        let operands = (matched.Groups[3].Value.Split('#')[0]).Trim()

        { Address = parseHex matched.Groups[1].Value
          Mnemonic = matched.Groups[2].Value
          Operands = if operands = "" then [] else operands.Split(", ") |> List.ofArray
          Text = matched.Value.Trim() }

    /// Splits the listing into functions, keeping any line that fits no known form.
    let private parse (listing: string) : Listing list * AuditFault list =
        let isPreamble (line: string) =
            line.Trim() = "" || line.Contains "file format" || line.StartsWith "Disassembly of section"

        let step (functions: Listing list, faults) (line: string) =
            let asHeader, asInstruction = header.Match line, instruction.Match line

            match functions with
            | _ when asHeader.Success ->
                { Name = asHeader.Groups[2].Value
                  Start = parseHex asHeader.Groups[1].Value
                  Lines = [] }
                :: functions,
                faults
            | current :: rest when asInstruction.Success ->
                { current with
                    Lines = parseLine asInstruction :: current.Lines }
                :: rest,
                faults
            | _ when isPreamble line -> functions, faults
            | _ -> functions, UnreadableLine line :: faults

        let functions, faults = listing.Split '\n' |> Array.fold step ([], [])

        functions
        |> List.rev
        |> List.map (fun item -> { item with Lines = List.rev item.Lines }),
        faults

    // ---- One instruction ----

    let private require condition fault : AuditFault list = if condition then [] else [ fault ]

    /// The bytes an operand moves. `lea` names no size and needs only its first byte in range.
    let private accessBytes (operand: string) : uint64 =
        match operand.Split(' ')[0] with
        | "word" -> 2UL
        | "dword" -> 4UL
        | "qword" -> 8UL
        | _ -> 1UL

    let private allowedAddress (frame: uint32) (bytes: uint64) (inner: string) : bool =
        let address = simpleAddress.Match inner
        let register, sign = address.Groups[1].Value, address.Groups[2].Value

        if not address.Success || stackPointerNames.Contains register then
            false
        elif not (framePointerNames.Contains register) then
            operandWords.Contains register
        elif sign <> "-" then
            false
        else
            // Every byte below the anchor and inside the frame, so never the return address.
            let depth = parseHex address.Groups[3].Value
            depth >= bytes && depth <= uint64 frame

    let private checkMemory (frame: uint32) (line: Line) : AuditFault list =
        [ for operand in line.Operands do
              for found in memory.Matches operand do
                  let allowed = allowedAddress frame (accessBytes operand) found.Groups[1].Value
                  yield! require allowed (ForbiddenMemoryOperand line.Text) ]

    let private checkWords (line: Line) : AuditFault list =
        let words =
            line.Operands
            |> List.collect (fun operand -> [ for found in word.Matches operand -> found.Value ])

        require (words |> List.forall operandWords.Contains) (ForbiddenOperand line.Text)

    [<Literal>]
    let private LinkageEntryBytes = 16UL

    /// An extern is reached through its own table entry. The first entry belongs to the linker.
    let private isLinkageEntry (table: LinkageTable) (destination: uint64) : bool =
        destination >= table.Start + LinkageEntryBytes
        && destination < table.Start + table.Size
        && (destination - table.Start) % LinkageEntryBytes = 0UL

    let private reachesFunction (starts: Set<uint64>) callsExtern linkage (destination: uint64) : bool =
        let entry = linkage |> ValueOption.exists (fun table -> isLinkageEntry table destination)
        starts.Contains destination || (callsExtern && entry)

    let private checkBranch subject (starts: Set<uint64>) (addresses: Set<uint64>) callsExtern (line: Line) =
        let target =
            match line.Operands with
            | [ single ] -> directTarget.Match single
            | _ -> Match.Empty

        if not target.Success then
            [ IndirectBranch line.Text ]
        else
            let destination = parseHex target.Groups[1].Value

            match line.Mnemonic, subject with
            | "call", ObjectFile -> []
            | "call", SharedLibrary linkage ->
                require (reachesFunction starts callsExtern linkage destination) (CallTargetNotAFunction line.Text)
            | _ -> require (addresses.Contains destination) (BranchLeavesFunction line.Text)

    let private movesStack (line: Line) : bool =
        let mentions (names: Set<string>) (operand: string) = names.Contains operand

        List.exists (mentions stackPointerNames) line.Operands
        || (line.Operands |> List.truncate 1 |> List.exists (mentions framePointerNames))

    // ---- One function ----

    /// Splits off `push rbp; mov rbp, rsp; sub rsp, N` and returns N.
    let private takePrologue (lines: Line list) : (uint32 * Line list) voption =
        let shape (line: Line) = line.Mnemonic, line.Operands

        match lines with
        | push :: anchor :: rest when shape push = ("push", [ "rbp" ]) && shape anchor = ("mov", [ "rbp"; "rsp" ]) ->
            match rest with
            | { Mnemonic = "sub"; Operands = [ "rsp"; size ] } :: body ->
                tryHex size |> ValueOption.map (fun bytes -> uint32 bytes, body)
            | _ -> ValueSome(0u, rest)
        | _ -> ValueNone

    /// Splits off the final `add rsp, N; pop rbp; ret`. A function that only traps has none.
    let private takeEpilogue (frame: uint32) (body: Line list) : Line list voption =
        let shape (line: Line) = line.Mnemonic, line.Operands
        let isReturn = List.tryLast body |> Option.exists (fun line -> line.Mnemonic = "ret")

        let expected =
            [ if frame <> 0u then
                  "add", [ "rsp"; $"0x{frame:x}" ]
              "pop", [ "rbp" ]
              "ret", [] ]

        if not isReturn then
            ValueSome body
        elif body.Length >= expected.Length then
            let inner, tail = List.splitAt (body.Length - expected.Length) body
            if List.map shape tail = expected then ValueSome inner else ValueNone
        else
            ValueNone

    let private withoutPadding (lines: Line list) : Line list =
        lines |> List.rev |> List.skipWhile (fun line -> line.Mnemonic = "nop") |> List.rev

    let private checkBody subject starts addresses (info: X64FunctionInfo) (frame: uint32) (line: Line) =
        let isBranch = line.Mnemonic = "call" || line.Mnemonic = "jmp" || conditionalJumps.Contains line.Mnemonic

        if not (bodyMnemonics.Contains line.Mnemonic || conditionalJumps.Contains line.Mnemonic) then
            [ ForbiddenInstruction line.Text ]
        elif isBranch then
            checkBranch subject starts addresses info.CallsExtern line
        else
            require (line.Mnemonic <> "ud2" || info.CanTrap) (TrapNotExpected line.Text)
            @ checkWords line
            @ checkMemory frame line
            @ require (not (movesStack line)) (StackMovedInBody line.Text)

    let private checkFrame (info: X64FunctionInfo) (frame: uint32) : AuditFault list =
        let sound = frame = info.FrameBytes && frame % Limits.FrameAlign = 0u && frame <= Limits.MaxFrameBytes
        require sound (FrameSizeMismatch(info.Name, info.FrameBytes, frame))

    let private checkFunction subject starts (listings: Map<string, Listing>) (info: X64FunctionInfo) =
        match listings.TryFind info.Name with
        | None -> [ FunctionMissing info.Name ]
        | Some listing ->
            let lines = withoutPadding listing.Lines
            let addresses = lines |> List.map _.Address |> Set.ofList
            let aligned = require (listing.Start % uint64 Limits.FrameAlign = 0UL) (FunctionNotAligned info.Name)

            match takePrologue lines with
            | ValueNone -> BadPrologue info.Name :: aligned
            | ValueSome(frame, rest) ->
                let body =
                    match takeEpilogue frame rest with
                    | ValueNone -> [ BadEpilogue info.Name ]
                    | ValueSome body -> List.collect (checkBody subject starts addresses info frame) body

                aligned @ checkFrame info frame @ body

    /// Every fault found, so an empty list means the code passed. Functions that the compiler did not
    /// report are faults too.
    let check (subject: AuditSubject) (functions: X64FunctionInfo list) (listing: string) : AuditFault list =
        let listings, unreadable = parse listing
        let known = functions |> List.map _.Name |> Set.ofList
        let byName = listings |> List.map (fun item -> item.Name, item) |> Map.ofList
        let starts = listings |> List.map _.Start |> Set.ofList

        let unexpected =
            listings
            |> List.filter (fun item -> not (known.Contains item.Name))
            |> List.map (fun item -> UnreadableLine item.Name)

        unreadable @ unexpected @ List.collect (checkFunction subject starts byName) functions
