/// One test per way to be refused, with the exact fault and place.
module Leana.Frontend.Tests.RejectTests

open Leana.LLIR
open Leana.Frontend
open Leana.Frontend.Tests.Support
open Xunit

let private bv (width: ScalarWidth) : ValueType = Scalar width
let private rw8 = regionType 8u ReadWrite
let private ro8 = regionType 8u ReadOnly

/// Puts an expression on line 2, starting at column 1.
let private inBody (header: string) (body: string) : string = $"def f {header} :=\n{body}"

let private scalars = "(a : BitVec 64) (w : BitVec 32) : BitVec 64"
let private oneRegion = "(@1 r : LinearRegion 8 RW) (a : BitVec 64) : LinearRegion 8 RW"

let private refuse header body column fault = inBody header body |> rejects 2 column fault

let private refuseJoin header body column parts reason =
    inBody header body |> rejectsJoin 2 column parts reason

let private named (low: string) (high: string) : PartName * PartName = Variable low, Variable high

let private wrongOrder (low: Extent) (high: Extent) : PartsApart = WrongLayout(WrongOrder, low, high)
let private gap (low: Extent) (high: Extent) : PartsApart = WrongLayout(Gap, low, high)

// ---- Lexing and parsing ----

[<Fact>]
let ``text that is no token`` () =
    refuse scalars "a $ 1" 3 (UnexpectedCharacter '$')
    refuse scalars "a &" 3 (UnexpectedCharacter '&')
    refuse scalars "12ab" 1 (Expected("a number", "12ab"))
    refuse scalars "0x" 1 (Expected("a number", "0x"))
    refuse scalars "18446744073709551616" 1 NumberTooLarge

[<Fact>]
let ``positions count lines and columns past comments`` () =
    rejects 3 4 (UnexpectedCharacter '?') "-- one\n\t-- two\r\n\t  ?"

[<Theory>]
[<InlineData("f", 1, "def", "f")>]
[<InlineData("def", 4, "a name", "end of file")>]
[<InlineData("def let", 5, "a name", "let")>]
[<InlineData("def f x", 7, ":", "x")>]
[<InlineData("def f :", 8, "a type", "end of file")>]
[<InlineData("def f : BitVec x", 16, "a number", "x")>]
[<InlineData("def f : LinearRegion 8 X", 24, "R or RW", "X")>]
[<InlineData("def f : BitVec 64 := )", 22, "an expression", ")")>]
[<InlineData("def f : BitVec 64 := let x = 1; x", 28, ":=", "=")>]
[<InlineData("def f : BitVec 64 := let x := 1 x", 33, ";", "x")>]
[<InlineData("def f : BitVec 64 := (1", 24, ")", "end of file")>]
[<InlineData("def f : BitVec 64 := if 1 then 1 else 2", 27, "a comparison", "then")>]
[<InlineData("def f : BitVec 64 := if 1 == 1 1 else 2", 32, "then", "1")>]
[<InlineData("def f : BitVec 64 := if 1 == 1 then 1", 38, "else", "end of file")>]
let ``grammar errors name what was expected`` (source: string, column: int, wanted: string, found: string) =
    // `=` alone is no token, so that case is a lexing error.
    let fault = if found = "=" then UnexpectedCharacter '=' else Expected(wanted, found)
    rejects 1 column fault source

[<Fact>]
let ``types outside the subset`` () =
    rejects 1 16 (UnsupportedWidth 65UL) "def f : BitVec 65 := 1"
    rejects 1 22 NumberTooLarge "def f : LinearRegion 4294967296 R := 1"

// ---- Names ----

[<Fact>]
let ``names must be known, new and free`` () =
    refuse scalars "b" 1 (UnknownName "b")
    refuse scalars "a + g a" 5 (UnknownName "g")
    refuse scalars "a a" 1 (NotAFunction "a")
    refuse scalars "let join := a; a" 5 (ReservedName "join")
    refuse scalars "let x := a; x + (let y := x; y) + y" 35 (UnknownName "y")
    rejects 1 5 (ReservedName "slt") "def slt : BitVec 64 := 1"
    rejects 2 5 (DuplicateName "f") "def f : BitVec 64 := 1\ndef f : BitVec 64 := 2"
    rejects 1 24 (DuplicateName "a") "def f (a : BitVec 64) (a : BitVec 64) : BitVec 64 := a"
    refuse oneRegion "let (x, x) := split_at r 4; join x x" 9 (DuplicateName "x")

