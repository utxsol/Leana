/// Writes ECMA-335 images row by row, so tests can build assemblies no compiler would produce.
module Leana.TacticSandbox.Tests.HostilePe

open System
open System.Collections.Generic
open System.Collections.Immutable
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335
open System.Reflection.PortableExecutable

let coreLibrary = "System.Private.CoreLib"
let private contracts = "Leana.TacticContracts"

/// An assembly under construction, with the references every tactic needs.
type Kit(metadata: MetadataBuilder, bodies: MethodBodyStreamEncoder) =
    let assemblies = Dictionary<string, AssemblyReferenceHandle>()

    member _.Metadata: MetadataBuilder = metadata

    member _.AssemblyRef(name: string) : AssemblyReferenceHandle =
        match assemblies.TryGetValue name with
        | true, handle -> handle
        | false, _ ->
            let version = if name = contracts then Version(1, 0, 0, 0) else Version(0, 0, 0, 0)

            let handle =
                metadata.AddAssemblyReference(
                    metadata.GetOrAddString name,
                    version,
                    StringHandle(),
                    BlobHandle(),
                    enum<AssemblyFlags> 0,
                    BlobHandle()
                )

            assemblies[name] <- handle
            handle

    member kit.TypeRef(assembly: string, space: string, name: string) : TypeReferenceHandle =
        metadata.AddTypeReference(
            AssemblyReferenceHandle.op_Implicit (kit.AssemblyRef assembly),
            metadata.GetOrAddString space,
            metadata.GetOrAddString name
        )

    member kit.CoreType(space: string, name: string) : TypeReferenceHandle = kit.TypeRef(coreLibrary, space, name)
    member kit.ContractType(name: string) : TypeReferenceHandle = kit.TypeRef(contracts, contracts, name)

    member _.RawMemberRef(parent: TypeReferenceHandle, name: string, signature: byte[]) : EntityHandle =
        metadata.AddMemberReference(
            TypeReferenceHandle.op_Implicit parent,
            metadata.GetOrAddString name,
            metadata.GetOrAddBlob(ImmutableArray.Create<byte> signature)
        )
        |> MemberReferenceHandle.op_Implicit

    /// A `TypeDefOrRef` coded index (ECMA-335 II.23.2.8), for hand-written signatures.
    member _.Coded(handle: TypeReferenceHandle) : byte list =
        let blob = BlobBuilder()
        blob.WriteCompressedInteger(CodedIndex.TypeDefOrRefOrSpec(TypeReferenceHandle.op_Implicit handle))
        List.ofArray (blob.ToArray())

    member _.Locals(signature: byte list) : StandaloneSignatureHandle =
        metadata.AddStandaloneSignature(metadata.GetOrAddBlob(ImmutableArray.CreateRange signature))

    member _.Body(il: InstructionEncoder, locals: StandaloneSignatureHandle, attributes: MethodBodyAttributes) : int =
        bodies.AddMethodBody(il, 8, locals, attributes)

    member _.AddMethod(name: string, flags: MethodAttributes, signature: byte list, bodyOffset: int) =
        metadata.AddMethodDefinition(
            flags,
            MethodImplAttributes.IL,
            metadata.GetOrAddString name,
            metadata.GetOrAddBlob(ImmutableArray.CreateRange signature),
            bodyOffset,
            MetadataTokens.ParameterHandle 1
        )

/// ECMA-335 II.23.1.16 element types used in hand-written signatures.
module Element =
    let Void = 0x01uy
    let Boolean = 0x02uy
    let Int32 = 0x08uy
    let String = 0x0Euy
    let Pointer = 0x0Fuy
    let ByReference = 0x10uy
    let ValueType = 0x11uy
    let Class = 0x12uy
    let Byte = 0x05uy
    let UInt32 = 0x09uy
    let NativeInt = 0x18uy
    let Object = 0x1Cuy
    let Array = 0x1Duy
    let LocalsMarker = 0x07uy
    let Static = 0x00uy
    let Instance = 0x20uy

/// What makes one image differ from the harmless baseline.
type Spec =
    {
        /// The type list of the local signature, without marker and count, and how many types it lists.
        Locals: Kit -> int * byte list
        /// Code between the entry guard and the return. It starts and ends with an empty stack.
        Code: Kit -> InstructionEncoder -> unit
        /// Adds more rows once `Run` exists.
        Extra: Kit -> unit
        /// Whether `Run` has the fuel and depth guard.
        Guarded: bool
        BodyAttributes: MethodBodyAttributes
        CorFlags: CorFlags
        AssemblyName: string
    }

let baseline: Spec =
    { Locals = fun _ -> 0, []
      Code = fun _ _ -> ()
      Extra = ignore
      Guarded = true
      BodyAttributes = MethodBodyAttributes.InitLocals
      CorFlags = CorFlags.ILOnly
      AssemblyName = "Leana.GeneratedTactic" }

