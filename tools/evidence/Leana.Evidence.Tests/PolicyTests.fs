/// The committed policy, and what a policy may not say.
module Leana.Evidence.Tests.PolicyTests

open System.IO
open Leana.Evidence
open Xunit

let private repositoryRoot: string =
    Path.GetFullPath(Path.Combine(__SOURCE_DIRECTORY__, "..", "..", ".."))

let private readCommitted () =
    Policy.read (Path.Combine(repositoryRoot, Policy.RelativePath)) Sample.none |> Expect.ok

[<Fact>]
let ``the kernel class requires a transcript for every kernel module`` () =
    task {
        let! policy = readCommitted ()
        let! kernel = task { return Policy.commandClass "kernel" policy } |> Expect.ok

        let modules =
            Directory.GetFiles(Path.Combine(repositoryRoot, "kernel"), "*.fst")
            |> Array.map (fun file -> "kernel-proofs/" + FileInfo(file).Name.Replace(".fst", ".log"))

        Assert.NotEmpty modules
        Assert.Empty(modules |> Seq.except kernel.RequiredOutputs)
    }

[<Fact>]
let ``the specs in the policy are all the specs in docs`` () =
    task {
        let! policy = readCommitted ()

        let specs =
            Directory.GetFiles(Path.Combine(repositoryRoot, "docs"), "*.md")
            |> Array.map (fun file -> $"docs/{FileInfo(file).Name}")

        Assert.Equal<Set<string>>(Set.ofArray specs, Set.ofList policy.Specs)
    }

[<Fact>]
let ``G1 needs every evidence class and the rehearsal can never be approved`` () =
    task {
        let! policy = readCommitted ()
        let! gate = task { return Policy.gate "g1" policy } |> Expect.ok
        let! rehearsal = task { return Policy.gate "rehearsal" policy } |> Expect.ok

        let all =
            (policy.CommandClasses |> List.map _.Name) @ (policy.AttestedClasses |> List.map _.Name)

        Assert.Equal<Set<string>>(Set.ofList all, Set.ofList gate.Classes)
        Assert.True gate.Approvable
        Assert.False rehearsal.Approvable
    }

[<Fact>]
let ``the committed scan allowances excuse the test name and no other host`` () =
    task {
        let! policy = readCommitted ()

        let scan (line: string) =
            let bytes = System.Text.Encoding.UTF8.GetBytes line
            Scan.document Sample.identity policy.ScanAllowances "audit/runs/parity/stdout.log" bytes Sample.none

        do! scan "Passed Leana.Codegen.X64.Tests.CompilerTests.internal functions are local" |> Expect.ok
        for host in [ "db1.corp."; "vault.prod.CompilerTests."; "vault.prod.Leana.Codegen.X64.Tests.CompilerTests." ] do
            let! other = scan ("connected to " + host + "internal") |> Expect.error
            Assert.True other.IsSensitiveData
    }

let private withFirstClass (change: CommandClass -> CommandClass) : Policy =
    { Sample.policy with
        CommandClasses = change Sample.policy.CommandClasses.Head :: Sample.policy.CommandClasses.Tail }

let private withFirstGate (change: GatePolicy -> GatePolicy) : Policy =
    { Sample.policy with
        Gates = change Sample.policy.Gates.Head :: Sample.policy.Gates.Tail }

[<Fact>]
let ``a policy that is contradictory, empty or unsafe is refused`` () =
    let faulty =
        [ withFirstClass (fun evidence -> { evidence with Name = "../x" })
          withFirstClass (fun evidence -> { evidence with Name = "fuzz" })
          withFirstClass (fun evidence -> { evidence with Command = [] })
          withFirstClass (fun evidence -> { evidence with RequiredOutputs = [] })
          withFirstClass (fun evidence -> { evidence with RequiredOutputs = [ "../x" ] })
          withFirstClass (fun evidence -> { evidence with BundleRoot = "/audit" })
          withFirstGate (fun gate -> { gate with Classes = [] })
          { Sample.policy with RequiredStores = [ "primary" ] }
          { Sample.policy with RequiredStores = [ "primary"; "primary" ] }
          { Sample.policy with RequiredStores = [] }
          { Sample.policy with Tools = [] }
          withFirstGate (fun gate -> { gate with Classes = [ "proofs"; "unknown" ] })
          withFirstGate (fun gate -> { gate with Classes = [ "proofs"; "proofs" ] })
          { Sample.policy with SchemaVersion = Schema.Version + 1 } ]

    Assert.True(Result.isOk (Policy.parse (Json.serialize Sample.policy)))
    Assert.All(faulty, fun policy -> Assert.True(Result.isError (Policy.parse (Json.serialize policy))))
