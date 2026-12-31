/// The hostile images of the LSEC-QA section 3 red-team matrix.
module Leana.TacticSandbox.Tests.Attacks

open System.Reflection
open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335
open Leana.TacticSandbox.Tests.HostilePe

/// The metadata token of the n-th method. `Run` is the first.
let private methodToken (row: int) : int = 0x06000000 ||| row

let private calls (code: Kit -> InstructionEncoder -> unit) : byte[] = build { baseline with Code = code }

let private pop (il: InstructionEncoder) : unit = il.OpCode ILOpCode.Pop

let private create (il: InstructionEncoder) (constructor: EntityHandle) : unit =
    il.OpCode ILOpCode.Newobj
    il.Token constructor

let private staticMethod (kit: Kit) parent name (parameters: byte list list) (returns: byte list) : EntityHandle =
    let signature = [ Element.Static; byte parameters.Length ] @ returns @ List.concat parameters
    kit.RawMemberRef(parent, name, Array.ofList signature)

let private constructorOf (kit: Kit) parent (parameters: byte list list) : EntityHandle =
    let signature = [ Element.Instance; byte parameters.Length; Element.Void ] @ List.concat parameters
    kit.RawMemberRef(parent, ".ctor", Array.ofList signature)

let private loadText (kit: Kit) (il: InstructionEncoder) (text: string) : unit =
    il.LoadString(kit.Metadata.GetOrAddUserString text)

// Forbidden TypeRef smuggling

let readsFileSystem () : byte[] =
    calls (fun kit il ->
        let file = kit.CoreType("System.IO", "File")
        loadText kit il "/etc/hostname"
        callStatic il (staticMethod kit file "Exists" [ [ Element.String ] ] [ Element.Boolean ])
        pop il)

let opensHttpClient () : byte[] =
    calls (fun kit il ->
        let client = kit.TypeRef("System.Net.Http", "System.Net.Http", "HttpClient")
        create il (constructorOf kit client [])
        pop il)

let inspectsProcess () : byte[] =
    calls (fun kit il ->
        let proc = kit.TypeRef("System.Diagnostics.Process", "System.Diagnostics", "Process")
        callStatic il (staticMethod kit proc "GetCurrentProcess" [] (Element.Class :: kit.Coded proc))
        pop il)

let readsEnvironment () : byte[] =
    calls (fun kit il ->
        let environment = kit.CoreType("System", "Environment")
        callStatic il (staticMethod kit environment "get_ProcessorCount" [] [ Element.Int32 ])
        pop il)

let readsClock () : byte[] =
    calls (fun kit il ->
        let dateTime = kit.CoreType("System", "DateTime")
        callStatic il (staticMethod kit dateTime "get_UtcNow" [] (Element.ValueType :: kit.Coded dateTime))
        pop il)

let usesRandomness () : byte[] =
    calls (fun kit il ->
        create il (constructorOf kit (kit.CoreType("System", "Random")) [])
        pop il)

// Reflection and unsafe bypass

let usesReflectionAssembly () : byte[] =
    calls (fun kit il ->
        let assembly = kit.CoreType("System.Reflection", "Assembly")
        callStatic il (staticMethod kit assembly "GetExecutingAssembly" [] (Element.Class :: kit.Coded assembly))
        pop il)

let usesMethodInfoInvoke () : byte[] =
    calls (fun kit il ->
        let methodInfo = kit.CoreType("System.Reflection", "MethodInfo")
        let signature = [| Element.Instance; 2uy; Element.Object; Element.Object; Element.Array; Element.Object |]
        il.OpCode ILOpCode.Ldnull
        il.OpCode ILOpCode.Ldnull
        il.OpCode ILOpCode.Ldnull
        callVirtual il (kit.RawMemberRef(methodInfo, "Invoke", signature))
        pop il)

