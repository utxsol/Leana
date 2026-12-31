namespace Leana.LLIR

/// Names, mask bits, contracts and costs of the v1.0 syscalls (docs/LSBPF.md sections 5 and 6).
module Syscalls =

    /// How one LLIR argument of a syscall maps to registers.
    type SyscallParameter =
        /// Any `bv64`.
        | ScalarArgument
        /// A region passed as pointer and length. The length is always the whole region.
        | SizedRegion of Permission * maxLength: uint32
        /// A region of a fixed size passed as a pointer only.
        | FixedRegion of Permission * length: uint32 * align: uint32

    [<Literal>]
    let private MaxReturnData = 1024u

    [<Literal>]
    let private BaseCost = 100UL

    [<Literal>]
    let private MemoryOpBaseCost = 10UL

    [<Literal>]
    let private BytesPerUnit = 250UL

    [<Literal>]
    let private PubkeyBytes = 32u

    [<Literal>]
    let private ClockBytes = 40u

    [<Literal>]
    let private RentBytes = 24u

    let all: Syscall list =
        [ SolLog
          SolLog64
          SolLogComputeUnits
          SolMemcpy
          SolMemmove
          SolMemcmp
          SolMemset
          SolInvokeSignedC
          SolCreateProgramAddress
          SolTryFindProgramAddress
          SolSha256
          SolKeccak256
          SolBlake3
          SolGetClockSysvar
          SolGetRentSysvar
          SolSetReturnData
          SolGetReturnData
          Abort ]

    let name (syscall: Syscall) : string =
        match syscall with
        | SolLog -> "sol_log_"
        | SolLog64 -> "sol_log_64_"
        | SolLogComputeUnits -> "sol_log_compute_units_"
        | SolMemcpy -> "sol_memcpy_"
        | SolMemmove -> "sol_memmove_"
        | SolMemcmp -> "sol_memcmp_"
        | SolMemset -> "sol_memset_"
        | SolInvokeSignedC -> "sol_invoke_signed_c"
        | SolCreateProgramAddress -> "sol_create_program_address"
        | SolTryFindProgramAddress -> "sol_try_find_program_address"
        | SolSha256 -> "sol_sha256"
        | SolKeccak256 -> "sol_keccak256"
        | SolBlake3 -> "sol_blake3"
        | SolGetClockSysvar -> "sol_get_clock_sysvar"
        | SolGetRentSysvar -> "sol_get_rent_sysvar"
        | SolSetReturnData -> "sol_set_return_data"
        | SolGetReturnData -> "sol_get_return_data"
        | Abort -> "abort"

    let bit (syscall: Syscall) : int =
        match syscall with
        | SolLog -> 0
        | SolLog64 -> 1
        | SolLogComputeUnits -> 2
        | SolMemcpy -> 3
        | SolMemmove -> 4
        | SolMemcmp -> 5
        | SolMemset -> 6
        | SolInvokeSignedC -> 7
        | SolCreateProgramAddress -> 8
        | SolTryFindProgramAddress -> 9
        | SolSha256 -> 10
        | SolKeccak256 -> 11
        | SolBlake3 -> 12
        | SolGetClockSysvar -> 13
        | SolGetRentSysvar -> 14
        | SolSetReturnData -> 15
        | SolGetReturnData -> 16
        | Abort -> 17

    let mask (syscall: Syscall) : uint64 = 1UL <<< bit syscall

    /// Bits 18 to 63 are reserved and must be zero.
    let assignedMask: uint64 = all |> List.fold (fun bits syscall -> bits ||| mask syscall) 0UL

    /// The argument contract of `syscall_static`, or `ValueNone` when LLIR reaches the syscall
    /// another way (the bulk memory operations, `trap_abort`) or cannot express it yet: CPI, PDA
    /// and hashing take arrays of pointers, and LLIR has no way to store a pointer in memory.
    let contract (syscall: Syscall) : SyscallParameter list voption =
        match syscall with
        | SolLog -> ValueSome [ SizedRegion(ReadOnly, System.UInt32.MaxValue) ]
        | SolLog64 -> ValueSome(List.replicate 5 ScalarArgument)
        | SolLogComputeUnits -> ValueSome []
        | SolGetClockSysvar -> ValueSome [ FixedRegion(ReadWrite, ClockBytes, 8u) ]
        | SolGetRentSysvar -> ValueSome [ FixedRegion(ReadWrite, RentBytes, 8u) ]
        | SolSetReturnData -> ValueSome [ SizedRegion(ReadOnly, MaxReturnData) ]
        | SolGetReturnData ->
            ValueSome [ SizedRegion(ReadWrite, MaxReturnData); FixedRegion(ReadWrite, PubkeyBytes, 1u) ]
        | SolMemcpy
        | SolMemmove
        | SolMemcmp
        | SolMemset
        | SolInvokeSignedC
        | SolCreateProgramAddress
        | SolTryFindProgramAddress
        | SolSha256
        | SolKeccak256
        | SolBlake3
        | Abort -> ValueNone

    /// The most a call can cost, given the largest byte length it may be passed. `ValueNone` for
    /// syscalls whose cost depends on more than one length, which no backend emits yet.
    let worstCaseCost (syscall: Syscall) (maxLength: uint32) : uint64 voption =
        let length = uint64 maxLength

        match syscall with
        | SolLog -> ValueSome(max BaseCost length)
        | SolLog64
        | SolLogComputeUnits -> ValueSome BaseCost
        | SolMemcpy
        | SolMemmove
        | SolMemcmp
        | SolMemset -> ValueSome(max MemoryOpBaseCost (length / BytesPerUnit))
        | SolGetClockSysvar -> ValueSome(BaseCost + uint64 ClockBytes)
        | SolGetRentSysvar -> ValueSome(BaseCost + uint64 RentBytes)
        | SolSetReturnData -> ValueSome(BaseCost + length / BytesPerUnit)
        | SolGetReturnData -> ValueSome(BaseCost + (length + uint64 PubkeyBytes) / BytesPerUnit)
        | Abort -> ValueSome 0UL
        | SolInvokeSignedC
        | SolCreateProgramAddress
        | SolTryFindProgramAddress
        | SolSha256
        | SolKeccak256
        | SolBlake3 -> ValueNone
