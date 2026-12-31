/// Unit propagation over hints, on the stamps of `Leana.LRAT.Marks.Pulse`.
module Leana.LRAT.Propagate.Pulse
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
open FStar.UInt32 { (+), (-), (<), (<=), (>), (>=) }
module A = Pulse.Lib.Array
module U8 = FStar.UInt8
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// Falsifies the literals `p .. e`, except `kept`.
fn falsify_run (input: A.array U8.t) (sec: U32.t) (scratch: A.array U32.t) (base cur p e kept: U32.t)
    (#len: erased U32.t) (#pm: perm) (#s: erased bytes) (#b #f: erased falsified)
  preserves A.pts_to input #pm s
  requires marking scratch base cur b f
  requires pure (lrat_section s sec len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len /\
                 base_kept base cur b b f)
  ensures exists* b'.
    marking scratch base cur b' (falsify_all (view s sec len) f (U32.v p) (U32.v e) kept) **
    pure (base_kept base cur b b' (falsify_all (view s sec len) f (U32.v p) (U32.v e) kept))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq bq fq. q |-> vq ** marking scratch base cur bq fq **
      pure (U32.v vq <= U32.v e /\ base_kept base cur b bq fq /\
            falsify_all (view s sec len) fq (U32.v vq) (U32.v e) kept ==
            falsify_all (view s sec len) f (U32.v p) (U32.v e) kept)
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    with bq fq. assert (marking scratch base cur bq fq);
    falsify_all_unfold (view s sec len) fq (U32.v vq) (U32.v e) kept;
    let l = read_at input sec vq #len;
    if (l <> kept)
      ensures exists* bn fn_. A.pts_to input #pm s ** q |-> vq ** marking scratch base cur bn fn_ **
        pure (base_kept base cur b bn fn_ /\ fn_ == (if l = kept then reveal fq else falsify fq l))
    {
      falsify_literal scratch base cur l;
    };
    q := vq + 1ul;
  };
  with bq fq. assert (marking scratch base cur bq fq);
  falsify_all_unfold (view s sec len) fq (U32.v e) (U32.v e) kept;
  rewrite (marking scratch base cur bq fq) as
    (marking scratch base cur bq (falsify_all (view s sec len) f (U32.v p) (U32.v e) kept));
}

/// Classifies the clause with literals `p .. e`; see `unit_of`.
fn classify (input: A.array U8.t) (sec: U32.t) (scratch: A.array U32.t) (base cur p e: U32.t)
    (#len: erased U32.t) (#pm: perm) (#s: erased bytes) (#b #f: erased falsified)
  preserves A.pts_to input #pm s
  preserves marking scratch base cur b f
  requires pure (lrat_section s sec len /\ U32.v p <= U32.v e /\ U32.v e <= U32.v len)
  returns r: U32.t
  ensures pure (r == unit_of (view s sec len) f (U32.v p) (U32.v e) no_literal)
{
  let mut q = p;
  let mut u = no_literal;
  while (!q < e)
    invariant exists* vq vu. q |-> vq ** u |-> vu **
      pure (U32.v vq <= U32.v e /\
            unit_of (view s sec len) f (U32.v vq) (U32.v e) vu ==
            unit_of (view s sec len) f (U32.v p) (U32.v e) no_literal)
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    let vu = !u;
    unit_of_unfold (view s sec len) f (U32.v vq) (U32.v e) vu;
    let l = read_at input sec vq #len;
    let already = check_false scratch base cur l;
    if (not already) {
      if (vu <> no_literal && vu <> l) {
        return not_unit;
      };
      u := l;
    };
    q := vq + 1ul;
  };
  let vu = !u;
  unit_of_unfold (view s sec len) f (U32.v e) (U32.v e) vu;
  vu
}

/// Applies the hints `p .. e`; see `propagate`.
fn apply_hints (input: A.array U8.t) (sec: U32.t) (len: capacity) (scratch: A.array U32.t) (n base cur p e: U32.t)
    (#pm: perm) (#s: erased bytes) (#d: erased database) (#b #f: erased falsified)
  preserves A.pts_to input #pm s
  requires pure (lrat_section s sec len)
  preserves table scratch len d
  requires marking scratch base cur b f
  requires pure (U32.v p <= U32.v e /\ U32.v e <= U32.v len /\
                 Seq.length d == U32.v n /\ base_kept base cur b b f)
  returns r: U32.t
  ensures exists* b' f'. marking scratch base cur b' f' **
    pure (base_kept base cur b b' f' /\
          (let g = propagate (view s sec len) d f (U32.v p) (U32.v e) in
           r == g.outcome /\ f' == g.marks))
{
  let mut q = p;
  while (!q < e)
    invariant exists* vq bq fq. q |-> vq ** marking scratch base cur bq fq **
      pure (U32.v vq <= U32.v e /\ base_kept base cur b bq fq /\
            propagate (view s sec len) d fq (U32.v vq) (U32.v e) ==
            propagate (view s sec len) d f (U32.v p) (U32.v e))
    decreases (U32.v e - U32.v !q)
  {
    let vq = !q;
    with bq fq. assert (marking scratch base cur bq fq);
    propagate_unfold (view s sec len) d fq (U32.v vq) (U32.v e);
    let hint = read_at input sec vq #len;
    let k = find_clause scratch len n (hint_id hint);
    if (k >= n) {
      return hint_not_unit;
    };
    find_live d (hint_id hint);
    let c = read_span scratch len k;
    let u = classify input sec scratch base cur c.first_word c.end_word #len;
    if (u = no_literal) {
      return conflict;
    };
    if (u = not_unit) {
      return hint_not_unit;
    };
    falsify_literal scratch base cur (negate u);
    q := vq + 1ul;
  };
  with bq fq. assert (marking scratch base cur bq fq);
  propagate_unfold (view s sec len) d fq (U32.v e) (U32.v e);
  no_conflict
}
