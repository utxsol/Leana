/// Entry point: checks a `.kcert` buffer against Stages 1-4 only, so acceptance means neither well-typed nor sBPF-safe.
module Leana.Entry.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Layout
open Leana.Spec.Wire
open Leana.Memory.Pulse
open FStar.UInt32 { ( * ), (<) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module SZ = FStar.SizeT
module Seq = FStar.Seq
module Spec = Leana.Spec
module Stage4 = Leana.Spec.Stage4
module Framing = Leana.Framing.Pulse
module Aux = Leana.Aux.Pulse
module Arena = Leana.Arena.Pulse
module LRAT = Leana.LRAT.Pulse

/// Scratch words to allocate for a header with these counts. The kernel's own check uses the same value.
let required_scratch_words (node_count aux_pool_words lrat_word_count sbpf_word_count: U32.t)
  : r: U32.t{U32.v r <= U32.v max_scratch_words} =
  required_words node_count aux_pool_words lrat_word_count sbpf_word_count

/// The exported helper is the kernel's own scratch need: Stage 1's 0x0106 capacity check compares
/// `scratch_len` against this same function of the parsed header.
let helper_is_the_kernels_check (h: header)
  : Lemma (required_scratch_words h.node_count h.aux_words h.lrat_words h.sbpf_words
           == needed_scratch h)
  = ()

/// A buffer that Stage 1 accepted was given at least the exported helper's answer for its header.
let acceptance_bound_by_helper (s: bytes{64 <= Seq.length s}) (scratch_len: nat)
  : Lemma (requires stage1 s scratch_len = ok)
          (ensures U32.v (required_scratch_words (parse_header s).node_count (parse_header s).aux_words
                           (parse_header s).lrat_words (parse_header s).sbpf_words) <= scratch_len)
  = header_status_sized s scratch_len

/// The helper's answer covers the three ranges that share the buffer. First, the SHA-256 work area.
let scratch_covers_sha256 (n a l sb: U32.t)
  : Lemma (U32.v sha256_words <= U32.v (required_scratch_words n a l sb))
  = ()

/// Second, the kinds table that Stages 2 and 3 classify records into.
let scratch_covers_aux (h: header)
  : Lemma (requires not (exceeds_ceiling h))
          (ensures U32.v h.aux_words <= U32.v (needed_scratch h))
  = ()

/// Third, the literal marks and the three clause tables of Stage 4, whenever there is a stream.
let scratch_covers_lrat (h: header)
  : Lemma (requires not (exceeds_ceiling h) /\ h.lrat_words <> 0ul)
          (ensures U32.v (LRAT.stream_words h.lrat_words) <= U32.v (needed_scratch h))
  = ()

/// With no LRAT section Stage 4 never runs its stream code: the kernel returns before touching it,
/// the need shrinks to the larger of the SHA-256 and kinds ranges, and the stream has no obligations.
let empty_lrat_skips_stage4 (s: bytes{sized s})
  : Lemma (let h = parse_header s in
           let stream = Spec.lrat_section s in
           h.lrat_words = 0ul ==>
             (U32.v (needed_scratch h)
                == U32.v (maximum sha256_words (minimum h.aux_words max_aux_pool_words))
              /\ (let verdict = Stage4.obligations stream 0 0 in
                  verdict.code = ok /\ verdict.count = 0)))
  = Stage4.obligations_unfold (Spec.lrat_section s) 0 0

/// `h` is the header of `s`, whose sections have the declared sizes, and `n` words of scratch are enough.
let framed (s: bytes) (h: header) (n: nat) : prop =
  sized s /\ h == parse_header s /\ U32.v (needed_scratch h) <= n

/// Stages 2 and 3 of `Spec.verify_payload`.
let structure_status (s: bytes{sized s}) : GTot U32.t =
  let h = parse_header s in
  let aux_result = Leana.Spec.Aux.stage2 h.flags (Spec.aux_section s) in
  if aux_result <> ok then aux_result
  else Leana.Spec.Arena.stage3 h.flags h.root h.node_count (Spec.arena_section s) (Spec.aux_section s)

fn check_framing (input: A.array U8.t) (input_len: SZ.t) (scratch: A.array U32.t) (scratch_len: SZ.t)
    (h: header) (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires A.pts_to scratch t0
  requires pure (SZ.v input_len == Seq.length s /\ SZ.v scratch_len == Seq.length t0 /\
                 64 <= Seq.length s /\ h == parse_header s)
  returns r: U32.t
  ensures exists* t. A.pts_to scratch t ** pure (Seq.length t == Seq.length t0)
  ensures pure (r == stage1 s (SZ.v scratch_len) /\ (r == ok ==> framed s h (SZ.v scratch_len)))
{
  let first_word = read_word input 0ul 0ul;
  let status = Framing.checked_header h first_word input_len scratch_len;
  Framing.checked_header_correct s input_len scratch_len;
  if (status <> ok) {
    status
  } else {
    header_status_sized s (SZ.v scratch_len);
    A.pts_to_len scratch;
    open_prefix scratch sha256_words;
    let matches = Framing.check_digest input (Framing.file_bytes h) scratch;
    close_prefix scratch sha256_words;
    if matches { ok } else { err_hdr_sha256_mismatch }
  }
}

/// Stages 2 and 3, on scratch narrowed to the table of record kinds that they share.
fn check_records (input: A.array U8.t) (scratch: A.array U32.t)
    (h: header{not (exceeds_ceiling h)}) (#pm: perm) (#s: erased bytes) (#k0: erased words)
  preserves A.pts_to input #pm s
  requires region scratch kinds_base h.aux_words k0
  requires pure (sized s /\ h == parse_header s)
  returns r: U32.t
  ensures exists* k. region scratch kinds_base h.aux_words k
  ensures pure (sized s /\ r == structure_status s)
{
  let base = Framing.aux_base h;
  let walked = Aux.walk_pool input base h.aux_words h.flags scratch;
  if (walked <> ok) {
    walked
  } else {
    Arena.check_arena input header_words h.node_count base h.aux_words h.flags h.root scratch
  }
}

fn check_structure (input: A.array U8.t) (scratch: A.array U32.t)
    (h: header{not (exceeds_ceiling h)}) (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires A.pts_to scratch t0
  requires pure (framed s h (Seq.length t0))
  returns r: U32.t
  ensures exists* t. A.pts_to scratch t ** pure (Seq.length t == Seq.length t0)
  ensures pure (sized s /\ r == structure_status s)
{
  A.pts_to_len scratch;
  open_prefix scratch h.aux_words;
  with k0. assert (region scratch 0ul h.aux_words k0);
  rewrite (region scratch 0ul h.aux_words k0) as (region scratch kinds_base h.aux_words k0);
  let r = check_records input scratch h;
  with k. assert (region scratch kinds_base h.aux_words k);
  rewrite (region scratch kinds_base h.aux_words k) as (region scratch 0ul h.aux_words k);
  close_prefix scratch h.aux_words;
  r
}

/// The obligations of Stage 4. An empty section needs no scratch and has no obligations.
fn check_certificates (input: A.array U8.t) (scratch: A.array U32.t)
    (h: header{not (exceeds_ceiling h)}) (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires A.pts_to scratch t0
  requires pure (framed s h (Seq.length t0))
  returns r: LRAT.summary
  ensures exists* t. A.pts_to scratch t ** pure (Seq.length t == Seq.length t0)
  ensures pure (sized s /\ LRAT.summarizes r (Stage4.obligations (Spec.lrat_section s) 0 0))
{
  if (h.lrat_words = 0ul) {
    Stage4.obligations_unfold (Spec.lrat_section s) 0 0;
    ({ LRAT.stream_status = ok; LRAT.obligation_count = 0ul })
  } else {
    A.pts_to_len scratch;
    open_prefix scratch (LRAT.stream_words h.lrat_words);
    let r = LRAT.check_stream input (Framing.lrat_base h) h.lrat_words scratch;
    close_prefix scratch (LRAT.stream_words h.lrat_words);
    r
  }
}

/// Stages 2-4, for a buffer that passed Stage 1.
fn check_payload (input: A.array U8.t) (scratch: A.array U32.t)
    (h: header{not (exceeds_ceiling h)}) (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires A.pts_to scratch t0
  requires pure (framed s h (Seq.length t0))
  returns r: U32.t
  ensures exists* t. A.pts_to scratch t ** pure (Seq.length t == Seq.length t0)
  ensures pure (sized s /\ r == Spec.verify_payload s)
{
  let structure = check_structure input scratch h;
  if (structure <> ok) {
    structure
  } else {
    let certificates = check_certificates input scratch h;
    if (certificates.stream_status <> ok) {
      certificates.stream_status
    } else {
      Stage4.obligations_count (Spec.lrat_section s) 0 0;
      Arena.check_discharge_nodes input header_words h.node_count certificates.obligation_count
    }
  }
}

/// Checks the `input_len` bytes at `input` and returns the status word of the first check that fails,
/// or 0. The result is `Leana.Spec.verify` of the input bytes and `scratch_len`: it has no term for the
/// contents of `scratch`, so they cannot affect it. `input` is only read; `scratch` is overwritten.
fn verify_kcert_buffer (input: A.array U8.t) (input_len: SZ.t) (scratch: A.array U32.t) (scratch_len: SZ.t)
    (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires A.pts_to scratch t0
  requires pure (SZ.v input_len == Seq.length s /\ SZ.v scratch_len == Seq.length t0)
  returns r: U32.t
  ensures exists* t. A.pts_to scratch t ** pure (Seq.length t == Seq.length t0)
  ensures pure (r == Spec.verify s (SZ.v scratch_len))
{
  if (Framing.size_below input_len 64ul) {
    err_hdr_truncated
  } else {
    let h = Framing.read_header input;
    let framing = check_framing input input_len scratch scratch_len h;
    if (framing <> ok) {
      framing
    } else {
      check_payload input scratch h
    }
  }
}