[<Fact>]
let ``calls and operations take a fixed number of arguments`` () =
    refuse scalars "shl a" 1 (WrongArgumentCount("shl", 2, 1))
    refuse scalars "zext" 1 (WrongArgumentCount("zext", 1, 0))
    refuse scalars "f a" 1 (WrongArgumentCount("f", 2, 1))
    refuse scalars "f" 1 (WrongArgumentCount("f", 2, 0))

// ---- Types and widths ----

[<Fact>]
let ``operands of different widths do not mix`` () =
    let mismatch = WrongType(bv Bits64, bv Bits32)
    refuse scalars "a + w" 5 mismatch
    refuse scalars "w" 1 mismatch
    refuse scalars "if a == w then 1 else 2" 9 mismatch
    refuse scalars "if a == 1 then 1 else w" 23 mismatch
    refuse scalars "f w w" 3 mismatch
    refuse scalars "shl a w" 7 mismatch
    refuse scalars "(w : BitVec 64)" 2 mismatch
    refuse scalars "zext (trunc8 w)" 14 mismatch

[<Fact>]
let ``numbers need a width and must fit it`` () =
    refuse scalars "let x := 1; a" 10 NumberNeedsType
    refuse scalars "if 1 == 2 then a else a" 4 NumberNeedsType
    refuse scalars "zext 1" 6 NumberNeedsType
    refuse scalars "zext (w + 0x100000000)" 11 (NumberTooWide(0x100000000UL, Bits32))
    refuse oneRegion "1" 1 (NumberIsNot rw8)
    refuse oneRegion "let (x, y) := split_at r 0x100000000; join x y" 26 (NumberTooWide(0x100000000UL, Bits32))

[<Fact>]
let ``arithmetic and comparisons exist at 32 and 64 bits only`` () =
    refuse scalars "zext (trunc8 a + 1)" 16 (NoArithmeticAt Bits8)
    refuse scalars "if trunc16 a == 1 then 1 else 2" 4 (NoArithmeticAt Bits16)
    refuse scalars "zext a" 1 (CannotWiden Bits64)

[<Fact>]
let ``scalars and regions do not stand in for each other`` () =
    refuse oneRegion "r + 1" 1 (NotAScalar rw8)
    refuse oneRegion "store_u64 a 0 a" 11 (NotARegion(bv Bits64))
    refuse oneRegion "a" 1 (WrongType(rw8, bv Bits64))

[<Fact>]
let ``pairs must meet pairs`` () =
    refuse oneRegion "load_u8 r 0" 1 (WrongShape(1, 2))
    refuse oneRegion "(a, r)" 1 (WrongShape(1, 2))
    refuse oneRegion "let (x, y) := r; y" 15 (WrongShape(2, 1))
    refuse oneRegion "let x := split_at r 4; x" 10 (WrongShape(1, 2))
    refuse "(@1 r : LinearRegion 8 RW) : BitVec 64 × LinearRegion 8 RW" "3" 1 (WrongShape(2, 1))

[<Fact>]
let ``a split point must be a written number`` () =
    refuse oneRegion "let (x, y) := split_at r (trunc32 a); join x y" 27 MustBeLiteral

// ---- Linearity ----

[<Fact>]
let ``grades must suit the type`` () =
    rejects 1 11 ErasedBinderUnsupported "def f (@0 a : BitVec 64) : BitVec 64 := 1"
    rejects 1 11 ScalarMustBeUnrestricted "def f (@1 a : BitVec 64) : BitVec 64 := a"
    rejects 1 8 RegionMustBeLinear "def f (r : LinearRegion 8 RW) : LinearRegion 8 RW := r"
    rejects 1 11 RegionMustBeLinear "def f (@ω r : LinearRegion 8 RW) : LinearRegion 8 RW := r"

