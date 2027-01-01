module Leana.Evidence.Tests.Expect

open System.Threading.Tasks
open Leana.Evidence
open Xunit

let ok (work: TaskResult<'T>) : Task<'T> =
    task {
        match! work with
        | Ok value -> return value
        | Error error -> return failwith $"unexpected error: {EvidenceError.describe error}"
    }

let error (work: TaskResult<'T>) : Task<EvidenceError> =
    task {
        match! work with
        | Ok _ -> return failwith "the operation succeeded instead of failing"
        | Error error -> return error
    }

/// The fault of a rejected bundle.
let fault (work: TaskResult<'T>) : Task<BundleFault> =
    task {
        match! error work with
        | RejectedBundle(_, fault) -> return fault
        | other -> return failwith $"not a rejected bundle: {EvidenceError.describe other}"
    }

/// Fails unless the evidence is reported incomplete with a finding that contains the text.
let finding (text: string) (work: TaskResult<'T>) : Task<unit> =
    task {
        match! error work with
        | MissingEvidence findings -> Assert.Contains(findings, fun (line: string) -> line.Contains text)
        | other -> failwith $"not missing evidence: {EvidenceError.describe other}"
    }
