module Leana.LratCertificate.Tests.Pipelines

open System
open System.IO
open System.Threading
open System.Threading.Tasks
open Leana.KernelBridge
open Leana.LratCertificate
open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Wire
open Xunit

let orFail (result: Result<'T, 'E>) : 'T =
    match result with
    | Ok value -> value
    | Error error -> failwith $"%A{error}"

let reference (words: uint32[]) : LratChecker.Summary = words |> LratChecker.check |> orFail

let nativeLibrary: string =
    Path.Combine(AppContext.BaseDirectory, "native", "libleana_kernel.so")

let private withKernels (action: KernelPair -> 'T) : 'T =
    use native = NativeKernel.load nativeLibrary |> orFail
    action { InProcess = ExtractedKernel() :> IKernel; Native = native :> IKernel }

let private statusOf (pair: KernelPair) (input: CallerInput) : uint32 =
    KernelFirewall.verifyBoth pair input |> KernelVerdict.status |> KernelStatus.value

let verify (certificate: Certificate) : uint32 =
    let bytes = CertificateCodec.encode certificate |> orFail
    let slices = Framing.split bytes |> orFail |> CertificateSlices.ofContainer

    withKernels (fun pair ->
        let status = statusOf pair (FileBytes bytes)
        Assert.Equal<uint32>(status, statusOf pair (Slices slices))
        status)

let private obligationOf (words: uint32[]) : Obligation =
    Refutation.ofWords words |> orFail |> _.Obligations |> Array.exactlyOne

let private section3 (certificate: Certificate) : uint32[] =
    let container = CertificateCodec.encode certificate |> orFail |> Framing.split |> orFail
    container.Sections.Lrat

let verifyWords (words: uint32[]) : uint32 =
    Assert.True((reference words).Additions > 0)
    let certificate = Refutation.ofWords words |> orFail
    let decoded = CertificateCodec.encode certificate |> orFail |> CertificateCodec.decode |> orFail
    Assert.Equal(certificate, decoded)
    Assert.Equal<uint32[]>(words, section3 certificate)
    verify certificate

let private wireWord (literal: Leana.Wire.Literal) : uint32 =
    match literal with
    | Positive(VarId variable) -> 2u * variable
    | Negative(VarId variable) -> 2u * variable + 1u

let route (formula: Cnf) : Task<uint32> =
    task {
        let identifier = Leana.Solvers.ObligationId 0u
        let! result = Cadical.refuteAsync CadicalConfig.defaults identifier formula CancellationToken.None
        let words = orFail result
        let asked = Cnf.clauses formula |> List.map (List.map Literal.toWord >> Array.ofList) |> Array.ofList
        let recorded = (reference words).InitialClauses |> List.map Array.ofList |> Array.ofList
        let typed = (obligationOf words).InitialClauses |> Array.map (Array.map wireWord)
        Assert.Equal<uint32[][]>(asked, recorded)
        Assert.Equal<uint32[][]>(asked, typed)
        return verifyWords words
    }

/// Swaps raw Section 3 words into a sealed container, so the kernel sees proofs the adapter rejects.
let reframe (certificate: Certificate) (words: uint32[]) : uint32 =
    let container = CertificateCodec.encode certificate |> orFail |> Framing.split |> orFail
    let (TermId root) = certificate.RootTheorem

    let choice =
        { MinorVersion = certificate.MinorVersion
          FeatureFlags = container.HeaderWords[HeaderIndex.FeatureFlags]
          RootTheoremId = root }

    let sections = { container.Sections with Lrat = words }
    let bytes = Container.seal choice sections |> Container.toBytes
    withKernels (fun pair -> statusOf pair (FileBytes bytes))
