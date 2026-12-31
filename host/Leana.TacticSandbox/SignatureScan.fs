/// Reads signature blobs that contain only allowlisted types.
///
/// Every allowed type is a single element with no type inside it, so this reader never recurses.
/// A deeply nested hostile signature therefore cannot exhaust the host's stack.
module internal Leana.TacticSandbox.SignatureScan

open System.Reflection.Metadata
open Leana.TacticSandbox.Allowlist

/// The local-variable signature marker (ECMA-335 II.23.2.6).
[<Literal>]
let private LocalsHeader = 0x07uy

[<Literal>]
let private StaticHeader = 0x00uy

[<Literal>]
let private InstanceHeader = 0x20uy

let typeReferenceName (reader: MetadataReader) (handle: TypeReferenceHandle) : string =
    let reference = reader.GetTypeReference handle
    let space = reader.GetString reference.Namespace
    let name = reader.GetString reference.Name

    if reference.ResolutionScope.Kind = HandleKind.AssemblyReference then
        let assembly = reader.GetAssemblyReference(AssemblyReferenceHandle.op_Explicit reference.ResolutionScope)
        qualifiedName (reader.GetString assembly.Name) space name
    else
        qualifiedName $"{reference.ResolutionScope.Kind}" space name

let private readContractType (reader: MetadataReader) (blob: byref<BlobReader>) (isValueType: bool) =
    let handle = blob.ReadTypeHandle()

    if handle.Kind = HandleKind.TypeReference then
        let name = typeReferenceName reader (TypeReferenceHandle.op_Explicit handle)
        let candidate = SignatureType.Contract(name, isValueType)
        if contractTypes.Contains candidate then Ok candidate else Error $"type {name}"
    else
        Error $"type token of kind {handle.Kind}"

let private readType (reader: MetadataReader) (blob: byref<BlobReader>) : Result<SignatureType, string> =
    match LanguagePrimitives.EnumOfValue<byte, SignatureTypeCode>(blob.ReadByte()) with
    | SignatureTypeCode.Void -> Ok SignatureType.Void
    | SignatureTypeCode.Int32 -> Ok SignatureType.Int32
    | SignatureTypeCode.Boolean -> Ok SignatureType.Boolean
    | SignatureTypeCode.String -> Ok SignatureType.String
    | code when byte code = byte SignatureTypeKind.ValueType -> readContractType reader &blob true
    | code when byte code = byte SignatureTypeKind.Class -> readContractType reader &blob false
    | code -> Error $"element type {code}"

/// Reads exactly `count` types and requires the blob to end there.
let private readTypes (reader: MetadataReader) (blob: byref<BlobReader>) (count: int) =
    let types = ResizeArray<SignatureType>()
    let mutable failure = ValueNone

    while failure.IsNone && types.Count < count do
        match readType reader &blob with
        | Ok signatureType -> types.Add signatureType
        | Error detail -> failure <- ValueSome detail

    match failure with
    | ValueSome detail -> Error detail
    | ValueNone when blob.RemainingBytes > 0 -> Error "trailing bytes"
    | ValueNone -> Ok(List.ofSeq types)

/// Reads a method signature: static or instance, never generic, vararg or unmanaged.
let readMethod (reader: MetadataReader) (handle: BlobHandle) : Result<MemberSignature, string> =
    let mutable blob = reader.GetBlobReader handle
    let header = blob.ReadByte()

    if header <> StaticHeader && header <> InstanceHeader then
        Error $"calling convention 0x{header:X2}"
    else
        let parameterCount = blob.ReadCompressedInteger()

        match readTypes reader &blob (parameterCount + 1) with
        | Ok(returns :: parameters) ->
            Ok
                { IsInstance = (header = InstanceHeader)
                  Returns = returns
                  Parameters = parameters }
        | Ok [] -> Error "no return type"
        | Error detail -> Error detail

/// Reads a method's local-variable signature.
let readLocals (reader: MetadataReader) (handle: StandaloneSignatureHandle) : Result<SignatureType list, string> =
    let signature = reader.GetStandaloneSignature handle
    let mutable blob = reader.GetBlobReader signature.Signature

    if blob.ReadByte() <> LocalsHeader then
        Error "not a local-variable signature"
    else
        let count = blob.ReadCompressedInteger()
        readTypes reader &blob count
