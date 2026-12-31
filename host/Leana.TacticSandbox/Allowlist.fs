/// Everything a tactic assembly may refer to. The gate rejects whatever is not listed here.
module internal Leana.TacticSandbox.Allowlist

open System
open System.Reflection
open Leana.TacticContracts

/// The only types a tactic signature can contain.
[<RequireQualifiedAccess>]
type SignatureType =
    | Void
    | Int32
    | Boolean
    | String
    | Contract of name: string * isValueType: bool

type MemberSignature =
    { IsInstance: bool
      Returns: SignatureType
      Parameters: SignatureType list }

type ContractMember =
    { DeclaringType: string
      Name: string
      Signature: MemberSignature }

let private simpleName (assembly: Assembly) : string =
    assembly.GetName().Name |> Option.ofObj |> Option.defaultValue String.Empty

let coreLibrary: Assembly = typeof<obj>.Assembly
let contracts: Assembly = typeof<ITacticHost>.Assembly

/// The assemblies a tactic may reference, by simple name. The load context binds each to this exact instance.
let assemblies: Map<string, Assembly> =
    [ coreLibrary; contracts ] |> List.map (fun a -> simpleName a, a) |> Map.ofList

/// How the scan writes a type reference: `[assembly]Namespace.Name`.
let qualifiedName (assembly: string) (space: string) (name: string) : string =
    if String.IsNullOrEmpty space then $"[{assembly}]{name}" else $"[{assembly}]{space}.{name}"

let private typeName (reference: Type) : string =
    qualifiedName (simpleName reference.Assembly) (string reference.Namespace) reference.Name

let private signatureType (reference: Type) : SignatureType =
    if reference = typeof<Void> then SignatureType.Void
    elif reference = typeof<int32> then SignatureType.Int32
    elif reference = typeof<bool> then SignatureType.Boolean
    elif reference = typeof<string> then SignatureType.String
    else SignatureType.Contract(typeName reference, reference.IsValueType)

let private memberOf (method: MethodInfo) : ContractMember =
    { DeclaringType = method.DeclaringType |> Option.ofObj |> Option.map typeName |> Option.defaultValue String.Empty
      Name = method.Name
      Signature =
        { IsInstance = not method.IsStatic
          Returns = signatureType method.ReturnType
          Parameters = [ for p in method.GetParameters() -> signatureType p.ParameterType ] } }

let private statusMembers: ContractMember list =
    typeof<TacticStatus>.GetMethods()
    |> Array.filter (fun m -> m.IsStatic && (m.Name = "get_Succeeded" || m.Name = "HasSucceeded"))
    |> Array.map memberOf
    |> Array.toList

let private interfaceMembers (contract: Type) : ContractMember list =
    contract.GetMethods() |> Array.map memberOf |> Array.toList

/// Every method a tactic may call outside its own assembly.
let members: Set<ContractMember> =
    interfaceMembers typeof<ITacticHost> @ interfaceMembers typeof<ITacticMeter> @ statusMembers
    |> Set.ofList

let rootTypeName: string = typeName typeof<obj>
let meterTypeName: string = typeName typeof<ITacticMeter>

let private signatureTypes (signature: MemberSignature) : SignatureType list = signature.Returns :: signature.Parameters

/// The contract types that may appear in signatures.
let contractTypes: Set<SignatureType> =
    members
    |> Seq.collect (fun m -> signatureTypes m.Signature)
    |> Seq.append [ signatureType typeof<ITacticHost>; signatureType typeof<ITacticMeter> ]
    |> Seq.filter (fun t ->
        match t with
        | SignatureType.Contract _ -> true
        | SignatureType.Void
        | SignatureType.Int32
        | SignatureType.Boolean
        | SignatureType.String -> false)
    |> Set.ofSeq

/// The types a tactic may name: the contract types and `System.Object`, the base of its static class.
let typeReferences: Set<string> =
    contractTypes
    |> Seq.choose (fun t ->
        match t with
        | SignatureType.Contract(name, _) -> Some name
        | SignatureType.Void
        | SignatureType.Int32
        | SignatureType.Boolean
        | SignatureType.String -> None)
    |> Seq.append [ rootTypeName ]
    |> Set.ofSeq

/// The one signature a tactic method can have, entry or macro.
let tacticMethodSignature: MemberSignature =
    { IsInstance = false
      Returns = signatureType typeof<TacticStatus>
      Parameters = [ signatureType typeof<ITacticHost>; signatureType typeof<ITacticMeter> ] }
