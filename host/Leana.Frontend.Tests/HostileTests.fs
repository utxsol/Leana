/// Sources written to crash, hang or exhaust the compiler. Each must give a module or an error.
module Leana.Frontend.Tests.HostileTests

open System.Threading
open Leana.LLIR
open Leana.Frontend
open Leana.Frontend.Tests.Support
open Xunit

/// Far less than the 8 MB of a .NET thread on Linux.
[<Literal>]
let private SmallStackBytes = 524_288

/// Generous for a loaded machine. Anything near it means a pass is no longer close to linear.
[<Literal>]
let private DeadlineMilliseconds = 60_000

/// Compiles on a thread with a small stack and fails if that does not finish in time.
let private compileBounded (source: string) : Result<ValidatedModule, FrontendError> =
    let outcome = ref ValueNone
    let worker = Thread((fun () -> outcome.Value <- ValueSome(Compiler.compile source)), SmallStackBytes)
    worker.IsBackground <- true
    worker.Start()
    Assert.True(worker.Join DeadlineMilliseconds, "the compiler did not finish in time")
    outcome.Value |> ValueOption.defaultWith (fun () -> failwith "the compiler did not return")

let private faultOf (source: string) : FrontendFault =
    match compileBounded source with
    | Ok _ -> failwith "expected a fault, but the source was accepted"
    | Error error -> error.Fault

let private compiles (source: string) : unit =
    match compileBounded source with
    | Ok _ -> ()
    | Error error -> Assert.Fail $"{error}"

let private repeat (count: int) (text: string) : string = String.replicate count text
let private scalarBody (body: string) : string = $"def f (a : BitVec 64) : BitVec 64 := {body}"
let private tooDeep = NestingTooDeep SourceLimits.MaxNesting

[<Fact>]
let ``source text has a maximum length`` () =
    let limit = SourceLimits.MaxSourceLength
    Assert.Equal(Refused EmptyModule, faultOf (repeat limit " "))
    Assert.Equal(SourceTooLong(limit, limit + 1), faultOf (repeat (limit + 1) " "))

let nested: objnull array list =
    [ ("(", "a", ")")
      ("- ", "a", "")
      ("~~~", "a", "")
      ("if a == 0 then ", "a", " else a")
      ("if a == 0 then a else ", "a", "")
      ("let x := ", "a", "; x")
      ("f (", "a", ")")
      ("a + (", "a", ")")
      ("if (", "a", ") == 0 then a else a") ]
    |> List.map (fun (opening, middle, closing) -> [| box opening; box middle; box closing |])

[<Theory; MemberData(nameof nested)>]
let ``deep nesting is refused at the limit and not before`` (opening: string, middle: string, closing: string) =
    let nest depth = scalarBody (repeat depth opening + middle + repeat depth closing)
    Assert.Equal(tooDeep, faultOf (nest (SourceLimits.MaxNesting + 1)))
    Assert.Equal(tooDeep, faultOf (nest 2_000))

    // Calling itself is the one shape here that is wrong at any depth.
    let shallow = compileBounded (nest (SourceLimits.MaxNesting - 1)) |> Result.mapError _.Fault

    match shallow with
    | Ok _
    | Error(Refused RecursiveCall) -> ()
    | Error fault -> Assert.Fail $"{fault}"

[<Fact>]
let ``unclosed nesting is refused`` () = Assert.Equal(tooDeep, faultOf (scalarBody (repeat 60_000 "(")))

[<Fact>]
let ``long chains of let compile`` () =
    compiles (scalarBody (repeat 4_000 "let a := a + 1; " + "a"))
    compiles (scalarBody (repeat 5_000 "let b := a; " + "b"))

[<Fact>]
let ``long chains of operators compile`` () =
    compiles (scalarBody ("a" + repeat 4_000 " + a"))
    compiles (scalarBody ("1" + repeat 2_000 " + 2 * a"))

[<Fact>]
let ``chains past the size of a function are refused`` () =
    let tooMany = Refused(TooManyInstructions(Limits.MaxInstructions + 1))
    Assert.Equal(tooMany, faultOf (scalarBody (repeat 4_200 "let a := a+1; " + "a")))
    Assert.Equal(tooMany, faultOf (scalarBody ("a" + repeat 16_000 " + a")))

[<Fact>]
let ``long lists of arguments, parameters and functions are refused`` () =
    Assert.Equal(WrongArgumentCount("f", 1, 30_000), faultOf (scalarBody ("f" + repeat 30_000 " a")))
    let parameters = [ 1..3_000 ] |> List.map (fun i -> $"(a{i} : BitVec 64)") |> String.concat ""
    Assert.Equal(Refused(TooManyParameters(5, 3_000)), faultOf $"def f {parameters} : BitVec 64 := 1")
    let functions = [ 0 .. Limits.MaxFunctions ] |> List.map (fun i -> $"def f{i} : BitVec 64 := 1 ")
    Assert.Equal(Refused(TooManyFunctions(Limits.MaxFunctions + 1)), faultOf (String.concat "" functions))
    functions |> List.tail |> String.concat "" |> compiles

