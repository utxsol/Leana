/// The set of falsified literals in scratch: one stamp per literal code.
///
/// A literal is falsified when its stamp is `base` (falsified by the step itself) or `cur` (falsified
/// only while refuting the current resolvent). Moving to a larger stamp empties a set without
/// writing to memory. Stamps are section positions, so they grow as the stream is read.
module Leana.LRAT.Marks.Pulse
#lang-pulse

open Pulse.Lib.Pervasives
open Leana.Layout
open Leana.Spec.Aux { words }
open Leana.Spec.LRAT
open Leana.Memory.Pulse
open FStar.UInt32 { (+), (<) }
module A = Pulse.Lib.Array
module U32 = FStar.UInt32
module Seq = FStar.Seq

/// Stamps `m` represent `b` at `base`, and `f` at `base` and `cur` together.
let stamped (base cur: U32.t) (b f: falsified) (m: words) : prop =
  Seq.length m == U32.v mark_words /\ U32.v base <= U32.v cur /\
  (forall (i: nat). {:pattern (Seq.index m i) \/ (Seq.index f i) \/ (Seq.index b i)}
     i < U32.v mark_words ==>
       U32.v (Seq.index m i) <= U32.v cur /\
       (Seq.index b i <==> Seq.index m i == base) /\
       (Seq.index f i <==> (Seq.index m i == base \/ Seq.index m i == cur)))

let marking (scratch: A.array U32.t) (base cur: U32.t) (b f: falsified) : slprop =
  exists* m. region scratch marks_base mark_words m ** pure (stamped base cur b f m)

/// Every stamp is smaller than `bound`.
let below (m: words) (bound: nat) : prop =
  Seq.length m == U32.v mark_words /\
  (forall (i: nat). {:pattern Seq.index m i} i < U32.v mark_words ==> U32.v (Seq.index m i) < bound)

let marks_below (scratch: A.array U32.t) (bound: nat) : slprop =
  exists* m. region scratch marks_base mark_words m ** pure (below m bound)

/// Falsifying literals changes `b` only while `cur` is still `base`.
let base_kept (base cur: U32.t) (b b' f': falsified) : prop =
  if base = cur then b' == f' else b' == b

fn check_false (scratch: A.array U32.t) (base cur l: U32.t) (#b #f: erased falsified)
  preserves marking scratch base cur b f
  returns r: bool
  ensures pure (r == is_false f l)
{
  if (l < mark_words) {
    unfold (marking scratch base cur b f);
    let m = read_region scratch marks_base l;
    fold (marking scratch base cur b f);
    m = base || m = cur
  } else {
    false
  }
}

let stamped_falsify (base cur: U32.t) (b f: falsified) (m: words) (l: U32.t{U32.v l < U32.v mark_words})
  : Lemma (requires stamped base cur b f m /\ not (is_false f l))
          (ensures stamped base cur (if base = cur then falsify f l else b) (falsify f l)
                     (Seq.upd m (U32.v l) cur))
  = if base = cur then assert (Seq.equal b f)

let falsify_again (base cur: U32.t) (b f: falsified) (m: words) (l: U32.t)
  : Lemma (requires stamped base cur b f m /\ (is_false f l \/ U32.v l >= U32.v mark_words))
          (ensures falsify f l == f /\ base_kept base cur b b f)
  = assert (Seq.equal (falsify f l) f);
    if base = cur then assert (Seq.equal b f)

fn falsify_literal (scratch: A.array U32.t) (base cur l: U32.t) (#b #f: erased falsified)
  requires marking scratch base cur b f
  ensures exists* b'. marking scratch base cur b' (falsify f l) **
    pure (base_kept base cur b b' (falsify f l))
{
  let already = check_false scratch base cur l;
  unfold (marking scratch base cur b f);
  with m. assert (region scratch marks_base mark_words m);
  if (l < mark_words && not already) {
    stamped_falsify base cur b f m l;
    write_region scratch marks_base l cur;
    fold (marking scratch base cur (if base = cur then falsify f l else b) (falsify f l));
  } else {
    falsify_again base cur b f m l;
    fold (marking scratch base cur b (falsify f l));
  }
}

/// A stamp above all existing ones represents the empty set.
ghost
fn start_marks (scratch: A.array U32.t) (stamp: U32.t) (#bound: nat)
  requires marks_below scratch bound
  requires pure (bound <= U32.v stamp)
  ensures marking scratch stamp stamp none_falsified none_falsified
{
  unfold (marks_below scratch bound);
  fold (marking scratch stamp stamp none_falsified none_falsified);
}

/// Forgets what the previous resolvent falsified and keeps what the step itself falsified.
ghost
fn next_marks (scratch: A.array U32.t) (base cur next: U32.t) (#b #f: falsified)
  requires marking scratch base cur b f
  requires pure (U32.v cur < U32.v next)
  ensures marking scratch base next b b
{
  unfold (marking scratch base cur b f);
  fold (marking scratch base next b b);
}

ghost
fn finish_marks (scratch: A.array U32.t) (base cur: U32.t) (bound: nat) (#b #f: falsified)
  requires marking scratch base cur b f
  requires pure (U32.v cur < bound)
  ensures marks_below scratch bound
{
  unfold (marking scratch base cur b f);
  fold (marks_below scratch bound);
}

ghost
fn weaken_marks (scratch: A.array U32.t) (bound bound': nat)
  requires marks_below scratch bound
  requires pure (bound <= bound')
  ensures marks_below scratch bound'
{
  unfold (marks_below scratch bound);
  fold (marks_below scratch bound');
}

/// Zeroes the stamps, so that nothing the scratch held before can matter.
fn clear_marks (scratch: A.array U32.t) (#m0: erased words)
  requires region scratch marks_base mark_words m0
  ensures marks_below scratch 1
{
  region_length scratch marks_base mark_words;
  let mut i = 0ul;
  while (!i < mark_words)
    invariant exists* vi m. i |-> vi ** region scratch marks_base mark_words m **
      pure (U32.v vi <= U32.v mark_words /\ Seq.length m == U32.v mark_words /\
            (forall (j: nat). {:pattern Seq.index m j} j < U32.v vi ==> Seq.index m j == 0ul))
    decreases (U32.v mark_words - U32.v !i)
  {
    let vi = !i;
    write_region scratch marks_base vi 0ul;
    i := vi + 1ul;
  };
  fold (marks_below scratch 1);
}
