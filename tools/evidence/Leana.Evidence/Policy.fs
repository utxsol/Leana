namespace Leana.Evidence

open System
open System.Threading

type ToolPolicy =
    { Name: string
      Executable: string
      VersionArguments: string list }

/// Evidence produced by a command. A required output is a file, or a directory with a trailing
/// slash that must hold at least one file; paths are relative to the evidence directory.
type CommandClass =
    { Name: string
      Command: string list
      BundleRoot: string
      RequiredOutputs: string list }

/// Evidence that is a signed-off report instead of a command.
type AttestedClass = { Name: string }

type TrackedFiles =
    { Source: string
      Suffix: string
      Destination: string }

type GatePolicy =
    { Name: string
      Approvable: bool
      Classes: string list }

/// A reviewed exception to one scan rule: exactly this text in this file, or below this directory
/// when the path ends with a slash. The text must not be a secret, because this file is public.
type ScanAllowance =
    { Rule: string
      Path: string
      Text: string
      Reason: string }

type Policy =
    { SchemaVersion: int
      RequiredStores: string list
      ScanAllowances: ScanAllowance list
      SpecTag: string
      Specs: string list
      Pins: string list
      Tools: ToolPolicy list
      CommandClasses: CommandClass list
      AttestedClasses: AttestedClass list
      TrackedFiles: TrackedFiles list
      Gates: GatePolicy list }

