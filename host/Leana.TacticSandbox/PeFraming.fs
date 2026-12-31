/// Checks the PE and CLI headers and the metadata stream list.
module internal Leana.TacticSandbox.PeFraming

open System.Reflection.Metadata
open System.Reflection.PortableExecutable

/// "BSJB", the signature that starts the metadata root (ECMA-335 II.24.2.1).
[<Literal>]
let private MetadataSignature = 0x424A5342u

/// Major version, minor version and reserved word that follow the signature.
[<Literal>]
let private VersionBytes = 8

/// Stream names are padded to this boundary.
[<Literal>]
let private StreamNameAlignment = 4

let private allowedStreams = Set.ofList [ "#~"; "#Strings"; "#US"; "#GUID"; "#Blob" ]

let private isPresent (directory: DirectoryEntry) : bool =
    directory.Size <> 0 || directory.RelativeVirtualAddress <> 0

let private checkCorHeader (header: CorHeader) : GateViolation list =
    [ if header.Flags <> CorFlags.ILOnly then
          GateViolation.ForbiddenHeader $"CLI flags {header.Flags}"
      if header.EntryPointTokenOrRelativeVirtualAddress <> 0 then
          GateViolation.ForbiddenHeader "entry point"
      for name, directory in
          [ "resources", header.ResourcesDirectory
            "strong name", header.StrongNameSignatureDirectory
            "code manager table", header.CodeManagerTableDirectory
            "vtable fixups", header.VtableFixupsDirectory
            "export address table jumps", header.ExportAddressTableJumpsDirectory
            "managed native header", header.ManagedNativeHeaderDirectory ] do
          if isPresent directory then
              GateViolation.ForbiddenHeader name ]

let private checkPeHeader (header: PEHeader) : GateViolation list =
    [ for name, directory in
          [ "native exports", header.ExportTableDirectory
            "thread-local storage", header.ThreadLocalStorageTableDirectory
            "delayed imports", header.DelayImportTableDirectory ] do
          if isPresent directory then
              GateViolation.ForbiddenHeader name ]

let private checkHeaders (headers: PEHeaders) : GateViolation list =
    match Option.ofObj headers.CorHeader, Option.ofObj headers.PEHeader with
    | Some corHeader, Some peHeader -> checkCorHeader corHeader @ checkPeHeader peHeader
    | _, None
    | None, _ -> [ GateViolation.MalformedImage "no CLI header" ]

/// A section that runs past the end of the file is left for the loader to interpret, so refuse it here.
let private checkSections (headers: PEHeaders) (imageBytes: int) : GateViolation list =
    [ for section in headers.SectionHeaders do
          if int64 section.PointerToRawData + int64 section.SizeOfRawData > int64 imageBytes then
              GateViolation.MalformedImage $"section {section.Name} is truncated" ]

let private readStreamName (reader: byref<BlobReader>) : string =
    let start = reader.Offset
    let length = reader.IndexOf 0uy
    let name = reader.ReadUTF8 length
    let padded = (length + StreamNameAlignment) / StreamNameAlignment * StreamNameAlignment
    reader.Offset <- start + padded
    name

let private readStreamNames (metadata: PEMemoryBlock) : string list =
    let mutable reader = metadata.GetReader()

    if reader.ReadUInt32() <> MetadataSignature then
        raise (System.BadImageFormatException "bad metadata signature")

    reader.Offset <- reader.Offset + VersionBytes
    let versionLength = reader.ReadInt32()
    reader.Offset <- reader.Offset + versionLength
    reader.ReadUInt16() |> ignore
    let count = int (reader.ReadUInt16())

    [ for _ in 1..count do
          reader.ReadUInt64() |> ignore
          readStreamName &reader ]

/// The runtime and the metadata reader could disagree about repeated or uncompressed streams, so neither is allowed.
let private checkStreams (metadata: PEMemoryBlock) : GateViolation list =
    let names = readStreamNames metadata

    [ for name, count in List.countBy id names do
          if count > 1 || not (allowedStreams.Contains name) then
              GateViolation.ForbiddenStream name ]

/// Runs before the metadata tables are read.
let check (image: PEReader) : GateViolation list =
    if image.HasMetadata then
        checkHeaders image.PEHeaders
        @ checkSections image.PEHeaders (image.GetEntireImage().Length)
        @ checkStreams (image.GetMetadata())
    else
        [ GateViolation.MalformedImage "no CLI metadata" ]
