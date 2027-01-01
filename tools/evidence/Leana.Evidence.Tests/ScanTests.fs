/// The planted values are fakes, put together at run time so that no scanner trips over this file.
module Leana.Evidence.Tests.ScanTests

open System
open System.Text
open System.Threading.Tasks
open Leana.Evidence
open Xunit

let private scanBytes (allowances: ScanAllowance list) (bytes: byte[]) : TaskResult<unit> =
    Scan.document Sample.identity allowances "audit/sample.log" bytes Sample.none

let private scan (allowances: ScanAllowance list) (text: string) : TaskResult<unit> =
    scanBytes allowances (Encoding.UTF8.GetBytes text)

let private random: string = "q7Zp2LxV9aTf4RkW8sYb3NcD6mHg1JuE5oQi"

let private planted: (string * string) list =
    [ "github-token", "ghp_" + random
      "github-token", "github_pat_" + random
      "aws-access-key", "AKIA" + "Q7ZP2LXV9ATF4RKW"
      "slack-token", "xoxb-" + "123456789012-abcdefABCDEF"
      "slack-token", "https://hooks.slack.com" + "/services/T000/B000/x"
      "json-web-token", "eyJ" + "hbGciOiJIUzI1NiJ9" + ".eyJ" + "zdWIiOiIxMjM0In0" + ".c2lnbmF0dXJl"
      "authorization-header", "Authorization: Bearer " + random
      "authorization-header", "authorization: Basic " + "dXNlcjpwYXNz"
      "private-key", "-----BEGIN OPENSSH " + "PRIVATE KEY-----"
      "private-key", "-----BEGIN " + "PRIVATE KEY-----"
      "secret-assignment", "aws_secret_access_key = " + random
      "secret-assignment", "\"apiKey\": \"" + random + "\""
      "secret-assignment", "DB_PASSWORD=" + random
      "email-address", "someone@" + "example.com"
      "ip-address", "connected to 203.0.113." + "7 port 22"
      "ip-address", "listening on 2001:db8::" + "1"
      "ip-address", "peer fe80::" + " on the link"
      "ip-address", "bound to ::" + "1"
      "ip-address", "from 2001:db8::" + "1: refused"
      "ip-address", "addr:2001:db8:85a3::" + "8a2e:370:7334"
      "ip-address", "IPv6:2a01:4f8:c17:" + "1234::1"
      "ip-address", "host_2001:db8::" + "1"
      "ip-address", "bad:2001:db8:85a3:1:" + "2:3:4:5"
      "ip-address", "listening on [2001:db8::" + "1]:443"
      "ip-address", "connected to 203.0.113." + "7:22"
      "ip-address", "client::2001:db8::" + "1"
      "ip-address", "bad::2001:db8::" + "1"
      "ip-address", "a1::b2::fe80::" + "1"
      "ip-address", "peer fdab:cdef::" + "face"
      "ip-address", "from fd12::" + "1 and ff02::" + "1"
      "ip-address", "mapped ::ffff:" + "c000:201"
      "ip-address", "via 64:ff9b::" + "c000:201"
      "authorization-header", "Authorization: token " + "9f8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c"
      "authorization-header", "\"authorization\": \"ApiKey " + random + "\""
      "authorization-header", "Authorization: " + "9f8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c"
      "secret-assignment", "password='-" + "Xy7!qLm2#vR9$kT4'"
      "secret-option", "login --password \"-" + "Xy7!qLm2#vR9$kT4\""
      "url-credentials", "postgres://admin:" + "pw@dbhost:5432/x"
      "url-credentials", "redis://:" + "hunter2@cache/0"
      "ip-address", "addr:203.0.113." + "7"
      "ip-address", "host_203.0.113." + "7"
      "secret-assignment", "DB_PASSWORD=Sup3r$ecret!" + "Passw0rd"
      "secret-option", "login --token " + "9f8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c"
      "secret-option", "run --api-key=" + random
      "api-key", "using sk-ant-" + "api03-" + random
      "api-key", "using sk_live_" + random
      "api-key", "using AIza" + "SyA9f3Kq7Lp2Xv8Rt4Wm6Nc1Hb5Jd0Gz3Ue"
      "hostname", "vault.prod.Leana.Codegen.X64.Tests.CompilerTests." + "internal"
      "hostname", "my_host." + "internal"
      "home-directory", "/home/" + "someone/project"
      "home-directory", "/Users/" + "someone/project"
      "home-directory", "/root/" + ".cargo"
      "username", "built by Planted-User today"
      "hostname", "on planted-host at noon"
      "hostname", "db1.corp." + "internal" ]

[<Fact>]
let ``every rule finds its planted value and reports file, line and rule but not the value`` () =
    task {
        for rule, value in planted do
            let! error = scan [] $"first line\nprefix {value}\nlast line\n" |> Expect.error

            match error with
            | SensitiveData findings ->
                Assert.Contains({ File = "audit/sample.log"; Line = 2; Rule = rule }, findings)
                Assert.DoesNotContain(value, EvidenceError.describe error)
            | other -> failwith $"{rule}: {EvidenceError.describe other}"
    }

