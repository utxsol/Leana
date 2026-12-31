/// Scalar operations on both targets (docs/LSEC-QA.md section 5, the first five rows).
module Leana.DiffFuzz.Tests.ArithmeticTests

open System.Buffers.Binary
open System.Threading.Tasks
open Leana.LLIR
open Leana.LLIR.Tests.Fixtures
open Leana.Codegen.SBPF
open Leana.DiffFuzz.Tests.Harness
open Leana.DiffFuzz.Tests.Programs
open Xunit

let private wrapping = [ Add; Sub; Mul; And; Or; Xor ]
let private shifts = [ Shl; LShr; AShr ]
let private unaries = [ Neg; Not ]
let private widths = [ Alu32; Alu64 ]

/// A binary operation on `bv64` operands, computed at `width` and widened again.
let private apply (body: Body) width operator left right : Operand =
    let left, right = narrowTo body width left, narrowTo body width right
    body.Define(fun result -> Binary(result, width, operator, left, right)) |> widenFrom body width

let private applyUnary (body: Body) width operator source : Operand =
    let source = narrowTo body width source
    body.Define(fun result -> Unary(result, width, operator, source)) |> widenFrom body width

[<Fact>]
let ``operations on two registers wrap alike`` () : Task =
    task {
        for width in widths do
            let program =
                computing $"registers_{width}" 2 (wrapping.Length + unaries.Length) [] (fun body inputs ->
                    (wrapping |> List.map (fun operator -> apply body width operator inputs[0] inputs[1]))
                    @ (unaries |> List.map (fun operator -> applyUnary body width operator inputs[0])))

            do!
                Reference.edgePairs
                |> List.map (fun (a, b) ->
                    computes
                        [ a; b ]
                        ((wrapping |> List.map (fun operator -> Reference.binary width operator a b))
                         @ (unaries |> List.map (fun operator -> Reference.unary width operator a))))
                |> agree program
    }

/// Every operator with every literal on its right.
let private withLiterals name width operators literals : Task<unit> =
    let cases = List.allPairs operators literals

    let program =
        computing name 1 cases.Length [] (fun body inputs ->
            cases |> List.map (fun (operator, literal) -> apply body width operator inputs[0] (lit literal)))

    Reference.edges @ Reference.randomWords 32
    |> List.map (fun a ->
        computes [ a ] (cases |> List.map (fun (operator, literal) -> Reference.binary width operator a literal)))
    |> agree program

[<Fact>]
let ``operations with a literal wrap alike`` () : Task =
    task {
        for width in widths do
            do! withLiterals $"literals_{width}" width wrapping Reference.edges
    }

[<Fact>]
let ``literal shift counts are masked alike`` () : Task =
    task {
        for width in widths do
            do! withLiterals $"shift_literals_{width}" width shifts Reference.shiftCounts
    }

[<Fact>]
let ``register shift counts are masked alike`` () : Task =
    task {
        for width in widths do
            let program =
                computing $"shift_registers_{width}" 2 shifts.Length [] (fun body inputs ->
                    shifts |> List.map (fun operator -> apply body width operator inputs[0] inputs[1]))

            do!
                List.allPairs Reference.edges (Reference.shiftCounts @ Reference.randomWords 4)
                |> List.map (fun (a, count) ->
                    computes [ a; count ] (shifts |> List.map (fun operator -> Reference.binary width operator a count)))
                |> agree program
    }

// ---- The upper half after a 32-bit operation ----

