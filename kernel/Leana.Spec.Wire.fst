/// Byte-to-word views and Stage 1 of `.kcert` v1.0 (docs/.kcert.md sections 1, 2 and 8).
module Leana.Spec.Wire

open Leana.Types
open Leana.Layout
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Cast = FStar.Int.Cast
module Seq = FStar.Seq
module SHA = Leana.Spec.SHA256

type bytes = Seq.seq U8.t
type words = Seq.seq U32.t

/// Little-endian 32-bit word.
[@@"opaque_to_smt"]
let le32 (b0 b1 b2 b3: U8.t) : U32.t =
  let open FStar.UInt32 in
  Cast.uint8_to_uint32 b0 + Cast.uint8_to_uint32 b1 * 256ul +
  Cast.uint8_to_uint32 b2 * 65536ul + Cast.uint8_to_uint32 b3 * 16777216ul

let word (b: bytes) (i: nat{4 * i + 4 <= Seq.length b}) : U32.t =
  le32 (Seq.index b (4 * i)) (Seq.index b (4 * i + 1))
       (Seq.index b (4 * i + 2)) (Seq.index b (4 * i + 3))

/// The `len` words of `b` that start at word `off`.
let section (b: bytes) (off: nat) (len: nat{4 * (off + len) <= Seq.length b})
  : GTot (s: words{Seq.length s == len}) =
  Seq.init_ghost len (fun i -> word b (off + i))

let section_index (b: bytes) (off: nat) (len: nat{4 * (off + len) <= Seq.length b}) (i: nat{i < len})
  : Lemma (Seq.index (section b off len) i == word b (off + i))
          [SMTPat (Seq.index (section b off len) i)]
  = Seq.init_ghost_index len (fun i -> word b (off + i))

type header = {
  version: U32.t;
  flags: U32.t;
  root: U32.t;
  node_count: U32.t;
  aux_words: U32.t;
  lrat_words: U32.t;
  sbpf_words: U32.t;
}

let parse_header (b: bytes{64 <= Seq.length b}) : header = {
  version = word b 1;
  flags = word b 2;
  root = word b 3;
  node_count = word b 4;
  aux_words = word b 5;
  lrat_words = word b 6;
  sbpf_words = word b 7;
}

let major_version (version: U32.t) : U32.t = U32.logand version 0xFFFFul

let exceeds_ceiling (h: header) : bool =
  let open FStar.UInt32 in
  h.node_count > max_node_count || h.aux_words > max_aux_pool_words ||
  h.lrat_words > max_lrat_words || h.sbpf_words > max_sbpf_words

/// Word offsets of the four payload sections, and the length of the whole file in words.
let aux_offset (h: header) : nat = 16 + 4 * U32.v h.node_count
let lrat_offset (h: header) : nat = aux_offset h + U32.v h.aux_words
let sbpf_offset (h: header) : nat = lrat_offset h + U32.v h.lrat_words
let file_words (h: header) : nat = sbpf_offset h + U32.v h.sbpf_words

let flag_section_conflict (h: header) : bool =
  let open FStar.UInt32 in
  (if has_flag h.flags has_lrat then h.lrat_words = 0ul else h.lrat_words <> 0ul) ||
  (if has_flag h.flags has_sbpf_v3
   then h.sbpf_words < min_sbpf_words || not (has_flag h.flags linear_qtt_strict)
   else h.sbpf_words <> 0ul)

/// The digest field holds the 32 digest bytes in standard SHA-256 output order.
let digest_word (b: bytes{64 <= Seq.length b}) (i: nat{i < 8}) : U32.t =
  SHA.be32 (Seq.index b (32 + 4 * i)) (Seq.index b (33 + 4 * i))
           (Seq.index b (34 + 4 * i)) (Seq.index b (35 + 4 * i))

let digest_field (b: bytes{64 <= Seq.length b}) : SHA.state = {
  a = digest_word b 0; b = digest_word b 1; c = digest_word b 2; d = digest_word b 3;
  e = digest_word b 4; f = digest_word b 5; g = digest_word b 6; h = digest_word b 7;
}

/// Scratch words this header needs in order to be verified.
let needed_scratch (h: header) : U32.t =
  required_words h.node_count h.aux_words h.lrat_words h.sbpf_words

/// The header checks of Stage 1, in the order fixed by section 8, for a caller that supplies
/// `scratch_len` words of scratch.
let header_status (b: bytes{64 <= Seq.length b}) (scratch_len: nat) : U32.t =
  let h = parse_header b in
  if word b 0 <> magic then err_hdr_bad_magic
  else if major_version h.version <> supported_major_version then err_hdr_unsupported_version
  else if U32.gte h.flags first_reserved_flag then err_hdr_reserved_bits
  else if exceeds_ceiling h then err_hdr_capacity_exceeded
  else if scratch_len < U32.v (needed_scratch h) then err_hdr_capacity_exceeded
  else if Seq.length b <> 4 * file_words h then err_hdr_length_mismatch
  else if flag_section_conflict h then err_hdr_flag_section_conflict
  else ok

let digest_matches (b: bytes{64 <= Seq.length b}) : bool =
  SHA.same_digest (digest_field b) (SHA.sha256 (Seq.slice b 64 (Seq.length b)))

/// Stage 1: the header checks, then the payload digest.
let stage1 (b: bytes) (scratch_len: nat) : U32.t =
  if Seq.length b < 64 then err_hdr_truncated
  else
    let status = header_status b scratch_len in
    if status <> ok then status
    else if digest_matches b then ok
    else err_hdr_sha256_mismatch

/// Buffers that pass the ceiling, scratch and exact-size checks.
let sized (b: bytes) : prop =
  64 <= Seq.length b /\ not (exceeds_ceiling (parse_header b)) /\
  Seq.length b == 4 * file_words (parse_header b)

let header_status_sized (b: bytes{64 <= Seq.length b}) (scratch_len: nat)
  : Lemma (requires header_status b scratch_len = ok)
          (ensures sized b /\ U32.v (needed_scratch (parse_header b)) <= scratch_len)
  = ()
