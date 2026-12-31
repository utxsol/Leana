namespace Leana.Codegen.X64

open System.Globalization
open System.Text.RegularExpressions

/// Audits headers, sections, segments and relocations as printed by `llvm-readelf`, against
/// docs/LX64-ABI.md section 5.
module FileAudit =

    /// What the report must be made with, besides the file.
    let readelfArguments: string list =
        [ "--file-header"; "--sections"; "--segments"; "--relocations"; "--dynamic-table"; "--wide" ]

    type private Section =
        { Name: string
          Type: string
          Flags: string
          Address: string
          Size: string
          Align: string }

    type private Segment = { Type: string; Flags: string }

    type private Report =
        { Lines: string list
          Sections: Section list
          Segments: Segment list
          /// The section a relocation applies to, and its type.
          Relocations: (string * string) list }

    [<Literal>]
    let private StackSegment = "GNU_STACK"

    [<Literal>]
    let private LinkageSection = ".plt"

    let private forbiddenSections: string list =
        [ ".data"; ".bss"; ".init_array"; ".fini_array"; ".preinit_array"; ".ctors"; ".dtors"; ".init"; ".fini" ]

    let private textRelocationTypes = Set.ofList [ "R_X86_64_PC32"; "R_X86_64_PLT32" ]

    let private sectionLine = Regex(@"^\s*\[\s*\d+\]\s+(\..*)$", RegexOptions.CultureInvariant)

    let private segmentLine =
        Regex(@"^\s*([A-Z_]+)(?:\s+0x[0-9a-f]+){5}\s+([RWE ]*?)\s*(?:0x[0-9a-f]+|0)$", RegexOptions.CultureInvariant)

    let private relocationTitle = Regex(@"^Relocation section '\.rela(\..+)' at", RegexOptions.CultureInvariant)
    let private relocationLine = Regex(@"^[0-9a-f]+\s+[0-9a-f]+\s+(R_\S+)", RegexOptions.CultureInvariant)

    let private dynamicLine = Regex(@"^\s*0x[0-9a-f]+\s+\((.*?)\)\s", RegexOptions.CultureInvariant)

    /// Symbols, their hash tables, and jump slots bound on load. Nothing here runs code.
    let private dynamicEntries: Set<string> =
        Set.ofList
            [ "FLAGS"; "FLAGS_1"; "JMPREL"; "PLTRELSZ"; "PLTGOT"; "PLTREL"; "SYMTAB"; "SYMENT"; "STRTAB"; "STRSZ"
              "GNU_HASH"; "HASH"; "NULL" ]

    let private words (text: string) : string list =
        text.Split([| ' ' |], System.StringSplitOptions.RemoveEmptyEntries) |> List.ofArray

    /// The flags column is blank for a section without flags.
    let private parseSection (line: string) : Section option =
        let matched = sectionLine.Match line

        match words matched.Groups[1].Value with
        | [ name; kind; address; _; size; _; flags; _; _; align ] ->
            Some
                { Name = name
                  Type = kind
                  Flags = flags
                  Address = address
                  Size = size
                  Align = align }
        | [ name; kind; address; _; size; _; _; _; align ] ->
            Some
                { Name = name
                  Type = kind
                  Flags = ""
                  Address = address
                  Size = size
                  Align = align }
        | _ -> None

    let private parseSegment (line: string) : Segment option =
        let matched = segmentLine.Match line

        if matched.Success then
            Some
                { Type = matched.Groups[1].Value
                  Flags = matched.Groups[2].Value.Replace(" ", "") }
        else
            None

    let private parseRelocations (lines: string list) : (string * string) list =
        let step (section, found) line =
            let title, entry = relocationTitle.Match line, relocationLine.Match line

            if title.Success then title.Groups[1].Value, found
            elif entry.Success then section, (section, entry.Groups[1].Value) :: found
            else section, found

        lines |> List.fold step ("", []) |> snd

    let private parse (report: string) : Report =
        let lines = report.Split '\n' |> List.ofArray

        { Lines = lines
          Sections = List.choose parseSection lines
          Segments = List.choose parseSegment lines
          Relocations = parseRelocations lines }

    let private require condition fault : AuditFault list = if condition then [] else [ fault ]

    /// `llvm-readelf` prints header fields as `  Name:   value`.
    let private checkHeader (report: Report) (field: string, expected: string) : AuditFault list =
        let matches (line: string) =
            let trimmed = line.Trim()
            trimmed.StartsWith(field + ":") && trimmed.Substring(field.Length + 1).Trim().StartsWith expected

        require (List.exists matches report.Lines) (WrongFileHeader field)

    let private checkForbiddenSections (report: Report) : AuditFault list =
        let isForbidden (name: string) =
            forbiddenSections |> List.exists (fun banned -> name = banned || name.StartsWith(banned + "."))

        report.Sections
        |> List.filter (fun item -> isForbidden item.Name)
        |> List.map (fun item -> ForbiddenSection item.Name)

    /// The stack segment is left to `checkLibrary`, which allows it nothing but read and write.
    let private checkWriteXorExecute (report: Report) : AuditFault list =
        let sections =
            report.Sections
            |> List.filter (fun item -> item.Flags.Contains 'W' && item.Flags.Contains 'X')
            |> List.map (fun item -> WritableAndExecutable item.Name)

        let segments =
            report.Segments
            |> List.filter (fun item -> item.Type <> StackSegment && item.Flags.Contains 'W' && item.Flags.Contains 'E')
            |> List.map (fun item -> WritableAndExecutable item.Type)

        sections @ segments

    /// A section must have exactly this type, flags and alignment.
    let private checkSection (report: Report) (required: bool) (expected: Section) : AuditFault list =
        match report.Sections |> List.tryFind (fun item -> item.Name = expected.Name) with
        | Some actual ->
            let same =
                { actual with
                    Address = expected.Address
                    Size = expected.Size } = expected

            require same (WrongSection expected.Name)
        | None -> require (not required) (SectionMissing expected.Name)

    let private expectedObjectSections: (bool * Section) list =
        let section name kind flags align =
            { Name = name
              Type = kind
              Flags = flags
              Address = ""
              Size = ""
              Align = align }

        [ true, section ".text" "PROGBITS" "AX" "16"
          false, section ".rodata" "PROGBITS" "A" "16"
          true, section ".eh_frame" "PROGBITS" "A" "8"
          true, section ".note.GNU-stack" "PROGBITS" "" "1" ]

    /// Faults in a relocatable object.
    let checkObject (readelf: string) : AuditFault list =
        let report = parse readelf
        let known = expectedObjectSections |> List.map (fun (_, item) -> item.Name) |> Set.ofList
        let tables = Set.ofList [ ".rela.text"; ".rela.eh_frame"; ".symtab"; ".strtab"; ".shstrtab" ]

        let unknown =
            report.Sections
            |> List.filter (fun item -> not (known.Contains item.Name || tables.Contains item.Name))
            |> List.map (fun item -> ForbiddenSection item.Name)

        let relocations =
            report.Relocations
            |> List.filter (fun (_, kind) -> not (textRelocationTypes.Contains kind))
            |> List.map (snd >> ForbiddenRelocation)

        List.collect (checkHeader report) [ "Type", "REL"; "Machine", "Advanced Micro Devices X86-64"; "Flags", "0x0" ]
        @ List.collect (fun (required, item) -> checkSection report required item) expectedObjectSections
        @ unknown
        @ relocations
        @ checkWriteXorExecute report

    let private addressIn (text: string) : uint64 =
        System.UInt64.Parse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)

    /// Where a library's procedure linkage table is, if it has one.
    let linkageTable (readelf: string) : LinkageTable voption =
        (parse readelf).Sections
        |> List.tryFind (fun item -> item.Name = LinkageSection)
        |> Option.map (fun item ->
            { Start = addressIn item.Address
              Size = addressIn item.Size })
        |> ValueOption.ofOption

    let private checkDynamicEntries (report: Report) : AuditFault list =
        report.Lines
        |> List.map dynamicLine.Match
        |> List.filter _.Success
        |> List.map _.Groups[1].Value
        |> List.filter (dynamicEntries.Contains >> not)
        |> List.map ForbiddenDynamicEntry

    /// Faults in a linked shared library. `callsExtern` tells whether a procedure linkage table, the
    /// linker's own indirect jumps, is to be expected.
    let checkLibrary (callsExtern: bool) (readelf: string) : AuditFault list =
        let report = parse readelf

        let stack =
            match report.Segments |> List.filter (fun item -> item.Type = StackSegment) with
            | [ marker ] -> require (marker.Flags = "RW") (WritableAndExecutable marker.Type)
            | _ -> [ StackMarkerMissing ]

        let linkage =
            report.Sections
            |> List.filter (fun item -> item.Name.StartsWith LinkageSection && not callsExtern)
            |> List.map (fun item -> ForbiddenSection item.Name)

        checkHeader report ("Type", "DYN")
        @ checkHeader report ("Machine", "Advanced Micro Devices X86-64")
        @ checkForbiddenSections report
        @ checkWriteXorExecute report
        @ checkDynamicEntries report
        @ stack
        @ linkage
        @ require (not (report.Lines |> List.exists (fun line -> line.Contains "TEXTREL"))) TextRelocation
