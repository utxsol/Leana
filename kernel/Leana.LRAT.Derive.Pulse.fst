/// The RUP and RAT checks of one Add Clause step.
module Leana.LRAT.Derive.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Types
open Leana.Spec.Wire { bytes }
open Leana.Spec.Aux { words, at }
open Leana.Spec.LRAT
open Leana.LRAT.Unfold
open Leana.Memory.Pulse
open Leana.LRAT.Scan.Pulse
open Leana.LRAT.Table.Pulse
open Leana.LRAT.Marks.Pulse
open Leana.LRAT.Propagate.Pulse
open FStar.UInt32 { (+), (-), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// The resolvent named by the marker at `q`, whose RUP hints end at `stop`. Uses `q` as the stamp.
fn check_resolvent (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (n base negated q stop: U32.t) (#cur: erased U32.t)
    (#pm: perm) (#s: erased bytes) (#d: erased database) (#b #f: erased falsified)
  preserves A.pts_to input #pm s
  preserves table scratch len d
  requires marking scratch base cur b f
  requires pure (lrat_section s sec len /\ U32.v base <= U32.v cur /\ U32.v cur < U32.v q /\
                 U32.v q < U32.v stop /\ U32.v stop <= U32.v len /\ Seq.length d == U32.v n)
  returns r: bool
  ensures exists* cur' f'. marking scratch base cur' b f' **
    pure (U32.v base <= U32.v cur' /\ U32.v cur' <= U32.v q /\
          (let v = view s sec len in
           let k = find d (hint_id (at v (U32.v q))) in
           r == (k < Seq.length d &&
                 (let c = Seq.index d k in
                  occurs v negated c.first (last_literal c) &&
                  (propagate v d (falsify_all v b c.first (last_literal c) negated)
                     (U32.v q + 1) (U32.v stop)).outcome = conflict))))
{
  let hint = read_at input sec q #len;
  let k = find_clause scratch len n (hint_id hint);
  if (k >= n) {
    return false;
  };
  find_live d (hint_id hint);
  let c = read_span scratch len k;
  let partner = check_occurs input sec negated c.first_word c.end_word #len;
  if (not partner) {
    return false;
  };
  next_marks scratch base cur q;
  falsify_run input sec scratch base q c.first_word c.end_word negated #len;
  let outcome = apply_hints input sec len scratch n base q (q + 1ul) stop;
  with b' f'. assert (marking scratch base q b' f');
  rewrite (marking scratch base q b' f') as (marking scratch base q b f');
  outcome = conflict
}

/// Every marker among the hints `p .. e`; see `resolvents_refuted`.
fn check_resolvents (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (n base negated p e: U32.t)
    (#pm: perm) (#s: erased bytes) (#d: erased database) (#b: erased falsified)
  preserves A.pts_to input #pm s
  preserves table scratch len d
  requires marking scratch base base b b
  requires pure (lrat_section s sec len /\ U32.v base < U32.v p /\ U32.v p <= U32.v e /\
                 U32.v e <= U32.v len /\ Seq.length d == U32.v n)
  returns r: bool
  ensures marks_below scratch (U32.v e)
  ensures pure (r == resolvents_refuted (view s sec len) d b negated (U32.v p) (U32.v e))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq cur f. q |-> vq ** marking scratch base cur b f **
      pure (U32.v base <= U32.v cur /\ U32.v cur < U32.v vq /\ U32.v vq <= U32.v e /\
            resolvents_refuted (view s sec len) d b negated (U32.v vq) (U32.v e) ==
            resolvents_refuted (view s sec len) d b negated (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    resolvents_refuted_unfold (view s sec len) d b negated (U32.v vq) (U32.v e);
    let stop = find_marker input sec (vq + 1ul) e #len;
    with cur f. assert (marking scratch base cur b f);
    let refuted = check_resolvent input sec len scratch n base negated vq stop;
    if (not refuted) {
      with cur' f'. assert (marking scratch base cur' b f');
      finish_marks scratch base cur' (U32.v e);
      return false;
    };
    q := stop;
  };
  with cur f. assert (marking scratch base cur b f);
  finish_marks scratch base cur (U32.v e);
  resolvents_refuted_unfold (view s sec len) d b negated (U32.v e) (U32.v e);
  true
}

/// Every active clause with the negated pivot is named by a marker; see `partners_named`.
fn check_partners (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (n negated p e: U32.t) (#pm: perm) (#s: erased bytes) (#d: erased database)
  preserves A.pts_to input #pm s
  preserves table scratch len d
  requires pure (lrat_section s sec len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len /\
                 Seq.length d == U32.v n)
  returns r: bool
  ensures pure (r == partners_named (view s sec len) d negated (U32.v p) (U32.v e) 0)
{
  let mut k = 0ul;
  while (!k < n)
    invariant exists* vk. k |-> vk **
      pure (U32.v vk <= Seq.length d /\
            partners_named (view s sec len) d negated (U32.v p) (U32.v e) (U32.v vk) ==
            partners_named (view s sec len) d negated (U32.v p) (U32.v e) 0)
    decreases (U32.v n - U32.v !k)
  {
    let vk = !k;
    partners_named_unfold (view s sec len) d negated (U32.v p) (U32.v e) (U32.v vk);
    let c = read_span scratch len vk;
    if (c.first_word <> 0ul) {
      let partner = check_occurs input sec negated c.first_word c.end_word #len;
      if (partner) {
        let id = read_clause_id scratch len vk;
        let named = check_marker_names input sec id p e #len;
        if (not named) {
          return false;
        }
      }
    };
    k := vk + 1ul;
  };
  partners_named_unfold (view s sec len) d negated (U32.v p) (U32.v e) (Seq.length d);
  true
}

/// Status of an Add Clause step with literals `first .. p` and hints `p .. e`; see `derivation_status`.
/// `base` is a stamp above every stamp in use.
fn check_derivation (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t)
    (n base first p e: U32.t)
    (#pm: perm) (#s: erased bytes) (#d: erased database)
  preserves A.pts_to input #pm s
  preserves table scratch len d
  requires marks_below scratch (U32.v base)
  requires pure (lrat_section s sec len /\ U32.v base < U32.v p /\ U32.v first <= U32.v p /\
                 U32.v p <= U32.v e /\ U32.v e <= U32.v len /\ Seq.length d == U32.v n)
  returns r: U32.t
  ensures marks_below scratch (U32.v e)
  ensures pure (U32.v first <= U32.v p /\
                r == derivation_status (view s sec len) d (U32.v first) (U32.v p - U32.v first)
                       (U32.v p) (U32.v e))
{
  let stop = find_marker input sec p e #len;
  start_marks scratch base;
  falsify_run input sec scratch base base first p no_literal #len;
  let outcome = apply_hints input sec len scratch n base base p stop;
  with b f. assert (marking scratch base base b f);
  if (outcome = conflict) {
    finish_marks scratch base base (U32.v e);
    ok
  } else if (stop >= e) {
    finish_marks scratch base base (U32.v e);
    err_lrat_rup_failed
  } else if (outcome = hint_not_unit || first = p) {
    finish_marks scratch base base (U32.v e);
    err_lrat_rat_failed
  } else {
    let pivot = read_at input sec first #len;
    rewrite (marking scratch base base b f) as (marking scratch base base f f);
    let refuted = check_resolvents input sec len scratch n base (negate pivot) stop e;
    let named = check_partners input sec len scratch n (negate pivot) p e;
    if (refuted && named) { ok } else { err_lrat_rat_failed }
  }
}
