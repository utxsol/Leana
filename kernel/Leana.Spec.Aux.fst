/// Stage 2 of `.kcert` v1.0: the auxiliary pool walk (docs/.kcert.md sections 4 and 8).
module Leana.Spec.Aux

open Leana.Types
module U32 = FStar.UInt32
module Seq = FStar.Seq

type words = Seq.seq U32.t

let record_kind (w: U32.t) : U32.t = U32.rem w 65536ul
let record_length (w: U32.t) : U32.t = U32.div w 65536ul

/// Kinds whose payload is any non-zero number of words. Stages 1-4 do not look inside them; rejecting
/// LOCKSTEP_WITNESS is left to Stage 6 (ruling R7).
let is_open_length (kind: U32.t) : bool = kind = kind_rodata_data || kind = kind_lockstep_witness

/// Kinds 1-4 are always allowed; 5 needs HAS_X64_METADATA; 6, 7 and 8 need HAS_SBPF_V3.
let kind_enabled (flags kind: U32.t) : bool =
  if kind = kind_x64_lower_map then has_flag flags has_x64_metadata
  else if kind = kind_loop_bound || is_open_length kind then has_flag flags has_sbpf_v3
  else U32.gte kind kind_bv64_lit && U32.lte kind kind_sbpf_lower_map

/// Whether a payload length is the listed one. `arm_count` is the record's second payload word.
let length_matches (kind len arm_count: U32.t) : bool =
  if kind = kind_bv64_lit then len = bv64_lit_words
  else if kind = kind_ind_desc then
    U32.gte len ind_desc_fixed_words && U32.sub len ind_desc_fixed_words = arm_count
  else if is_open_length kind then U32.gt len 0ul
  else len = fixed_record_words

/// The word at `p`, or zero past the end of the section.
let at (s: words) (p: nat) : U32.t = if p < Seq.length s then Seq.index s p else 0ul

/// The record whose header is at `p` is known, enabled, inside the pool and of the right length.
let record_ok (flags: U32.t) (aux: words) (p: nat) : bool =
  p < Seq.length aux &&
  (let kind = record_kind (at aux p) in
   let len = record_length (at aux p) in
   p + 1 + U32.v len <= Seq.length aux && kind_enabled flags kind &&
   length_matches kind len (at aux (p + 2)))

/// Words left from `p` to the end of the section.
let remaining (s: words) (p: nat) : nat = if p < Seq.length s then Seq.length s - p else 0

let next_record (aux: words) (p: nat) : nat = p + 1 + U32.v (record_length (at aux p))

let rec walk (flags: U32.t) (aux: words) (p: nat) : Tot U32.t (decreases (remaining aux p)) =
  if p >= Seq.length aux then ok
  else if record_ok flags aux p then walk flags aux (next_record aux p)
  else err_aux_malformed_record

let stage2 (flags: U32.t) (aux: words) : U32.t = walk flags aux 0

/// Whether walking from `p` visits a record header at `target`.
let rec visits (aux: words) (p target: nat) : Tot bool (decreases (remaining aux p)) =
  if p >= Seq.length aux || target < p then false
  else p = target || visits aux (next_record aux p) target

/// The kind of the well-formed record that starts at `p`, or `kind_none` if none starts there.
let kind_at (flags: U32.t) (aux: words) (p: nat) : U32.t =
  if visits aux 0 p && record_ok flags aux p then record_kind (at aux p) else kind_none

let walk_unfold (flags: U32.t) (aux: words) (p: nat)
  : Lemma (walk flags aux p ==
           (if p >= Seq.length aux then ok
            else if record_ok flags aux p then walk flags aux (next_record aux p)
            else err_aux_malformed_record))
  = norm_spec [delta_once [`%walk]; zeta] (walk flags aux p)

let visits_unfold (aux: words) (p target: nat)
  : Lemma (visits aux p target ==
           (if p >= Seq.length aux || target < p then false
            else p = target || visits aux (next_record aux p) target))
  = norm_spec [delta_once [`%visits]; zeta] (visits aux p target)

/// Records below `p` are already classified; those from `p` on are found by walking from `p`.
let walked (aux: words) (p: nat) : prop =
  forall (t: nat). {:pattern visits aux 0 t} t >= p ==> visits aux 0 t == visits aux p t

let walked_start (aux: words) : Lemma (walked aux 0) = ()

/// One walk step: `p` starts a record, and no record starts strictly inside it.
let walked_step (aux: words) (p: nat{p < Seq.length aux})
  : Lemma (requires walked aux p)
          (ensures walked aux (next_record aux p) /\ visits aux 0 p /\
                   (forall (t: nat). {:pattern visits aux 0 t}
                      p < t /\ t < next_record aux p ==> not (visits aux 0 t)))
  = let q = next_record aux p in
    let step (t: nat) : Lemma (visits aux p t == (if t < p then false else p = t || visits aux q t)) =
      visits_unfold aux p t in
    let inside (t: nat) : Lemma (t < q ==> not (visits aux q t)) = visits_unfold aux q t in
    FStar.Classical.forall_intro step;
    FStar.Classical.forall_intro inside
