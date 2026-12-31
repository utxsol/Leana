/// Attacks on the gate itself, beyond the named LSEC-QA vectors.
module Leana.TacticSandbox.Tests.GateHardeningTests

open System
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335
open System.Reflection.PortableExecutable
open System.Text
open Leana.TacticSandbox
open Leana.TacticSandbox.Tests
open Leana.TacticSandbox.Tests.GateAssertions
open Leana.TacticSandbox.Tests.HostilePe
open Xunit

let private withExtra (extra: Kit -> unit) : byte[] = build { baseline with Extra = extra }

let private isTable (table: TableIndex) (violation: GateViolation) : bool =
    violation = GateViolation.ForbiddenTable table

let private isMethodProblem (name: string) (detail: string) (violation: GateViolation) : bool =
    violation = GateViolation.ForbiddenMethod(name, detail)

[<Fact>]
let ``the harmless baseline that every hostile image starts from is admitted and runs`` () =
    let image = build baseline
    assertAdmitted image
    assertRunsWithoutGate image

[<Fact>]
let ``static fields, which could carry state between runs, are rejected`` () =
    let image =
        withExtra (fun kit ->
            let signature = kit.Metadata.GetOrAddBlob [| 0x06uy; Element.Int32 |]
            let flags = FieldAttributes.Public ||| FieldAttributes.Static
            kit.Metadata.AddFieldDefinition(flags, kit.Metadata.GetOrAddString "state", signature) |> ignore)

    assertScanRejects image (isTable TableIndex.Field)

let private addVoidMethod (name: string) (flags: MethodAttributes) (convention: byte) (kit: Kit) : unit =
    let il = InstructionEncoder(BlobBuilder())
    il.OpCode ILOpCode.Ret
    let body = kit.Body(il, StandaloneSignatureHandle(), MethodBodyAttributes.InitLocals)
    kit.AddMethod(name, flags, [ convention; 0uy; Element.Void ], body) |> ignore

[<Fact>]
let ``a static constructor, which would run without fuel, is rejected`` () =
    let flags =
        MethodAttributes.Private ||| MethodAttributes.Static ||| MethodAttributes.SpecialName ||| MethodAttributes.RTSpecialName

    let image = withExtra (addVoidMethod ".cctor" flags Element.Static)
    assertScanRejects image (isMethodProblem ".cctor" "special name")

[<Fact>]
let ``a finalizer, which would run on the finalizer thread, is rejected`` () =
    let flags = MethodAttributes.Family ||| MethodAttributes.Virtual ||| MethodAttributes.HideBySig
    let image = withExtra (addVoidMethod "Finalize" flags Element.Instance)
    assertScanRejects image (isMethodProblem "Finalize" $"flags {flags}")

[<Fact>]
let ``an extra type is rejected`` () =
    let image =
        withExtra (fun kit ->
            kit.Metadata.AddTypeDefinition(
                TypeAttributes.Public,
                StringHandle(),
                kit.Metadata.GetOrAddString "Extra",
                TypeReferenceHandle.op_Implicit (kit.CoreType("System", "Object")),
                MetadataTokens.FieldDefinitionHandle 1,
                MetadataTokens.MethodDefinitionHandle 2
            )
            |> ignore)

    assertScanRejects image (fun violation ->
        violation = GateViolation.ForbiddenTypeDefinition("*", "3 types instead of 2"))

/// Wraps the call to an endless loop in `try { } catch { }`, which would swallow the fuel abort.
let private swallowsAborts () : byte[] =
    let addMethod (kit: Kit) : unit =
        let flow = ControlFlowBuilder()
        let il = InstructionEncoder(BlobBuilder(), flow)
        let tryStart, tryEnd = il.DefineLabel(), il.DefineLabel()
        let handlerEnd = il.DefineLabel()
        il.MarkLabel tryStart
        il.Branch(ILOpCode.Leave, handlerEnd)
        il.MarkLabel tryEnd
        il.OpCode ILOpCode.Pop
        il.Branch(ILOpCode.Leave, handlerEnd)
        il.MarkLabel handlerEnd
        il.OpCode ILOpCode.Ret
        let anything = TypeReferenceHandle.op_Implicit (kit.CoreType("System", "Object")): EntityHandle
        flow.AddCatchRegion(tryStart, tryEnd, tryEnd, handlerEnd, anything)
        let body = kit.Body(il, StandaloneSignatureHandle(), MethodBodyAttributes.InitLocals)
        kit.AddMethod("Macro0", tacticMethodFlags, [ Element.Static; 0uy; Element.Void ], body) |> ignore

    withExtra addMethod

[<Fact>]
let ``exception handlers, which could swallow a fuel abort, are rejected`` () =
    assertScanRejects (swallowsAborts ()) (isMethodProblem "Macro0" "exception handler")

[<Fact>]
let ``locals that are not zeroed are rejected`` () =
    let image =
        build
            { baseline with
                Locals = fun _ -> 1, [ Element.Int32 ]
                BodyAttributes = MethodBodyAttributes.None }

    assertScanRejects image (isMethodProblem "Run" "uninitialized locals")

