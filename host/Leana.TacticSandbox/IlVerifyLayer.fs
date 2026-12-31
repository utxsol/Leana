/// The second gate layer: Microsoft's IL verifier, run on the raw bytes. Nothing is loaded.
module internal Leana.TacticSandbox.IlVerifyLayer

open System
open System.Collections.Immutable
open System.IO
open System.Reflection
open System.Reflection.Metadata
open System.Reflection.PortableExecutable
open ILVerify
open Leana.TacticContracts

let private openTrusted (assembly: Assembly) : PEReader =
    new PEReader(File.OpenRead assembly.Location, PEStreamOptions.PrefetchEntireImage)

/// The verifier may look into the allowlisted assemblies and the ones those are built on.
let private trustedImages: Lazy<Map<string, PEReader>> =
    lazy
        (let facade = Assembly.Load(AssemblyName "System.Runtime")

         [ typeof<obj>.Assembly; facade; typeof<ITacticHost>.Assembly; typeof<option<int>>.Assembly ]
         |> List.map (fun assembly -> string (assembly.GetName().Name), openTrusted assembly)
         |> Map.ofList)

type private TrustedResolver() =
    interface IResolver with
        member _.ResolveAssembly(name: AssemblyNameInfo) : PEReader =
            match trustedImages.Value.TryFind name.Name with
            | Some image -> image
            | None -> raise (FileNotFoundException $"{name.Name} is not available to tactics")

        member _.ResolveModule(_: AssemblyNameInfo, fileName: string) : PEReader =
            raise (FileNotFoundException $"module {fileName} is not available to tactics")

let private describe (result: VerificationResult) : string = $"{result.Code}: {result.Message}"

let private verify (bytes: ImmutableArray<byte>) : string list =
    use image = new PEReader(bytes)
    let options = VerifierOptions(SanityChecks = true, IncludeMetadataTokensInErrorMessages = true)
    let verifier = Verifier(TrustedResolver(), options)
    verifier.SetSystemModuleName(AssemblyNameInfo(string (typeof<obj>.Assembly.GetName().Name)))

    [ for handle in image.GetMetadataReader().TypeDefinitions do
          yield! verifier.Verify(image, handle, true) |> Seq.map describe ]

/// Lists the verification errors of an image. An empty list means the layer accepts it.
let check (bytes: ImmutableArray<byte>) : string list =
    try
        verify bytes
    with error ->
        // Fail closed: the verifier throws several unrelated exception types on references it cannot resolve.
        [ $"{error.GetType().Name}: {error.Message}" ]