module Policy =

    [<Literal>]
    let RelativePath = "tools/evidence/policy.json"

    /// No policy can ask for less than a copy and its backup.
    [<Literal>]
    let private MinimumStores = 2

    [<Literal>]
    let private DigestLength = 64

    let private repeated (names: string list) : string list =
        names |> List.countBy id |> List.filter (fun (_, count) -> count > 1) |> List.map fst

    let private classNames (policy: Policy) : string list =
        (policy.CommandClasses |> List.map _.Name) @ (policy.AttestedClasses |> List.map _.Name)

    let private isOutputPath (path: string) : bool =
        Files.isSafeRelativePath (if path.EndsWith '/' then path[.. path.Length - 2] else path)

    let private faults (policy: Policy) : string list =
        let known = classNames policy
        let gates = policy.Gates |> List.map _.Name

        [ if (List.distinct policy.RequiredStores).Length < MinimumStores then
              $"fewer than {MinimumStores} stores are required"
          if policy.Tools.IsEmpty then
              "no tool is recorded"
          for allowance in policy.ScanAllowances do
              if String.IsNullOrWhiteSpace allowance.Reason || allowance.Text = "" then
                  $"the allowance for '{allowance.Path}' needs a text and a reason"
          for name in repeated policy.RequiredStores do
              $"store '{name}' is required twice"
          for name in known @ gates @ policy.RequiredStores do
              if not (Files.isName name) then
                  $"'{name}' is not a valid name"
          for name in repeated known @ repeated gates do
              $"'{name}' is defined twice"
          for gate in policy.Gates do
              if gate.Classes.IsEmpty then
                  $"gate '{gate.Name}' requires nothing"

              for name in List.except known gate.Classes do
                  $"gate '{gate.Name}' requires unknown class '{name}'"

              for name in repeated gate.Classes do
                  $"gate '{gate.Name}' lists class '{name}' twice"
          for evidence in policy.CommandClasses do
              if evidence.Command.IsEmpty then
                  $"class '{evidence.Name}' has no command"

              if evidence.RequiredOutputs.IsEmpty then
                  $"class '{evidence.Name}' requires no output"

              for path in evidence.BundleRoot :: evidence.RequiredOutputs do
                  if not (isOutputPath path) then
                      $"class '{evidence.Name}' has the unsafe path '{path}'" ]

    let private validate (policy: Policy) : Result<Policy, EvidenceError> =
        match faults policy with
        | [] -> Schema.requireVersion RelativePath policy.SchemaVersion |> Result.map (fun () -> policy)
        | reasons -> Error(InvalidDocument(RelativePath, String.Join("; ", reasons)))

    let parse (bytes: byte[]) : Result<Policy, EvidenceError> =
        Json.parse<Policy> RelativePath bytes |> Result.bind validate

    let read (path: string) (cancel: CancellationToken) : TaskResult<Policy> =
        taskResult {
            let! policy = Json.read<Policy> path cancel
            return! validate policy
        }

    let private find (kind: string) (name: string) (nameOf: 'T -> string) (items: 'T list) : Result<'T, EvidenceError> =
        match items |> List.tryFind (fun item -> nameOf item = name) with
        | Some item -> Ok item
        | None -> Error(InvalidArgument $"the policy has no {kind} '{name}'")

    let gate (name: string) (policy: Policy) : Result<GatePolicy, EvidenceError> =
        find "gate" name (fun (gate: GatePolicy) -> gate.Name) policy.Gates

    let commandClass (name: string) (policy: Policy) : Result<CommandClass, EvidenceError> =
        find "command class" name (fun (evidence: CommandClass) -> evidence.Name) policy.CommandClasses

    let attestedClass (name: string) (policy: Policy) : Result<AttestedClass, EvidenceError> =
        find "attested class" name (fun (evidence: AttestedClass) -> evidence.Name) policy.AttestedClasses

    let coveredBy (outputPath: string) (requirement: string) : bool =
        if requirement.EndsWith '/' then
            outputPath.StartsWith(requirement, StringComparison.Ordinal)
        else
            outputPath = requirement

    let private isToolDigest (tool: ToolRecord) : bool =
        tool.Sha256.Length = DigestLength
        && Seq.forall Char.IsAsciiHexDigitLower tool.Sha256
        && not (String.IsNullOrWhiteSpace tool.Version)

    let private toolFindings (tools: ToolPolicy list) (name: string) (recorded: ToolRecord list) : string list =
        let expected = tools |> List.map (fun tool -> tool.Name, tool.Executable)

        [ if (recorded |> List.map (fun tool -> tool.Name, tool.Executable)) <> expected then
              $"{name}: not recorded with the policy's tools"
          if not (List.forall isToolDigest recorded) then
              $"{name}: a recorded tool has no digest or version" ]

    let private runFindings
        (policy: Policy)
        (committedAt: DateTimeOffset)
        (evidence: CommandClass)
        (run: RunRecord)
        : string list =
        [ if run.Command <> evidence.Command then
              $"{evidence.Name}: ran a different command than the policy names"
          if run.ExitCode <> 0 then
              $"{evidence.Name}: the command exited with {run.ExitCode}"
          yield! toolFindings policy.Tools evidence.Name run.Toolchain
          if run.StartedAt < committedAt then
              $"{evidence.Name}: started before its commit existed"
          if run.FinishedAt < run.StartedAt then
              $"{evidence.Name}: finished before it started"
          if run.Stdout.Bytes = 0L then
              $"{evidence.Name}: the log is empty"
          for requirement in evidence.RequiredOutputs do
              let isMet (output: FileDigest) = output.Bytes > 0L && coveredBy output.Path requirement

              if not (List.exists isMet run.Outputs) then
                  $"{evidence.Name}: missing or empty output '{requirement}'" ]

    let private attestationFindings (name: string) (item: Attestation) : string list =
        [ if not item.Accepted then
              $"{name}: the attestation is a rejection"
          if String.IsNullOrWhiteSpace item.Author then
              $"{name}: the attestation names no author"
          if item.Report.Bytes = 0L then
              $"{name}: the report is empty" ]

    /// Everything the gate still lacks, given the records of one commit.
    let findings
        (policy: Policy)
        (gate: GatePolicy)
        (commit: string)
        (committedAt: DateTimeOffset)
        (runs: RunRecord list)
        (attestations: Attestation list)
        : string list =
        let commandFindings (evidence: CommandClass) =
            match runs |> List.tryFind (fun run -> run.Class = evidence.Name) with
            | None -> [ $"{evidence.Name}: no recorded run" ]
            | Some run when run.Commit <> commit -> [ $"{evidence.Name}: recorded at commit {run.Commit}" ]
            | Some run -> runFindings policy committedAt evidence run

        let attestedFindings (evidence: AttestedClass) =
            match attestations |> List.tryFind (fun item -> item.Class = evidence.Name) with
            | None -> [ $"{evidence.Name}: no attestation" ]
            | Some item when item.Commit <> commit -> [ $"{evidence.Name}: attests commit {item.Commit}" ]
            | Some item -> attestationFindings evidence.Name item

        let isRequired name = List.contains name gate.Classes

        [ for evidence in policy.CommandClasses do
              if isRequired evidence.Name then
                  yield! commandFindings evidence
          for evidence in policy.AttestedClasses do
              if isRequired evidence.Name then
                  yield! attestedFindings evidence ]
