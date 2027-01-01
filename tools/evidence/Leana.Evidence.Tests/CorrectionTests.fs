/// A correction is a higher revision that names what it corrects, and what it names must exist.
module Leana.Evidence.Tests.CorrectionTests

open System.Threading.Tasks
open Leana.Evidence
open Leana.Evidence.Approval
open Leana.Evidence.Tests.ApprovalTests
open Xunit

let private collectRevision (case: Case) (revision: int) (sha256: string) : Task<Case> =
    task {
        let repository = case.Repository

        let correction =
            { Revision = Schema.FirstRevision
              BundleSha256 = sha256
              Reason = "The first run used the wrong corpus." }

        let request =
            { Sample.request repository "gate" $"revision-{revision}-{sha256[..7]}" with
                Revision = revision
                Corrects = Some correction }

        let! collected =
            Collection.collect repository.Workspace Sample.policy Sample.identity request Sample.none |> Expect.ok

        return openCase repository collected
    }

[<Fact>]
let ``a higher revision that names nothing is refused`` () =
    withCase (fun case ->
        task {
            do!
                Forge.replace case.Collected (fun manifest ->
                    { manifest with Revision = 2; Corrects = None }, id)

            do! upload case.Session "primary" Sample.none |> Expect.finding Schema.CorrectionRule
            let! record = Verification.readRecord case.Session.Directory Sample.none |> Expect.ok
            let bundle = System.IO.Path.Combine(case.Session.Directory, record.Reference.Bundle.Path)

            let! fault =
                Verification.verify Bundle.standardLimits record bundle bundle Sample.none |> Expect.fault

            Assert.Equal(ReferenceMismatch Schema.CorrectionRule, fault)
        })

[<Fact>]
let ``a correction is accepted only when a store holds what it names`` () =
    withCase (fun case ->
        task {
            let sha256 = case.Collected.Record.Reference.Bundle.Sha256
            let! corrected = collectRevision case 2 sha256
            let refused (subject: Case) =
                upload subject.Session "primary" Sample.none |> Expect.finding "which this revision says it corrects"

            do! refused corrected
            let! _ = upload case.Session "backup" Sample.none |> Expect.ok
            let! misnamed = collectRevision case 2 (String.replicate 64 "0")
            do! refused misnamed
            do! uploadAll corrected
            do! validateAll corrected
            do! recordUserApproval corrected
            do! publishAll corrected
            let! destination = approve corrected.Session Sample.none |> Expect.ok
            Assert.EndsWith("r2", destination)
        })
