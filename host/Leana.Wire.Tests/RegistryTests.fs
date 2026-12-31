module Leana.Wire.Tests.RegistryTests

open System
open System.Globalization
open System.Text.RegularExpressions
open Leana.Wire
open Xunit

/// Code and symbolic name of every row in the tables of `.kcert.md` section 7.
let private specRegistry: (uint32 * string) list =
    Regex.Matches(Repository.readSpec ".kcert.md", @"^\| 0x(0[0-9]{3}) \| (OK_\w+|ERR_\w+) \|", RegexOptions.Multiline)
    |> Seq.map (fun row -> UInt32.Parse(row.Groups[1].Value, NumberStyles.HexNumber), row.Groups[2].Value)
    |> List.ofSeq

[<Fact>]
let ``StatusCode has exactly the codes and names of the spec tables`` () =
    let codes =
        Enum.GetValues<StatusCode>() |> Seq.map (fun code -> uint32 code, string code) |> List.ofSeq

    Assert.NotEmpty specRegistry
    Assert.Equal<(uint32 * string) list>(List.sort specRegistry, List.sort codes)

[<Fact>]
let ``a status word outside the registry keeps its exact value`` () =
    let status = KernelStatus 0x0999u
    Assert.Equal(ValueNone, KernelStatus.tryCode status)
    Assert.Equal(0x0999u, KernelStatus.value status)
    Assert.Contains("0x0999", KernelStatus.describe status)

[<Fact>]
let ``a registered status is described by its code and symbolic name`` () =
    Assert.Equal("0x0204 ERR_ARENA_ACYCLICITY_VIOLATION", KernelStatus.describe (KernelStatus 0x0204u))