/// Members of the contract, as `EntityHandle`s, for use in `Code`.
type Contract(kit: Kit) =
    let host = kit.ContractType "ITacticHost"
    let meter = kit.ContractType "ITacticMeter"
    let status = kit.ContractType "TacticStatus"
    let statusType = Element.ValueType :: kit.Coded status

    let instanceMethod (parent: TypeReferenceHandle) name (parameters: byte list list) (returns: byte list) =
        let signature = [ Element.Instance; byte parameters.Length ] @ returns @ List.concat parameters
        kit.RawMemberRef(parent, name, Array.ofList signature)

    member val ConsumeFuel = instanceMethod meter "ConsumeFuel" [ [ Element.Int32 ] ] [ Element.Void ]
    member val EnterCall = instanceMethod meter "EnterCall" [] [ Element.Void ]
    member val LeaveCall = instanceMethod meter "LeaveCall" [] [ Element.Void ]

    member val Succeeded = kit.RawMemberRef(status, "get_Succeeded", Array.ofList ([ Element.Static; 0uy ] @ statusType))

    member _.HostMethod(name: string, parameters: byte list list, returns: byte list) : EntityHandle =
        instanceMethod host name parameters returns

    /// `static TacticStatus (ITacticHost, ITacticMeter)`.
    member val EntrySignature: byte list =
        [ Element.Static; 2uy ]
        @ statusType
        @ (Element.Class :: kit.Coded host)
        @ (Element.Class :: kit.Coded meter)

let loadInt (il: InstructionEncoder) (value: int) : unit =
    il.OpCode ILOpCode.Ldc_i4
    il.CodeBuilder.WriteInt32 value

let callVirtual (il: InstructionEncoder) (target: EntityHandle) : unit =
    il.OpCode ILOpCode.Callvirt
    il.Token target

let callStatic (il: InstructionEncoder) (target: EntityHandle) : unit =
    il.OpCode ILOpCode.Call
    il.Token target

let burnFuel (contract: Contract) (il: InstructionEncoder) (amount: int) : unit =
    il.OpCode ILOpCode.Ldarg_1
    loadInt il amount
    callVirtual il contract.ConsumeFuel

let private enter (contract: Contract) (il: InstructionEncoder) : unit =
    burnFuel contract il 1
    il.OpCode ILOpCode.Ldarg_1
    callVirtual il contract.EnterCall

let private leave (contract: Contract) (il: InstructionEncoder) : unit =
    il.OpCode ILOpCode.Ldarg_1
    callVirtual il contract.LeaveCall

/// Encodes a whole method body around `code`.
let encodeBody (kit: Kit) (guarded: bool) (code: InstructionEncoder -> unit) (locals: StandaloneSignatureHandle) attributes =
    let contract = Contract kit
    let il = InstructionEncoder(BlobBuilder(), ControlFlowBuilder())

    if guarded then
        enter contract il

    code il
    callStatic il contract.Succeeded

    if guarded then
        leave contract il

    il.OpCode ILOpCode.Ret
    kit.Body(il, locals, attributes)

let tacticMethodFlags =
    MethodAttributes.Public ||| MethodAttributes.Static ||| MethodAttributes.HideBySig

let private addTypes (kit: Kit) : unit =
    let metadata = kit.Metadata
    let firstField = MetadataTokens.FieldDefinitionHandle 1
    let firstMethod = MetadataTokens.MethodDefinitionHandle 1

    metadata.AddTypeDefinition(
        enum<TypeAttributes> 0,
        StringHandle(),
        metadata.GetOrAddString "<Module>",
        EntityHandle(),
        firstField,
        firstMethod
    )
    |> ignore

    metadata.AddTypeDefinition(
        TypeAttributes.Public ||| TypeAttributes.Abstract ||| TypeAttributes.Sealed,
        StringHandle(),
        metadata.GetOrAddString "GeneratedTactic",
        TypeReferenceHandle.op_Implicit (kit.CoreType("System", "Object")),
        firstField,
        firstMethod
    )
    |> ignore

let private serialize (metadata: MetadataBuilder) (code: BlobBuilder) (flags: CorFlags) : byte[] =
    let header =
        PEHeaderBuilder(imageCharacteristics = (Characteristics.ExecutableImage ||| Characteristics.Dll))

    let image = BlobBuilder()
    ManagedPEBuilder(header, MetadataRootBuilder metadata, code, strongNameSignatureSize = 0, flags = flags).Serialize image |> ignore
    image.ToArray()

let private addIdentity (metadata: MetadataBuilder) (name: string) : unit =
    let moduleId = metadata.GetOrAddGuid(Guid.NewGuid())
    metadata.AddModule(0, metadata.GetOrAddString $"{name}.dll", moduleId, GuidHandle(), GuidHandle()) |> ignore

    metadata.AddAssembly(
        metadata.GetOrAddString name,
        Version(1, 0, 0, 0),
        StringHandle(),
        BlobHandle(),
        enum<AssemblyFlags> 0,
        AssemblyHashAlgorithm.None
    )
    |> ignore

let build (spec: Spec) : byte[] =
    let metadata = MetadataBuilder()
    let code = BlobBuilder()
    let kit = Kit(metadata, MethodBodyStreamEncoder code)
    addIdentity metadata spec.AssemblyName
    addTypes kit
    let localCount, localTypes = spec.Locals kit

    let locals =
        if localCount = 0 then
            StandaloneSignatureHandle()
        else
            kit.Locals(Element.LocalsMarker :: byte localCount :: localTypes)

    let body = encodeBody kit spec.Guarded (spec.Code kit) locals spec.BodyAttributes
    kit.AddMethod("Run", tacticMethodFlags, (Contract kit).EntrySignature, body) |> ignore
    spec.Extra kit
    serialize metadata code spec.CorFlags
