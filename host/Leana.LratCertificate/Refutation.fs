namespace Leana.LratCertificate

open Leana.Wire

/// Assembles a Stage 1-4 discharge certificate without asserting proof validity.
module Refutation =

    let private node (body: NodeBody) : ArenaNode =
        { Multiplicity = Erased
          Flags = NodeFlags.None
          Body = body }

    /// A typed obligation is still a claim until the verified kernel checks its derivation.
    let ofObligation (obligation: Obligation) : Certificate =
        { MinorVersion = 0us
          QttMode = Standard
          X64Metadata = Absent
          RootTheorem = TermId 1u
          Nodes =
            [| node (Universe 0u)
               node (LratDischarge(TermId 0u, ObligationId 0u)) |]
          AuxPool = [||]
          Obligations = [| obligation |]
          Sbpf = ValueNone }

    /// Validates raw Section 3 words and constructs its single-discharge certificate.
    let ofWords (words: uint32[]) : Result<Certificate, BlockError> =
        LratBlock.decode (global.Leana.Solvers.ObligationId 0u) words |> Result.map ofObligation
