/// Accepted programs go through both existing backends, and the x86-64 library is run.
module Leana.Frontend.Tests.BackendTests

open System.IO
open System.Runtime.InteropServices
open System.Threading
open System.Threading.Tasks
open Leana.LLIR
open Leana.Codegen.SBPF
open Leana.Codegen.X64
open Leana.Frontend.Tests.Support
open Xunit

type private Scalars = delegate of uint64 * uint64 -> uint64
type private Words = delegate of uint32 * uint32 -> uint32
type private Entry = delegate of nativeint -> uint64

let private orFail (outcome: Result<'T, 'E>) : 'T =
    match outcome with
    | Ok value -> value
    | Error error -> failwith $"{error}"

/// Compiles a source for x86-64, audits and loads the library, and runs `body` on it.
let private withLibrary (source: string) (body: nativeint -> unit) : Task =
    task {
        let directory = Directory.CreateTempSubdirectory "leana-frontend-"

        try
            let program = accept source |> X64Compiler.compile |> orFail
            let! library = Toolchain.build program directory.FullName "surface" CancellationToken.None
            let handle = NativeLibrary.Load(orFail library)

            try
                body handle
            finally
                NativeLibrary.Free handle
        finally
            directory.Delete true
    }

let private import<'D when 'D :> System.Delegate> (library: nativeint) (name: string) : 'D =
    Marshal.GetDelegateForFunctionPointer<'D>(NativeLibrary.GetExport(library, name))

/// Each of these is `f` on two scalars, wrapped for sBPF, whose entry takes one region.
let scalarPrograms: TheoryData<string> =
    TheoryData<string>(
        [ "a + b * 3 - 1"
          "(a &&& b) ||| (a ^^^ 0xffffffffffffffff)"
          "shl a b + lshr a 3 + ashr b 65"
          "-a / 7 + ~~~b % 1000"
          "if b != 0 then a / b else a"
          "if slt a b then a - b else if a > b then b - a else 1"
          "zext (trunc32 a * trunc32 b) + zext (trunc16 a) + zext (trunc8 b)" ]
    )

let private scalarSource (body: string) : string =
    $"def f (a : BitVec 64) (b : BitVec 64) : BitVec 64 := {body}
      export def entry (@1 input : LinearRegion 16 RW) : BitVec 64 × LinearRegion 16 RW :=
        let (a, input) := load_u64 input 0;
        let (b, input) := load_u64 input 8;
        (f a b, input)"

let private compilesForBoth (source: string) : unit =
    let compiled = accept source
    let program = SbpfCompiler.compile compiled "entry" |> orFail
    Assert.True(program.WorstCaseCu <= (functionNamed "entry" compiled).Claims.MaxCu)
    X64Compiler.compile compiled |> orFail |> ignore

[<Theory; MemberData(nameof scalarPrograms)>]
let ``scalar programs compile with both backends`` (body: string) = compilesForBoth (scalarSource body)

[<Theory>]
[<InlineData(8)>]
[<InlineData(16)>]
[<InlineData(32)>]
[<InlineData(64)>]
let ``region programs compile with both backends`` (bits: int) =
    compilesForBoth
        $"export def entry (@1 input : LinearRegion 64 RW) : BitVec 64 × LinearRegion 64 RW :=
            let (i, input) := load_u64 input 0;
            let (low, high) := split_at input 32;
            let (x, low) := if i < 9 then load_u{bits} low (trunc32 i) else load_u{bits} low 8;
            let high := if i == 3 then high else store_u{bits} high (trunc32 i &&& 15) x;
            (i, join low high)"

[<Fact>]
let ``the sample program compiles with both backends`` () = compilesForBoth Sample

/// Many live values force both backends to spill inside the planned frame.
[<Fact>]
let ``a function with many live values compiles with both backends`` () =
    let count = 100
    let lets = [ 1..count ] |> List.map (fun i -> $"let x{i} := a * {i} ^^^ b;") |> String.concat " "
    let sum = [ 1..count ] |> List.map (fun i -> $"x{i}") |> String.concat " + "
    compilesForBoth (scalarSource $"{lets} {sum}")

[<Fact>]
let ``the native code computes what the source says at 64 bits`` () =
    let source =
        "export def sub (a : BitVec 64) (b : BitVec 64) : BitVec 64 := a - b
         export def chain (a : BitVec 64) (b : BitVec 64) : BitVec 64 := a - b - 1 + a * b
         export def smaller (a : BitVec 64) (b : BitVec 64) : BitVec 64 := if slt a b then a else b
         export def below (a : BitVec 64) (b : BitVec 64) : BitVec 64 := if a < b then a else b
         export def shift (a : BitVec 64) (b : BitVec 64) : BitVec 64 := ashr a b
         export def ratio (a : BitVec 64) (b : BitVec 64) : BitVec 64 := if b == 0 then 0 else a / b + a % b"

    withLibrary source (fun library ->
        let check name expected (a, b) =
            Assert.Equal<uint64>(expected a b, (import<Scalars> library name).Invoke(a, b))

        let samples = [ 0UL; 1UL; 7UL; 63UL; 0x80000000UL; 0x7fffffffffffffffUL; 0x8000000000000000UL; ~~~0UL ]

        for a, b in List.allPairs samples samples do
            check "sub" (fun a b -> a - b) (a, b)
            check "chain" (fun a b -> a - b - 1UL + a * b) (a, b)
            check "smaller" (fun a b -> if int64 a < int64 b then a else b) (a, b)
            check "below" min (a, b)
            check "shift" (fun a b -> uint64 (int64 a >>> int (b &&& 63UL))) (a, b)
            check "ratio" (fun a b -> if b = 0UL then 0UL else a / b + a % b) (a, b))

[<Fact>]
let ``the native code computes what the source says at 32 bits`` () =
    let source =
        "export def mixed (a : BitVec 32) (b : BitVec 32) : BitVec 32 := -a * 3 - ~~~b
         export def larger (a : BitVec 32) (b : BitVec 32) : BitVec 32 := if sge a b then a else b"

    withLibrary source (fun library ->
        let samples = [ 0u; 1u; 5u; 0x7fffffffu; 0x80000000u; ~~~0u ]

        for a, b in List.allPairs samples samples do
            Assert.Equal((0u - a) * 3u - ~~~b, (import<Words> library "mixed").Invoke(a, b))
            let larger = if int32 a >= int32 b then a else b
            Assert.Equal(larger, (import<Words> library "larger").Invoke(a, b)))

[<Fact>]
let ``the native code reads and writes the region the source names`` () =
    withLibrary Sample (fun library ->
        let words = [| 0x1_0000_0002UL; 9UL; 0UL; 0x5555UL |]
        let pinned = GCHandle.Alloc(words, GCHandleType.Pinned)

        let answer =
            try
                (import<Entry> library "entry").Invoke(pinned.AddrOfPinnedObject())
            finally
                pinned.Free()

        let mix (a: uint64) (b: uint64) = (uint64 (uint32 a * 3u) ^^^ b) + 0x10UL
        let expected = max (mix words[0] words[1]) (mix words[1] words[0])
        Assert.Equal(expected, answer)
        Assert.Equal<uint64 array>([| 0x1_0000_0002UL; 9UL; expected; 0x5555UL |], words))
