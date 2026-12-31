/// The dual-target smoke gate of docs/L3-PBO.md section 2.
module Leana.DiffFuzz.Tests.SmokeTests

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.X64
open Leana.Frontend
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Xunit

let private cases: (byte array * Expected) list =
    Reference.edgePairs
    |> List.map (fun (a, b) ->
        let account = SmokeProgram.account a b

        if b = 0UL then
            account, Status SmokeProgram.DivisorIsZero
        else
            account, Data(SmokeProgram.expected a b))

[<Fact>]
let ``the smoke program, compiled from source, gives the computed results on both targets`` () : Task =
    task { do! agreeValidated (orFail (SmokeProgram.compile ())) cases }

[<Fact>]
let ``the same computation with its constant in read-only data gives the same results`` () : Task =
    task { do! agree RodataProgram.source cases }

/// Checks a program's certificate alone and with the program, using both builds of leana-verify.
let private certificateIsAccepted (program: ValidatedModule) : Task<unit> =
    withDirectory (fun directory ->
        task {
            let! built = buildValidated directory program
            let certificate = Path.Combine(directory, "smoke.kcert")
            do! File.WriteAllBytesAsync(certificate, CertificateDraft.encode built |> orFail)

            for verifier in verifiers () do
                for arguments in [ [ certificate ]; [ certificate; built.SbpfFile ] ] do
                    let! reply = BoundedProcess.run (config ()).Limits verifier arguments "" CancellationToken.None
                    let reply = orFail reply
                    Assert.Equal((0, ""), (reply.ExitCode, reply.Errors))
                    Assert.StartsWith("0x0000 OK_VERIFIED: Stages 1 to 4 passed.\n", reply.Output)
                    Assert.Contains("NOT CHECKED: Stage 5", reply.Output)
                    Assert.Contains("the program is not certified", reply.Output)
                    Assert.Equal(arguments.Length = 2, reply.Output.Contains "ELF BINDING:")
        })

[<Fact>]
let ``the smoke certificates pass Stages 1 to 4, say no more, and bind the program`` () : Task =
    task {
        do! certificateIsAccepted (orFail (SmokeProgram.compile ()))
        do! certificateIsAccepted (validated RodataProgram.source)
    }

/// Loading a library with this function once ran it, with whatever its argument register held.
[<Theory>]
[<InlineData("_init")>]
[<InlineData("_fini")>]
[<InlineData("_GLOBAL_OFFSET_TABLE_")>]
let ``source cannot name a function that would run on load`` (name: string) =
    let source = $"export def {name} (@1 r : LinearRegion 8 RW) : LinearRegion 8 RW := store_u64 r 0 7"
    let outcome = Compiler.compile source |> orFail |> X64Compiler.compile
    Assert.Equal(Error(ReservedSymbolName name), Result.map ignore outcome)
