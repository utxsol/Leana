namespace Leana.DiffFuzz

open Leana.LLIR.LittleEndian

/// The input buffer Agave builds for the one transaction the LiteSVM runner sends: a single unique,
/// writable account and no instruction data (docs/LELF-ABI.md section 5).
///
/// The native build gets these bytes. That LiteSVM presents the same ones is not assumed: the test
/// suite has a program that copies its input into the account, and compares.
module SealevelInput =

    /// These four must match the constants in `runner/src/main.rs`.
    [<Literal>]
    let private ProgramIdByte = 0x50uy

    [<Literal>]
    let private AccountKeyByte = 0x41uy

    [<Literal>]
    let private AccountLamports = 10_000_000_000UL

    [<Literal>]
    let private RentEpoch = System.UInt64.MaxValue

    [<Literal>]
    let private PubkeyBytes = 32

    [<Literal>]
    let private ReallocBytes = 10_240

    [<Literal>]
    let private EntryAlign = 8

    /// Where the account's data starts.
    [<Literal>]
    let DataOffset = 96

    /// No duplicate, not a signer, writable, not executable.
    let private accountFlags: byte array = [| 0xFFuy; 0uy; 1uy; 0uy |]

    let private pubkey (value: byte) : byte array = Array.replicate PubkeyBytes value

    let build (data: byte array) : byte array =
        let padding = (EntryAlign - data.Length % EntryAlign) % EntryAlign

        Array.concat
            [ bytes64 1UL // account count
              accountFlags
              bytes32 0u // original data length
              pubkey AccountKeyByte
              pubkey ProgramIdByte // the owner is the program itself
              bytes64 AccountLamports
              bytes64 (uint64 data.Length)
              data
              Array.zeroCreate (ReallocBytes + padding)
              bytes64 RentEpoch
              bytes64 0UL // instruction data length
              pubkey ProgramIdByte ]