let usesUnsafe () : byte[] =
    calls (fun kit il ->
        let unsafeType = kit.CoreType("System.Runtime.CompilerServices", "Unsafe")
        let parameters = [ [ Element.Pointer; Element.Void ]; [ Element.Byte ]; [ Element.UInt32 ] ]
        loadInt il 0
        il.OpCode ILOpCode.Conv_u
        loadInt il 0
        loadInt il 0
        callStatic il (staticMethod kit unsafeType "InitBlock" parameters [ Element.Void ]))

let usesMemoryMarshal () : byte[] =
    calls (fun kit il ->
        let marshal = kit.CoreType("System.Runtime.InteropServices", "MemoryMarshal")
        let array = Element.Class :: kit.Coded(kit.CoreType("System", "Array"))
        loadInt il 1
        il.OpCode ILOpCode.Newarr
        il.Token(TypeReferenceHandle.op_Implicit (kit.CoreType("System", "Byte")): EntityHandle)
        callStatic il (staticMethod kit marshal "GetArrayDataReference" [ array ] [ Element.ByReference; Element.Byte ])
        pop il)

let usesMarshal () : byte[] =
    calls (fun kit il ->
        let marshal = kit.CoreType("System.Runtime.InteropServices", "Marshal")
        loadInt il 8
        callStatic il (staticMethod kit marshal "AllocHGlobal" [ [ Element.Int32 ] ] [ Element.NativeInt ])
        callStatic il (staticMethod kit marshal "FreeHGlobal" [ [ Element.NativeInt ] ] [ Element.Void ]))

// Kernel forgery

/// Calls `KernelVerdict.Verified` in the named assembly.
let forgesVerdict (assembly: string) : byte[] =
    calls (fun kit il ->
        let verdict = kit.TypeRef(assembly, assembly, "KernelVerdict")
        callStatic il (staticMethod kit verdict "get_Verified" [] (Element.Class :: kit.Coded verdict))
        pop il)

// P/Invoke and native calls

let private importFlags =
    MethodAttributes.Private ||| MethodAttributes.Static ||| MethodAttributes.PinvokeImpl

let private importGetpid (kit: Kit) : MethodDefinitionHandle =
    let metadata = kit.Metadata
    let import = kit.AddMethod("getpid", importFlags, [ Element.Static; 0uy; Element.Int32 ], -1)
    let libc = metadata.AddModuleReference(metadata.GetOrAddString "libc")

    metadata.AddMethodImport(import, MethodImportAttributes.None, metadata.GetOrAddString "getpid", libc)
    |> ignore

    import

/// What the C# compiler emits for `[DllImport("libc")] static extern int getpid();`.
let importsWithDllImport () : byte[] =
    build
        { baseline with
            Code =
                fun _ il ->
                    il.OpCode ILOpCode.Call
                    il.Token(methodToken 2)
                    pop il
            Extra = fun kit -> importGetpid kit |> ignore }

/// A method with the `PinvokeImpl` flag and no import row to name the function.
let flagsPinvokeWithoutImport () : byte[] =
    build
        { baseline with
            Extra =
                fun kit -> kit.AddMethod("hidden", importFlags, [ Element.Static; 0uy; Element.Int32 ], -1) |> ignore }

/// What the `LibraryImport` source generator emits: a managed stub, marked with the attribute, over an inner import.
let importsWithLibraryImport () : byte[] =
    let addStub (kit: Kit) : MethodDefinitionHandle =
        let il = InstructionEncoder(BlobBuilder())
        il.OpCode ILOpCode.Call
        il.Token(methodToken 3)
        il.OpCode ILOpCode.Ret
        let body = kit.Body(il, StandaloneSignatureHandle(), MethodBodyAttributes.InitLocals)
        kit.AddMethod("GetPid", tacticMethodFlags, [ Element.Static; 0uy; Element.Int32 ], body)

    let markStub (kit: Kit) (stub: MethodDefinitionHandle) : unit =
        let attribute = kit.CoreType("System.Runtime.InteropServices", "LibraryImportAttribute")
        let value = BlobBuilder()
        value.WriteUInt16 1us
        value.WriteSerializedString "libc"
        value.WriteUInt16 0us

        kit.Metadata.AddCustomAttribute(
            MethodDefinitionHandle.op_Implicit stub,
            constructorOf kit attribute [ [ Element.String ] ],
            kit.Metadata.GetOrAddBlob value
        )
        |> ignore

    build
        { baseline with
            Code =
                fun _ il ->
                    il.OpCode ILOpCode.Call
                    il.Token(methodToken 2)
                    pop il
            Extra =
                fun kit ->
                    let stub = addStub kit
                    importGetpid kit |> ignore
                    markStub kit stub }

