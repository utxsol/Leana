module Leana.LratCertificate.Tests.RefutationTests

open System.Threading
open System.Threading.Tasks
open Leana.LratCertificate
open Leana.Solvers
open Leana.Solvers.Tests
open Leana.Wire
open Xunit

[<Fact>]
let aContradictionByCaDiCaLIsAcceptedByBothKernels () : Task =
    task {
        let! status = Pipelines.route (Formulas.ofDimacs 1 [ [ 1 ]; [ -1 ] ])
        Assert.Equal(0u, status)
    }

[<Fact>]
let aBareEmptyClauseIsAcceptedByBothKernels () : Task =
    task {
        let! status = Pipelines.route (Formulas.ofDimacs 0 [ [] ])
        Assert.Equal(0u, status)
    }

[<Theory>]
[<InlineData 2>]
[<InlineData 3>]
[<InlineData 4>]
let pigeonholeRefutationsAreAcceptedByBothKernels (holes: int) : Task =
    task {
        let! status = Pipelines.route (Formulas.pigeonhole holes)
        Assert.Equal(0u, status)
    }

[<Theory>]
[<InlineData 1>]
[<InlineData 4>]
[<InlineData 8>]
let bitBlastedAdditionRefutationsAreAcceptedByBothKernels (width: int) : Task =
    task {
        let! status = Pipelines.route (Formulas.additionIsNotAssociative width)
        Assert.Equal(0u, status)
    }

[<Fact>]
let aSatisfiableFormulaCannotBeConvertedToACertificate () : Task =
    task {
        let! result =
            Cadical.refuteAsync
                CadicalConfig.defaults
                (Leana.Solvers.ObligationId 0u)
                (Formulas.ofDimacs 1 [ [ 1 ] ])
                CancellationToken.None

        Assert.Equal(Error SolverError.Satisfiable, result)
    }

[<Fact>]
let theFirewallRejectsAnEncodableStructurallyInvalidObligation () : unit =
    let obligation =
        { MaxVarId = 1u
          InitialClauses = [| [| Positive(VarId 1u) |]; [| Negative(VarId 1u) |] |]
          Steps = [| Delete [| ClauseId 0u |] |] }
    Assert.Equal(0x0404u, Pipelines.verify (Refutation.ofObligation obligation))
