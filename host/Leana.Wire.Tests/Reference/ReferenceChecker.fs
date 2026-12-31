namespace Leana.Reference

/// Expected status of Stages 1 to 4 for any input. A corpus oracle for tests, never a kernel.
module ReferenceChecker =

    let verify (scratch: ScratchSupply) (bytes: byte[]) : uint32 =
        let outcome =
            check {
                let! file = ReferenceFraming.run scratch bytes
                do! ReferenceArena.run file
                do! ReferenceLrat.run file
            }

        match outcome with
        | Ok() -> 0u
        | Error code -> code
