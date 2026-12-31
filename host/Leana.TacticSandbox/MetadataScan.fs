/// The first gate layer: an allowlist scan of the raw bytes. Nothing is loaded.
module internal Leana.TacticSandbox.MetadataScan

open System
open System.Collections.Immutable
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335
open System.Reflection.PortableExecutable
open Leana.TacticSandbox.Allowlist

/// Has no `ImplMap`, `ModuleRef`, `Field`, `CustomAttribute`, `TypeSpec`, `ManifestResource` and so on.
let private allowedTables =
    Set.ofList
        [ TableIndex.Module
          TableIndex.TypeRef
          TableIndex.TypeDef
          TableIndex.MethodDef
          TableIndex.Param
          TableIndex.MemberRef
          TableIndex.StandAloneSig
          TableIndex.Assembly
          TableIndex.AssemblyRef ]

/// The name of the pseudo-type that holds module-level methods.
[<Literal>]
let private ModuleTypeName = "<Module>"

let private checkTables (reader: MetadataReader) : GateViolation list =
    [ for table in Enum.GetValues<TableIndex>() do
          if not (allowedTables.Contains table) && reader.GetTableRowCount table > 0 then
              GateViolation.ForbiddenTable table ]

let private checkAssembly (reader: MetadataReader) : GateViolation list =
    let name = reader.GetString(reader.GetAssemblyDefinition().Name)

    [ if name <> TacticShape.AssemblyName then
          GateViolation.ForbiddenHeader $"assembly name {name}"
      for handle in reader.AssemblyReferences do
          let reference = reader.GetString(reader.GetAssemblyReference(handle).Name)

          if not (assemblies.ContainsKey reference) then
              GateViolation.ForbiddenAssemblyReference reference ]

let private checkTypeReferences (reader: MetadataReader) : GateViolation list =
    [ for handle in reader.TypeReferences do
          let name = SignatureScan.typeReferenceName reader handle

          if not (typeReferences.Contains name) then
              GateViolation.ForbiddenTypeReference name ]

let private parentName (reader: MetadataReader) (parent: EntityHandle) : string =
    if parent.Kind = HandleKind.TypeReference then
        SignatureScan.typeReferenceName reader (TypeReferenceHandle.op_Explicit parent)
    else
        $"[{parent.Kind}]"

/// Finds the contract member a reference names. The type, name and full signature must all match.
let private resolveMember (reader: MetadataReader) (handle: MemberReferenceHandle) : Result<ContractMember, string> =
    let reference = reader.GetMemberReference handle
    let declaringType = parentName reader reference.Parent
    let name = reader.GetString reference.Name

    match SignatureScan.readMethod reader reference.Signature with
    | Error detail -> Error $"{declaringType}::{name} ({detail})"
    | Ok signature ->
        let candidate =
            { DeclaringType = declaringType
              Name = name
              Signature = signature }

        if members.Contains candidate then Ok candidate else Error $"{declaringType}::{name}"

let private checkMemberReferences (reader: MetadataReader) : GateViolation list =
    [ for handle in reader.MemberReferences do
          match resolveMember reader handle with
          | Ok _ -> ()
          | Error name -> GateViolation.ForbiddenMemberReference name ]

let private checkModuleType (reader: MetadataReader) (definition: TypeDefinition) : GateViolation list =
    let name = reader.GetString definition.Name

    [ if name <> ModuleTypeName then
          GateViolation.ForbiddenTypeDefinition(name, "the first type must be <Module>")
      if definition.GetMethods().Count > 0 then
          GateViolation.ForbiddenTypeDefinition(name, "module-level methods") ]

let private checkTacticType (reader: MetadataReader) (definition: TypeDefinition) : GateViolation list =
    let name = reader.GetString definition.Name
    let forbidden detail = GateViolation.ForbiddenTypeDefinition(name, detail)

    [ if name <> TacticShape.TypeName || not definition.Namespace.IsNil then
          forbidden "unexpected name"
      if definition.Attributes <> TacticShape.TypeFlags then
          forbidden $"flags {definition.Attributes}"
      if definition.BaseType.IsNil || parentName reader definition.BaseType <> rootTypeName then
          forbidden "base type is not System.Object" ]

let private checkTypeDefinitions (reader: MetadataReader) : GateViolation list =
    match [ for handle in reader.TypeDefinitions -> reader.GetTypeDefinition handle ] with
    | [ moduleType; tacticType ] -> checkModuleType reader moduleType @ checkTacticType reader tacticType
    | types -> [ GateViolation.ForbiddenTypeDefinition("*", $"{types.Length} types instead of 2") ]