[<Fact>]
let ``a region cannot be dropped`` () =
    rejects 1 11 (LinearValueUnused "r") "def f (@1 r : LinearRegion 8 RW) : BitVec 64 := 1"
    refuse oneRegion "let (x, y) := split_at r 8; x" 9 (LinearValueUnused "y")
    refuse oneRegion "let (x, s) := load_u8 r 0; store_u8 r 0 x" 37 (LinearValueUsedTwice "r")
    rejects 2 8 (LinearValueUnused "r") "def f (@1 r : LinearRegion 8 RW) : BitVec 64 :=\nlet (x,r) := load_u64 r 0; x"

[<Fact>]
let ``a region cannot be used twice`` () =
    refuse oneRegion "join r r" 8 (LinearValueUsedTwice "r")
    refuse oneRegion "let s := r; store_u64 r 0 a" 23 (LinearValueUsedTwice "r")
    refuse oneRegion "let s := store_u64 r 0 a; r" 27 (LinearValueUsedTwice "r")

[<Fact>]
let ``renaming a region moves it`` () =
    refuse oneRegion "let s := r; let t := s; s" 25 (LinearValueUsedTwice "s")
    refuse "(@1 r : LinearRegion 8 RW) : BitVec 64" "let s := r; 1" 5 (LinearValueUnused "s")

[<Fact>]
let ``both arms must use the same regions`` () =
    let header = "(@1 r : LinearRegion 8 RW) (@1 s : LinearRegion 8 RW) (a : BitVec 64) : LinearRegion 8 RW"
    refuse header "if a == 0 then r else s" 1 (ArmsDisagreeOnLinearValue "r")
    // Dropped in one arm only, then used after the join.
    refuse oneRegion "let x := if a == 0 then (let (x, r) := load_u64 r 0; x) else a; r" 34 (LinearValueUnused "r")

[<Fact>]
let ``a region used inside an arm is gone afterwards`` () =
    refuse oneRegion "let s := if a == 0 then r else store_u64 r 0 a; join s r" 56 (LinearValueUsedTwice "r")
    refuse oneRegion "if a == 0 then join r r else r" 23 (LinearValueUsedTwice "r")

[<Fact>]
let ``a region neither arm uses is still dropped at the end`` () =
    inBody "(@1 r : LinearRegion 8 RW) (a : BitVec 64) : BitVec 64" "if a == 0 then 1 else 2"
    |> rejects 1 11 (LinearValueUnused "r")

[<Fact>]
let ``halves that an arm may have swapped cannot be joined`` () =
    let body = "let (x, y) := split_at r 4; let (x, y) := if a == 0 then (x, y) else (y, x); join x y"
    let lost = LostTrack(LowPart, AfterConditional { Line = 2; Column = 43 })
    refuseJoin oneRegion body 78 (named "x" "y") lost

[<Fact>]
let ``the high part can be the one that an arm lost`` () =
    let header = "(@1 r : LinearRegion 8 RW) (@1 s : LinearRegion 4 RW) (a : BitVec 64)"
    let returns = " : LinearRegion 8 RW × LinearRegion 4 RW"
    let body = "let (x, y) := split_at r 4; let (y, s) := if a == 0 then (y, s) else (s, y); (join x y, s)"
    let lost = LostTrack(HighPart, AfterConditional { Line = 2; Column = 43 })
    refuseJoin (header + returns) body 79 (named "x" "y") lost

[<Fact>]
let ``a region a helper lost track of is blamed on the helper, not on a later if`` () =
    let pick =
        "def pick (@1 x : LinearRegion 4 RW) (@1 y : LinearRegion 4 RW) (c : BitVec 64)\n"
        + "    : LinearRegion 4 RW × LinearRegion 4 RW := if c == 0 then (x, y) else (y, x)\n"

    let header = "def f (@1 r : LinearRegion 8 RW) (a : BitVec 64) : LinearRegion 8 RW :=\n"
    let body = "let (x, y) := split_at r 4; let (x, y) := pick x y a; let (x, y) := if a == 0 then (x, y) else (y, x); join x y"
    let lost = LostTrack(LowPart, InCallTo "pick")
    rejectsJoin 4 104 (named "x" "y") lost (pick + header + body)

// ---- Rules the LLIR validator owns, with the place in the source ----

