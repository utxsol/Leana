/// Runs any `IKernel` over the corpus. The real kernels of Window 1B are passed in here.
module Leana.KernelBridge.Tests.CorpusHarness

open Leana.Corpus
open Leana.KernelBridge
open Leana.Wire
open Leana.Wire.Tests

/// A fixture id and what went wrong with it.
type Finding = string * string

/// What scratch may contain on entry. The status must not depend on it.
let scratchFills: uint32 list = [ 0x00000000u; 0xAAAAAAAAu; 0xFFFFFFFFu ]

let private hex (status: uint32) : string = $"0x%04X{status}"

let private scratchWords (kernel: IKernel) (fixture: Fixture) (bytes: byte[]) : int =
    let required = Invocation.requiredScratchWords kernel bytes

    match fixture.Entry.Kind with
    | ShortScratchFile -> required - 1
    | CertificateFile
    | HostScenario -> required

/// Runs a committed fixture with scratch filled with one word. Short-scratch fixtures get one word
/// less than the kernel asks for.
let statusWith (kernel: IKernel) (fill: uint32) (fixture: Fixture) : uint32 =
    let bytes = Repository.committedBytes fixture
    let scratch = Array.create (scratchWords kernel fixture bytes) fill
    Invocation.runWithScratch kernel bytes scratch |> KernelStatus.value

/// Runs a committed fixture with all the scratch the kernel asks for, ignoring the harness's
/// short-scratch sizing. This is how a host that honors the scratch contract always runs.
let statusSized (kernel: IKernel) (fill: uint32) (fixture: Fixture) : uint32 =
    let bytes = Repository.committedBytes fixture
    let required = Invocation.requiredScratchWords kernel bytes
    let scratch = Array.create required fill
    Invocation.runWithScratch kernel bytes scratch |> KernelStatus.value

/// The status the manifest says this fixture must give under the harness's own scratch sizing:
/// a short-scratch fixture runs with one word less than the kernel asks for, so it gives its
/// `expected` column; a plain certificate runs with exactly what the kernel asks for.
let expectedOf (fixture: Fixture) : uint32 = fixture.Entry.Expected

/// Fixtures whose status differs from the manifest.
let unexpected (kernel: IKernel) (fixtures: Fixture list) : Finding list =
    fixtures
    |> List.choose (fun fixture ->
        let actual = statusWith kernel scratchFills.Head fixture

        if actual = expectedOf fixture then
            None
        else
            Some(fixture.Entry.Id, $"expected {hex (expectedOf fixture)}, got {hex actual}"))

/// Fixtures whose status depends on what scratch held on entry.
let fillDependent (kernel: IKernel) (fixtures: Fixture list) : Finding list =
    fixtures
    |> List.choose (fun fixture ->
        let statuses = scratchFills |> List.map (fun fill -> statusWith kernel fill fixture)

        if List.forall ((=) statuses.Head) statuses then
            None
        else
            Some(fixture.Entry.Id, statuses |> List.map hex |> String.concat ", "))

/// Fixtures on which the two kernels disagree.
let divergent (kernels: KernelPair) (fixtures: Fixture list) : Finding list =
    fixtures
    |> List.choose (fun fixture ->
        let inProcess = statusWith kernels.InProcess scratchFills.Head fixture
        let native = statusWith kernels.Native scratchFills.Head fixture

        if inProcess = native then
            None
        else
            Some(fixture.Entry.Id, $"in-process {hex inProcess}, native {hex native}"))
