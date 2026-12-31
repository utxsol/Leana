/// The `host` rows of the corpus manifest: faults that are calls rather than files.
module Leana.KernelBridge.Tests.HostScenarios

open Leana.Corpus
open Leana.KernelBridge
open Leana.KernelBridge.Tests
open Leana.Wire

type Scenario =
    { Kernels: KernelPair
      Input: CallerInput
      /// For a precedence case: the later fault on its own.
      LaterFault: (KernelPair * CallerInput) option }

/// A null array, as a careless or hostile caller would pass it.
let missing<'item> : 'item[] | null = Option.toObj None

let everything: Container =
    match Framing.split (Draft.build (Draft.ofCertificate Baselines.everythingCertificate) []) with
    | Ok container -> container
    | Error error -> failwith $"the baseline does not decode: {error}"

let soundSlices: CertificateSlices = CertificateSlices.ofContainer everything

let private refused (slices: CertificateSlices) : Scenario =
    { Kernels = KernelDoubles.pair KernelDoubles.unreachable KernelDoubles.unreachable
      Input = Slices slices
      LaterFault = None }

let private withHeaderWord (index: int) (value: uint32) : CertificateSlices =
    { soundSlices with
        HeaderWords = Array.updateAt index value everything.HeaderWords }

let private miscounted (index: int) : Scenario =
    refused (withHeaderWord index (everything.HeaderWords[index] + 1u))

let private diverging (inProcess: uint32) (native: uint32) : KernelPair =
    KernelDoubles.pair (KernelDoubles.returning inProcess) (KernelDoubles.returning native)

let private divergence (inProcess: uint32) (native: uint32) : Scenario =
    { Kernels = diverging inProcess native
      Input = Slices soundSlices
      LaterFault = None }

let private missingArrays: (string * Scenario) list =
    [ "host-null-file",
      { refused soundSlices with
          Input = FileBytes missing }
      "host-null-header", refused { soundSlices with HeaderWords = missing }
      "host-null-arena", refused { soundSlices with ArenaWords = missing }
      "host-null-aux-pool", refused { soundSlices with AuxPoolWords = missing }
      "host-null-lrat", refused { soundSlices with LratWords = missing }
      "host-null-sbpf", refused { soundSlices with SbpfWords = missing } ]

let private wrongLengths: (string * Scenario) list =
    [ "host-header-length",
      refused
          { soundSlices with
              HeaderWords = Array.truncate (Layout.HeaderWords - 1) everything.HeaderWords }
      "host-node-count-mismatch", miscounted HeaderIndex.NodeCount
      "host-aux-pool-count-mismatch", miscounted HeaderIndex.AuxPoolWords
      "host-lrat-count-mismatch", miscounted HeaderIndex.LratWordCount
      "host-sbpf-count-mismatch", miscounted HeaderIndex.SbpfWordCount
      // 4 * (count + 2^30) equals 4 * count in 32-bit arithmetic.
      "host-node-count-wraps",
      refused (withHeaderWord HeaderIndex.NodeCount (everything.HeaderWords[HeaderIndex.NodeCount] + 0x40000000u)) ]

let private divergences: (string * Scenario) list =
    [ "host-divergence-accept-reject", divergence 0x0000u 0x0405u
      "host-divergence-reject-accept", divergence 0x0405u 0x0000u
      "host-divergence-between-rejections", divergence 0x0405u 0x0406u ]

let private precedence: (string * Scenario) list =
    let badDigest = withHeaderWord HeaderIndex.PayloadSha256 0u
    let bothReference = KernelDoubles.pair KernelDoubles.reference KernelDoubles.reference
    let split = diverging 0x0000u 0x0405u

    [ "order-host-0601-over-0108",
      { Kernels = bothReference
        Input = Slices { badDigest with SbpfWords = missing }
        LaterFault = Some(bothReference, Slices badDigest) }
      "order-host-0601-over-0602",
      { Kernels = split
        Input = Slices { soundSlices with ArenaWords = missing }
        LaterFault = Some(split, Slices soundSlices) } ]

let all: Map<string, Scenario> =
    missingArrays @ wrongLengths @ divergences @ precedence |> Map.ofList