[<Fact>]
let ``a contract struct disguised as a class in a signature is rejected`` () =
    let image =
        withExtra (fun kit ->
            let goalAsClass = Element.Class :: kit.Coded(kit.ContractType "GoalId")
            (Contract kit).HostMethod("HypothesisCount", [ goalAsClass ], [ Element.Int32 ]) |> ignore)

    assertScanRejects image (function
        | GateViolation.ForbiddenMemberReference name -> name.Contains "ITacticHost::HypothesisCount"
        | _ -> false)

[<Fact>]
let ``handle constructors and accessors are not on the allowlist`` () =
    let image =
        withExtra (fun kit ->
            let signature = [| Element.Instance; 0uy; Element.UInt32 |]
            kit.RawMemberRef(kit.ContractType "GoalId", "get_value", signature) |> ignore)

    assertScanRejects image (function
        | GateViolation.ForbiddenMemberReference name -> name.Contains "GoalId::get_value"
        | _ -> false)

[<Fact>]
let ``a signature nested 200,000 levels deep is rejected without overflowing the host stack`` () =
    let image =
        withExtra (fun kit ->
            let nested = List.replicate 200_000 Element.Array @ [ Element.Int32 ]
            let signature = [ Element.Static; 0uy ] @ nested
            kit.RawMemberRef(kit.ContractType "TacticStatus", "HasSucceeded", Array.ofList signature) |> ignore)

    assertScanRejects image (function
        | GateViolation.ForbiddenMemberReference name -> name.Contains "element type SZArray"
        | _ -> false)

[<Fact>]
let ``a type reference nested inside itself is rejected without looping`` () =
    let image =
        withExtra (fun kit ->
            let next = kit.Metadata.GetRowCount TableIndex.TypeRef + 1
            let itself = TypeReferenceHandle.op_Implicit (MetadataTokens.TypeReferenceHandle next): EntityHandle
            let name = kit.Metadata.GetOrAddString "Loop"
            kit.Metadata.AddTypeReference(itself, StringHandle(), name) |> ignore)

    assertScanRejects image (fun violation ->
        violation = GateViolation.ForbiddenTypeReference "[TypeReference]Loop")

[<Fact>]
let ``an image that claims to be a mixed-mode assembly is rejected`` () =
    let image = build { baseline with CorFlags = CorFlags.Requires32Bit }

    assertScanRejects image (function
        | GateViolation.ForbiddenHeader detail -> detail.StartsWith "CLI flags"
        | _ -> false)

[<Fact>]
let ``an image that takes the name of a trusted assembly is rejected`` () =
    let image = build { baseline with AssemblyName = "Leana.TacticContracts" }

    assertScanRejects image (fun violation ->
        violation = GateViolation.ForbiddenHeader "assembly name Leana.TacticContracts")

let private indexOf (image: byte[]) (text: string) : int = image.AsSpan().IndexOf(ReadOnlySpan(Encoding.ASCII.GetBytes text))

[<Fact>]
let ``an uncompressed metadata stream is rejected`` () =
    let image = build baseline
    image[indexOf image "#~\000" + 1] <- byte '-'

    match SandboxGate.inspect limits image with
    | Error(GateRejection.MetadataScan violations) ->
        Assert.Contains(GateViolation.ForbiddenStream "#-", violations)
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``an oversized image is rejected before it is parsed`` () =
    let size = limits.MaxAssemblyBytes + 1

    match SandboxGate.inspect limits (Array.zeroCreate size) with
    | Error(GateRejection.MetadataScan [ GateViolation.ImageTooLarge bytes ]) -> Assert.Equal(size, bytes)
    | other -> Assert.Fail $"%A{other}"

let private assertMalformed (image: byte[]) : unit =
    match SandboxGate.inspect limits image with
    | Error(GateRejection.MetadataScan _) -> ()
    | other -> Assert.Fail $"%A{other}"

[<Fact>]
let ``every truncation of a valid image is rejected without an exception`` () =
    let image = build baseline

    for length in 0 .. image.Length - 1 do
        assertMalformed image[.. length - 1]

[<Fact>]
let ``corrupting any single byte never makes the gate throw`` () =
    let image = build baseline
    let random = Random 20261231

    for position in 0 .. image.Length - 1 do
        let corrupted = Array.copy image
        corrupted[position] <- corrupted[position] ^^^ byte (random.Next(1, 256))
        SandboxGate.inspect limits corrupted |> ignore

[<Fact>]
let ``the sandbox and its contracts reference no kernel or bridge assembly`` () =
    let references =
        [ typeof<SandboxLimits>.Assembly; typeof<Leana.TacticContracts.ITacticHost>.Assembly ]
        |> List.collect (fun assembly -> List.ofArray (assembly.GetReferencedAssemblies()))
        |> List.map (fun reference -> string reference.Name)

    Assert.Contains("Leana.TacticContracts", references)
    Assert.Empty(references |> List.filter _.StartsWith("Leana.Kernel"))
