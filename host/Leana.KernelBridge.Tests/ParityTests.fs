/// Full Stage 1-4 parity over the whole corpus, across the three execution paths of LSEC-QA
/// section 2: the in-process Custard F# extraction, the C11 kernel behind the host bridge, and the
/// standalone leana-verify CLI linked with the same C11 kernel. Every fixture must return one
/// identical status word on all three paths — with its harness-scheduled short-scratch run
/// matching the manifest too — and no verdict may depend on what scratch held on entry. Any
/// mismatch or divergence fails the suite loudly and is written to the parity evidence.
module Leana.KernelBridge.Tests.ParityTests

open System
open System.IO
open Leana.Corpus
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.Wire
open Leana.Wire.Tests
open Leana.Wire.Tests.Repository
open Xunit

/// Where the evidence is written, for LSEC-QA section 2 and the LTCB-AUDIT 5C parity checklist
/// item: `qa-evidence/parity/` under `LEANA_EVIDENCE_DIR`, by default the ignored
/// `artifacts/evidence/`. A relative setting is relative to the repository root.
let private evidenceDirectory: string =
    let repositoryRoot = Path.Combine(__SOURCE_DIRECTORY__, "..", "..")

    let root =
        match Environment.GetEnvironmentVariable "LEANA_EVIDENCE_DIR" |> Option.ofObj with
        | None
        | Some "" -> Path.Combine("artifacts", "evidence")
        | Some configured -> configured

    Path.GetFullPath(Path.Combine(repositoryRoot, root, "qa-evidence", "parity"))

/// LSEC-QA G1 asks for at least 50 parity fixtures; the corpus is far larger. Checked here so a
/// corpus accident cannot silently shrink the parity basin.
[<Literal>]
let private MinimumFixtures = 50

let private hex (status: uint32) : string = $"0x%04X{status}"

let private certificateFixtures: Fixture list =
    Repository.fixtures |> List.filter (fun fixture -> not fixture.Entry.Kind.IsHostScenario)

/// What a fixture must give when the host honors the scratch contract: a short-scratch fixture
/// then gives its masked code, the one the same file gives with all the scratch it asks for.
let private sufficientExpected (fixture: Fixture) : uint32 =
    match fixture.Entry.Kind with
    | ShortScratchFile -> fixture.Entry.Masked |> ValueOption.defaultValue fixture.Entry.Expected
    | CertificateFile
    | HostScenario -> fixture.Entry.Expected

/// The verdicts of one fixture on the two bridge paths and the tool path.
type private FixtureRuns =
    { BridgeFull: (uint32 * uint32) list
      BridgeShort: (uint32 * uint32) list
      Tool: Result<uint32, string> }

/// Every way the harness can run a fixture. Each run gets its own input copy and its own scratch
/// buffer, so a kernel that wrongly writes to its input, or reads a scratch that is not its own,
/// shows up as a divergence or a fill dependence between two runs of the same fixture.
let private runsOf (pair: KernelPair) (transcript: TextWriter) (fixture: Fixture) : FixtureRuns =
    let runs fill =
        CorpusHarness.statusWith pair.InProcess fill fixture,
        CorpusHarness.statusWith pair.Native fill fixture

    let sized fill =
        CorpusHarness.statusSized pair.InProcess fill fixture,
        CorpusHarness.statusSized pair.Native fill fixture

    { BridgeShort = CorpusHarness.scratchFills |> List.map runs
      BridgeFull = CorpusHarness.scratchFills |> List.map sized
      Tool = ToolHarness.run transcript KernelArtifacts.toolPath (fixturePath fixture) }

/// Judges one fixture's runs against the manifest and against each other.
type private Findings =
    { Mismatches: (string * string) list
      Divergences: (string * string) list
      Lines: string list }

    static member Empty: Findings = { Mismatches = []; Divergences = []; Lines = [] }

let private examine (fixture: Fixture) (runs: FixtureRuns) (state: Findings) : Findings =
    let want = sufficientExpected fixture
    let shortWant = fixture.Entry.Expected
    let id = fixture.Entry.Id
    let inProcess, native = List.head runs.BridgeFull

    let bridgeFailures =
        [ for (fsharp, c11) in runs.BridgeShort do
              if fsharp <> shortWant then
                  id, $"f# with the harness's short scratch: manifest {hex shortWant}, got {hex fsharp}"

              if c11 <> shortWant then
                  id, $"C11 with the harness's short scratch: manifest {hex shortWant}, got {hex c11}"

          for (fsharp, c11) in runs.BridgeFull do
              if fsharp <> want then
                  id, $"f# with all the scratch asked for: manifest {hex want}, got {hex fsharp}"

              if c11 <> want then
                  id, $"C11 with all the scratch asked for: manifest {hex want}, got {hex c11}" ]

    let divergences =
        [ for (fsharp, c11) in runs.BridgeShort do
              if fsharp <> c11 then
                  id, $"short scratch: in-process {hex fsharp}, C11 {hex c11}"

          for (fsharp, c11) in runs.BridgeFull do
              if fsharp <> c11 then
                  id, $"full scratch: in-process {hex fsharp}, C11 {hex c11}" ]

    let toolMismatch =
        match runs.Tool with
        | Ok status when status = want -> []
        | Ok status -> [ id, $"leana-verify: manifest {hex want}, got {hex status}" ]
        | Error message -> [ id, $"leana-verify: {message}" ]

    let toolWord = match runs.Tool with Ok status -> hex status | Error _ -> "error"

    let line =
        $"{id}  manifest {hex want} | short-scratch {hex shortWant} | f# {hex inProcess} | C11 {hex native} | tool {toolWord}"

    { Mismatches = state.Mismatches @ bridgeFailures @ toolMismatch
      Divergences = state.Divergences @ divergences
      Lines = state.Lines @ [ line ] }

/// One full sweep: every fixture, every path, every scratch fill.
let private sweep () : Findings =
    use native = KernelArtifacts.loadKernel ()

    let pair: KernelPair =
        { InProcess = ExtractedKernel() :> IKernel
          Native = native :> IKernel }

    use toolTranscript = new StringWriter()

    let state =
        certificateFixtures
        |> List.fold (fun state fixture -> examine fixture (runsOf pair toolTranscript fixture) state) Findings.Empty

    let header = [
        "Stage 1-4 corpus parity: Custard F# in process, C11 behind the bridge, standalone leana-verify"
        $"one verdict line per fixture: the manifest word, then the three paths agree on it"
        $"{certificateFixtures.Length} fixtures, {CorpusHarness.scratchFills.Length} scratch fills each on both bridge paths, \
{state.Divergences.Length} F#-vs-C11 divergences, {state.Mismatches.Length} manifest mismatches"
    ]

    Directory.CreateDirectory evidenceDirectory |> ignore

    File.WriteAllLines(
        Path.Combine(evidenceDirectory, "parity-table.txt"),
        [ yield! header
          yield! state.Lines ])

    File.WriteAllText(
        Path.Combine(evidenceDirectory, "leana-verify-transcript.txt"),
        toolTranscript.ToString())

    state

[<Fact>]
let ``every fixture gives one status word on all three execution paths, on every scratch fill`` () =
    let state = sweep ()
    Assert.True(certificateFixtures.Length >= MinimumFixtures, "the parity corpus has shrunk below the G1 minimum of 50")
    Assert.True(List.isEmpty state.Mismatches, String.Join(Environment.NewLine, state.Mismatches))
    Assert.True(List.isEmpty state.Divergences, String.Join(Environment.NewLine, state.Divergences))
