/// Stage 2 in Pulse: walks the auxiliary pool and tabulates which words start which kind of record.
module Leana.Aux.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Spec.Wire { bytes }
open Leana.Spec.Aux
open Leana.Layout
open Leana.Memory.Pulse
open FStar.UInt32 { (+), (-), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// `kinds` classifies every pool word below `p` and is zero from there on.
let classified (flags: U32.t) (aux kinds: words) (p: nat) : prop =
  Seq.length aux <= U32.v max_aux_pool_words /\
  Seq.length kinds == Seq.length aux /\
  (forall (t: nat). {:pattern Seq.index kinds t} t < Seq.length aux ==>
    Seq.index kinds t == (if t < p then kind_at flags aux t else kind_none))

let classified_step (flags: U32.t) (aux kinds: words) (p: nat)
  : Lemma (requires classified flags aux kinds p /\ walked aux p /\ record_ok flags aux p)
          (ensures p < Seq.length kinds /\
                   classified flags aux (Seq.upd kinds p (record_kind (at aux p))) (next_record aux p))
  = walked_step aux p

fn clear_kinds (scratch: A.array U32.t) (n: U32.t) (#k0: erased words) (#flags: erased U32.t)
    (#aux: erased words)
  requires region scratch kinds_base n k0
  requires pure (U32.v n == Seq.length aux /\ U32.v n <= U32.v max_aux_pool_words)
  ensures exists* k. region scratch kinds_base n k ** pure (classified flags aux k 0)
{
  region_length scratch kinds_base n;
  let mut i = 0ul;
  while (!i < n)
    invariant exists* vi k. i |-> vi ** region scratch kinds_base n k **
      pure (U32.v vi <= U32.v n /\ Seq.length k == U32.v n /\
            (forall (t: nat). {:pattern Seq.index k t} t < U32.v vi ==> Seq.index k t == kind_none))
    decreases (U32.v n - U32.v !i)
  {
    let vi = !i;
    write_region scratch kinds_base vi kind_none;
    i := vi + 1ul;
  }
}

fn check_record (input: A.array U8.t) (base len flags p: U32.t) (#pm: perm) (#s: erased bytes)
  preserves A.pts_to input #pm s
  requires pure (in_bounds s base len /\ U32.v p < U32.v len)
  returns r: bool
  ensures pure (r == record_ok flags (view s base len) (U32.v p))
{
  let header = read_view input base p #len;
  let kind = record_kind header;
  let n = record_length header;
  if (n > len - p - 1ul || not (kind_enabled flags kind)) {
    false
  } else if (kind = kind_ind_desc && n >= ind_desc_fixed_words) {
    let arm_count = read_view input base (p + 2ul) #len;
    length_matches kind n arm_count
  } else {
    length_matches kind n 0ul
  }
}

/// Returns the Stage 2 status and leaves the record classification in scratch.
fn walk_pool (input: A.array U8.t) (base len flags: U32.t) (scratch: A.array U32.t)
    (#pm: perm) (#s: erased bytes) (#k0: erased words)
  preserves A.pts_to input #pm s
  requires region scratch kinds_base len k0
  requires pure (in_bounds s base len /\ U32.v len <= U32.v max_aux_pool_words)
  returns r: U32.t
  ensures exists* k. region scratch kinds_base len k **
    pure (r == stage2 flags (view s base len) /\
          (r == ok ==> classified flags (view s base len) k (U32.v len)))
{
  clear_kinds scratch len #_ #flags #(view s base len);
  walked_start (view s base len);
  let mut p = 0ul;
  while (!p < len)
    invariant exists* vp k. p |-> vp ** region scratch kinds_base len k **
      pure (U32.v vp <= U32.v len /\ classified flags (view s base len) k (U32.v vp) /\
            walked (view s base len) (U32.v vp) /\
            walk flags (view s base len) (U32.v vp) == stage2 flags (view s base len))
    decreases (U32.v len - U32.v !p)
  {
    let vp = !p;
    walk_unfold flags (view s base len) (U32.v vp);
    let good = check_record input base len flags vp;
    if (not good) {
      return err_aux_malformed_record;
    };
    let header = read_view input base vp #len;
    with k. assert (region scratch kinds_base len k);
    classified_step flags (view s base len) k (U32.v vp);
    walked_step (view s base len) (U32.v vp);
    write_region scratch kinds_base vp (record_kind header);
    p := vp + 1ul + record_length header;
  };
  walk_unfold flags (view s base len) (U32.v len);
  ok
}