let private resolveCall (reader: MetadataReader) (token: int) : IlScan.CallTarget =
    let handle = MetadataTokens.EntityHandle token

    match handle.Kind with
    | HandleKind.MemberReference ->
        match resolveMember reader (MemberReferenceHandle.op_Explicit handle) with
        | Ok target -> IlScan.CallTarget.Contract target
        | Error _ -> IlScan.CallTarget.Unlisted
    | HandleKind.MethodDefinition when MetadataTokens.GetRowNumber handle <= reader.MethodDefinitions.Count ->
        IlScan.CallTarget.OwnMethod
    | _ -> IlScan.CallTarget.Unlisted

let private checkLocals (reader: MetadataReader) (limits: SandboxLimits) name (body: MethodBodyBlock) =
    if body.LocalSignature.IsNil then
        []
    else
        match SignatureScan.readLocals reader body.LocalSignature with
        | Error detail -> [ GateViolation.ForbiddenSignature($"{name} locals", detail) ]
        | Ok locals when locals.Length > limits.MaxLocals ->
            [ GateViolation.ForbiddenMethod(name, $"{locals.Length} locals") ]
        | Ok _ when not body.LocalVariablesInitialized ->
            [ GateViolation.ForbiddenMethod(name, "uninitialized locals") ]
        | Ok _ -> []

let private checkBody (reader: MetadataReader) (limits: SandboxLimits) (name: string) (body: MethodBodyBlock) =
    let ilBytes = body.GetILReader().Length

    if ilBytes > limits.MaxMethodIlBytes then
        [ GateViolation.ForbiddenMethod(name, $"{ilBytes} bytes of CIL") ]
    else
        [ if body.MaxStack > limits.MaxStackSlots then
              GateViolation.ForbiddenMethod(name, $"evaluation stack of {body.MaxStack}")
          if not body.ExceptionRegions.IsEmpty then
              GateViolation.ForbiddenMethod(name, "exception handler")
          yield! checkLocals reader limits name body
          yield! IlScan.check name (resolveCall reader) (body.GetILReader()) ]

let private checkMethod (image: PEReader) (reader: MetadataReader) limits (method: MethodDefinition) =
    let name = reader.GetString method.Name

    [ if method.Attributes <> TacticShape.MethodFlags then
          GateViolation.ForbiddenMethod(name, $"flags {method.Attributes}")
      if method.ImplAttributes <> MethodImplAttributes.IL then
          GateViolation.ForbiddenMethod(name, $"implementation flags {method.ImplAttributes}")
      if name.StartsWith '.' then
          GateViolation.ForbiddenMethod(name, "special name")
      match SignatureScan.readMethod reader method.Signature with
      | Error detail -> GateViolation.ForbiddenSignature(name, detail)
      | Ok signature when signature <> tacticMethodSignature ->
          GateViolation.ForbiddenSignature(name, "not a tactic method")
      | Ok _ -> ()
      if method.RelativeVirtualAddress = 0 then
          GateViolation.ForbiddenMethod(name, "no CIL body")
      else
          yield! checkBody reader limits name (image.GetMethodBody method.RelativeVirtualAddress) ]

let private checkMethods (image: PEReader) (reader: MetadataReader) (limits: SandboxLimits) : GateViolation list =
    let methods = [ for handle in reader.MethodDefinitions -> reader.GetMethodDefinition handle ]

    let entries =
        methods |> List.filter (fun m -> reader.GetString m.Name = TacticShape.EntryName) |> List.length

    if methods.Length > limits.MaxMethods then
        [ GateViolation.ForbiddenMethod("*", $"{methods.Length} methods") ]
    else
        [ if entries <> 1 then
              GateViolation.ForbiddenMethod(TacticShape.EntryName, $"{entries} entry methods")
          yield! methods |> List.collect (checkMethod image reader limits) ]

let private checkMetadata (limits: SandboxLimits) (image: PEReader) : GateViolation list =
    let reader = image.GetMetadataReader MetadataReaderOptions.None

    [ yield! checkTables reader
      yield! checkAssembly reader
      yield! checkTypeReferences reader
      yield! checkMemberReferences reader
      yield! checkTypeDefinitions reader
      yield! checkMethods image reader limits ]

let private scan (limits: SandboxLimits) (bytes: ImmutableArray<byte>) : GateViolation list =
    use image = new PEReader(bytes)

    match PeFraming.check image with
    | [] -> checkMetadata limits image
    | violations -> violations

/// Lists everything about an image that is not on the allowlist. An empty list means the layer accepts it.
let check (limits: SandboxLimits) (bytes: ImmutableArray<byte>) : GateViolation list =
    if bytes.Length > limits.MaxAssemblyBytes then
        [ GateViolation.ImageTooLarge bytes.Length ]
    else
        try
            scan limits bytes
        with error ->
            // Fail closed: the metadata reader reports hostile input with several unrelated exception types.
            [ GateViolation.MalformedImage $"{error.GetType().Name}: {error.Message}" ]