[<Fact>]
let ``many branches compile up to the block limit`` () =
    let step = "let a := if a == 0 then 1 else a; "
    compiles (scalarBody (repeat 340 step + "a"))
    Assert.Equal(Refused(TooManyBlocks(Limits.MaxBlocks + 1)), faultOf (scalarBody (repeat 400 step + "a")))

[<Fact>]
let ``many live regions across many branches are refused`` () =
    let splits = [ 1..1_000 ] |> List.map (fun i -> $"let (p{i}, r) := split_at r 1; ") |> String.concat ""
    let branches = repeat 300 "let a := if a == 0 then 1 else a; "

    match faultOf $"def f (@1 r : LinearRegion 9000 RW) (a : BitVec 64) : LinearRegion 9000 RW := {splits}{branches}r" with
    | Refused(TooManyInstructions _ | TooManyValues _) -> ()
    | fault -> Assert.Fail $"{fault}"

[<Fact>]
let ``compute units that double with every call are refused`` () =
    let calls = [ 1..200 ] |> List.map (fun i -> $"def f{i} (a : BitVec 64) : BitVec 64 := f{i - 1} (f{i - 1} a) ")
    let source = "def f0 (a : BitVec 64) : BitVec 64 := a " + String.concat "" calls

    match faultOf source with
    | Refused(CuClaimAboveCeiling _) -> ()
    | fault -> Assert.Fail $"{fault}"

[<Fact>]
let ``a call chain deeper than the target allows is refused`` () =
    let calls = [ 1..100 ] |> List.map (fun i -> $"def f{i} (a : BitVec 64) : BitVec 64 := f{i - 1} a ")

    match faultOf ("def f0 (a : BitVec 64) : BitVec 64 := a " + String.concat "" calls) with
    | Refused(CallDepthClaimAboveCeiling _ | CumulativeStackClaimAboveCeiling _) -> ()
    | fault -> Assert.Fail $"{fault}"

[<Fact>]
let ``more live values than a frame holds are refused`` () =
    let lets = [ 1..1_000 ] |> List.map (fun i -> $"let x{i} := a * {i}; ") |> String.concat ""
    let sum = [ 1..1_000 ] |> List.map (fun i -> $"x{i}") |> String.concat " + "

    match faultOf (scalarBody (lets + sum)) with
    | Refused(FrameTooLarge _) -> ()
    | fault -> Assert.Fail $"{fault}"

/// The dearest shape found for the passes behind the frontend: many blocks with many live values.
[<Fact>]
let ``the largest sources finish in time`` () =
    let lets = [ 1..1_500 ] |> List.map (fun i -> $"let x{i} := a * {i}; ") |> String.concat ""
    let branches = repeat 340 "let a := if a == 0 then 1 else a; "
    let sum = [ 1..1_500 ] |> List.map (fun i -> $"x{i}") |> String.concat " + "
    match faultOf (scalarBody (lets + branches + sum)) with
    | Refused(FrameTooLarge _) -> ()
    | fault -> Assert.Fail $"{fault}"

    let branching = [ 1..5 ] |> List.map (fun i -> $"def g{i} (a : BitVec 64) : BitVec 64 := {branches}a ")
    compiles (String.concat "" branching)

[<Theory>]
[<InlineData("\000")>]
[<InlineData("\uD800")>]
[<InlineData("\uFEFFdef")>]
[<InlineData("dеf f : BitVec 64 := 1")>]
[<InlineData("def f\u202E : BitVec 64 := 1")>]
[<InlineData("def f\u00A0: BitVec 64 := 1")>]
let ``characters outside the language are refused`` (source: string) =
    match faultOf source with
    | UnexpectedCharacter _ -> ()
    | fault -> Assert.Fail $"{fault}"

[<Fact>]
let ``no prefix of a program crashes the compiler`` () =
    for length in 0 .. Sample.Length do
        Compiler.compile (Sample.Substring(0, length)) |> ignore

/// Replaces, removes and repeats each word of the sample in turn.
[<Fact>]
let ``no small change to a program crashes the compiler`` () =
    let words = Sample.Substring(Sample.IndexOf '\n').Split(' ', System.StringSplitOptions.RemoveEmptyEntries)
    let compileWords (changed: string array) = Compiler.compile (String.concat " " changed) |> ignore

    for index in 0 .. words.Length - 1 do
        compileWords (Array.removeAt index words)
        compileWords (Array.insertAt index words[index] words)

        for replacement in [ "("; ")"; "let"; "if"; ":="; "0"; "input"; "entry"; "join"; "@1"; "R" ] do
            compileWords (Array.updateAt index replacement words)

[<Fact>]
let ``the same bad source always gives the same error`` () =
    let source = scalarBody "a + b"
    Assert.Equal((faultOf source), (faultOf source))