/// Applies `operation` to the two inputs, stores its result shifted right by 32 and by 4, and returns
/// status 1 if a 64-bit comparison sees more than 32 bits.
let private upperHalfProgram name (operation: Body -> Operand list -> Operand) : Module =
    let accountBytes = 32
    let region = inputRegion accountBytes
    let at word = lit (uint64 (Leana.DiffFuzz.SealevelInput.DataOffset + 8 * word))
    let body = Body(10, 0, 1)
    let inputs = [ body.Load(Bits64, at 0); body.Load(Bits64, at 1) ]
    let widened = operation body inputs
    let high = body.Define(fun result -> Binary(result, Alu64, LShr, widened, lit 32UL))
    let low = body.Define(fun result -> Binary(result, Alu64, LShr, widened, lit 4UL))
    body.Store(Bits64, at 2, high)
    body.Store(Bits64, at 3, low)
    let next target = goto target [ use' body.Region; use' body.Cu ]
    let isDirty = when64 UGt widened (lit 0xFFFFFFFFUL)

    let leave number region' cu status =
        block number [ param region' region; param cu CuToken ] [] (Return([ lit status; use' region' ], v cu))

    programOf
        name
        [ entryOf
              accountBytes
              []
              [ block 0 [ param 0 region; param 1 CuToken ] body.Instructions (BranchIf(isDirty, next 1, next 2))
                leave 1 2 3 1UL
                leave 2 4 5 0UL ] ]

/// Operands whose 32-bit result has bit 31 set, among others.
let private upperHalfCases (reference: uint64 -> uint64 -> uint64) =
    Reference.edgePairs @ [ 0x80000001UL, 0x7FFFFFFFUL; 0xDEADBEEFUL, 1UL; 5UL, 0xFFFFFFFEUL ]
    |> List.map (fun (a, b) ->
        let result = reference a b
        words [ a; b; 0UL; 0UL ], Data(words [ a; b; result >>> 32; result >>> 4 ]))

[<Fact>]
let ``neg32 is a single instruction and clears the upper half`` () : Task =
    task {
        let program = upperHalfProgram "upper_neg" (fun body inputs -> applyUnary body Alu32 Neg inputs[0])

        do!
            withDirectory (fun directory ->
                task {
                    let! built = build directory program
                    let slots = built.Sbpf.Text |> Array.chunkBySize Isa.SlotBytes |> Array.map BinaryPrimitives.ReadUInt64LittleEndian
                    let position = slots |> Array.findIndex (fun slot -> (Isa.decode slot).Opcode = 0x84uy)
                    // The next instruction already uses the result as 64 bits: nothing narrows it.
                    let following = Isa.decode slots[position + 1]
                    Assert.NotEqual(0xBCuy, following.Opcode)
                })

        let cases = upperHalfCases (fun a _ -> Reference.unary Alu32 Neg a)
        let setsBit31 = Reference.edgePairs |> List.filter (fun (a, _) -> Reference.unary Alu32 Neg a >= 0x80000000UL)
        Assert.True(setsBit31.Length > 8)
        do! agree program cases
    }

[<Fact>]
let ``every 32-bit operation clears the upper half`` () : Task =
    task {
        for operator in wrapping @ shifts do
            let program = upperHalfProgram $"upper_{operator}" (fun body inputs -> apply body Alu32 operator inputs[0] inputs[1])
            do! agree program (upperHalfCases (Reference.binary Alu32 operator))

        // A divisor of one keeps bit 31 in the quotient; all ones keeps it in the remainder.
        for operator, divisor in [ UDivNz, 1UL; URemNz, 0xFFFFFFFFUL ] do
            let program =
                upperHalfProgram $"upper_{operator}" (fun body inputs -> apply body Alu32 operator inputs[0] (lit divisor))

            do! agree program (upperHalfCases (fun a _ -> Reference.binary Alu32 operator a divisor))

        let complement = upperHalfProgram "upper_not" (fun body inputs -> applyUnary body Alu32 Not inputs[0])
        do! agree complement (upperHalfCases (fun a _ -> Reference.unary Alu32 Not a))
    }

// ---- Division ----

/// `p0 op p1`, mixed with p2, p3 and p4, which on x86-64 arrive in rdx, rcx and r8 and must survive
/// the division. Returns zero for a zero divisor.
let private guardedDivision id width operator : Function =
    let names = [ 0..4 ]
    let guard = Body(10, 0, 5)
    let divisor = narrowTo guard width (use' 1)

    let divide = Body(100, 0, 21)
    let dividend = narrowTo divide width (use' 0)
    let quotient = divide.Define(fun result -> Binary(result, width, operator, dividend, divisor)) |> widenFrom divide width

    let mixed =
        [ 2..4 ]
        |> List.fold
            (fun mixed name -> divide.Define(fun result -> Binary(result, Alu64, Add, mixed, use' name)))
            quotient

    let isSet =
        { Width = width
          Comparison = Ne
          Left = divisor
          Right = lit 0UL }

    internalFunction
        id
        (List.replicate 5 bv64)
        []
        [ block 0 ((names |> List.map (fun name -> param name bv64)) @ [ param 5 CuToken ]) guard.Instructions
          <| BranchIf(isSet, goto 1 [ use' 5 ], goto 2 [ use' 5 ])
          block 1 [ param 21 CuToken ] divide.Instructions (Return([ mixed ], v 21))
          block 2 [ param 22 CuToken ] [] (Return([ lit 0UL ], v 22)) ]

[<Fact>]
let ``division keeps live registers and never traps`` () : Task =
    task {
        let kinds = List.allPairs widths [ UDivNz; URemNz ]
        let callees = kinds |> List.mapi (fun index (width, operator) -> guardedDivision (index + 1) width operator)

        let program =
            computing "division" 5 kinds.Length callees (fun body inputs ->
                kinds |> List.mapi (fun index _ -> body.Call(index + 1, inputs)))

        let extra = [ 0x8000000000000000UL, 3UL; 0UL, 7UL; System.UInt64.MaxValue, 0x100000000UL ]

        do!
            Reference.edgePairs @ extra
            |> List.map (fun (a, b) ->
                let rest = [ 0x1111111111111111UL; 0x2222222222222222UL; b ^^^ a ]

                let expected (width, operator) =
                    if Reference.truncated width b = 0UL then
                        0UL
                    else
                        Reference.binary width operator a b + List.fold (+) 0UL rest

                computes (a :: b :: rest) (List.map expected kinds))
            |> agree program
    }

[<Fact>]
let ``division by literals agrees`` () : Task =
    task {
        for width in widths do
            let divisors = [ 1UL; 3UL; 7UL; 0x7FFFFFFFUL; 0x80000000UL; 0xFFFFFFFFUL ]
            do! withLiterals $"divide_literals_{width}" width [ UDivNz; URemNz ] divisors
    }

// ---- Conversions ----

[<Fact>]
let ``byte swaps and conversions agree`` () : Task =
    task {
        let swaps = [ Swap16, Bits16; Swap32, Bits32; Swap64, Bits64 ]
        let narrow = [ Bits8; Bits16; Bits32 ]

        let valueOf operand =
            match operand with
            | Value value -> value
            | Literal _ -> failwith "expected a value"

        let truncateAndWiden (body: Body) width source =
            let narrowed = body.Define(fun result -> Truncate(result, width, valueOf source))
            body.Define(fun result -> ZeroExtend(result, valueOf narrowed))

        let swap (body: Body) source (operation, width) =
            match width with
            | Bits64 -> body.Define(fun result -> ByteSwap(result, operation, source))
            | Bits8
            | Bits16
            | Bits32 ->
                let narrowed = body.Define(fun result -> Truncate(result, width, valueOf source))
                let swapped = body.Define(fun result -> ByteSwap(result, operation, narrowed))
                body.Define(fun result -> ZeroExtend(result, valueOf swapped))

        let program =
            computing "conversions" 1 (swaps.Length + narrow.Length) [] (fun body inputs ->
                (swaps |> List.map (swap body inputs[0]))
                @ (narrow |> List.map (fun width -> truncateAndWiden body width inputs[0])))

        do!
            0x0123456789ABCDEFUL :: Reference.edges @ Reference.randomWords 32
            |> List.map (fun a ->
                computes
                    [ a ]
                    [ uint64 (BinaryPrimitives.ReverseEndianness(uint16 a))
                      uint64 (BinaryPrimitives.ReverseEndianness(uint32 a))
                      BinaryPrimitives.ReverseEndianness a
                      a &&& 0xFFUL
                      a &&& 0xFFFFUL
                      a &&& 0xFFFFFFFFUL ])
            |> agree program
    }
