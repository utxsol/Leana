namespace Leana.LratCertificate

open Leana.Wire

/// Why raw Section 3 words do not make a single-obligation certificate.
[<RequireQualifiedAccess>]
type BlockError =
    | SectionTooLarge of words: int
    | Malformed of DecodeError
    | ObligationCount of count: int

/// Assembles a Stage 4 discharge certificate without asserting proof validity.
module Refutation =

    let private node (flags: NodeFlags) (body: NodeBody) : ArenaNode =
        { Multiplicity = Erased
          Flags = flags
          Body = body }

    /// A typed obligation is still a claim until the verified kernel checks its derivation.
    /// The goal is a placeholder `Universe 0`, whose shape Stage 5 rejects with 0x0408.
    let ofObligation (obligation: Obligation) : Certificate =
        { MinorVersion = 0us
          QttMode = Standard
          X64Metadata = Absent
          RootTheorem = TermId 1u
          Nodes =
            [| node NodeFlags.ProofIrrelevant (Universe 0u)
               node NodeFlags.None (LratDischarge(TermId 0u, ObligationId 0u)) |]
          AuxPool = [||]
          Obligations = [| obligation |]
          Sbpf = ValueNone }

    /// Decodes Section 3 words that hold exactly one obligation, numbered 0.
    let ofWords (words: uint32[]) : Result<Certificate, BlockError> =
        if words.Length > Layout.MaxLratWords then
            Error(BlockError.SectionTooLarge words.Length)
        else
            match CertificateCodec.decodeObligations words with
            | Error error -> Error(BlockError.Malformed error)
            | Ok [| obligation |] -> Ok(ofObligation obligation)
            | Ok obligations -> Error(BlockError.ObligationCount obligations.Length)