[<Fact>]
let ``accesses must be shown to be in bounds`` () =
    refuse oneRegion "store_u64 r 1 a" 1 (Refused(AccessOutOfBounds 8u))
    refuse oneRegion "let r := store_u64 r 0 a; store_u8 r (trunc32 a) 1" 27 (Refused(AccessOutOfBounds 8u))
    refuse oneRegion "let r := if a < 9 then store_u8 r (trunc32 a) 1 else r; r" 24 (Refused(AccessOutOfBounds 8u))
    refuse oneRegion "let (x, y) := split_at r 9; join x y" 15 (Refused(SplitOutOfBounds 8u))

[<Fact>]
let ``a read-only region cannot be written`` () =
    refuse "(@1 r : LinearRegion 8 R) : LinearRegion 8 R" "store_u8 r 0 1" 1 (Refused(PermissionDenied ReadWrite))
    refuse "(@1 r : LinearRegion 8 R) : LinearRegion 8 RW" "r" 1 (WrongType(rw8, ro8))

[<Fact>]
let ``only neighbours can be joined`` () =
    let order = wrongOrder (extent 4L 4u) (extent 0L 4u)
    refuseJoin oneRegion "let (x, y) := split_at r 4; join y x" 29 (named "y" "x") order

    refuse
        "(@1 r : LinearRegion 4294967295 R) (@1 s : LinearRegion 1 R) : LinearRegion 0 R"
        "join r s"
        1
        (Refused RegionLengthOverflow)

[<Fact>]
let ``a divisor must be shown not to be zero`` () =
    refuse scalars "1 + a / a" 7 (Refused DivisorMayBeZero)
    refuse scalars "a % 0" 3 (Refused DivisorMayBeZero)

[<Fact>]
let ``whole functions and modules can be refused`` () =
    rejects 1 1 (Refused EmptyModule) "-- nothing\n"
    rejects 1 5 (Refused RecursiveCall) "def f : BitVec 64 := g def g : BitVec 64 := f"
    let six = [ 1..6 ] |> List.map (fun i -> $"(a{i} : BitVec 64)") |> String.concat " "
    rejects 1 5 (Refused(TooManyParameters(5, 6))) $"def f {six} : BitVec 64 := a1"
    rejects 1 5 (Refused(NotASignatureType(bv Bits64))) "def f : BitVec 64 × BitVec 64 := (1, 2)"

// ---- Split regions through calls ----

/// Runs `body` on line 2 with a region of 8 bytes in reach of these helpers.
let private withHelpers (body: string) : string =
    $"def f {oneRegion} :=\n{body}\n
      def same (@1 r : LinearRegion 4 RW) : LinearRegion 4 RW := r
      def swap (@1 r : LinearRegion 4 RW) (@1 s : LinearRegion 4 RW) (a : BitVec 64)
          : LinearRegion 4 RW × LinearRegion 4 RW :=
        if a == 0 then (r, s) else (s, r)
      def halve (@1 r : LinearRegion 4 RW) : LinearRegion 2 RW × LinearRegion 2 RW := split_at r 2"

let private refuseCall body column fault = withHelpers body |> rejects 2 column fault

[<Fact>]
let ``calls that do not keep the parts in place prevent a join`` () =
    let refuseParts body column parts reason = withHelpers body |> rejectsJoin 2 column parts reason
    let same = ResultOf "same", ResultOf "same"
    let order = wrongOrder (extent 4L 4u) (extent 0L 4u)
    refuseParts "let (x, y) := split_at r 4; join (same y) (same x)" 29 same order
    let lost = LostTrack(LowPart, InCallTo "swap")
    refuseParts "let (x, y) := split_at r 4; let (x, y) := swap x y a; join x y" 55 (named "x" "y") lost
    // A gap: bytes 2 to 4 are missing between the first part and `y`.
    let missing = gap (extent 0L 2u) (extent 4L 4u)
    refuseParts "let (x, y) := split_at r 4; let (p, q) := halve x; join (join p y) q" 58 (named "p" "y") missing

