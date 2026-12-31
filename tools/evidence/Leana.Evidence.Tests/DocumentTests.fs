module Leana.Evidence.Tests.DocumentTests

open System.Text
open Leana.Evidence
open Xunit

let private parse (text: string) : Result<StoredCopy, EvidenceError> =
    Json.parse<StoredCopy> "sample" (Encoding.UTF8.GetBytes text)

[<Fact>]
let ``a document round-trips and always serializes to the same bytes`` () =
    let copy = { Store = "primary"; Location = "/archive" }
    Assert.Equal(Ok copy, Json.parse<StoredCopy> "sample" (Json.serialize copy))
    Assert.Equal<byte[]>(Json.serialize copy, Json.serialize copy)

[<Theory>]
[<InlineData("""{"store":"a"}""")>]
[<InlineData("""{"store":"a","location":null}""")>]
[<InlineData("""{"store":"a","location":"b","extra":1}""")>]
[<InlineData("""{"store":"a","store":"c","location":"b"}""")>]
[<InlineData("null")>]
[<InlineData("")>]
[<InlineData("{")>]
let ``a document with missing, null, unknown or repeated members is refused`` (text: string) =
    Assert.True(Result.isError (parse text))

[<Theory>]
[<InlineData("audit/runs/a.log", true)>]
[<InlineData(".kcert.md", true)>]
[<InlineData("", false)>]
[<InlineData("/etc/passwd", false)>]
[<InlineData("../a", false)>]
[<InlineData("a/../b", false)>]
[<InlineData("a/./b", false)>]
[<InlineData("a//b", false)>]
[<InlineData("a/", false)>]
[<InlineData("a\\b", false)>]
[<InlineData("a\nb", false)>]
let ``only normal relative paths are safe`` (path: string, expected: bool) =
    Assert.Equal(expected, Files.isSafeRelativePath path)

[<Theory>]
[<InlineData("g1", true)>]
[<InlineData("sandbox-red-team", true)>]
[<InlineData("", false)>]
[<InlineData("..", false)>]
[<InlineData("-g1", false)>]
[<InlineData("a/b", false)>]
[<InlineData("a b", false)>]
[<InlineData("a:b", false)>]
let ``names are single path segments that cannot be read as an option`` (name: string, expected: bool) =
    Assert.Equal(expected, Files.isName name)

[<Fact>]
let ``calling the tool without a valid command exits with 2`` () =
    Assert.Equal(2, Program.entryPoint [||])
    Assert.Equal(2, Program.entryPoint [| "collect"; "--gate"; "g1" |])
    Assert.Equal(2, Program.entryPoint [| "verify"; "--record"; "a"; "--bundle"; "b"; "--force"; "c" |])
