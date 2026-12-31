/// The one shape every tactic assembly has. The emitter produces it and the gate accepts nothing else.
module internal Leana.TacticSandbox.TacticShape

open System.Reflection

[<Literal>]
let AssemblyName = "Leana.GeneratedTactic"

[<Literal>]
let TypeName = "GeneratedTactic"

[<Literal>]
let EntryName = "Run"

/// A static class: no instances, so no constructors, finalizers or virtual methods.
let TypeFlags: TypeAttributes =
    TypeAttributes.Public ||| TypeAttributes.Abstract ||| TypeAttributes.Sealed

let MethodFlags: MethodAttributes =
    MethodAttributes.Public ||| MethodAttributes.Static ||| MethodAttributes.HideBySig
