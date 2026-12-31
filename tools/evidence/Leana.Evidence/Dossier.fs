/// The records that turn a verified candidate into an accepted gate: one validation per required
/// store and the project owner's approval. They sit beside the manifest, never inside the bundle.
module Leana.Evidence.Dossier

open System
open System.IO
open System.Threading
open Leana.Evidence.Stores
open Leana.Evidence.Verification

[<Literal>]
let ApprovalFile = "approval.json"

let validationFile (store: string) : string = $"validation-{store}.json"

type Dossier =
    { Validations: StoreValidation list
      Approval: UserApproval option }

let private readOptional<'T when 'T: not struct and 'T: not null>
    (path: string)
    (cancel: CancellationToken)
    : TaskResult<'T option> =
    taskResult {
        if File.Exists path then
            let! value = Json.read<'T> path cancel
            return Some value
        else
            return None
    }

let read (directory: string) (stores: string list) (cancel: CancellationToken) : TaskResult<Dossier> =
    taskResult {
        let! validations =
            stores
            |> TaskResult.traverse (fun store ->
                readOptional<StoreValidation> (Path.Combine(directory, validationFile store)) cancel)

        let! approval = readOptional<UserApproval> (Path.Combine(directory, ApprovalFile)) cancel

        return
            { Validations = List.choose id validations
              Approval = approval }
    }

/// What a validation and an approval must name to be about this very bundle.
let private subject (reference: ArchiveReference) =
    reference.Gate, reference.Commit, reference.Revision, reference.Bundle.Sha256, reference.ManifestSha256

let private validationFindings
    (reference: ArchiveReference)
    (dossier: Dossier)
    (store: IEvidenceStore)
    : string list =
    match dossier.Validations |> List.tryFind (fun item -> item.Store = store.Name) with
    | None -> [ $"store '{store.Name}': no independent validation" ]
    | Some item ->
        let named = item.Gate, item.Commit, item.Revision, item.BundleSha256, item.ManifestSha256

        [ if item.SchemaVersion <> Schema.Version then
              $"store '{store.Name}': unsupported validation schema"
          if not item.Passed then
              $"store '{store.Name}': the validation failed"
          if named <> subject reference then
              $"store '{store.Name}': the validation is about another bundle"
          if item.Location <> store.Location then
              $"store '{store.Name}': the validation is about another location"
          if String.IsNullOrWhiteSpace item.Reviewer then
              $"store '{store.Name}': the validation names no reviewer" ]

let private approvalFindings (reference: ArchiveReference) (dossier: Dossier) : string list =
    match dossier.Approval with
    | None -> [ "no recorded user approval" ]
    | Some item ->
        let named = item.Gate, item.Commit, item.Revision, item.BundleSha256, item.ManifestSha256

        [ if item.SchemaVersion <> Schema.Version then
              "unsupported approval schema"
          if named <> subject reference then
              "the user approval is about another bundle"
          if String.IsNullOrWhiteSpace item.ApprovedBy || String.IsNullOrWhiteSpace item.Reference then
              "the user approval names no approver or reference" ]

let requireValidations
    (reference: ArchiveReference)
    (stores: IEvidenceStore list)
    (dossier: Dossier)
    : Result<unit, EvidenceError> =
    let findings = List.collect (validationFindings reference dossier) stores
    Check.require findings.IsEmpty (MissingEvidence findings)

/// Requires a passing validation of this bundle in every given store, and the user's approval of it.
let require (reference: ArchiveReference) (stores: IEvidenceStore list) (dossier: Dossier) : Result<unit, EvidenceError> =
    let findings =
        List.collect (validationFindings reference dossier) stores
        @ approvalFindings reference dossier

    Check.require findings.IsEmpty (MissingEvidence findings)

let createApproval (record: GateRecord) (approvedBy: string) (reference: string) : UserApproval =
    { SchemaVersion = Schema.Version
      Gate = record.Reference.Gate
      Commit = record.Reference.Commit
      Revision = record.Reference.Revision
      BundleSha256 = record.Reference.Bundle.Sha256
      ManifestSha256 = record.Reference.ManifestSha256
      ApprovedBy = approvedBy
      ApprovedOn = DateOnly.FromDateTime DateTime.UtcNow
      Reference = reference }
