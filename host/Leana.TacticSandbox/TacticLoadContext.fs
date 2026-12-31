namespace Leana.TacticSandbox

open System
open System.IO
open System.Reflection
open System.Runtime.Loader

/// Holds one tactic assembly. It can be unloaded, and it binds only the allowlisted assemblies.
type internal TacticLoadContext() =
    inherit AssemblyLoadContext(TacticShape.AssemblyName, isCollectible = true)

    /// Throws for anything else. Returning nothing would let the default context answer instead.
    override _.Load(name: AssemblyName) : Assembly | null =
        match Allowlist.assemblies.TryFind(string name.Name) with
        | Some assembly -> assembly
        | None -> raise (FileLoadException $"{name.Name} is not available to tactics")

    override _.LoadUnmanagedDll(name: string) : nativeint =
        raise (DllNotFoundException $"native library {name} is not available to tactics")
