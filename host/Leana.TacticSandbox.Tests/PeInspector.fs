/// Reads back what an image contains, without using any of the gate's own code.
/// Tests use it to show that a hostile image really holds the construct it is named after.
module Leana.TacticSandbox.Tests.PeInspector

open System.Collections.Immutable
open System.Reflection
open System.Reflection.Emit
open System.Reflection.Metadata
open System.Reflection.PortableExecutable

let private withReader (image: byte[]) (read: PEReader -> MetadataReader -> 'T) : 'T =
    use pe = new PEReader(ImmutableArray.Create<byte> image)
    read pe (pe.GetMetadataReader())

let moduleId (image: byte[]) : System.Guid =
    withReader image (fun _ reader -> reader.GetGuid(reader.GetModuleDefinition().Mvid))

let assemblyReferences (image: byte[]) : string list =
    withReader image (fun _ reader ->
        [ for handle in reader.AssemblyReferences -> reader.GetString(reader.GetAssemblyReference(handle).Name) ])

let typeReferences (image: byte[]) : string list =
    withReader image (fun _ reader ->
        [ for handle in reader.TypeReferences do
              let reference = reader.GetTypeReference handle
              $"{reader.GetString reference.Namespace}.{reader.GetString reference.Name}" ])

let memberReferences (image: byte[]) : string list =
    withReader image (fun _ reader ->
        [ for handle in reader.MemberReferences -> reader.GetString(reader.GetMemberReference(handle).Name) ])

let customAttributeCount (image: byte[]) : int =
    withReader image (fun _ reader -> reader.CustomAttributes.Count)

/// `module!function` for every P/Invoke import.
let nativeImports (image: byte[]) : string list =
    withReader image (fun _ reader ->
        [ for handle in reader.MethodDefinitions do
              let method = reader.GetMethodDefinition handle

              if method.Attributes.HasFlag MethodAttributes.PinvokeImpl then
                  let import = method.GetImport()

                  if import.Module.IsNil then
                      "none"
                  else
                      let library = reader.GetString(reader.GetModuleReference(import.Module).Name)
                      $"{library}!{reader.GetString import.Name}" ])

let private opCodes: Map<int16, OpCode> =
    typeof<OpCodes>.GetFields(BindingFlags.Public ||| BindingFlags.Static)
    |> Array.choose (fun field ->
        match field.GetValue(None |> Option.toObj) with
        | :? OpCode as opcode -> Some(opcode.Value, opcode)
        | _ -> None)
    |> Map.ofArray

let private operandSize (il: BlobReader) (opcode: OpCode) : int =
    match opcode.OperandType with
    | OperandType.InlineNone -> 0
    | OperandType.ShortInlineBrTarget
    | OperandType.ShortInlineI
    | OperandType.ShortInlineVar -> 1
    | OperandType.InlineVar -> 2
    | OperandType.InlineI8
    | OperandType.InlineR -> 8
    | OperandType.InlineSwitch ->
        let mutable copy = il
        4 + 4 * copy.ReadInt32()
    | _ -> 4

let private decode (body: BlobReader) : string list =
    let mutable il = body

    [ while il.RemainingBytes > 0 do
          let first = il.ReadByte()
          let value = if first = 0xFEuy then int16 (0xFE00us ||| uint16 (il.ReadByte())) else int16 first
          let opcode = opCodes[value]
          il.Offset <- il.Offset + operandSize il opcode
          string opcode.Name ]

/// Every opcode of every method, by its ECMA-335 name.
let opcodes (image: byte[]) : string list =
    withReader image (fun pe reader ->
        [ for handle in reader.MethodDefinitions do
              let method = reader.GetMethodDefinition handle

              if method.RelativeVirtualAddress <> 0 then
                  yield! decode (pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader()) ])

/// The raw local-variable signatures.
let localSignatures (image: byte[]) : byte list list =
    withReader image (fun pe reader ->
        [ for handle in reader.MethodDefinitions do
              let method = reader.GetMethodDefinition handle

              if method.RelativeVirtualAddress <> 0 then
                  let locals = pe.GetMethodBody(method.RelativeVirtualAddress).LocalSignature

                  if not locals.IsNil then
                      List.ofArray (reader.GetBlobBytes(reader.GetStandaloneSignature(locals).Signature)) ])
