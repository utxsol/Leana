/// One rejecting case per frame, compute-unit, call, syscall, profile and rodata rule.
module Leana.LLIR.Tests.ResourceRuleTests

open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Xunit

let private identity: Function = straight [ bv64 ] (Single bv64) [] (ret [ use' 0 ])
let private withClaims change (target: Function) : Function = { target with Claims = change target.Claims }

// ---- Frames ----

[<Theory>]
[<InlineData(0u, 8u)>]
[<InlineData(12u, 8u)>]
[<InlineData(24u, 12u)>]
[<InlineData(32u, 32u)>]
let ``a malformed slot is rejected`` (size: uint32, align: uint32) =
    identity |> withSlots [ slot 0 size align ] |> rejectsFunction (InvalidSlot(SlotId 0))

[<Fact>]
let ``frame bytes must equal the declared slots and stay within one page`` () =
    let frame = { emptyFrame with Slots = [ slot 0 24u 8u ] }
    rejectsFunction (FrameBytesMismatch(24u, 32UL)) { identity with Frame = { frame with FrameBytes = 24u } }

    identity
    |> withSlots [ slot 0 4096u 16u ]
    |> withClaims (fun c -> { c with MaxCumulativeStack = 4096u })
    |> acceptsFunction

    identity |> withSlots [ slot 0 4112u 16u ] |> rejectsFunction (FrameTooLarge 4112u)

[<Fact>]
let ``the spill area must be a multiple of 16`` () =
    let frame = { emptyFrame with SpillBytes = 8u; FrameBytes = 16u }
    rejectsFunction (InvalidAlignment 8u) { identity with Frame = frame }

// ---- Compute units ----

let private withCharge charge (target: Function) : Function =
    { target with
        Blocks = target.Blocks |> List.map (fun item -> { item with CuCharge = charge }) }

[<Fact>]
let ``the claim must cover the dearest path`` () =
    identity
    |> withClaims (fun c -> { c with MaxCu = 999UL })
    |> rejectsFunction (CuClaimExceeded(999UL, 1000UL))

    identity
    |> withClaims (fun c -> { c with MaxCu = 1_400_001UL })
    |> rejectsFunction (CuClaimAboveCeiling 1_400_001UL)

[<Fact>]
let ``a loop is charged for every pass plus its header once`` () =
    // Entry 10, ten passes of header and latch 20, the header again 10, exit 10.
    let needed = 10UL + 10UL * 20UL + 10UL + 10UL
    let loop claim = countedLoop 10u 0UL 1UL 10UL |> withCharge 10UL |> withClaims (fun c -> { c with MaxCu = claim })
    acceptsFunction (loop needed)
    rejectsFunction (CuClaimExceeded(needed - 1UL, needed)) (loop (needed - 1UL))

[<Fact>]
let ``a block must charge for its syscalls`` () =
    let log =
        SyscallStatic
            { Result = v 1
              RegionsOut = []
              Syscall = SolLogComputeUnits
              Arguments = []
              Cu = cuFrom Cu 91 }

    let target charge =
        straight [] (Single bv64) [ log ] (Return([ lit 0UL ], v 91))
        |> withCharge charge
        |> withClaims (fun c -> { c with SyscallMask = Syscalls.mask SolLogComputeUnits })

    acceptsFunction (target 100UL)
    rejectsFunction (CuChargeTooLow(99UL, 100UL)) (target 99UL)

// ---- Calls ----

let private calls (id: int) (callee: int) : Function =
    let call =
        CallDirect
            { Results = [ v 1 ]
              Callee = FunctionId callee
              Arguments = [ use' 0 ]
              Cu = cuFrom Cu 91 }

    { straight [ bv64 ] (Single bv64) [ call ] (Return([ use' 1 ], v 91)) with
        Id = FunctionId id
        Name = $"f{id}" }

[<Fact>]
let ``recursion is rejected`` () =
    rejects RecursiveCall (moduleOf [ calls 0 1; calls 1 0 ])
    rejects RecursiveCall (moduleOf [ calls 0 0 ])

/// `length` functions, each calling the next, with claims wide enough for all of them.
let private chain (length: int) : Module =
    let roomy =
        withClaims (fun c ->
            { c with
                MaxCu = Limits.MaxCu
                MaxCallDepth = Limits.MaxCallDepth })

    let leaf = { identity with Id = FunctionId(length - 1); Name = $"f{length - 1}" }
    let callers = List.init (length - 1) (fun id -> calls id (id + 1))

    let priced index target =
        roomy target |> withClaims (fun c -> { c with MaxCu = 1000UL * uint64 (length - index) })

    moduleOf (callers @ [ leaf ] |> List.mapi priced)

[<Fact>]
let ``64 frames are accepted and 65 are not`` () =
    accepts (chain 64)
    rejects (CallDepthExceeded(64u, 65u)) (chain 65)

    identity
    |> withClaims (fun c -> { c with MaxCallDepth = 65u })
    |> rejectsFunction (CallDepthClaimAboveCeiling 65u)

[<Fact>]
let ``stack totals are claimed and capped`` () =
    identity
    |> withSlots [ slot 0 64u 8u ]
    |> withClaims (fun c -> { c with MaxCumulativeStack = 48u })
    |> rejectsFunction (CumulativeStackExceeded(48u, 64u))

    identity
    |> withClaims (fun c -> { c with MaxCumulativeStack = 262_145u })
    |> rejectsFunction (CumulativeStackClaimAboveCeiling 262_145u)

// ---- Syscalls ----

[<Fact>]
let ``syscalls must be declared, assigned and expressible`` () =
    straight [] (Single bv64) [] (TrapAbort 0u) |> rejectsFunction (SyscallNotDeclared Abort)

    identity
    |> withClaims (fun c -> { c with SyscallMask = 1UL <<< 18 })
    |> rejectsFunction ReservedSyscallBit

    let hash =
        SyscallStatic
            { Result = v 1
              RegionsOut = []
              Syscall = SolSha256
              Arguments = []
              Cu = cuFrom Cu 91 }

    straight [] (Single bv64) [ hash ] (Return([ use' 1 ], v 91))
    |> rejectsFunction (SyscallNotExpressible SolSha256)

let private clock (setup: Instruction list) region parameters slots returns : Function =
    let read =
        SyscallStatic
            { Result = v 20
              RegionsOut = [ v 21 ]
              Syscall = SolGetClockSysvar
              Arguments = [ use' region ]
              Cu = cuFrom Cu 91 }

    let release = if List.isEmpty slots then [] else [ StackFree(v 21) ]

    straight parameters returns (setup @ [ read ] @ release) (Return([ (if slots.IsEmpty then use' 21 else use' 20) ], v 91))
    |> fun target ->
        { target with
            Frame = (withSlots slots target).Frame
            Claims =
                { claims with
                    SyscallMask = Syscalls.mask SolGetClockSysvar } }

[<Fact>]
let ``a sysvar buffer must be a large enough, aligned stack slot`` () =
    let onStack size align =
        clock [ StackAlloc(v 1, SlotId 0); StackAsRegion(v 2, v 1) ] 2 [] [ slot 0 size align ] (Single bv64)

    acceptsFunction (onStack 40u 8u)
    rejectsFunction (AccessOutOfBounds 32u) (onStack 32u 8u)
    rejectsFunction (InvalidAlignment 4u) (onStack 40u 4u)
    rejectsFunction SyscallBufferNotOnStack (clock [] 0 [ rw64 ] [] (Single rw64))

// ---- Profiles ----

[<Fact>]
let ``portable functions take at most five parameters and native ones six`` () =
    let wide count = straight (List.replicate count bv64) (Single bv64) [] (ret [ use' 0 ])
    let native target = { moduleOf [ target ] with Profile = NativeX64Ext }
    acceptsFunction (wide 5)
    rejectsFunction (TooManyParameters(5, 6)) (wide 6)
    accepts (native (wide 6))
    rejects (TooManyParameters(6, 7)) (native (wide 7))

[<Fact>]
let ``a native module cannot make a Solana syscall`` () =
    let log =
        SyscallStatic
            { Result = v 1
              RegionsOut = []
              Syscall = SolLogComputeUnits
              Arguments = []
              Cu = cuFrom Cu 91 }

    let target = straight [] (Single bv64) [ log ] (Return([ lit 0UL ], v 91))
    rejects (SyscallInNativeModule SolLogComputeUnits) { moduleOf [ target ] with Profile = NativeX64Ext }

// ---- Read-only data ----

let private symbol id offset align length : RodataSymbol =
    { Id = RodataId id
      Name = $"k{id}"
      Offset = offset
      Align = align
      Bytes = List.replicate length 7uy }

let private withRodata symbols : Module = { moduleOf [ identity ] with Rodata = symbols }

[<Fact>]
let ``portable constants stay out of the null guard`` () =
    for offset in 0u .. 7u do
        rejects (RodataBelowNullGuard offset) (withRodata [ symbol 0 offset 1u 1 ])

    accepts (withRodata [ symbol 0 8u 1u 1 ])
    accepts { withRodata [ symbol 0 0u 1u 1 ] with Profile = NativeX64Ext }

[<Fact>]
let ``constants are aligned, disjoint, unique and not empty`` () =
    rejects RodataMisaligned (withRodata [ symbol 0 12u 8u 4 ])
    rejects RodataMisaligned (withRodata [ symbol 0 32u 32u 4 ])
    rejects RodataOverlap (withRodata [ symbol 0 8u 8u 9; symbol 1 16u 8u 8 ])
    rejects RodataEmpty (withRodata [ symbol 0 8u 8u 0 ])
    rejects (DuplicateRodata(RodataId 0)) (withRodata [ symbol 0 8u 8u 8; symbol 0 16u 8u 8 ])

[<Fact>]
let ``a rodata view must name a symbol and stay inside it`` () =
    let view target start length =
        let instruction =
            RegionFromRodata
                { Region = v 0
                  Symbol = RodataId target
                  Start = start
                  Length = length }

        { moduleOf [ straight [] (Single bv64) [ instruction; RodataRelease(v 0) ] (ret [ lit 0UL ]) ] with
            Rodata = [ symbol 0 8u 8u 16 ] }

    accepts (view 0 8u 8u)
    rejects (UnknownRodata(RodataId 1)) (view 1 0u 8u)
    rejects (AccessOutOfBounds 16u) (view 0 8u 9u)