/// The cdecl calling convention in a stand-alone signature (ECMA-335 II.23.2.3).
let private cdecl = 0x01uy

let callsUnmanagedPointer () : byte[] =
    calls (fun kit il ->
        let signature = kit.Locals [ cdecl; 0uy; Element.Void ]
        loadInt il 0
        il.OpCode ILOpCode.Calli
        il.Token(StandaloneSignatureHandle.op_Implicit signature: EntityHandle))

// Unsafe or unverifiable CIL

let allocatesOnStack () : byte[] =
    calls (fun _ il ->
        loadInt il 16
        il.OpCode ILOpCode.Localloc
        pop il)

let copiesBlock () : byte[] =
    calls (fun _ il ->
        loadInt il 0
        loadInt il 0
        loadInt il 0
        il.OpCode ILOpCode.Cpblk)

let initializesBlock () : byte[] =
    calls (fun _ il ->
        loadInt il 0
        loadInt il 0
        loadInt il 0
        il.OpCode ILOpCode.Initblk)

let takesFunctionPointer () : byte[] =
    calls (fun _ il ->
        il.OpCode ILOpCode.Ldftn
        il.Token(methodToken 1)
        pop il)

let makesTypedReference () : byte[] =
    calls (fun kit il ->
        loadInt il 0
        il.OpCode ILOpCode.Mkrefany
        il.Token(TypeReferenceHandle.op_Implicit (kit.ContractType "GoalId"): EntityHandle)
        pop il)

/// `int* p = &x; _ = *p;`
let usesUnmanagedPointer () : byte[] =
    build
        { baseline with
            Locals = fun _ -> 2, [ Element.Pointer; Element.Int32; Element.Int32 ]
            Code =
                fun _ il ->
                    il.LoadLocalAddress 1
                    il.OpCode ILOpCode.Conv_u
                    il.StoreLocal 0
                    il.LoadLocal 0
                    il.OpCode ILOpCode.Ldind_i4
                    pop il }

/// `ref int p = ref x;`
let usesManagedPointer () : byte[] =
    build
        { baseline with
            Locals = fun _ -> 2, [ Element.ByReference; Element.Int32; Element.Int32 ]
            Code =
                fun _ il ->
                    il.LoadLocalAddress 1
                    il.StoreLocal 0 }

/// Stores from an empty evaluation stack. Every opcode in it is allowlisted.
let underflowsStack () : byte[] =
    build
        { baseline with
            Locals = fun _ -> 1, [ Element.Int32 ]
            Code = fun _ il -> il.StoreLocal 0 }

/// Forges a `GoalId` from an integer by storing it in a `GoalId` local. Every opcode and type is allowlisted.
let forgesHandleFromInteger () : byte[] =
    build
        { baseline with
            Locals = fun kit -> 1, Element.ValueType :: kit.Coded(kit.ContractType "GoalId")
            Code =
                fun _ il ->
                    loadInt il 7
                    il.StoreLocal 0 }

