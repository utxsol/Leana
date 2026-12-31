/// Stage 1 in Pulse: header, ceilings, scratch size, exact size, flags and payload digest.
module Leana.Framing.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Layout
open Leana.Spec.Wire
open Leana.Memory.Pulse
open FStar.UInt32 { (+), (-), ( * ), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module SZ = FStar.SizeT
module Seq = FStar.Seq
module Spec = Leana.Spec
module SHA = Leana.Spec.SHA256
module Digest = Leana.SHA256.Pulse

/// `n < x`, for a size of any width. Splitting at 32768 keeps every conversion below 16 bits, so no
/// assumption about the width of `size_t` is needed.
let size_below (n: SZ.t) (x: U32.t{U32.v x < pow2 31}) : b: bool{b == (SZ.v n < U32.v x)} =
  let high = SZ.uint32_to_sizet (U32.div x 32768ul) in
  let low = SZ.uint32_to_sizet (U32.rem x 32768ul) in
  let n_high = SZ.div n 32768sz in
  let n_low = SZ.rem n 32768sz in
  SZ.lt n_high high || (n_high = high && SZ.lt n_low low)

/// Word offsets of the sections and length of the file, for a header within its ceilings.
let aux_base (h: header{not (exceeds_ceiling h)}) : r: U32.t{U32.v r == aux_offset h} =
  header_words + words_per_node * h.node_count
let lrat_base (h: header{not (exceeds_ceiling h)}) : r: U32.t{U32.v r == lrat_offset h} =
  aux_base h + h.aux_words
let sbpf_base (h: header{not (exceeds_ceiling h)}) : r: U32.t{U32.v r == sbpf_offset h} =
  lrat_base h + h.lrat_words
let file_bytes (h: header{not (exceeds_ceiling h)}) : r: U32.t{U32.v r == Prims.op_Star 4 (file_words h)} =
  4ul * (sbpf_base h + h.sbpf_words)

fn read_header (input: A.array U8.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (64 <= Seq.length s)
  returns h: header
  ensures pure (64 <= Seq.length s /\ h == parse_header s)
{
  let version = read_word input 0ul 1ul;
  let flags = read_word input 0ul 2ul;
  let root = read_word input 0ul 3ul;
  let node_count = read_word input 0ul 4ul;
  let aux_words = read_word input 0ul 5ul;
  let lrat_words = read_word input 0ul 6ul;
  let sbpf_words = read_word input 0ul 7ul;
  ({ version; flags; root; node_count; aux_words; lrat_words; sbpf_words })
}

fn read_digest_word (input: A.array U8.t) (i: U32.t{U32.v i < 8}) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (64 <= Seq.length s)
  returns r: U32.t
  ensures pure (64 <= Seq.length s /\ r == digest_word s (U32.v i))
{
  let o = 32ul + 4ul * i;
  let b0 = read_byte input o;
  let b1 = read_byte input (o + 1ul);
  let b2 = read_byte input (o + 2ul);
  let b3 = read_byte input (o + 3ul);
  SHA.be32 b0 b1 b2 b3
}

fn read_digest_field (input: A.array U8.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (64 <= Seq.length s)
  returns r: SHA.state
  ensures pure (64 <= Seq.length s /\ r == digest_field s)
{
  let a = read_digest_word input 0ul;
  let b = read_digest_word input 1ul;
  let c = read_digest_word input 2ul;
  let d = read_digest_word input 3ul;
  let e = read_digest_word input 4ul;
  let f = read_digest_word input 5ul;
  let g = read_digest_word input 6ul;
  let h = read_digest_word input 7ul;
  Digest.make_state a b c d e f g h
}

/// Machine form of `header_status`.
let checked_header (h: header) (first_word: U32.t) (input_len scratch_len: SZ.t) : U32.t =
  if first_word <> magic then err_hdr_bad_magic
  else if major_version h.version <> supported_major_version then err_hdr_unsupported_version
  else if h.flags >= first_reserved_flag then err_hdr_reserved_bits
  else if exceeds_ceiling h then err_hdr_capacity_exceeded
  else if size_below scratch_len (needed_scratch h) then err_hdr_capacity_exceeded
  else if size_below input_len (file_bytes h) || not (size_below input_len (file_bytes h + 1ul))
  then err_hdr_length_mismatch
  else if flag_section_conflict h then err_hdr_flag_section_conflict
  else ok

let checked_header_correct (b: bytes{64 <= Seq.length b}) (input_len scratch_len: SZ.t)
  : Lemma (requires SZ.v input_len == Seq.length b)
          (ensures checked_header (parse_header b) (word b 0) input_len scratch_len ==
                   header_status b (SZ.v scratch_len))
  = ()

/// SHA-256 of the payload against the header's digest field.
fn check_digest (input: A.array U8.t) (len: U32.t) (scratch: A.array U32.t)
    (#pm: perm) (#s: erased bytes) (#t0: erased words)
  preserves A.pts_to input #pm s
  requires region scratch 0ul sha256_words t0
  requires pure (64 <= U32.v len /\ Seq.length s == U32.v len /\
                 U32.v len <= U32.v Digest.max_message_bytes)
  returns r: bool
  ensures exists* t. region scratch 0ul sha256_words t
  ensures pure (64 <= Seq.length s /\ r == digest_matches s)
{
  let expected = read_digest_field input;
  let payload = 4ul * header_words;
  let actual = Digest.digest input payload (len - payload) scratch;
  SHA.same_digest expected actual
}
