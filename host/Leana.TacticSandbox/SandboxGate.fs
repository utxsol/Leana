namespace Leana.TacticSandbox

open System.Collections.Immutable
open System.IO

/// The pre-JIT gate. Generated tactics go through it like any other bytes.
module SandboxGate =

    /// The bytes of an assembly that passed every layer. Only `admit` can make one, and only
    /// one of these can be loaded.
    type AdmittedAssembly = private Admitted of ImmutableArray<byte>

    let internal openImage (Admitted bytes) : MemoryStream = new MemoryStream(bytes.AsSpan().ToArray(), false)

    /// Runs the metadata scan, then ILVerify, on a private copy of the bytes.
    let internal admit (limits: SandboxLimits) (image: byte[]) : Result<AdmittedAssembly, GateRejection> =
        let bytes = ImmutableArray.Create<byte>(image)

        match MetadataScan.check limits bytes with
        | [] ->
            match IlVerifyLayer.check bytes with
            | [] -> Ok(Admitted bytes)
            | errors -> Error(GateRejection.IlVerify errors)
        | violations -> Error(GateRejection.MetadataScan violations)

    /// Says whether the gate accepts some bytes. It never loads them, and no public API loads outside bytes.
    let inspect (limits: SandboxLimits) (image: byte[]) : Result<unit, GateRejection> =
        admit limits image |> Result.map ignore