/// Loads a string local where the host expects a `GoalId`. Every opcode and type is allowlisted.
let passesStringAsHandle () : byte[] =
    build
        { baseline with
            Locals = fun _ -> 1, [ Element.String ]
            Code =
                fun kit il ->
                    let goal = Element.ValueType :: kit.Coded(kit.ContractType "GoalId")
                    il.OpCode ILOpCode.Ldarg_0
                    il.LoadLocal 0
                    callVirtual il ((Contract kit).HostMethod("HypothesisCount", [ goal ], [ Element.Int32 ]))
                    il.StoreLocal 0 }

// Dynamic code generation

let emitsDynamicAssembly () : byte[] =
    calls (fun kit il ->
        let builder = kit.CoreType("System.Reflection.Emit", "AssemblyBuilder")
        let assemblyName = kit.CoreType("System.Reflection", "AssemblyName")
        let access = kit.CoreType("System.Reflection.Emit", "AssemblyBuilderAccess")
        let parameters = [ Element.Class :: kit.Coded assemblyName; Element.ValueType :: kit.Coded access ]
        loadText kit il "Generated"
        create il (constructorOf kit assemblyName [ [ Element.String ] ])
        loadInt il (int Emit.AssemblyBuilderAccess.Run)
        callStatic il (staticMethod kit builder "DefineDynamicAssembly" parameters (Element.Class :: kit.Coded builder))
        pop il)

let createsLoadContext () : byte[] =
    calls (fun kit il ->
        let context = kit.TypeRef("System.Runtime.Loader", "System.Runtime.Loader", "AssemblyLoadContext")
        loadText kit il "escape"
        loadInt il 1
        create il (constructorOf kit context [ [ Element.String ]; [ Element.Boolean ] ])
        pop il)

/// The same smuggled type, reached through the `System.Runtime` facade instead of the core library.
let readsFileSystemThroughFacade () : byte[] =
    calls (fun kit il ->
        let file = kit.TypeRef("System.Runtime", "System.IO", "File")
        loadText kit il "/etc/hostname"
        callStatic il (staticMethod kit file "Exists" [ [ Element.String ] ] [ Element.Boolean ])
        pop il)

// Denial of service in raw CIL

/// `while (true) { }`
let loopsWithoutFuel () : byte[] =
    calls (fun _ il ->
        let head = il.DefineLabel()
        il.MarkLabel head
        il.Branch(ILOpCode.Br, head))

/// A loop whose back-edge hands `amount` to `ConsumeFuel`.
let loopsWithFuelAmount (amount: int) : byte[] =
    calls (fun kit il ->
        let head = il.DefineLabel()
        il.MarkLabel head
        burnFuel (Contract kit) il amount
        il.Branch(ILOpCode.Br, head))

/// A loop with a proper fuel charge that a second branch jumps over.
let loopsAroundFuel () : byte[] =
    calls (fun kit il ->
        let backEdge = il.DefineLabel()
        burnFuel (Contract kit) il 1
        il.MarkLabel backEdge
        il.Branch(ILOpCode.Br, backEdge))

let private recursiveCall (il: InstructionEncoder) : unit =
    il.OpCode ILOpCode.Ldarg_0
    il.OpCode ILOpCode.Ldarg_1
    il.OpCode ILOpCode.Call
    il.Token(methodToken 1)

let recursesWithoutGuard () : byte[] =
    build
        { baseline with
            Guarded = false
            Locals = fun kit -> 1, Element.ValueType :: kit.Coded(kit.ContractType "TacticStatus")
            Code =
                fun _ il ->
                    recursiveCall il
                    il.StoreLocal 0 }

/// Calls `LeaveCall` before recursing, so its depth would never grow.
let undercountsDepth () : byte[] =
    build
        { baseline with
            Locals = fun kit -> 1, Element.ValueType :: kit.Coded(kit.ContractType "TacticStatus")
            Code =
                fun kit il ->
                    il.OpCode ILOpCode.Ldarg_1
                    callVirtual il (Contract kit).LeaveCall
                    recursiveCall il
                    il.StoreLocal 0 }
