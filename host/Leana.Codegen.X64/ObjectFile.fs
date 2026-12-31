namespace Leana.Codegen.X64

open Leana.LLIR
open Leana.LLIR.LittleEndian

/// The relocatable ELF64 object of docs/LX64-ABI.md section 5.
module internal ObjectFile =

    [<Literal>]
    let private HeaderBytes = 64

    [<Literal>]
    let private SectionHeaderBytes = 64

    [<Literal>]
    let private SymbolBytes = 24

    [<Literal>]
    let private RelocationBytes = 24

    // e_type and e_machine.
    [<Literal>]
    let private TypeRelocatable = 1us

    [<Literal>]
    let private MachineX64 = 62us

    // sh_type.
    [<Literal>]
    let private ProgramBits = 1u

    [<Literal>]
    let private SymbolTable = 2u

    [<Literal>]
    let private StringTable = 3u

    [<Literal>]
    let private Relocations = 4u

    // sh_flags.
    [<Literal>]
    let private Allocated = 0x2UL

    [<Literal>]
    let private Executable = 0x4UL

    [<Literal>]
    let private InfoIsLink = 0x40UL

    // Relocation types.
    [<Literal>]
    let private Pc32 = 2UL

    [<Literal>]
    let private Plt32 = 4UL

    /// A relocated field is relative to its own end, four bytes further on.
    [<Literal>]
    let private FieldAddend = -4L

    // Symbol binding (high four bits) and type (low four bits).
    [<Literal>]
    let private LocalSection = 0x03uy

    [<Literal>]
    let private LocalObject = 0x01uy

    [<Literal>]
    let private LocalFunction = 0x02uy

    [<Literal>]
    let private GlobalUntyped = 0x10uy

    [<Literal>]
    let private GlobalFunction = 0x12uy

    /// Section names, in file order, for the sections that symbols and links refer to.
    [<Literal>]
    let private Text = ".text"

    [<Literal>]
    let private Rodata = ".rodata"

    [<Literal>]
    let private Unwind = ".eh_frame"

    [<Literal>]
    let private Symbols = ".symtab"

    [<Literal>]
    let private Strings = ".strtab"

    [<Literal>]
    let private SectionStrings = ".shstrtab"

    type private Section =
        { Name: string
          Type: uint32
          Flags: uint64
          /// The section this one refers to, by name.
          Link: string voption
          Info: uint32
          Align: int
          EntryBytes: int
          Bytes: byte array }

    type private Symbol =
        { Name: string
          Info: byte
          /// Undefined if absent.
          Section: string voption
          Value: int
          Size: int }

    /// NUL-separated names, and where each begins. Offset 0 is the empty name.
    let private stringTable (names: string list) : byte array * Map<string, int> =
        let add (offsets: Map<string, int>, size) (name: string) = offsets.Add(name, size), size + name.Length + 1
        let distinct = names |> List.filter (fun name -> name <> "") |> List.distinct
        let offsets, _ = List.fold add (Map.ofList [ "", 0 ], 1) distinct
        let bytes = distinct |> List.collect (fun name -> [ System.Text.Encoding.ASCII.GetBytes name; [| 0uy |] ])
        Array.concat ([| 0uy |] :: bytes), offsets

    let private section name sectionType flags align bytes : Section =
        { Name = name
          Type = sectionType
          Flags = flags
          Link = ValueNone
          Info = 0u
          Align = align
          EntryBytes = 0
          Bytes = bytes }

    // ---- Symbols ----

    /// Stands for the start of `.text`. Section symbols have no name.
    let private textSymbol: Symbol =
        { Name = ""
          Info = LocalSection
          Section = ValueSome Text
          Value = 0
          Size = 0 }

    let private rodataName (RodataId id) : string = $"{Rodata}.{id}"

    let private rodataSymbols (llir: Module) : Symbol list =
        llir.Rodata
        |> List.map (fun symbol ->
            { Name = rodataName symbol.Id
              Info = LocalObject
              Section = ValueSome Rodata
              Value = int symbol.Offset
              Size = symbol.Bytes.Length })

    let private functionSymbol (placed: PlacedFunction) : Symbol =
        { Name = placed.Function.Name
          Info =
            match placed.Function.Visibility with
            | Internal -> LocalFunction
            | ExportedEntrypoint -> GlobalFunction
          Section = ValueSome Text
          Value = placed.Offset
          Size = placed.Length }

    let private externSymbols (text: TextSection) : Symbol list =
        text.References
        |> List.choose (fun reference ->
            match reference.Target with
            | ToExtern name -> Some name
            | ToFunction _
            | ToRodata _
            | ToLabel _ -> None)
        |> List.distinct
        |> List.map (fun name ->
            { Name = name
              Info = GlobalUntyped
              Section = ValueNone
              Value = 0
              Size = 0 })

    /// Local symbols first, as ELF requires, with how many there are.
    let private symbolsOf (llir: Module) (text: TextSection) : Symbol list * int =
        let internals, exported =
            text.Functions |> List.partition (fun placed -> placed.Function.Visibility = Internal)

        let locals = textSymbol :: rodataSymbols llir @ List.map functionSymbol internals
        locals @ List.map functionSymbol exported @ externSymbols text, locals.Length

    // ---- Relocations ----

    let private relocation offset (symbol: int) (kind: uint64) (addend: int64) : byte array =
        Array.concat [ bytes64 (uint64 offset); bytes64 ((uint64 symbol <<< 32) ||| kind); bytes64 (uint64 addend) ]

    let private textRelocations (llir: Module) (text: TextSection) (symbolIndex: string -> int) : byte array =
        let functionNames = llir.Functions |> List.map (fun func -> func.Id, func.Name) |> Map.ofList

        text.References
        |> List.choose (fun reference ->
            match reference.Target with
            | ToFunction callee ->
                Some(relocation reference.Offset (symbolIndex functionNames[callee]) Plt32 FieldAddend)
            | ToExtern name -> Some(relocation reference.Offset (symbolIndex name) Plt32 FieldAddend)
            | ToRodata(id, start) ->
                Some(relocation reference.Offset (symbolIndex (rodataName id)) Pc32 (FieldAddend + int64 start))
            | ToLabel _ -> None)
        |> Array.concat

    // ---- File ----

    let private encodeSymbols (sections: Map<string, int>) (names: Map<string, int>) (symbols: Symbol list) =
        let encode (symbol: Symbol) =
            let index = symbol.Section |> ValueOption.map (fun name -> sections[name]) |> ValueOption.defaultValue 0

            Array.concat
                [ bytes32 (uint32 names[symbol.Name])
                  [| symbol.Info; 0uy |]
                  bytes16 (uint16 index)
                  bytes64 (uint64 symbol.Value)
                  bytes64 (uint64 symbol.Size) ]

        Array.concat (Array.zeroCreate SymbolBytes :: List.map encode symbols)

    let private fileHeader (sectionCount: int) (sectionTable: int) : byte array =
        let identification = [| 0x7Fuy; byte 'E'; byte 'L'; byte 'F'; 2uy; 1uy; 1uy |]

        Array.concat
            [ Array.append identification (Array.zeroCreate 9)
              bytes16 TypeRelocatable
              bytes16 MachineX64
              bytes32 1u
              bytes64 0UL // e_entry
              bytes64 0UL // e_phoff
              bytes64 (uint64 sectionTable)
              bytes32 0u // e_flags
              bytes16 (uint16 HeaderBytes)
              bytes16 0us // e_phentsize
              bytes16 0us // e_phnum
              bytes16 (uint16 SectionHeaderBytes)
              bytes16 (uint16 sectionCount)
              bytes16 (uint16 (sectionCount - 1)) ] // the section names come last

    let private sectionHeader (names: Map<string, int>) (indices: Map<string, int>) (offset, item: Section) =
        let link = item.Link |> ValueOption.map (fun name -> indices[name]) |> ValueOption.defaultValue 0

        Array.concat
            [ bytes32 (uint32 names[item.Name])
              bytes32 item.Type
              bytes64 item.Flags
              bytes64 0UL // sh_addr
              bytes64 (uint64 offset)
              bytes64 (uint64 item.Bytes.Length)
              bytes32 (uint32 link)
              bytes32 item.Info
              bytes64 (uint64 item.Align)
              bytes64 (uint64 item.EntryBytes) ]

    let private roundUp align (offset: int) : int = (offset + align - 1) / align * align

    /// Lays the sections out in order, then the section header table.
    let private assemble (sections: Section list) : byte array =
        let nameTable, names = stringTable (sections |> List.map _.Name |> List.append [ SectionStrings ])
        let all = sections @ [ section SectionStrings StringTable 0UL 1 nameTable ]
        let indices = all |> List.mapi (fun index item -> item.Name, index + 1) |> Map.ofList

        let placed, size =
            all
            |> List.mapFold
                (fun offset (item: Section) ->
                    let start = roundUp item.Align offset
                    (start, item), start + item.Bytes.Length)
                HeaderBytes

        let sectionTable = roundUp sizeof<uint64> size
        let headers = Array.zeroCreate SectionHeaderBytes :: List.map (sectionHeader names indices) placed
        let file = Array.zeroCreate<byte> (sectionTable + headers.Length * SectionHeaderBytes)
        Array.blit (fileHeader headers.Length sectionTable) 0 file 0 HeaderBytes

        for start, item in placed do
            Array.blit item.Bytes 0 file start item.Bytes.Length

        Array.blit (Array.concat headers) 0 file sectionTable (headers.Length * SectionHeaderBytes)
        file

    let private relocationSection (target: string) (targetIndex: int) (entries: byte array) : Section list =
        if Array.isEmpty entries then
            []
        else
            [ { section $".rela{target}" Relocations InfoIsLink sizeof<uint64> entries with
                  Link = ValueSome Symbols
                  Info = uint32 targetIndex
                  EntryBytes = RelocationBytes } ]

    let private unwindRelocations (unwind: UnwindTable.UnwindSection) (symbolIndex: string -> int) : byte array =
        unwind.FunctionPointers
        |> List.map (fun (field, offset) -> relocation field (symbolIndex textSymbol.Name) Pc32 (int64 offset))
        |> Array.concat

    let write (llir: Module) (rodata: byte array) (text: TextSection) (unwind: UnwindTable.UnwindSection) : byte array =
        let symbols, localCount = symbolsOf llir text
        let stringBytes, names = stringTable (symbols |> List.map _.Name)
        let indices = symbols |> List.mapi (fun index symbol -> symbol.Name, index + 1) |> Map.ofList
        let symbolIndex name = indices[name]

        let code = section Text ProgramBits (Allocated ||| Executable) TextLayout.FunctionAlign text.Bytes

        let constants =
            if Array.isEmpty rodata then
                []
            else
                [ section Rodata ProgramBits Allocated (int Limits.FrameAlign) rodata ]

        let unwindSection = section Unwind ProgramBits Allocated sizeof<uint64> unwind.Bytes
        let content = code :: constants @ [ unwindSection ]
        let contentIndices = content |> List.mapi (fun index item -> item.Name, index + 1) |> Map.ofList

        let symbolTable =
            { section Symbols SymbolTable 0UL sizeof<uint64> (encodeSymbols contentIndices names symbols) with
                Link = ValueSome Strings
                Info = uint32 (localCount + 1)
                EntryBytes = SymbolBytes }

        content
        @ relocationSection Text contentIndices[Text] (textRelocations llir text symbolIndex)
        @ relocationSection Unwind contentIndices[Unwind] (unwindRelocations unwind symbolIndex)
        @ [ section ".note.GNU-stack" ProgramBits 0UL 1 [||]
            symbolTable
            section Strings StringTable 0UL 1 stringBytes ]
        |> assemble
