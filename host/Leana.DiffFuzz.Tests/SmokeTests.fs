/// The dual-target smoke gate of docs/L3-PBO.md section 2.
module Leana.DiffFuzz.Tests.SmokeTests

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Xunit

[<Fact>]
let ``the smoke program gives the computed results on both targets`` () : Task =
    task {
        do!
            Reference.edgePairs
            |> List.map (fun (a, b) ->
                let account = SmokeProgram.account a b

                if b = 0UL then
                    account, Status SmokeProgram.DivisorIsZero
                else
                    account, Data(SmokeProgram.expected a b))
            |> agree SmokeProgram.source
    }

[<Fact>]
let ``the smoke certificate passes Stages 1 to 4, says no more, and binds the program`` () : Task =
    task {
        do!
            withDirectory (fun directory ->
                task {
                    let! built = build directory SmokeProgram.source
                    let certificate = Path.Combine(directory, "smoke.kcert")
                    let bytes = CertificateDraft.encode built |> orFail
                    do! File.WriteAllBytesAsync(certificate, bytes)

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
    }
