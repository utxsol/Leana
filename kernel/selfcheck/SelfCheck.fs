/// Hand-made `.kcert` buffers run through the F# extraction: NIST SHA-256 vectors, expected
/// verdicts for the Stage 1-4 status codes, and dirty-scratch independence.
/// Agent 2 owns the real corpus and the cross-backend parity harness.
module SelfCheck

open System
open Kernel

let put32 (b: byte[]) (off: int) (v: uint32) =
  for i = 0 to 3 do
    b.[off + i] <- byte ((v >>> (8 * i)) &&& 0xFFu)

let get32 (b: byte[]) (off: int) =
  uint32 b.[off] ||| (uint32 b.[off + 1] <<< 8)
  ||| (uint32 b.[off + 2] <<< 16) ||| (uint32 b.[off + 3] <<< 24)

let fnv1a (h: uint32) (bs: byte list) =
  List.fold (fun h b -> (h ^^^ uint32 b) * 16777619u) h bs

/// FNV-1a over the twelve little-endian bytes of three words, as `.kcert` section 3 fixes it.
let hashNode (w0: uint32) (a: uint32) (b: uint32) =
  let word (w: uint32) =
    [ byte (w &&& 0xFFu); byte ((w >>> 8) &&& 0xFFu)
      byte ((w >>> 16) &&& 0xFFu); byte (w >>> 24) ]
  fnv1a (fnv1a (fnv1a 2166136261u (word w0)) (word a)) (word b)

