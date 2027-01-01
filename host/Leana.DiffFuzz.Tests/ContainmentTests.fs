/// Nothing is written outside the output directory (docs/LLIR.md section 5 names each output after the
/// module).
module Leana.DiffFuzz.Tests.ContainmentTests

open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.X64
open Leana.DiffFuzz
open Leana.DiffFuzz.Tests.Harness
open Xunit

[<Literal>]
let private Untouched = "untouched"

/// Runs `body` with an output directory that has a neighbour, `victim`, where a link could lead.
let private withSandbox (body: string -> string -> Task<unit>) : Task<unit> =
    withDirectory (fun sandbox ->
        task {
            let output = Directory.CreateDirectory(Path.Combine(sandbox, "output")).FullName
            let victim = Path.Combine(sandbox, "victim")
            do! File.WriteAllTextAsync(victim, Untouched)
            do! body output victim
        })

/// The sandbox holds what it held before: nothing was made beside the output directory, and the file
/// a link leads to still reads the same.
let private assertContained (victim: string) : unit =
    let sandbox = string (Path.GetDirectoryName victim)

    let entries =
        Directory.GetFileSystemEntries sandbox
        |> Seq.map (fun path -> Path.GetRelativePath(sandbox, path))
        |> Seq.sort
        |> List.ofSeq

    Assert.Equal<string list>([ "output"; "victim" ], entries)
    Assert.Equal(Untouched, File.ReadAllText victim)

let private source = FlowTests.returningStatus

[<Theory>]
[<InlineData(".sbpf.so")>]
[<InlineData(".o")>]
[<InlineData(".so")>]
let ``a link where the dual-target build writes is refused and not followed`` (suffix: string) : Task =
    withSandbox (fun output victim ->
        task {
            let prefix = if suffix = ".so" then "lib" else ""
            let name = prefix + source.Name + suffix

            for target in [ victim; victim + "-absent" ] do
                let link = File.CreateSymbolicLink(Path.Combine(output, name), target)
                let! built = DualTarget.build output (validated source) CancellationToken.None
                let fault = OutputIsNotAFile link.FullName

                let expected =
                    if suffix = ".sbpf.so" then
                        SbpfOutputRefused fault
                    else
                        NativeBuildFailed(OutputRefused fault)

                Assert.Equal(Error expected, Result.map ignore built)
                assertContained victim
                link.Delete()
        })

[<Fact>]
let ``a link where the certificate goes is refused and not followed`` () : Task =
    withSandbox (fun output victim ->
        task {
            File.CreateSymbolicLink(Path.Combine(output, "smoke.kcert"), victim) |> ignore
            let config = config ()
            let tool = typeof<RunnerConfig>.Assembly.Location
            let arguments = [ tool; "--cross-target"; output ]
            let! reply = BoundedProcess.run config.Limits config.Dotnet arguments "" CancellationToken.None
            let reply = orFail reply
            Assert.Equal(ExitCode.NoResult, reply.ExitCode)
            Assert.Contains(nameof OutputIsNotAFile, reply.Errors)
            assertContained victim
        })
