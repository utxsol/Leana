namespace Leana.TacticSandbox

open System.Reflection.Metadata
open System.Reflection.Metadata.Ecma335

/// One thing the metadata scan found that is not on the allowlist.
[<RequireQualifiedAccess>]
type GateViolation =
    /// The image is larger than the limit.
    | ImageTooLarge of bytes: int
    /// The bytes are not a well-formed managed PE file.
    | MalformedImage of detail: string
    /// A PE or CLI header asks for something other than plain IL.
    | ForbiddenHeader of detail: string
    /// A metadata stream is unknown, repeated or uncompressed.
    | ForbiddenStream of name: string
    /// A metadata table that tactics never need has rows, such as `ImplMap` for P/Invoke.
    | ForbiddenTable of table: TableIndex
    | ForbiddenAssemblyReference of name: string
    | ForbiddenTypeReference of name: string
    | ForbiddenMemberReference of name: string
    | ForbiddenTypeDefinition of name: string * detail: string
    | ForbiddenMethod of name: string * detail: string
    /// A signature uses an element type other than the few contract types.
    | ForbiddenSignature of owner: string * detail: string
    | ForbiddenOpcode of methodName: string * opcode: ILOpCode
    | ForbiddenOperand of methodName: string * offset: int
    /// A backward branch does not burn fuel first.
    | UnfueledBackEdge of methodName: string * offset: int
    /// A method does not count its own call depth and fuel.
    | UnguardedCall of methodName: string * detail: string

/// Which layer of the pre-JIT gate refused an assembly, and why.
[<RequireQualifiedAccess>]
type GateRejection =
    /// The allowlist scan of headers, metadata, signatures and opcodes.
    | MetadataScan of violations: GateViolation list
    /// Microsoft's IL verifier.
    | IlVerify of errors: string list