/// NIST FIPS 180-4 vectors, cross-checked against sha256sum.
let nistVectors: (string * string) list = [
  ("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
  ("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
  ("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq",
   "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1");
]

let digestWords (msg: byte[]) =
  let scratch = Array.create 128 0ul
  let st = leana_SHA256_Pulse_digest msg 0u (uint32 msg.Length) scratch
  [| st.a; st.b; st.c; st.d; st.e; st.f; st.g; st.h |]

let hex (bs: byte[]) = bs |> Array.map (sprintf "%02x") |> String.concat ""

let checkNist () =
  nistVectors |> List.iter (fun (msg, want) ->
    let ws = digestWords (Text.Encoding.ASCII.GetBytes msg)
    let got = ws |> Array.collect (fun w ->
      [| byte (w >>> 24); byte (w >>> 16); byte (w >>> 8); byte w |]) |> hex
    if got <> want then
      failwithf "SHA-256 NIST vector failed: msg=\"%s\" got=%s want=%s" msg got want)

/// A header, an Arena of explicit four-word nodes, and the three sections, all little-endian.
/// The digest field is filled with the kernel's own digest of the payload, which the NIST
/// vectors above validate independently.
let build (flags: uint32) (root: uint32) (arena: uint32 list list) (aux: uint32 list) (lrat: uint32 list) (sbpf: uint32 list) =
  let nodeCount = List.length arena
  let totalWords = 16 + 4 * nodeCount + List.length aux + List.length lrat + List.length sbpf
  let buf = Array.create (4 * totalWords) 0uy
  put32 buf 0 0x43414E4Cu
  put32 buf 4 1u
  put32 buf 8 flags
  put32 buf 12 root
  put32 buf 16 (uint32 nodeCount)
  put32 buf 20 (uint32 (List.length aux))
  put32 buf 24 (uint32 (List.length lrat))
  put32 buf 28 (uint32 (List.length sbpf))
  let mutable off = 64
  let emit (ws: uint32 list) = ws |> List.iter (fun w -> put32 buf off w; off <- off + 4)
  arena |> List.iter emit
  emit aux; emit lrat; emit sbpf
  let ws = digestWords buf.[64..]
  Array.iteri (fun i w ->
    buf.[32 + 4 * i] <- byte (w >>> 24); buf.[33 + 4 * i] <- byte (w >>> 16)
    buf.[34 + 4 * i] <- byte (w >>> 8); buf.[35 + 4 * i] <- byte w) ws
  buf

let node (w0: uint32) (a: uint32) (b: uint32) = [ w0; a; b; hashNode w0 a b ]
let universe = node 0x01u 0u 0u
/// Overwrites the digest field with the digest of the payload as it stands now.
let refillDigest (buf: byte[]) =
  let ws = digestWords buf.[64..]
  Array.iteri (fun i w ->
    buf.[32 + 4 * i] <- byte (w >>> 24); buf.[33 + 4 * i] <- byte (w >>> 16)
    buf.[34 + 4 * i] <- byte (w >>> 8); buf.[35 + 4 * i] <- byte w) ws
  buf

/// Runs the kernel on `buf` with `n` words of scratch pre-filled with `fill`.
let runSized (buf: byte[]) (n: int) (fill: uint32) =
  leana_Entry_Pulse_verify_kcert_buffer buf (uint64 (Array.length buf))
    (Array.create n fill) (uint64 n)

/// Sizes scratch from the header counts, as the contract says a host must.
let run (buf: byte[]) (fill: uint32) =
  let need = leana_Entry_Pulse_required_scratch_words (get32 buf 16) (get32 buf 20) (get32 buf 24) (get32 buf 28)
  runSized buf (int need) fill

let mutable failed = 0
let expect (name: string) (got: uint32) (want: uint32) =
  if got <> want then
    failed <- failed + 1
    printfn "FAIL %-26s got 0x%04x want 0x%04x" name got want
  else
    printfn "pass %-26s 0x%04x" name want

let sameAllFills (name: string) (buf: byte[]) (want: uint32) =
  [ 0x00000000u; 0xAAAAAAAAu; 0xFFFFFFFFu ] |> List.iter (fun fill ->
    let got = run buf fill
    if got <> want then
      failed <- failed + 1
      printfn "FAIL %s (scratch fill %08x): got 0x%04x want 0x%04x" name fill got want)
  printfn "pass %-26s 0x%04x (3 scratch fills)" name want

[<EntryPoint>]
let main _ =
  checkNist ()
  printfn "sha-256: NIST vectors pass"

  // Stage 1.
  let okBuf = build 0u 0u [ universe ] [] [] []
  sameAllFills "ok-universe" okBuf 0x0000u
  expect "truncated" (runSized okBuf.[0..62] 128 0u) 0x0101u
  let edit (f: byte[] -> unit) = let b = Array.copy okBuf in f b; b
  expect "magic" (run (edit (fun b -> put32 b 0 0x44414E4Cu)) 0u) 0x0102u
  expect "version" (run (edit (fun b -> put32 b 4 2u)) 0u) 0x0103u
  expect "reserved-flag-bits" (run (edit (fun b -> put32 b 8 16u)) 0u) 0x0104u
  expect "node-ceiling" (run (edit (fun b -> put32 b 16 1048577u)) 0u) 0x0106u
  expect "aux-ceiling" (run (edit (fun b -> put32 b 20 2097153u)) 0u) 0x0106u
  expect "lrat-ceiling" (run (edit (fun b -> put32 b 24 4194305u)) 0u) 0x0106u
  expect "sbpf-ceiling" (run (edit (fun b -> put32 b 28 262145u)) 0u) 0x0106u
  expect "scratch-too-small" (runSized okBuf 127 0u) 0x0106u
  expect "scratch-dirty-ok" (runSized okBuf 128 0xAAAAAAAAu) 0x0000u
  expect "length-mismatch" (run (Array.append okBuf [| 0uy |]) 0u) 0x0105u
  expect "sha-mismatch" (run (edit (fun b -> b.[64] <- b.[64] ^^^ 1uy)) 0u) 0x0108u
  expect "flag-conflict-lrat" (run (build 1u 0u [ universe ] [] [] []) 0u) 0x0107u
  expect "flag-conflict-sbpf" (run (build 2u 0u [ universe ] [] [] []) 0u) 0x0107u
  expect "sbpf-section-too-short"
    (run (build 6u 0u [ universe ] [] [] (List.init 4 (fun _ -> 0u))) 0u) 0x0107u
  sameAllFills "ok-with-sbpf-section"
    (build 6u 0u [ universe ] [] [] (List.init 8 (fun _ -> 0u))) 0x0000u

  // Arena (Stage 3) and its aux-pool views (Stage 2 supplies the kinds).
  expect "arena-empty" (run (build 0u 0u [] [] [] []) 0u) 0x0201u
  expect "arena-bad-root" (run (build 0u 1u [ universe ] [] [] []) 0u) 0x0201u
  expect "arena-unknown-tag" (run (build 0u 0u [ node 0x0Eu 0u 0u ] [] [] []) 0u) 0x0202u
  expect "arena-reserved-bits" (run (build 0u 0u [ node 0x0301u 0u 0u ] [] [] []) 0u) 0x0203u
  expect "arena-acyclicity" (run (build 0u 0u [ node 0x05u 0u 0u ] [] [] []) 0u) 0x0204u
  expect "arena-hash"
    (run (refillDigest (edit (fun b -> put32 b 76 (hashNode 0x01u 0u 0u + 1u)))) 0u) 0x0205u
  expect "aux-bad-offset"
    (run (build 0u 0u [ node 0x50008u 0u 0u ] [] [] []) 0u) 0x0207u
  expect "aux-noncanonical-literal"
    (run (build 0u 0u [ node 0x50008u 0u 0u ] [ 0x00020001u; 0x1FFu; 0u ] [] []) 0u) 0x0208u
  sameAllFills "ok-canonical-literal"
    (build 0u 0u [ node 0x50008u 0u 0u ] [ 0x00020001u; 5u; 0u ] [] []) 0x0000u
  expect "aux-record-length"
    (run (build 0u 0u [ universe ] [ 0x00030001u; 0u; 0u; 0u ] [] []) 0u) 0x0206u
  expect "aux-record-overrun" (run (build 0u 0u [ universe ] [ 0x00020001u ] [] []) 0u) 0x0206u
  expect "aux-disabled-kind"
    (run (build 0u 0u [ universe ] [ 0x00040006u; 0u; 0u; 0u; 0u ] [] []) 0u) 0x0206u
  sameAllFills "ok-x64-record"
    (build 8u 0u [ universe ] [ 0x00040005u; 0u; 0u; 0u; 0u ] [] []) 0x0000u

  // Stage 4. Obligation 0 refutes {a, ~a} by adding the empty clause on RUP hints 1, 2.
  let arena2 = [ universe; node 0x0Cu 0u 0u ]
  let ob0 (close: int) =
    [ 0u; 1u; 2u; uint32 close; 1u; 2u; 1u; 3u ]          // header + clauses (a) and (~a)
  let addEmpty = [ 1u; 3u; 0u; 2u; 1u; 2u ]               // add clause 3 = {}, hints 1, 2
  let deleteOne = [ 2u; 1u; 1u ]                          // delete clause 1
  let withFlags (f: uint32) (lrat: uint32 list) = build 1u f arena2 [] lrat []

  sameAllFills "ok-lrat" (withFlags 0u (ob0 1 @ addEmpty)) 0x0000u
  expect "ok-delete-after-close" (run (withFlags 0u (ob0 2 @ addEmpty @ deleteOne)) 0u) 0x0000u
  expect "lrat-truncated" (run (withFlags 0u [ 0u; 1u; 2u; 1u; 1u; 2u ]) 0u) 0x0401u
  expect "lrat-bad-obligation-id" (run (withFlags 0u [ 1u; 1u; 0u; 0u ]) 0u) 0x0402u
  expect "lrat-bad-max-var" (run (withFlags 0u [ 0u; 0u; 0u; 0u ]) 0u) 0x0403u
  expect "lrat-bad-literal" (run (withFlags 0u [ 0u; 1u; 1u; 0u; 1u; 1u ]) 0u) 0x0403u
  expect "lrat-clause-id-order" (run (withFlags 0u (ob0 1 @ [ 1u; 2u; 0u; 2u; 1u; 2u ])) 0u) 0x0404u
  expect "lrat-hint-inactive" (run (withFlags 0u (ob0 1 @ [ 1u; 3u; 0u; 1u; 99u ])) 0u) 0x0404u
  expect "lrat-delete-unknown" (run (withFlags 0u (ob0 2 @ addEmpty @ [ 2u; 1u; 99u ])) 0u) 0x0404u
  expect "lrat-rup-failed" (run (withFlags 0u (ob0 1 @ [ 1u; 3u; 0u; 1u; 1u ])) 0u) 0x0405u
  expect "lrat-rat-failed"
    (run (withFlags 0u (ob0 1 @ [ 1u; 3u; 1u; 1u; 2u; 0x80000002u ])) 0u) 0x0406u
  expect "lrat-no-empty-clause"
    (run (withFlags 0u (ob0 1 @ [ 1u; 3u; 1u; 2u; 2u; 1u; 2u ])) 0u) 0x0407u
  expect "lrat-bad-op" (run (withFlags 0u (ob0 1 @ [ 9u; 3u; 0u; 0u ])) 0u) 0x0403u
  expect "lrat-discharge-name-high"
    (run (build 1u 0u [ universe; node 0x0Cu 0u 5u ] [] (ob0 1 @ addEmpty) []) 0u) 0x0402u
  expect "lrat-obligation-sequence-broken"
    (run (withFlags 0u (ob0 1 @ addEmpty @ [ 2u; 1u; 0u; 0u ])) 0u) 0x0402u
  // Two obligations in sequence: 0 then 1.
  sameAllFills "ok-two-obligations"
    (withFlags 0u ((ob0 1) @ addEmpty @ [ 1u; 1u; 2u; 1u; 1u; 2u; 1u; 3u ] @ addEmpty)) 0x0000u
  // No LRAT section at all: Stage 4 is never entered.
  sameAllFills "ok-no-lrat-section" (build 0u 0u [ universe ] [] [] []) 0x0000u

  if failed = 0 then printfn "SELF-CHECK PASS" else printfn "SELF-CHECK FAIL: %d" failed
  exit (if failed = 0 then 0 else 1)