[<Fact>]
let ``calls use up their regions like anything else`` () =
    refuseCall "let (x, y) := split_at r 4; let z := same x; join x y" 51 (LinearValueUsedTwice "x")
    refuseCall "let (x, y) := split_at r 4; let z := same x; join z z" 53 (LinearValueUsedTwice "z")
    refuseCall "let (x, y) := split_at r 4; let y := same y; r" 46 (LinearValueUsedTwice "r")
    refuseCall "let (x, y) := split_at r 8; x" 9 (LinearValueUnused "y")

[<Fact>]
let ``a function cannot join two of its parameters`` () =
    rejectsJoin
        2
        1
        (named "x" "y")
        SeparateOrigins
        "def g (@1 x : LinearRegion 4 RW) (@1 y : LinearRegion 4 RW) : LinearRegion 8 RW :=
join x y
def f (@1 r : LinearRegion 8 RW) : LinearRegion 8 RW :=
let (x, y) := split_at r 4; g x y"

/// Two 4 byte regions of separate origin, or one of 8 bytes, and helpers on them.
let private twoRegions (body: string) : string =
    $"def f (@1 r : LinearRegion 4 RW) (@1 s : LinearRegion 4 RW) : LinearRegion 8 RW :=\n{body}\n
      def same (@1 r : LinearRegion 4 RW) : LinearRegion 4 RW := r"

[<Fact>]
let ``regions from two parameters do not join, with or without calls`` () =
    twoRegions "join r s" |> rejectsJoin 2 1 (named "r" "s") SeparateOrigins
    let results = ResultOf "same", ResultOf "same"
    twoRegions "join (same r) (same s)" |> rejectsJoin 2 1 results SeparateOrigins

[<Fact>]
let ``pieces with a gap between them do not join`` () =
    let source =
        "def f (@1 r : LinearRegion 8 RW) : LinearRegion 4 RW × LinearRegion 4 RW :=
           let (a, rest) := split_at r 2; let (b, c) := split_at rest 4;
           (join a c, b)"

    rejectsJoin 3 13 (named "a" "c") (gap (extent 0L 2u) (extent 6L 2u)) source

[<Fact>]
let ``a helper cannot return only part of its region`` () =
    "def f (@1 r : LinearRegion 4 RW) : LinearRegion 2 RW :=
let (a, b) := split_at r 2; a"
    |> rejects 2 9 (LinearValueUnused "b")

[<Fact>]
let ``a helper that trades its regions trades their places too`` () =
    let source (order: string) =
        $"def f (@1 r : LinearRegion 8 RW) : LinearRegion 8 RW :=
let (x, y) := split_at r 4; let (p, q) := trade x y; join {order}
def trade (@1 x : LinearRegion 4 RW) (@1 y : LinearRegion 4 RW) : LinearRegion 4 RW × LinearRegion 4 RW := (y, x)"

    accept (source "q p") |> ignore
    let order = wrongOrder (extent 4L 4u) (extent 0L 4u)
    source "p q" |> rejectsJoin 2 54 (named "p" "q") order

// ---- What a refused join is told ----

/// Refused for good: nothing in the signature says that the two are neighbours.
[<Fact>]
let ``two parameters are never taken to be neighbours`` () =
    "def g (@1 x : LinearRegion 4 RW) (@1 y : LinearRegion 4 RW) : LinearRegion 8 RW := join x y"
    |> rejectsJoin 1 84 (named "x" "y") SeparateOrigins

[<Fact>]
let ``a part that starts inside the other is an overlap`` () =
    // Only an empty part can.
    let body = "let (x, y) := split_at r 4; let (e, y) := split_at y 0; let w := join x y; join w e"
    let overlap = WrongLayout(Overlap, extent 0L 8u, extent 4L 0u)
    refuseJoin oneRegion body 76 (named "w" "e") overlap

[<Fact>]
let ``an operand that no name stands for is told apart by its place`` () =
    let body = "let (x, y) := split_at r 4; join (let z := y; z) (if a == 0 then x else x)"

    match Compiler.compile (inBody oneRegion body) with
    | Error { Fault = PartsNotAdjacent(low, high, _) } ->
        Assert.Equal({ Name = Variable "z"; Position = { Line = 2; Column = 35 } }, low)
        Assert.Equal({ Name = Unnamed; Position = { Line = 2; Column = 51 } }, high)
    | other -> Assert.Fail $"{other}"
