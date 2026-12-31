namespace Leana.Corpus

open Leana.Wire

/// Files that the harness runs with a scratch buffer one word shorter than the kernel asks for.
module ScratchFixtures =

    let private trailingWord: Edit =
        FileBytes(fun bytes -> Array.append bytes (Array.zeroCreate Layout.WordBytes))

    let private reservedFlag: Edit = Edit.flags (fun flags -> flags ||| 0x10u)

    let all: (string * Recipe) list =
        [ "0106-scratch-one-word-short", Valid Baselines.proof
          "order-0106-scratch-over-0105", SingleFault(Baselines.proof, trailingWord)
          "order-0104-over-0106-scratch", SingleFault(Baselines.proof, reservedFlag) ]