[<Fact>]
let ``ordinary log lines pass`` () =
    let lines =
        [ "Verified module: Leana.LRAT.Pulse"
          "/nix/store/4vwbb8fyrpq097aclclp95wyhgq43vka-fstar-2026.12.20/lib/fstar"
          "0c97adce60b09185c5053efc408c3381aced05b3727723ffeab68d1046075030  kernel.c"
          "elapsed 12:34:56.789, version 10.0.405, Leana::add, section 1.2.3"
          "\"startedAt\": \"2026-12-31T12:34:56.1234567+00:00\""
          "token: linear region; secret = xxxxxxxxxxxxxxxxxxxxxxxx"
          "999.999.999.999 is no address"
          "row |> Result.map (fun entry -> entry :: parsed)"
          "use std::fs; Vec::new(); solana_sbpf::ebpf::ADD64; core::fmt::Debug"
          "Leana.LRAT::add_one and <T>::add_x and Self::Add"
          "a::b; bad::add; dead::beef; face::cafe; fade::add; x::b0::b1::rest; a1::a2"
          "<u64 as Add>::add(self) and Vec::<u8>::dec and (e)::add and [c]::bb"
          "password_file = --from-stdin; https://example.org/a:b@c and git+ssh://git@host/x"
          "Authorization: required for this; see the authorization: token section"
          "version 1.2.3.4.5 and v1.2.3.4, MAC 0a:1b:2c:3d:4e:5f"
          "SHA256 fingerprint AB:CD:EF:01:23:45:67:89:AB:CD:EF:01:23:45:67:89:AB:CD:EF:01"
          "usage: tool --token-file <path>; --password prompt" ]

    task { do! scan [] (String.Join("\n", lines)) |> Expect.ok }

[<Fact>]
let ``values in UTF-16 text and in binary data are found`` () =
    task {
        let value = "ghp_" + random
        let binary = Array.concat [ [| 0uy; 255uy; 10uy; 200uy |]; Encoding.ASCII.GetBytes $" {value} "; [| 1uy; 254uy |] ]

        for bytes in [ Encoding.Unicode.GetBytes $"text {value}"; binary ] do
            let! error = scanBytes [] bytes |> Expect.error
            Assert.True error.IsSensitiveData
    }

[<Fact>]
let ``an allowance covers only its own rule, file and text`` () =
    task {
        let text = "127.0.0." + "1"

        let allowance =
            { Rule = "ip-address"
              Path = "audit/"
              Text = text
              Reason = "The loopback address names no machine." }

        do! scan [ allowance ] $"bound to {text}" |> Expect.ok

        let insufficient =
            [ { allowance with Rule = "hostname" }
              { allowance with Path = "audit/other.log" }
              { allowance with Text = "127.0.0." + "2" } ]

        for other in insufficient do
            let! error = scan [ other ] $"bound to {text}" |> Expect.error
            Assert.True error.IsSensitiveData

        let! second = scan [ allowance ] $"{text} and 127.0.0.{2}" |> Expect.error
        Assert.True second.IsSensitiveData
    }

[<Fact>]
let ``a bundle is scanned in its paths and in its manifest too`` () =
    task {
        let! repository, collected = Sample.createCollected ()
        use _ = repository

        let scanFor (identity: Scan.Identity) =
            Scan.bundle identity [] Bundle.standardLimits "the copy" (Sample.bundlePath collected) Sample.none
            |> Expect.error

        let findingsOf (error: EvidenceError) =
            match error with
            | SensitiveData findings -> findings
            | other -> failwith (EvidenceError.describe other)

        let! inPath = scanFor { Sample.identity with User = "attestation" }
        Assert.Contains({ File = "(a file path)"; Line = 0; Rule = "username" }, findingsOf inPath)
        let! inManifest = scanFor { Sample.identity with User = "frozen" }
        Assert.Contains(findingsOf inManifest, fun finding -> finding.File = Schema.ManifestEntry)
    }

/// Such an error is recorded in a validation, which is committed publicly.
[<Fact>]
let ``a rejected copy is named by its source, never by where its file lies`` () =
    Files.withTemporaryDirectory (fun directory ->
        task {
            let path = IO.Path.Combine(directory, "copy.tar.gz")
            IO.File.WriteAllText(path, "not a bundle")

            let! fault =
                Scan.bundle Sample.identity [] Bundle.standardLimits "the copy" path Sample.none |> Expect.error

            match fault with
            | RejectedBundle(source, _) -> Assert.Equal("the copy", source)
            | other -> failwith (EvidenceError.describe other)

            let! repository, collected = Sample.createCollected ()
            use _ = repository
            let missing = IO.Path.Combine(directory, "missing.tar.gz")
            let verify = Verification.verify Bundle.standardLimits collected.Record "the copy" missing Sample.none
            let! error = verify |> Expect.error
            Assert.DoesNotContain(directory, EvidenceError.describe error)
        })
